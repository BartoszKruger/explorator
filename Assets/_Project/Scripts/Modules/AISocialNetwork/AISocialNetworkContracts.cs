using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Blackboard;
using Explorator.Core.Optimization.Scheduling;
using UnityEngine;

namespace Explorator.Modules.AISocialNetwork
{
    /// <summary>
    /// Abstraction over Unity Physics line-of-sight checks invoked ONLY after spatial partitioning
    /// and FOV cone math pass, keeping AI vision zero-waste and fully testable in EditMode.
    /// </summary>
    public interface IAIVisionLosBackend
    {
        bool HasLineOfSight(Vector3 eyePosition, Vector3 targetPosition);
    }

    /// <summary>
    /// Default Unity Physics line-of-sight backend for AI vision cones.
    /// </summary>
    public sealed class UnityPhysicsVisionLosBackend : IAIVisionLosBackend
    {
        private readonly int _visionBlockerMask;

        public UnityPhysicsVisionLosBackend(int visionBlockerMask = Physics.DefaultRaycastLayers)
        {
            _visionBlockerMask = visionBlockerMask;
        }

        public bool HasLineOfSight(Vector3 eyePosition, Vector3 targetPosition)
        {
            return !Physics.Linecast(eyePosition, targetPosition, _visionBlockerMask, QueryTriggerInteraction.Ignore);
        }
    }

    /// <summary>
    /// Pure, allocation-free frustum/cone visibility math evaluated strictly before LOS raycasts.
    /// </summary>
    public static class AIVisionConeEvaluator
    {
        public static bool IsPointInsideCone(
            Vector3 eyePosition,
            Vector3 forwardNormalized,
            Vector3 targetPosition,
            float maxRangeMeters,
            float halfAngleDegrees)
        {
            Vector3 delta = targetPosition - eyePosition;
            float distSqr = delta.sqrMagnitude;
            if (distSqr <= 0.0001f)
            {
                return true;
            }

            if (distSqr > maxRangeMeters * maxRangeMeters)
            {
                return false;
            }

            float cosThreshold = Mathf.Cos(halfAngleDegrees * (Mathf.PI / 180f));
            float invDist = 1f / Mathf.Sqrt(distSqr);
            float dot = Vector3.Dot(forwardNormalized, delta * invDist);
            return dot >= cosThreshold;
        }
    }

