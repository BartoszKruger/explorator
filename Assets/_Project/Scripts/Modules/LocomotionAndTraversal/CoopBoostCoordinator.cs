using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// 2-Player Co-op Boost coordinator (GDO Section 6).
    /// Enables two synchronized players at designated high ledges/pipes unreachable by a single agent
    /// to perform a mutual boost maneuver elevating the partner onto the upper route.
    /// </summary>
    public sealed class CoopBoostCoordinator : ICoopBoostCoordinator
    {
        private struct ActiveBoostSession
        {
            public SimEntityId BoosterId;
            public SimEntityId ClimberId;
            public TraversalAnchorDescriptor TargetAnchor;
            public float NormalizedProgress;
        }

        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly List<ActiveBoostSession> _activeSessions = new List<ActiveBoostSession>(2);

        public CoopBoostCoordinator(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
        }

        public bool IsBoostActiveFor(SimEntityId entityId)
        {
            for (int i = 0; i < _activeSessions.Count; i++)
            {
                if (_activeSessions[i].BoosterId == entityId || _activeSessions[i].ClimberId == entityId)
                {
                    return true;
                }
            }
            return false;
        }

        public float GetNormalizedProgress(SimEntityId entityId)
        {
            for (int i = 0; i < _activeSessions.Count; i++)
            {
                if (_activeSessions[i].BoosterId == entityId || _activeSessions[i].ClimberId == entityId)
                {
                    return _activeSessions[i].NormalizedProgress;
                }
            }
            return 0f;
        }

        public bool CanInitiateBoost(
            in CoopBoostRequest request,
            MechanicalCapabilityFlags boosterCapabilities,
            MechanicalCapabilityFlags climberCapabilities)
        {
            if (_authority != null && _authority.SessionMode != GameSessionMode.TwoPlayerCoop)
            {
                return false;
            }

            if (!request.BoosterEntityId.IsValid
                || !request.ClimberEntityId.IsValid
                || request.BoosterEntityId == request.ClimberEntityId
                || !request.TargetAnchor.AnchorEntityId.IsValid)
            {
                return false;
            }

            if (IsBoostActiveFor(request.BoosterEntityId) || IsBoostActiveFor(request.ClimberEntityId))
            {
                return false;
            }

            // Booster requires Co-op Boost Assist capability; climber requires Vertical Traversal capability.
            if ((boosterCapabilities & MechanicalCapabilityFlags.CoopBoostAssist) == 0
                || (climberCapabilities & MechanicalCapabilityFlags.VerticalTraversal) == 0)
            {
                return false;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
            if (request.TargetAnchor.HeightMeters > cfg.CoopBoostMaxHeight)
            {
                return false;
            }

            float maxPartnerDist = cfg.CoopBoostAssistRadius;
            if ((request.BoosterPosition - request.ClimberPosition).sqrMagnitude > maxPartnerDist * maxPartnerDist)
            {
                return false;
            }

            return true;
        }

        public bool TryBeginCoopBoost(in CoopBoostRequest request)
        {
            return TryBeginCoopBoost(in request, MechanicalCapabilityFlags.All, MechanicalCapabilityFlags.All);
        }

        public bool TryBeginCoopBoost(
            in CoopBoostRequest request,
            MechanicalCapabilityFlags boosterCapabilities,
            MechanicalCapabilityFlags climberCapabilities)
        {
            if (_authority != null && !_authority.HasStateAuthority)
            {
                return false;
            }

            if (!CanInitiateBoost(in request, boosterCapabilities, climberCapabilities))
            {
                return false;
            }

            _activeSessions.Add(new ActiveBoostSession
            {
                BoosterId = request.BoosterEntityId,
                ClimberId = request.ClimberEntityId,
                TargetAnchor = request.TargetAnchor,
                NormalizedProgress = 0f
            });

            _eventBus?.Publish(new CoopBoostStateChangedEvent(
                request.BoosterEntityId,
                request.ClimberEntityId,
                request.TargetAnchor.WorldPosition,
                isActive: true,
                completed: false));

            return true;
        }

        public void TickBoosts(float deltaTime, Action<SimEntityId, TraversalAnchorDescriptor> onClimberElevated)
        {
            if (deltaTime <= 0f || _activeSessions.Count == 0)
            {
                return;
            }

            float duration = Mathf.Max(0.1f, _configProvider.Current.LocomotionAndTraversal.CoopBoostDurationSeconds);

            for (int i = _activeSessions.Count - 1; i >= 0; i--)
            {
                ActiveBoostSession session = _activeSessions[i];
                session.NormalizedProgress = Mathf.Clamp01(session.NormalizedProgress + (deltaTime / duration));

                if (session.NormalizedProgress >= 1f)
                {
                    _activeSessions.RemoveAt(i);
                    onClimberElevated?.Invoke(session.ClimberId, session.TargetAnchor);

                    _eventBus?.Publish(new CoopBoostStateChangedEvent(
                        session.BoosterId,
                        session.ClimberId,
                        session.TargetAnchor.WorldPosition,
                        isActive: false,
                        completed: true));
                }
                else
                {
                    _activeSessions[i] = session;
                }
            }
        }

        public void CancelCoopBoost(SimEntityId participantEntityId)
        {
            for (int i = _activeSessions.Count - 1; i >= 0; i--)
            {
                ActiveBoostSession session = _activeSessions[i];
                if (session.BoosterId == participantEntityId || session.ClimberId == participantEntityId)
                {
                    _activeSessions.RemoveAt(i);
                    _eventBus?.Publish(new CoopBoostStateChangedEvent(
                        session.BoosterId,
                        session.ClimberId,
                        session.TargetAnchor.WorldPosition,
                        isActive: false,
                        completed: false));
                }
            }
        }
    }
}
