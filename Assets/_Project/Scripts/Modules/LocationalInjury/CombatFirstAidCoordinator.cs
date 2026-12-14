using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocationalInjury
{
    /// <summary>
    /// Deterministic Combat First Aid coordinator (GDO Sections 3 &amp; 6).
    /// Enforces safe-cover initiation, full defenseless lock during bandaging, cancellation upon interruption
    /// without partial healing, and 2-Player Co-op partner assistance acceleration.
    /// </summary>
    public sealed class CombatFirstAidCoordinator : IFirstAidCoordinator
    {
        private struct ActiveFirstAidSession
        {
            public SimEntityId PatientId;
            public SimEntityId ProviderId;
            public LimbRegion TargetRegion;
            public FirstAidMode Mode;
            public Vector3 AnchorPosition;
            public float NormalizedProgress;
        }

        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly Func<SimEntityId, IInjuryReceiver> _receiverLookup;

        private readonly Dictionary<SimEntityId, ActiveFirstAidSession> _sessions = new Dictionary<SimEntityId, ActiveFirstAidSession>(SessionConstraints.MaxSupportedPlayers);
        private readonly List<SimEntityId> _iterationScratch = new List<SimEntityId>(SessionConstraints.MaxSupportedPlayers);
        private FirstAidReplicationState _lastReplicatedState;

        public SimEntityId AuthorityEntityId => SimEntityId.Invalid;

        public CombatFirstAidCoordinator(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            Func<SimEntityId, IInjuryReceiver> receiverLookup)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _receiverLookup = receiverLookup ?? throw new ArgumentNullException(nameof(receiverLookup));
        }

        public bool IsFirstAidActive(SimEntityId patientEntityId)
        {
            return patientEntityId.IsValid && _sessions.ContainsKey(patientEntityId);
        }

        public bool TryGetActiveSession(SimEntityId patientEntityId, out FirstAidReplicationState sessionState)
        {
            if (_sessions.TryGetValue(patientEntityId, out ActiveFirstAidSession session))
            {
                sessionState = ToReplicationState(in session, isActive: true);
                return true;
            }

            sessionState = default;
            return false;
        }

        public bool TryBeginFirstAid(in FirstAidRequest request)
        {
            if (_authority != null && !_authority.HasStateAuthority)
            {
                return false;
            }

            if (!request.PatientEntityId.IsValid || _sessions.ContainsKey(request.PatientEntityId))
            {
                return false;
            }

            IInjuryReceiver patient = _receiverLookup(request.PatientEntityId);
            if (patient == null)
            {
                return false;
            }

            LocationalInjuryConfig cfg = _configProvider.Current.LocationalInjury;
            if (cfg.RequireCoverForFirstAid && !request.PatientIsInSafeCover)
            {
                return false;
            }

            LimbInjurySeverity targetSeverity = request.TargetRegion == LimbRegion.UpperLimb
                ? patient.UpperLimbSeverity
                : patient.LowerLimbSeverity;

            if (targetSeverity == LimbInjurySeverity.Intact)
            {
                return false;
            }

            FirstAidMode mode = request.Mode;
            SimEntityId providerId = request.ProviderEntityId;
            if (mode == FirstAidMode.CoopPartnerAssisted)
            {
                if (!providerId.IsValid || providerId == request.PatientEntityId)
                {
                    return false;
                }

                float maxAssistDist = cfg.CoopFirstAidAssistRangeMeters;
                if ((request.PatientPosition - request.ProviderPosition).sqrMagnitude > maxAssistDist * maxAssistDist)
                {
                    return false;
                }
            }
            else
            {
                mode = FirstAidMode.SelfAdministered;
                providerId = request.PatientEntityId;
            }

            var session = new ActiveFirstAidSession
            {
                PatientId = request.PatientEntityId,
                ProviderId = providerId,
                TargetRegion = request.TargetRegion,
                Mode = mode,
                AnchorPosition = request.PatientPosition,
                NormalizedProgress = 0f
            };

            _sessions[request.PatientEntityId] = session;
            patient.SetFirstAidDefenselessLock(true);

            PublishAndReplicate(in session, isActive: true, wasCompleted: false, wasInterrupted: false);
            return true;
        }

        public bool TryAttachCoopAssistant(SimEntityId patientEntityId, SimEntityId partnerEntityId, Vector3 patientPos, Vector3 partnerPos)
        {
            if (_authority != null && !_authority.HasStateAuthority)
            {
                return false;
            }

            if (!partnerEntityId.IsValid || partnerEntityId == patientEntityId)
            {
                return false;
            }

            if (!_sessions.TryGetValue(patientEntityId, out ActiveFirstAidSession session))
            {
                return false;
            }

            float maxRange = _configProvider.Current.LocationalInjury.CoopFirstAidAssistRangeMeters;
            if ((patientPos - partnerPos).sqrMagnitude > maxRange * maxRange)
            {
                return false;
            }

            session.ProviderId = partnerEntityId;
            session.Mode = FirstAidMode.CoopPartnerAssisted;
            _sessions[patientEntityId] = session;

            PublishAndReplicate(in session, isActive: true, wasCompleted: false, wasInterrupted: false);
            return true;
        }

        public bool TryDetachCoopAssistant(SimEntityId patientEntityId, SimEntityId partnerEntityId)
        {
            if (_authority != null && !_authority.HasStateAuthority)
            {
                return false;
            }

            if (!_sessions.TryGetValue(patientEntityId, out ActiveFirstAidSession session))
            {
                return false;
            }

            if (session.Mode != FirstAidMode.CoopPartnerAssisted || session.ProviderId != partnerEntityId)
            {
                return false;
            }

            // Partner can break off to cover the sector; patient continues self-bandaging at standard speed.
            session.ProviderId = patientEntityId;
            session.Mode = FirstAidMode.SelfAdministered;
            _sessions[patientEntityId] = session;

            PublishAndReplicate(in session, isActive: true, wasCompleted: false, wasInterrupted: false);
            return true;
        }

        public void TickFirstAid(float deltaTime)
        {
            if (deltaTime <= 0f || _sessions.Count == 0)
            {
                return;
            }

            if (_authority != null && !_authority.HasStateAuthority)
            {
                return;
            }

            LocationalInjuryConfig cfg = _configProvider.Current.LocationalInjury;
            _iterationScratch.Clear();
            foreach (SimEntityId patientId in _sessions.Keys)
            {
                _iterationScratch.Add(patientId);
            }

            for (int i = 0; i < _iterationScratch.Count; i++)
            {
                SimEntityId patientId = _iterationScratch[i];
                if (!_sessions.TryGetValue(patientId, out ActiveFirstAidSession session))
                {
                    continue;
                }

                float duration = session.Mode == FirstAidMode.CoopPartnerAssisted
                    ? cfg.CoopPartnerFirstAidDurationSeconds
                    : cfg.SelfFirstAidDurationSeconds;

                float safeDuration = Mathf.Max(0.05f, duration);
                session.NormalizedProgress = Mathf.Clamp01(session.NormalizedProgress + (deltaTime / safeDuration));

                if (session.NormalizedProgress >= 1f)
                {
                    CompleteSession(in session);
                }
                else
                {
                    _sessions[patientId] = session;
                    PublishAndReplicate(in session, isActive: true, wasCompleted: false, wasInterrupted: false);
                }
            }
        }

        public void ValidatePatientContinuity(SimEntityId patientEntityId, Vector3 currentPatientPosition, bool isInSafeCover)
        {
            if (!_sessions.TryGetValue(patientEntityId, out ActiveFirstAidSession session))
            {
                return;
            }

            LocationalInjuryConfig cfg = _configProvider.Current.LocationalInjury;
            if (cfg.RequireCoverForFirstAid && !isInSafeCover)
            {
                CancelFirstAid(patientEntityId);
                return;
            }

            float maxMove = cfg.FirstAidCancelMovementThreshold;
            if ((currentPatientPosition - session.AnchorPosition).sqrMagnitude > maxMove * maxMove)
            {
                CancelFirstAid(patientEntityId);
            }
        }

        public void CancelFirstAid(SimEntityId patientEntityId)
        {
            if (!_sessions.TryGetValue(patientEntityId, out ActiveFirstAidSession session))
            {
                return;
            }

            _sessions.Remove(patientEntityId);
            IInjuryReceiver patient = _receiverLookup(patientEntityId);
            patient?.SetFirstAidDefenselessLock(false);

            // GDO Section 3: Interrupting cancels recovery with zero partial limb restoration.
            session.NormalizedProgress = 0f;
            PublishAndReplicate(in session, isActive: false, wasCompleted: false, wasInterrupted: true);
        }

        public FirstAidReplicationState CaptureAuthoritativeState(uint tick)
        {
            _lastReplicatedState.SequenceTick = tick;
            return _lastReplicatedState;
        }

        public void ApplyAuthoritativeState(in FirstAidReplicationState state)
        {
            _lastReplicatedState = state;
            IInjuryReceiver patient = _receiverLookup(state.PatientEntityId);
            if (!state.IsActive)
            {
                _sessions.Remove(state.PatientEntityId);
                patient?.SetFirstAidDefenselessLock(false);
                return;
            }

            _sessions[state.PatientEntityId] = new ActiveFirstAidSession
            {
                PatientId = state.PatientEntityId,
                ProviderId = state.ProviderEntityId,
                TargetRegion = state.TargetRegion,
                Mode = state.Mode,
                AnchorPosition = Vector3.zero,
                NormalizedProgress = state.NormalizedProgress
            };
            patient?.SetFirstAidDefenselessLock(true);
        }

        private void CompleteSession(in ActiveFirstAidSession session)
        {
            _sessions.Remove(session.PatientId);
            IInjuryReceiver patient = _receiverLookup(session.PatientId);
            if (patient != null)
            {
                patient.SetFirstAidDefenselessLock(false);
                patient.RestoreLimbSeverity(session.TargetRegion, LimbInjurySeverity.Intact, stopBleeding: true);
            }

            PublishAndReplicate(in session, isActive: false, wasCompleted: true, wasInterrupted: false);
        }

        private void PublishAndReplicate(
            in ActiveFirstAidSession session,
            bool isActive,
            bool wasCompleted,
            bool wasInterrupted)
        {
            _eventBus?.Publish(new FirstAidStateChangedEvent(
                session.PatientId,
                session.ProviderId,
                session.TargetRegion,
                session.Mode,
                session.NormalizedProgress,
                isActive,
                wasCompleted,
                wasInterrupted));

            _lastReplicatedState = ToReplicationState(in session, isActive);
            if (_authority != null && _authority.HasStateAuthority)
            {
                _authority.Replicator?.ReplicateFirstAid(in _lastReplicatedState);
            }
        }

        private FirstAidReplicationState ToReplicationState(in ActiveFirstAidSession session, bool isActive)
        {
            return new FirstAidReplicationState
            {
                PatientEntityId = session.PatientId,
                ProviderEntityId = session.ProviderId,
                SequenceTick = _authority != null ? _authority.CurrentSimulationTick : 0u,
                TargetRegion = session.TargetRegion,
                Mode = session.Mode,
                NormalizedProgress = session.NormalizedProgress,
                IsActive = isActive
            };
        }
    }
}
