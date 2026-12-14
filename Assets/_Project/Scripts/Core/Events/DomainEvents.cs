using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Events
{
    /// <summary>
    /// Published when the 4-phase Core Gameplay Loop transitions between mission phases.
    /// </summary>
    public readonly struct MissionPhaseChangedEvent : IGameEvent
    {
        public readonly MissionLoopPhase PreviousPhase;
        public readonly MissionLoopPhase CurrentPhase;
        public readonly double SimulationTime;

        public MissionPhaseChangedEvent(MissionLoopPhase previousPhase, MissionLoopPhase currentPhase, double simulationTime)
        {
            PreviousPhase = previousPhase;
            CurrentPhase = currentPhase;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when externalized GameBalanceConfig data is hot-reloaded at runtime or in Editor.
    /// </summary>
    public readonly struct BalanceConfigReloadedEvent : IGameEvent
    {
        public readonly int ConfigRevision;
        public readonly double SimulationTime;

        public BalanceConfigReloadedEvent(int configRevision, double simulationTime)
        {
            ConfigRevision = configRevision;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when an acoustic impulse is emitted into the world and propagated to nearby listeners.
    /// </summary>
    public readonly struct AcousticImpulseEvent : IGameEvent
    {
        public readonly SimEntityId SourceEntityId;
        public readonly RoomId SourceRoomId;
        public readonly Vector3 WorldPosition;
        public readonly AcousticImpulseCategory Category;
        public readonly AcousticEnvironmentType EnvironmentType;
        public readonly SurfaceAcousticType SurfaceType;
        public readonly float EffectiveRadius;
        public readonly float Intensity;
        public readonly double SimulationTime;

        public AcousticImpulseEvent(
            SimEntityId sourceEntityId,
            RoomId sourceRoomId,
            Vector3 worldPosition,
            AcousticImpulseCategory category,
            AcousticEnvironmentType environmentType,
            SurfaceAcousticType surfaceType,
            float effectiveRadius,
            float intensity,
            double simulationTime)
        {
            SourceEntityId = sourceEntityId;
            SourceRoomId = sourceRoomId;
            WorldPosition = worldPosition;
            Category = category;
            EnvironmentType = environmentType;
            SurfaceType = surfaceType;
            EffectiveRadius = effectiveRadius;
            Intensity = intensity;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when an acoustic portal changes openness/transmittance (e.g., door opened/closed),
    /// triggering targeted invalidation of cached room-portal paths.
    /// </summary>
    public readonly struct AcousticPortalStateChangedEvent : IGameEvent
    {
        public readonly PortalId PortalId;
        public readonly RoomId RoomA;
        public readonly RoomId RoomB;
        public readonly float Transmittance;

        public AcousticPortalStateChangedEvent(PortalId portalId, RoomId roomA, RoomId roomB, float transmittance)
        {
            PortalId = portalId;
            RoomA = roomA;
            RoomB = roomB;
            Transmittance = transmittance;
        }
    }

    /// <summary>
    /// Published when a player's discrete Upper or Lower limb injury severity changes.
    /// </summary>
    public readonly struct LimbInjuryStateChangedEvent : IGameEvent
    {
        public readonly SimEntityId TargetEntityId;
        public readonly LimbRegion Region;
        public readonly LimbInjurySeverity PreviousSeverity;
        public readonly LimbInjurySeverity CurrentSeverity;
        public readonly MechanicalCapabilityFlags ActiveCapabilities;
        public readonly bool IsBleeding;

        public LimbInjuryStateChangedEvent(
            SimEntityId targetEntityId,
            LimbRegion region,
            LimbInjurySeverity previousSeverity,
            LimbInjurySeverity currentSeverity,
            MechanicalCapabilityFlags activeCapabilities,
            bool isBleeding)
        {
            TargetEntityId = targetEntityId;
            Region = region;
            PreviousSeverity = previousSeverity;
            CurrentSeverity = currentSeverity;
            ActiveCapabilities = activeCapabilities;
            IsBleeding = isBleeding;
        }
    }

    /// <summary>
    /// Published on First Aid start, milestone progression, interruption, or completion.
    /// </summary>
    public readonly struct FirstAidStateChangedEvent : IGameEvent
    {
        public readonly SimEntityId PatientEntityId;
        public readonly SimEntityId ProviderEntityId;
        public readonly LimbRegion TargetRegion;
        public readonly FirstAidMode Mode;
        public readonly float NormalizedProgress;
        public readonly bool IsActive;
        public readonly bool WasCompleted;
        public readonly bool WasInterrupted;

        public FirstAidStateChangedEvent(
            SimEntityId patientEntityId,
            SimEntityId providerEntityId,
            LimbRegion targetRegion,
            FirstAidMode mode,
            float normalizedProgress,
            bool isActive,
            bool wasCompleted,
            bool wasInterrupted)
        {
            PatientEntityId = patientEntityId;
            ProviderEntityId = providerEntityId;
            TargetRegion = targetRegion;
            Mode = mode;
            NormalizedProgress = normalizedProgress;
            IsActive = isActive;
            WasCompleted = wasCompleted;
            WasInterrupted = wasInterrupted;
        }
    }

    /// <summary>
    /// Published when a player manually tags or untags a threat during reconnaissance.
    /// Synchronized across 2-player co-op.
    /// </summary>
    public readonly struct TargetTagChangedEvent : IGameEvent
    {
        public readonly TagId TagId;
        public readonly SimEntityId TargetEntityId;
        public readonly PlayerSlotId TaggedBySlot;
        public readonly bool IsTagged;
        public readonly Vector3 LastKnownPosition;

        public TargetTagChangedEvent(
            TagId tagId,
            SimEntityId targetEntityId,
            PlayerSlotId taggedBySlot,
            bool isTagged,
            Vector3 lastKnownPosition)
        {
            TagId = tagId;
            TargetEntityId = targetEntityId;
            TaggedBySlot = taggedBySlot;
            IsTagged = isTagged;
            LastKnownPosition = lastKnownPosition;
        }
    }

    /// <summary>
    /// Published when an AI agent changes alert tier.
    /// </summary>
    public readonly struct AIAlertTierChangedEvent : IGameEvent
    {
        public readonly SimEntityId AgentId;
        public readonly AIAlertTier PreviousTier;
        public readonly AIAlertTier CurrentTier;
        public readonly Vector3 InterestPosition;
        public readonly double SimulationTime;

        public AIAlertTierChangedEvent(
            SimEntityId agentId,
            AIAlertTier previousTier,
            AIAlertTier currentTier,
            Vector3 interestPosition,
            double simulationTime)
        {
            AgentId = agentId;
            PreviousTier = previousTier;
            CurrentTier = currentTier;
            InterestPosition = interestPosition;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when an AI agent is neutralized (Lethal or Non-Lethal).
    /// </summary>
    public readonly struct AgentNeutralizedEvent : IGameEvent
    {
        public readonly SimEntityId AgentId;
        public readonly SimEntityId InstigatorId;
        public readonly NeutralizationMethod Method;
        public readonly AgentVitalState ResultingVitalState;
        public readonly Vector3 WorldPosition;
        public readonly double SimulationTime;

        public AgentNeutralizedEvent(
            SimEntityId agentId,
            SimEntityId instigatorId,
            NeutralizationMethod method,
            AgentVitalState resultingVitalState,
            Vector3 worldPosition,
            double simulationTime)
        {
            AgentId = agentId;
            InstigatorId = instigatorId;
            Method = method;
            ResultingVitalState = resultingVitalState;
            WorldPosition = worldPosition;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when a non-lethally neutralized AI agent regains consciousness.
    /// </summary>
    public readonly struct AgentRecoveredFromUnconsciousEvent : IGameEvent
    {
        public readonly SimEntityId AgentId;
        public readonly Vector3 WorldPosition;
        public readonly double SimulationTime;

        public AgentRecoveredFromUnconsciousEvent(SimEntityId agentId, Vector3 worldPosition, double simulationTime)
        {
            AgentId = agentId;
            WorldPosition = worldPosition;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when an AI agent visually discovers a blood trail, unconscious body, or deceased body.
    /// </summary>
    public readonly struct EvidenceDetectedEvent : IGameEvent
    {
        public readonly SimEntityId ObserverAgentId;
        public readonly SimEntityId EvidenceEntityId;
        public readonly EvidenceType EvidenceType;
        public readonly Vector3 WorldPosition;
        public readonly double SimulationTime;

        public EvidenceDetectedEvent(
            SimEntityId observerAgentId,
            SimEntityId evidenceEntityId,
            EvidenceType evidenceType,
            Vector3 worldPosition,
            double simulationTime)
        {
            ObserverAgentId = observerAgentId;
            EvidenceEntityId = evidenceEntityId;
            EvidenceType = evidenceType;
            WorldPosition = worldPosition;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when an AI-to-AI conversation starts, finishes normally, or breaks abruptly (Conversational Continuity).
    /// </summary>
    public readonly struct ConversationStateChangedEvent : IGameEvent
    {
        public readonly ConversationId ConversationId;
        public readonly SimEntityId SpeakerAId;
        public readonly SimEntityId SpeakerBId;
        public readonly SimEntityId MissingOrSilentAgentId;
        public readonly ConversationState PreviousState;
        public readonly ConversationState CurrentState;
        public readonly double SimulationTime;

        public ConversationStateChangedEvent(
            ConversationId conversationId,
            SimEntityId speakerAId,
            SimEntityId speakerBId,
            SimEntityId missingOrSilentAgentId,
            ConversationState previousState,
            ConversationState currentState,
            double simulationTime)
        {
            ConversationId = conversationId;
            SpeakerAId = speakerAId;
            SpeakerBId = speakerBId;
            MissingOrSilentAgentId = missingOrSilentAgentId;
            PreviousState = previousState;
            CurrentState = currentState;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when an AI agent's scheduled HQ radio check-in state changes or expires.
    /// </summary>
    public readonly struct HQCheckInStatusChangedEvent : IGameEvent
    {
        public readonly SimEntityId AgentId;
        public readonly RadioLinkState PreviousState;
        public readonly RadioLinkState CurrentState;
        public readonly Vector3 LastKnownAgentPosition;
        public readonly double SimulationTime;

        public HQCheckInStatusChangedEvent(
            SimEntityId agentId,
            RadioLinkState previousState,
            RadioLinkState currentState,
            Vector3 lastKnownAgentPosition,
            double simulationTime)
        {
            AgentId = agentId;
            PreviousState = previousState;
            CurrentState = currentState;
            LastKnownAgentPosition = lastKnownAgentPosition;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when HQ escalates or de-escalates its global alert posture due to missed check-ins or reports.
    /// </summary>
    public readonly struct HQAlertStateChangedEvent : IGameEvent
    {
        public readonly HQAlertState PreviousState;
        public readonly HQAlertState CurrentState;
        public readonly SimEntityId TriggeringAgentId;
        public readonly double SimulationTime;

        public HQAlertStateChangedEvent(
            HQAlertState previousState,
            HQAlertState currentState,
            SimEntityId triggeringAgentId,
            double simulationTime)
        {
            PreviousState = previousState;
            CurrentState = currentState;
            TriggeringAgentId = triggeringAgentId;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when a synchronized 2-player co-op takedown changes coordination state.
    /// </summary>
    public readonly struct CoopTakedownStateChangedEvent : IGameEvent
    {
        public readonly PlayerSlotId InitiatorSlot;
        public readonly SimEntityId TargetAId;
        public readonly SimEntityId TargetBId;
        public readonly NeutralizationMethod Method;
        public readonly TakedownSyncState SyncState;
        public readonly double SimulationTime;

        public CoopTakedownStateChangedEvent(
            PlayerSlotId initiatorSlot,
            SimEntityId targetAId,
            SimEntityId targetBId,
            NeutralizationMethod method,
            TakedownSyncState syncState,
            double simulationTime)
        {
            InitiatorSlot = initiatorSlot;
            TargetAId = targetAId;
            TargetBId = targetBId;
            Method = method;
            SyncState = syncState;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Published when a 2-player co-op vertical boost begins, completes, or cancels.
    /// </summary>
    public readonly struct CoopBoostStateChangedEvent : IGameEvent
    {
        public readonly SimEntityId BoosterEntityId;
        public readonly SimEntityId ClimberEntityId;
        public readonly Vector3 AnchorPosition;
        public readonly bool IsActive;
        public readonly bool Completed;

        public CoopBoostStateChangedEvent(
            SimEntityId boosterEntityId,
            SimEntityId climberEntityId,
            Vector3 anchorPosition,
            bool isActive,
            bool completed)
        {
            BoosterEntityId = boosterEntityId;
            ClimberEntityId = climberEntityId;
            AnchorPosition = anchorPosition;
            IsActive = isActive;
            Completed = completed;
        }
    }

    /// <summary>
    /// Published by an event-driven Blackboard when a tracked key changes value.
    /// </summary>
    public readonly struct BlackboardFactChangedEvent : IGameEvent
    {
        public readonly SimEntityId OwnerEntityId;
        public readonly int KeyHash;
        public readonly double SimulationTime;

        public BlackboardFactChangedEvent(SimEntityId ownerEntityId, int keyHash, double simulationTime)
        {
            OwnerEntityId = ownerEntityId;
            KeyHash = keyHash;
            SimulationTime = simulationTime;
        }
    }
}