    /// <summary>
    /// Sensory sample describing visual contact with a player or world evidence (blood trail / body).
    /// </summary>
    public readonly struct VisualStimulusSample
    {
        public readonly SimEntityId ObservedEntityId;
        public readonly Vector3 ObservedPosition;
        public readonly float VisibilityConfidence;
        public readonly bool IsEvidence;
        public readonly EvidenceType EvidenceType;
        public readonly double SimulationTime;

        public VisualStimulusSample(
            SimEntityId observedEntityId,
            Vector3 observedPosition,
            float visibilityConfidence,
            bool isEvidence,
            EvidenceType evidenceType,
            double simulationTime)
        {
            ObservedEntityId = observedEntityId;
            ObservedPosition = observedPosition;
            VisibilityConfidence = visibilityConfidence;
            IsEvidence = isEvidence;
            EvidenceType = evidenceType;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Sensory sample delivered to an AI agent after acoustic propagation and occlusion filtering.
    /// </summary>
    public readonly struct HearingStimulusSample
    {
        public readonly SimEntityId SourceEntityId;
        public readonly Vector3 PerceivedPosition;
        public readonly AcousticImpulseCategory Category;
        public readonly float AudibleIntensity;
        public readonly double SimulationTime;

        public HearingStimulusSample(
            SimEntityId sourceEntityId,
            Vector3 perceivedPosition,
            AcousticImpulseCategory category,
            float audibleIntensity,
            double simulationTime)
        {
            SourceEntityId = sourceEntityId;
            PerceivedPosition = perceivedPosition;
            Category = category;
            AudibleIntensity = audibleIntensity;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Fact packet propagated across the AI Social Network Blackboard when agents share alerts or evidence.
    /// </summary>
    public readonly struct SharedKnowledgePacket
    {
        public readonly SimEntityId SenderAgentId;
        public readonly AIAlertTier EscalatedTier;
        public readonly Vector3 InterestPosition;
        public readonly SimEntityId SubjectEntityId;
        public readonly bool BroadcastViaRadio;
        public readonly double SimulationTime;

        public SharedKnowledgePacket(
            SimEntityId senderAgentId,
            AIAlertTier escalatedTier,
            Vector3 interestPosition,
            SimEntityId subjectEntityId,
            bool broadcastViaRadio,
            double simulationTime)
        {
            SenderAgentId = senderAgentId;
            EscalatedTier = escalatedTier;
            InterestPosition = interestPosition;
            SubjectEntityId = subjectEntityId;
            BroadcastViaRadio = broadcastViaRadio;
            SimulationTime = simulationTime;
        }
    }

    /// <summary>
    /// Active AI-to-AI dialogue pairing monitored by Conversational Continuity.
    /// </summary>
    public readonly struct ConversationSessionDescriptor
    {
        public readonly ConversationId ConversationId;
        public readonly SimEntityId SpeakerAId;
        public readonly SimEntityId SpeakerBId;
        public readonly ConversationMedium Medium;
        public readonly ConversationState State;

        public ConversationSessionDescriptor(
            ConversationId conversationId,
            SimEntityId speakerAId,
            SimEntityId speakerBId,
            ConversationState state,
            ConversationMedium medium = ConversationMedium.FaceToFace)
        {
            ConversationId = conversationId;
            SpeakerAId = speakerAId;
            SpeakerBId = speakerBId;
            Medium = medium;
            State = state;
        }
    }

    /// <summary>
    /// Radio check-in schedule state for an AI agent linked to HQ.
    /// </summary>
    public readonly struct RadioCheckInStatus
    {
        public readonly SimEntityId AgentId;
        public readonly RadioLinkState LinkState;
        public readonly double NextCheckInDueTime;
        public readonly int ConsecutiveMissedCount;

        public RadioCheckInStatus(
            SimEntityId agentId,
            RadioLinkState linkState,
            double nextCheckInDueTime,
            int consecutiveMissedCount)
        {
            AgentId = agentId;
            LinkState = linkState;
            NextCheckInDueTime = nextCheckInDueTime;
            ConsecutiveMissedCount = consecutiveMissedCount;
        }
    }

    /// <summary>
    /// Request to synchronize a simultaneous 2-player co-op neutralization against paired targets.
    /// </summary>
    public readonly struct SimultaneousTakedownRequest
    {
        public readonly PlayerSlotId InitiatorSlot;
        public readonly SimEntityId Player1TargetId;
        public readonly SimEntityId Player2TargetId;
        public readonly NeutralizationMethod Method;

        public SimultaneousTakedownRequest(
            PlayerSlotId initiatorSlot,
            SimEntityId player1TargetId,
            SimEntityId player2TargetId,
            NeutralizationMethod method)
        {
            InitiatorSlot = initiatorSlot;
            Player1TargetId = player1TargetId;
            Player2TargetId = player2TargetId;
            Method = method;
        }
    }

    /// <summary>
    /// Individual AI agent contract participating in time-sliced updates, event-driven blackboards,
    /// sensory processing, lethal/non-lethal neutralization aftermath, and radio check-ins.
    /// </summary>
    public interface IAIAgent : ITimeSlicedUpdatable, IAuthoritativeState<AIAlertReplicationState>
    {
        RoomId CurrentRoomId { get; }
        AgentVitalState VitalState { get; }
        RadioLinkState RadioLinkState { get; }
        Vector3 ForwardDirection { get; }
        Vector3 InterestPosition { get; }
        float VisionRangeMeters { get; }
        float VisionHalfAngleDegrees { get; }
        float HearingSensitivityMultiplier { get; }
        IBlackboard LocalBlackboard { get; }

        void SetPose(Vector3 worldPosition, Vector3 forwardDirection, RoomId roomId = default);
        void SetRadioLinkState(RadioLinkState newState);
        void ReceiveVisualStimulus(in VisualStimulusSample stimulus);
        void ReceiveHearingStimulus(in HearingStimulusSample stimulus);
        void ReceiveSharedKnowledge(in SharedKnowledgePacket packet);
        void EscalateAlert(AIAlertTier targetTier, Vector3 interestPosition, double simulationTime);
        void ApplyNeutralization(SimEntityId instigatorId, NeutralizationMethod method, double simulationTime, float toolAcousticMultiplier = 1f);
        void WakeFromUnconscious(SimEntityId wokenByAgentId, double simulationTime);
        void ResetToInitialState(Vector3 position, Vector3 forward, RoomId roomId, double simulationTime);
    }

    /// <summary>
    /// Event-driven knowledge sharing network connecting local AI Blackboards and HQ alert posture.
    /// </summary>
    public interface IAIBlackboardNetwork
    {
        IBlackboard GlobalHQBlackboard { get; }
        void ShareKnowledge(in SharedKnowledgePacket packet);
    }

    /// <summary>
    /// Tracks active AI dialogues (face-to-face and remote radio) so abrupt silence alerts the surviving partner,
    /// while synchronized 2-player eliminations within the configured tolerance window silence both cleanly.
    /// </summary>
    public interface IConversationCoordinator : IAuthoritativeState<ConversationReplicationState>
    {
        bool TryStartConversation(SimEntityId speakerAId, SimEntityId speakerBId, out ConversationId conversationId);
        bool TryStartConversation(SimEntityId speakerAId, SimEntityId speakerBId, ConversationMedium medium, out ConversationId conversationId);
        void NotifyAgentSilentOrNeutralized(SimEntityId agentId, double simulationTime);
        void TickConversations(float deltaTime, double simulationTime);
        bool TryGetActiveConversation(SimEntityId participantId, out ConversationSessionDescriptor descriptor);
        void ResetAllConversations();
    }

    /// <summary>
    /// Manages scheduled HQ radio check-ins and escalates HQ alert posture when neutralized/missing agents
    /// fail to report within their configured check-in window.
    /// </summary>
    public interface IHQCheckInScheduler
    {
        HQAlertState CurrentHQAlertState { get; }
        int TotalMissedCheckIns { get; }
        bool IsQuickReactionForceDispatched { get; }
        bool RegisterRadioLinkedAgent(SimEntityId agentId, double initialNextCheckInTime);
        bool UnregisterAgent(SimEntityId agentId);
        void NotifyAgentNeutralized(SimEntityId agentId, double simulationTime);
        bool ConfirmAgentCheckIn(SimEntityId agentId, double simulationTime);
        void TickCheckInTimers(double simulationTime);
        bool TryGetStatus(SimEntityId agentId, out RadioCheckInStatus status);
        int CopyAllStatuses(System.Collections.Generic.List<RadioCheckInStatus> destination, bool clearDestination = true);
        void ResetAgentCheckIn(SimEntityId agentId, double nextCheckInDueTime);
        void ResetGlobalHQAlertState(double simulationTime);
    }

    /// <summary>
    /// Coordinates simultaneous 2-player co-op takedowns with authoritative commit validation.
    /// </summary>
    public interface ISimultaneousTakedownCoordinator : IAuthoritativeState<CoopTakedownReplicationState>
    {
        TakedownSyncState CurrentSyncState { get; }
        bool TryPrepareTakedown(in SimultaneousTakedownRequest request, double simulationTime);
        bool TryConfirmPartnerReady(PlayerSlotId partnerSlot, double simulationTime);
        void AbortTakedown(PlayerSlotId requesterSlot);
    }

    /// <summary>
    /// Top-level facade for the GDO v1.0 AI Social Network subsystem.
    /// </summary>
    public interface IAISocialNetworkModule
    {
        IAIBlackboardNetwork BlackboardNetwork { get; }
        IConversationCoordinator ConversationCoordinator { get; }
        IHQCheckInScheduler HQCheckInScheduler { get; }
        ISimultaneousTakedownCoordinator SimultaneousTakedownCoordinator { get; }

        bool RegisterAgent(IAIAgent agent);
        bool UnregisterAgent(SimEntityId agentId);
        bool TryGetAgent(SimEntityId agentId, out IAIAgent agent);
        void TickSocialNetwork(float deltaTime, double simulationTime);
        void ReturnAllBloodMarkersToPool();
    }
}
