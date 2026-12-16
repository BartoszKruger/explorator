using System;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Authority
{
    /// <summary>
    /// Session constants enforcing GDO v1.0 player limits (Single-Player + Max 2-Player Co-op).
    /// </summary>
    public static class SessionConstraints
    {
        public const int MaxSupportedPlayers = 2;
    }

    /// <summary>
    /// Metadata for an active player slot tracked by the unified state-authority layer.
    /// </summary>
    [Serializable]
    public readonly struct PlayerRegistration
    {
        public readonly PlayerSlotId SlotId;
        public readonly SimEntityId EntityId;
        public readonly bool IsLocal;
        public readonly bool IsConnected;

        public PlayerRegistration(PlayerSlotId slotId, SimEntityId entityId, bool isLocal, bool isConnected)
        {
            SlotId = slotId;
            EntityId = entityId;
            IsLocal = isLocal;
            IsConnected = isConnected;
        }
    }

    #region Authoritative Replication State Contracts (GDO v1.0)

    /// <summary>
    /// Authoritative snapshot for locomotion, cover, leaning, and vertical/co-op traversal states.
    /// Encodes compact HSM state enums and normalized progress values for low-bandwidth 2P Co-op sync.
    /// </summary>
    [Serializable]
    public struct TraversalReplicationState : IEquatable<TraversalReplicationState>
    {
        public SimEntityId EntityId;
        public uint SequenceTick;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Velocity;
        public Vector3 IkAnchorPosition;
        public CharacterRootState RootState;
        public CharacterSubState SubState;
        public MovementStance Stance;
        public LocomotionGait Gait;
        public TraversalMode TraversalMode;
        public CoverAttachmentState CoverState;
        public CoverNodeId AttachedCoverNodeId;
        public CoverFacingDirection CoverFacing;
        public float CompressedCoverHeightMeters;
        public LeanDirection LeanDirection;
        public float AimYawDegrees;
        public float AimPitchDegrees;
        public float NormalizedActionProgress;
        public bool IsLimping;
        public bool BypassLedgeCatch;
        public CharacterAnimationFlags AnimationFlags;
        public SimEntityId CoopPartnerEntityId;

        public bool Equals(TraversalReplicationState other)
        {
            return EntityId == other.EntityId
                && SequenceTick == other.SequenceTick
                && Position == other.Position
                && Rotation == other.Rotation
                && Velocity == other.Velocity
                && IkAnchorPosition == other.IkAnchorPosition
                && RootState == other.RootState
                && SubState == other.SubState
                && Stance == other.Stance
                && Gait == other.Gait
                && TraversalMode == other.TraversalMode
                && CoverState == other.CoverState
                && AttachedCoverNodeId == other.AttachedCoverNodeId
                && CoverFacing == other.CoverFacing
                && Mathf.Approximately(CompressedCoverHeightMeters, other.CompressedCoverHeightMeters)
                && LeanDirection == other.LeanDirection
                && Mathf.Approximately(AimYawDegrees, other.AimYawDegrees)
                && Mathf.Approximately(AimPitchDegrees, other.AimPitchDegrees)
                && Mathf.Approximately(NormalizedActionProgress, other.NormalizedActionProgress)
                && IsLimping == other.IsLimping
                && BypassLedgeCatch == other.BypassLedgeCatch
                && AnimationFlags == other.AnimationFlags
                && CoopPartnerEntityId == other.CoopPartnerEntityId;
        }
    }

    /// <summary>
    /// Authoritative replication payload for acoustic impulses synchronized between co-op peers.
    /// </summary>
    [Serializable]
    public struct AcousticEventReplicationData
    {
        public uint SequenceTick;
        public SimEntityId SourceEntityId;
        public RoomId SourceRoomId;
        public Vector3 WorldPosition;
        public AcousticImpulseCategory Category;
        public AcousticEnvironmentType EnvironmentType;
        public SurfaceAcousticType SurfaceType;
        public float EffectiveRadius;
        public float Intensity;
        public double ServerTimestamp;
    }

    /// <summary>
    /// Authoritative state for discrete Upper and Lower limb injuries and derived capability locks.
    /// </summary>
    [Serializable]
    public struct LocationalInjuryReplicationState : IEquatable<LocationalInjuryReplicationState>
    {
        public SimEntityId EntityId;
        public uint SequenceTick;
        public LimbInjurySeverity UpperLimbSeverity;
        public LimbInjurySeverity LowerLimbSeverity;
        public MechanicalCapabilityFlags ActiveCapabilities;
        public bool IsBleeding;

        public bool Equals(LocationalInjuryReplicationState other)
        {
            return EntityId == other.EntityId
                && SequenceTick == other.SequenceTick
                && UpperLimbSeverity == other.UpperLimbSeverity
                && LowerLimbSeverity == other.LowerLimbSeverity
                && ActiveCapabilities == other.ActiveCapabilities
                && IsBleeding == other.IsBleeding;
        }
    }

    /// <summary>
    /// Authoritative progress snapshot for self or co-op partner-assisted First Aid.
    /// </summary>
    [Serializable]
    public struct FirstAidReplicationState : IEquatable<FirstAidReplicationState>
    {
        public SimEntityId PatientEntityId;
        public SimEntityId ProviderEntityId;
        public uint SequenceTick;
        public LimbRegion TargetRegion;
        public FirstAidMode Mode;
        public float NormalizedProgress;
        public bool IsActive;

        public bool Equals(FirstAidReplicationState other)
        {
            return PatientEntityId == other.PatientEntityId
                && ProviderEntityId == other.ProviderEntityId
                && SequenceTick == other.SequenceTick
                && TargetRegion == other.TargetRegion
                && Mode == other.Mode
                && Mathf.Approximately(NormalizedProgress, other.NormalizedProgress)
                && IsActive == other.IsActive;
        }
    }

    /// <summary>
    /// Authoritative manual threat tag shared across players in 2-player co-op.
    /// </summary>
    [Serializable]
    public struct ManualTagReplicationState : IEquatable<ManualTagReplicationState>
    {
        public TagId TagId;
        public SimEntityId TargetEntityId;
        public PlayerSlotId TaggedBySlot;
        public uint SequenceTick;
        public bool IsActive;
        public Vector3 LastKnownPosition;
        public Vector3 LastKnownForward;

        public bool Equals(ManualTagReplicationState other)
        {
            return TagId == other.TagId
                && TargetEntityId == other.TargetEntityId
                && TaggedBySlot == other.TaggedBySlot
                && SequenceTick == other.SequenceTick
                && IsActive == other.IsActive
                && LastKnownPosition == other.LastKnownPosition
                && LastKnownForward == other.LastKnownForward;
        }
    }

    /// <summary>
    /// Authoritative AI alert posture, vital status, and radio link status.
    /// </summary>
    [Serializable]
    public struct AIAlertReplicationState : IEquatable<AIAlertReplicationState>
    {
        public SimEntityId AgentId;
        public uint SequenceTick;
        public AIAlertTier AlertTier;
        public AgentVitalState VitalState;
        public RadioLinkState RadioLinkState;
        public Vector3 InterestPosition;
        public float UnconsciousRemainingSeconds;

        public bool Equals(AIAlertReplicationState other)
        {
            return AgentId == other.AgentId
                && SequenceTick == other.SequenceTick
                && AlertTier == other.AlertTier
                && VitalState == other.VitalState
                && RadioLinkState == other.RadioLinkState
                && InterestPosition == other.InterestPosition
                && Mathf.Approximately(UnconsciousRemainingSeconds, other.UnconsciousRemainingSeconds);
        }
    }

    /// <summary>
    /// Authoritative Conversational Continuity state for AI dialogue sessions.
    /// </summary>
    [Serializable]
    public struct ConversationReplicationState : IEquatable<ConversationReplicationState>
    {
        public ConversationId ConversationId;
        public uint SequenceTick;
        public SimEntityId SpeakerAId;
        public SimEntityId SpeakerBId;
        public SimEntityId ActiveSpeakerId;
        public ConversationState State;
        public float ElapsedLineSeconds;

        public bool Equals(ConversationReplicationState other)
        {
            return ConversationId == other.ConversationId
                && SequenceTick == other.SequenceTick
                && SpeakerAId == other.SpeakerAId
                && SpeakerBId == other.SpeakerBId
                && ActiveSpeakerId == other.ActiveSpeakerId
                && State == other.State
                && Mathf.Approximately(ElapsedLineSeconds, other.ElapsedLineSeconds);
        }
    }

    /// <summary>
    /// Authoritative synchronization state for simultaneous 2-player co-op takedowns.
    /// </summary>
    [Serializable]
    public struct CoopTakedownReplicationState : IEquatable<CoopTakedownReplicationState>
    {
        public uint SequenceTick;
        public PlayerSlotId InitiatorSlot;
        public SimEntityId Player1TargetId;
        public SimEntityId Player2TargetId;
        public NeutralizationMethod Method;
        public TakedownSyncState SyncState;
        public double CommitServerTime;

        public bool Equals(CoopTakedownReplicationState other)
        {
            return SequenceTick == other.SequenceTick
                && InitiatorSlot == other.InitiatorSlot
                && Player1TargetId == other.Player1TargetId
                && Player2TargetId == other.Player2TargetId
                && Method == other.Method
                && SyncState == other.SyncState
                && Math.Abs(CommitServerTime - other.CommitServerTime) < 0.0001;
        }
    }

    /// <summary>
    /// Compact 2-bit direct line-of-sight delta payload synchronized between 2-player co-op peers:
    /// Bit 0 (1 &lt;&lt; 0) = Player 1 has unobstructed direct sight; Bit 1 (1 &lt;&lt; 1) = Player 2 has unobstructed direct sight.
    /// Broadcast strictly on bitmask state transitions (zero per-frame chatter).
    /// </summary>
    [Serializable]
    public struct DirectSightBitmaskReplicationState : IEquatable<DirectSightBitmaskReplicationState>
    {
        public const byte Player1Bit = 1 << 0;
        public const byte Player2Bit = 1 << 1;

        public SimEntityId TargetEntityId;
        public uint SequenceTick;
        public byte DirectSightBitmask;

        public bool Equals(DirectSightBitmaskReplicationState other)
        {
            return TargetEntityId == other.TargetEntityId
                && SequenceTick == other.SequenceTick
                && DirectSightBitmask == other.DirectSightBitmask;
        }
    }

    #endregion

    /// <summary>
    /// Transport-agnostic interface for any component holding authoritative, deterministically replicable state.
    /// </summary>
    public interface IAuthoritativeState<TState> where TState : struct
    {
        SimEntityId AuthorityEntityId { get; }
        TState CaptureAuthoritativeState(uint tick);
        void ApplyAuthoritativeState(in TState state);
    }

    /// <summary>
    /// Transport-agnostic replication sink/source plugged into Unity Netcode or a custom co-op transport.
    /// In Single-Player mode, runs as a deterministic zero-overhead local pass-through.
    /// </summary>
    public interface IStateReplicator
    {
        void ReplicateTraversal(in TraversalReplicationState state);
        void ReplicateAcousticEvent(in AcousticEventReplicationData acousticEvent);
        void ReplicateLocationalInjury(in LocationalInjuryReplicationState state);
        void ReplicateFirstAid(in FirstAidReplicationState state);
        void ReplicateManualTag(in ManualTagReplicationState state);
        void ReplicateDirectSightBitmask(in DirectSightBitmaskReplicationState state);
        void ReplicateAIAlert(in AIAlertReplicationState state);
        void ReplicateConversation(in ConversationReplicationState state);
        void ReplicateCoopTakedown(in CoopTakedownReplicationState state);
    }

    /// <summary>
    /// Unified state-authority contract governing Single-Player (1 player) and Co-op (up to 2 players)
    /// without simplifying hardcore simulation rules across modes.
    /// </summary>
    public interface INetworkAuthority
    {
        GameSessionMode SessionMode { get; }
        AuthorityRole Role { get; }
        bool HasStateAuthority { get; }
        uint CurrentSimulationTick { get; }
        double AuthoritativeTime { get; }
        int ActivePlayerCount { get; }
        IStateReplicator Replicator { get; }

        bool TryRegisterPlayer(PlayerSlotId slotId, SimEntityId entityId, bool isLocal);
        bool UnregisterPlayer(PlayerSlotId slotId);
        bool TryGetPlayer(PlayerSlotId slotId, out PlayerRegistration registration);
        int CopyActivePlayerPositions(Vector3[] destinationBuffer, Func<SimEntityId, Vector3> positionLookup);
        bool HasEntityAuthority(SimEntityId entityId);
        SimEntityId AllocateAuthoritativeEntityId();
        void AdvanceSimulationTick(double deltaTime);
    }
}
