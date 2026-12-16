using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Blackboard;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.AISocialNetwork
{
    /// <summary>
    /// Concrete GDO v1.0 AI Agent participating in:
    /// - Time-sliced Distance-LOD sensory updates (spatial grid + cone math BEFORE LOS raycasts)
    /// - Event-driven acoustic reception &amp; Blackboard knowledge sharing
    /// - Asymmetric Lethal vs. Non-Lethal neutralization consequences (blood trails vs. temporary unconsciousness &amp; ally wake-up alarms)
    /// - Conversational Continuity &amp; Scheduled HQ Check-ins
    /// </summary>
    public sealed class AIAgentController : IAIAgent
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly IDomainPoolRegistry _poolRegistry;
        private readonly IAIBlackboardNetwork _blackboardNetwork;
        private readonly IAIVisionLosBackend _visionLosBackend;
        private readonly Action<SimEntityId, NeutralizationMethod, Vector3, RoomId, float> _onNeutralizationCompleted;
        private readonly Action<SimEntityId, SimEntityId, double> _onDiscoveredUnconsciousAlly;
        private readonly Func<Vector3[], int> _playerPositionsProvider;
        private Func<Vector3[], int> _playerVisualTargetsProvider;

        private readonly List<BodySpatialRecord> _bodyQueryScratch = new List<BodySpatialRecord>(8);
        private readonly List<PooledBloodStainMarker> _bloodQueryScratch = new List<PooledBloodStainMarker>(16);
        private readonly List<PooledBloodStainMarker> _spawnedBloodMarkers = new List<PooledBloodStainMarker>(8);
        private readonly Vector3[] _playerPosScratch = new Vector3[SessionConstraints.MaxSupportedPlayers];

        private BodySpatialRecord _ownBodyRecord;
        private float _unconsciousRemainingSeconds;
        private float _reviveAllyAnimTimer;
        private float _suspicionGauge;

        public SimEntityId AgentId { get; }
        public SimEntityId AuthorityEntityId => AgentId;
        public RoomId CurrentRoomId { get; private set; }
        public Vector3 WorldPosition { get; private set; }
        public Vector3 ForwardDirection { get; private set; }
        public Vector3 InterestPosition { get; private set; }
        public AIAlertTier CurrentAlertTier { get; private set; } = AIAlertTier.Unaware;
        public AgentVitalState VitalState { get; private set; } = AgentVitalState.Active;
        public RadioLinkState RadioLinkState { get; private set; } = RadioLinkState.Unlinked;
        public float VisionRangeMeters => _configProvider.Current.AISocialNetwork.BaseVisionRangeMeters;
        public float VisionHalfAngleDegrees => _configProvider.Current.AISocialNetwork.BaseVisionHalfAngleDegrees;
        public float HearingSensitivityMultiplier { get; set; } = 1f;
        public bool IsActiveForScheduling => VitalState != AgentVitalState.Deceased;
        public IBlackboard LocalBlackboard { get; }
        public bool IsRevivingUnconsciousAlly => _reviveAllyAnimTimer > 0f;

        public int VisionLosRaycastCount { get; private set; }

        public AIAgentController(
            SimEntityId agentId,
            Vector3 initialPosition,
            Vector3 initialForward,
            RoomId initialRoomId,
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            ISpatialPartitioningService spatialService,
            IDomainPoolRegistry poolRegistry,
            IAIBlackboardNetwork blackboardNetwork,
            IAIVisionLosBackend visionLosBackend = null,
            Action<SimEntityId, NeutralizationMethod, Vector3, RoomId, float> onNeutralizationCompleted = null,
            Action<SimEntityId, SimEntityId, double> onDiscoveredUnconsciousAlly = null,
            Func<Vector3[], int> playerPositionsProvider = null)
        {
            if (!agentId.IsValid)
            {
                throw new ArgumentException("AgentId must be valid.", nameof(agentId));
            }

            AgentId = agentId;
            WorldPosition = initialPosition;
            ForwardDirection = initialForward.sqrMagnitude > 0.0001f ? initialForward.normalized : Vector3.forward;
            InterestPosition = initialPosition;
            CurrentRoomId = initialRoomId;

            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _spatialService = spatialService;
            _poolRegistry = poolRegistry;
            _blackboardNetwork = blackboardNetwork;
            _visionLosBackend = visionLosBackend;
            _onNeutralizationCompleted = onNeutralizationCompleted;
            _onDiscoveredUnconsciousAlly = onDiscoveredUnconsciousAlly;
            _playerPositionsProvider = playerPositionsProvider;

            LocalBlackboard = new EventDrivenBlackboard(agentId, eventBus);
        }

        public void SetPose(Vector3 worldPosition, Vector3 forwardDirection, RoomId roomId = default)
        {
            WorldPosition = worldPosition;
            if (forwardDirection.sqrMagnitude > 0.0001f)
            {
                ForwardDirection = forwardDirection.normalized;
            }
            if (roomId.IsValid)
            {
                CurrentRoomId = roomId;
            }

            if (_ownBodyRecord != null)
            {
                _ownBodyRecord.Position = worldPosition;
                _spatialService?.Bodies.UpdatePosition(AgentId, worldPosition);
            }
        }

        public void SetRadioLinkState(RadioLinkState newState)
        {
            RadioLinkState = newState;
        }

        /// <summary>
        /// Sets an optional stance-aware visual target provider (returning head/torso target points adjusted
        /// for Standing, Crouching, and Prone heights so low barriers accurately conceal prone operatives).
        /// </summary>
        public void SetPlayerVisualTargetsProvider(Func<Vector3[], int> provider)
        {
            _playerVisualTargetsProvider = provider;
        }

        public void OnTimeSlicedTick(float accumulatedDeltaTime, UpdateLodTier assignedTier)
        {
            if (accumulatedDeltaTime <= 0f || VitalState == AgentVitalState.Deceased)
            {
                return;
            }

            double now = _authority != null ? _authority.AuthoritativeTime : 0.0;
            if (_reviveAllyAnimTimer > 0f)
            {
                _reviveAllyAnimTimer = Mathf.Max(0f, _reviveAllyAnimTimer - accumulatedDeltaTime);
            }

            // Non-Lethal temporary unconsciousness timer (GDO Section 4.2)
            if (VitalState == AgentVitalState.Unconscious)
            {
                _unconsciousRemainingSeconds -= accumulatedDeltaTime;
                if (_unconsciousRemainingSeconds <= 0f)
                {
                    WakeFromUnconscious(SimEntityId.Invalid, now);
                }
                return;
            }

            // Active guard time-sliced vision sweep: spatial hash + cone math BEFORE any LOS raycast
            EvaluateVisionConeSweep(accumulatedDeltaTime, now);
        }

        public void ReceiveVisualStimulus(in VisualStimulusSample stimulus)
        {
            if (VitalState != AgentVitalState.Active)
            {
                return;
            }

            if (stimulus.IsEvidence)
            {
                _eventBus?.Publish(new EvidenceDetectedEvent(
                    AgentId,
                    stimulus.ObservedEntityId,
                    stimulus.EvidenceType,
                    stimulus.ObservedPosition,
                    stimulus.SimulationTime));

                if (stimulus.EvidenceType == EvidenceType.BloodTrail)
                {
                    EscalateAlert(AIAlertTier.Suspicious, stimulus.ObservedPosition, stimulus.SimulationTime);
                }
                else
                {
                    EscalateAlert(AIAlertTier.Alerted, stimulus.ObservedPosition, stimulus.SimulationTime);
                    _blackboardNetwork?.ShareKnowledge(new SharedKnowledgePacket(
                        AgentId,
                        AIAlertTier.Alerted,
                        stimulus.ObservedPosition,
                        stimulus.ObservedEntityId,
                        broadcastViaRadio: RadioLinkState != RadioLinkState.Unlinked,
                        stimulus.SimulationTime));
                }
                return;
            }

            AISocialNetworkConfig cfg = _configProvider.Current.AISocialNetwork;
            _suspicionGauge = Mathf.Clamp01(_suspicionGauge + stimulus.VisibilityConfidence);
            LocalBlackboard.SetFloat(AIBlackboardKeys.SuspicionLevel, _suspicionGauge, stimulus.SimulationTime);
            LocalBlackboard.SetEntityId(AIBlackboardKeys.LastVisualContactEntity, stimulus.ObservedEntityId, stimulus.SimulationTime);

            if (_suspicionGauge >= cfg.CombatEscalationThreshold)
            {
                EscalateAlert(AIAlertTier.Combat, stimulus.ObservedPosition, stimulus.SimulationTime);
            }
            else if (_suspicionGauge >= cfg.AlertEscalationThreshold)
            {
                EscalateAlert(AIAlertTier.Alerted, stimulus.ObservedPosition, stimulus.SimulationTime);
            }
            else if (_suspicionGauge > 0.1f)
            {
                EscalateAlert(AIAlertTier.Suspicious, stimulus.ObservedPosition, stimulus.SimulationTime);
            }
        }

        public void ReceiveHearingStimulus(in HearingStimulusSample stimulus)
        {
            if (VitalState != AgentVitalState.Active)
            {
                return;
            }

            AISocialNetworkConfig cfg = _configProvider.Current.AISocialNetwork;
            if (stimulus.AudibleIntensity < cfg.HearingSuspicionThreshold)
            {
                return;
            }

            LocalBlackboard.SetVector3(AIBlackboardKeys.LastHeardPosition, stimulus.PerceivedPosition, stimulus.SimulationTime);

            AIAlertTier targetTier = stimulus.AudibleIntensity >= cfg.HearingAlertThreshold
                ? AIAlertTier.Alerted
                : AIAlertTier.Suspicious;

            EscalateAlert(targetTier, stimulus.PerceivedPosition, stimulus.SimulationTime);
        }

        public void ReceiveSharedKnowledge(in SharedKnowledgePacket packet)
        {
            if (VitalState != AgentVitalState.Active)
            {
                return;
            }

            EscalateAlert(packet.EscalatedTier, packet.InterestPosition, packet.SimulationTime);
        }

        public void EscalateAlert(AIAlertTier targetTier, Vector3 interestPosition, double simulationTime)
        {
            if (VitalState != AgentVitalState.Active)
            {
                return;
            }

            InterestPosition = interestPosition;
            LocalBlackboard.SetVector3(AIBlackboardKeys.LastInterestPosition, interestPosition, simulationTime);

            if (targetTier <= CurrentAlertTier)
            {
                return;
            }

            AIAlertTier previous = CurrentAlertTier;
            CurrentAlertTier = targetTier;

            _eventBus?.Publish(new AIAlertTierChangedEvent(AgentId, previous, CurrentAlertTier, interestPosition, simulationTime));
            ReplicateState();
        }

        public void ApplyNeutralization(
            SimEntityId instigatorId,
            NeutralizationMethod method,
            double simulationTime,
            float toolAcousticMultiplier = 1f)
        {
            if (VitalState == AgentVitalState.Deceased || method == NeutralizationMethod.None)
            {
                return;
            }

            if (_authority != null && !_authority.HasStateAuthority)
            {
                return;
            }

            AISocialNetworkConfig aiCfg = _configProvider.Current.AISocialNetwork;

            if (method == NeutralizationMethod.NonLethal)
            {
                // GDO Section 4.2: Silent neutralization, zero bloodshed, temporary unconsciousness
                VitalState = AgentVitalState.Unconscious;
                _unconsciousRemainingSeconds = aiCfg.NonLethalUnconsciousDurationSeconds;
                RegisterBodyRecord(AgentVitalState.Unconscious);
            }
            else
            {
                // GDO Section 4.2: Permanent irreversible removal + persistent pooled blood trails
                VitalState = AgentVitalState.Deceased;
                _unconsciousRemainingSeconds = 0f;
                RegisterBodyRecord(AgentVitalState.Deceased);
                SpawnLethalBloodTrail(simulationTime, aiCfg);
            }

            _eventBus?.Publish(new AgentNeutralizedEvent(
                AgentId,
                instigatorId,
                method,
                VitalState,
                WorldPosition,
                simulationTime));

            _onNeutralizationCompleted?.Invoke(AgentId, method, WorldPosition, CurrentRoomId, toolAcousticMultiplier);
            ReplicateState();
        }

        public void WakeFromUnconscious(SimEntityId wokenByAgentId, double simulationTime)
        {
            if (VitalState != AgentVitalState.Unconscious)
            {
                return;
            }

            VitalState = AgentVitalState.Active;
            _unconsciousRemainingSeconds = 0f;

            if (_ownBodyRecord != null)
            {
                _spatialService?.Bodies.Remove(AgentId);
                _ownBodyRecord = null;
            }

            _eventBus?.Publish(new AgentRecoveredFromUnconsciousEvent(AgentId, WorldPosition, simulationTime));

            // Waking up after a knockout immediately places the guard in Alerted state
            EscalateAlert(AIAlertTier.Alerted, WorldPosition, simulationTime);

            // If woken by another patrolling guard, broadcast sector alarm across the AI Social Network
            if (wokenByAgentId.IsValid)
            {
                _blackboardNetwork?.ShareKnowledge(new SharedKnowledgePacket(
                    wokenByAgentId,
                    AIAlertTier.Alerted,
                    WorldPosition,
                    AgentId,
                    broadcastViaRadio: true,
                    simulationTime));
            }
        }

        public void ResetToInitialState(Vector3 position, Vector3 forward, RoomId roomId, double simulationTime)
        {
            WorldPosition = position;
            ForwardDirection = forward.sqrMagnitude > 0.0001f ? forward.normalized : Vector3.forward;
            InterestPosition = position;
            CurrentRoomId = roomId;
            VitalState = AgentVitalState.Active;
            CurrentAlertTier = AIAlertTier.Unaware;
            _unconsciousRemainingSeconds = 0f;
            _suspicionGauge = 0f;
            VisionLosRaycastCount = 0;

            if (_ownBodyRecord != null)
            {
                _spatialService?.Bodies.Remove(AgentId);
                _ownBodyRecord = null;
            }

            ReturnSpawnedBloodMarkersToPool();
            LocalBlackboard.Clear();
            ReplicateState();
        }

        public void ReturnSpawnedBloodMarkersToPool()
        {
            for (int i = _spawnedBloodMarkers.Count - 1; i >= 0; i--)
            {
                PooledBloodStainMarker stain = _spawnedBloodMarkers[i];
                _spatialService?.BloodTrails.Remove(stain.MarkerId);
                _poolRegistry?.BloodStainMarkers.Return(stain);
            }
            _spawnedBloodMarkers.Clear();
        }

        public AIAlertReplicationState CaptureAuthoritativeState(uint tick)
        {
            return new AIAlertReplicationState
            {
                AgentId = AgentId,
                SequenceTick = tick,
                AlertTier = CurrentAlertTier,
                VitalState = VitalState,
                RadioLinkState = RadioLinkState,
                InterestPosition = InterestPosition,
                UnconsciousRemainingSeconds = _unconsciousRemainingSeconds
            };
        }

        public void ApplyAuthoritativeState(in AIAlertReplicationState state)
        {
            if (state.AgentId != AgentId)
            {
                return;
            }

            CurrentAlertTier = state.AlertTier;
            VitalState = state.VitalState;
            RadioLinkState = state.RadioLinkState;
            InterestPosition = state.InterestPosition;
            _unconsciousRemainingSeconds = state.UnconsciousRemainingSeconds;
        }

        private void EvaluateVisionConeSweep(float deltaTime, double now)
        {
            AISocialNetworkConfig cfg = _configProvider.Current.AISocialNetwork;
            Vector3 eyePos = WorldPosition + Vector3.up * 1.6f;

            // 1. Check active player visibility (cone math strictly BEFORE LOS raycast)
            // Uses stance-adjusted visual target points when available so Prone operatives behind low cover stay concealed!
            Func<Vector3[], int> activeProvider = _playerVisualTargetsProvider ?? _playerPositionsProvider;
            bool positionsAreVisualTargets = _playerVisualTargetsProvider != null;
            if (activeProvider != null)
            {
                int playerCount = activeProvider(_playerPosScratch);
                for (int i = 0; i < playerCount; i++)
                {
                    Vector3 targetPos = positionsAreVisualTargets
                        ? _playerPosScratch[i]
                        : _playerPosScratch[i] + Vector3.up * 1.2f;
                    bool inPrimary = AIVisionConeEvaluator.IsPointInsideCone(eyePos, ForwardDirection, targetPos, cfg.BaseVisionRangeMeters, cfg.BaseVisionHalfAngleDegrees);
                    bool inPeripheral = !inPrimary && AIVisionConeEvaluator.IsPointInsideCone(eyePos, ForwardDirection, targetPos, cfg.PeripheralVisionRangeMeters, cfg.PeripheralVisionHalfAngleDegrees);

                    if (!inPrimary && !inPeripheral)
                    {
                        continue;
                    }

                    if (!HasLineOfSight(eyePos, targetPos))
                    {
                        continue;
                    }

                    float fillRate = inPrimary ? cfg.SuspicionFillRatePerSecond : cfg.SuspicionFillRatePerSecond * 0.5f;
                    ReceiveVisualStimulus(new VisualStimulusSample(
                        SimEntityId.Invalid,
                        _playerPosScratch[i],
                        fillRate * deltaTime,
                        isEvidence: false,
                        EvidenceType.BloodTrail,
                        now));
                }
            }

            if (_spatialService == null)
            {
                return;
            }

            float evidenceRange = Mathf.Min(cfg.BaseVisionRangeMeters, cfg.EvidenceDetectionRangeMeters);

            // 2. Check unconscious & deceased bodies via SpatialPartitioningService.Bodies
            int bodyCount = _spatialService.Bodies.QueryRadius(WorldPosition, evidenceRange, _bodyQueryScratch);
            for (int i = 0; i < bodyCount; i++)
            {
                BodySpatialRecord body = _bodyQueryScratch[i];
                if (body.EntityId == AgentId || body.IsHidden || body.DiscoveredByAI)
                {
                    continue;
                }

                if (!AIVisionConeEvaluator.IsPointInsideCone(eyePos, ForwardDirection, body.Position, evidenceRange, cfg.BaseVisionHalfAngleDegrees))
                {
                    continue;
                }

                if (!HasLineOfSight(eyePos, body.Position + Vector3.up * 0.35f))
                {
                    continue;
                }

                body.DiscoveredByAI = true;
                EvidenceType evType = body.VitalState == AgentVitalState.Unconscious
                    ? EvidenceType.UnconsciousBody
                    : EvidenceType.DeceasedBody;

                ReceiveVisualStimulus(new VisualStimulusSample(
                    body.EntityId,
                    body.Position,
                    1f,
                    isEvidence: true,
                    evType,
                    now));

                if (body.VitalState == AgentVitalState.Unconscious)
                {
                    // GDO Section 4.2: Discovering an unconscious guard wakes them up & triggers immediate alarm!
                    _reviveAllyAnimTimer = 1.8f;
                    _onDiscoveredUnconsciousAlly?.Invoke(AgentId, body.EntityId, now);
                }
            }

            // 3. Check persistent pooled blood trails via SpatialPartitioningService.BloodTrails
            int bloodCount = _spatialService.BloodTrails.QueryRadius(WorldPosition, evidenceRange, _bloodQueryScratch);
            for (int i = 0; i < bloodCount; i++)
            {
                PooledBloodStainMarker stain = _bloodQueryScratch[i];
                if (stain.DiscoveredByAI)
                {
                    continue;
                }

                if (!AIVisionConeEvaluator.IsPointInsideCone(eyePos, ForwardDirection, stain.WorldPosition, evidenceRange, cfg.BaseVisionHalfAngleDegrees))
                {
                    continue;
                }

                if (!HasLineOfSight(eyePos, stain.WorldPosition + Vector3.up * 0.1f))
                {
                    continue;
                }

                stain.DiscoveredByAI = true;
                ReceiveVisualStimulus(new VisualStimulusSample(
                    stain.MarkerId,
                    stain.WorldPosition,
                    1f,
                    isEvidence: true,
                    EvidenceType.BloodTrail,
                    now));
            }
        }

        private bool HasLineOfSight(Vector3 eyePos, Vector3 targetPos)
        {
            VisionLosRaycastCount++;
            return _visionLosBackend == null || _visionLosBackend.HasLineOfSight(eyePos, targetPos);
        }

        private void RegisterBodyRecord(AgentVitalState vitalState)
        {
            if (_spatialService == null)
            {
                return;
            }

            if (_ownBodyRecord == null)
            {
                _ownBodyRecord = new BodySpatialRecord
                {
                    EntityId = AgentId,
                    Position = WorldPosition,
                    VitalState = vitalState,
                    IsHidden = false,
                    DiscoveredByAI = false
                };
                _spatialService.Bodies.Insert(_ownBodyRecord);
            }
            else
            {
                _ownBodyRecord.Position = WorldPosition;
                _ownBodyRecord.VitalState = vitalState;
                _ownBodyRecord.DiscoveredByAI = false;
                _spatialService.Bodies.UpdatePosition(AgentId, WorldPosition);
            }
        }

        private void SpawnLethalBloodTrail(double now, AISocialNetworkConfig aiCfg)
        {
            if (_poolRegistry == null || _spatialService == null || _authority == null)
            {
                return;
            }

            int markerCount = Math.Max(1, aiCfg.LethalBloodTrailMarkerCount);
            float spacing = Mathf.Max(0.15f, aiCfg.BloodTrailMarkerSpacingMeters);
            float lifetime = _configProvider.Current.LocationalInjury.BloodStainLifetimeSeconds;

            for (int i = 0; i < markerCount; i++)
            {
                SimEntityId markerId = _authority.AllocateAuthoritativeEntityId();
                if (!markerId.IsValid)
                {
                    break;
                }

                PooledBloodStainMarker stain = _poolRegistry.BloodStainMarkers.Rent();
                stain.MarkerId = markerId;
                stain.SourceEntityId = AgentId;
                stain.WorldPosition = WorldPosition - ForwardDirection * (i * spacing);
                stain.SurfaceNormal = Vector3.up;
                stain.CreatedAtTime = now;
                stain.ExpiresAtTime = now + lifetime;
                stain.DiscoveredByAI = false;

                _spatialService.BloodTrails.Insert(stain);
                _spawnedBloodMarkers.Add(stain);
            }
        }

        private void ReplicateState()
        {
            if (_authority != null && _authority.HasStateAuthority)
            {
                AIAlertReplicationState snapshot = CaptureAuthoritativeState(_authority.CurrentSimulationTick);
                _authority.Replicator?.ReplicateAIAlert(in snapshot);
            }
        }
    }
}
