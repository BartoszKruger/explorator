using System;

namespace Explorator.Core.Enums
{
    /// <summary>
    /// Supported session configurations per GDO v1.0 (strictly 1 local or up to 2 synchronized players).
    /// </summary>
    public enum GameSessionMode : byte
    {
        SinglePlayer = 0,
        TwoPlayerCoop = 1
    }

    /// <summary>
    /// State authority role for the local simulation instance.
    /// </summary>
    public enum AuthorityRole : byte
    {
        LocalSinglePlayer = 0,
        AuthoritativeHost = 1,
        RemoteClient = 2
    }

    /// <summary>
    /// Core 4-phase mission/encounter gameplay loop defined in GDO v1.0.
    /// </summary>
    public enum MissionLoopPhase : byte
    {
        ReconnaissanceAndTagging = 0,
        SilentInfiltration = 1,
        TacticalNeutralizationOrBypass = 2,
        ExtractionOrRepositioning = 3
    }

    public enum MovementStance : byte
    {
        Standing = 0,
        Crouching = 1,
        Prone = 2
    }

    public enum LocomotionGait : byte
    {
        Idle = 0,
        SlowStealth = 1,
        Walk = 2,
        Sprint = 3
    }

    public enum TraversalMode : byte
    {
        None = 0,
        WallScale = 1,
        LedgeHang = 2,
        LedgeShimmy = 3,
        LedgeMantle = 4,
        PipeClimb = 5,
        CoopBoostLaunch = 6,
        CoopBoostReceive = 7,
        HorizontalPipeHang = 8,
        LedgeDynamicJump = 9,
        CoopBoostPrepare = 10,
        LedgeCornerWrap = 11,
        LedgeHorizontalJump = 12,
        LedgeTopEdgeMount = 13,
        LedgeDropToLower = 14,
        PipeToWallTopOut = 15
    }

    /// <summary>
    /// Top-level root state of the deterministic character Hierarchical State Machine (HSM).
    /// </summary>
    public enum CharacterRootState : byte
    {
        Grounded = 0,
        Airborne = 1,
        Cover = 2,
        Traversal = 3,
        FirstAid = 4
    }

    /// <summary>
    /// Compact deterministic sub-state of the character HSM replicated across 2-Player Co-op.
    /// </summary>
    public enum CharacterSubState : byte
    {
        None = 0,
        Idle = 1,
        StealthMove = 2,
        StandardWalk = 3,
        Sprint = 4,
        LimpingMove = 5,
        ObstacleJump = 6,
        Falling = 7,
        LedgeDynamicJump = 8,
        LowCoverAttached = 9,
        CoverLowCrouch = LowCoverAttached,
        HighCoverAttached = 10,
        CoverHighStand = HighCoverAttached,
        CoverTransitioning = 11,
        CoverToCoverMove = CoverTransitioning,
        CoverLeaning = 12,
        WallMantle = 13,
        HighWallMantle = WallMantle,
        LedgeHang = 14,
        LedgeShimmy = 15,
        LedgeMantle = 16,
        HighWallTopOut = LedgeMantle,
        VerticalPipeClimb = 17,
        HorizontalPipeHang = 18,
        OverheadPipeHang = HorizontalPipeHang,
        HorizontalPipeTraverse = 19,
        OverheadPipeCrawl = HorizontalPipeTraverse,
        CoopBoostPrepare = 20,
        CoopBoostLaunch = 21,
        CoopBoostReceive = 22,
        SelfBandaging = 23,
        CoopAssistedBandaging = 24,
        LowObstacleVault = 25,
        LedgeCornerWrap = 26,
        LedgeHorizontalJump = 27,
        LedgeTopEdgeMount = 28,
        LedgeDropToLower = 29,
        PipeToWallTopOut = 30,
        StealthProneCrawl = 31
    }

    /// <summary>
    /// GDO Section 2.2 movement acoustic emission categories.
    /// </summary>
    public enum MovementAcousticProfile : byte
    {
        Silent = 0,
        StealthMinimal = 1,
        StandardWalkMedium = 2,
        SprintVeryHigh = 3,
        TraversalDynamic = 4
    }

    /// <summary>
    /// GDO Section 3 trauma causes producing discrete locational limb injuries.
    /// </summary>
    public enum InjuryDamageSource : byte
    {
        Gunshot = 0,
        Fall = 1
    }

    public enum CoverAttachmentState : byte
    {
        None = 0,
        HighCover = 1,
        LowCover = 2
    }

    /// <summary>
    /// Lateral body facing orientation along an attached cover surface (preserved when idle in cover).
    /// </summary>
    public enum CoverFacingDirection : byte
    {
        Right = 0,
        Left = 1
    }

    public enum LeanDirection : byte
    {
        None = 0,
        Left = 1,
        Right = 2,
        Up = 3
    }

    public enum AcousticEnvironmentType : byte
    {
        OpenSpace = 0,
        Corridor = 1,
        EnclosedRoom = 2,
        SemiEnclosed = 3
    }

    public enum SurfaceAcousticType : byte
    {
        Default = 0,
        Soft = 1,
        Hard = 2,
        Metallic = 3,
        Wet = 4,
        Debris = 5
    }

    public enum AcousticImpulseCategory : byte
    {
        Footstep = 0,
        Traversal = 1,
        WorldInteraction = 2,
        Impact = 3,
        Vocalization = 4,
        RadioTransmission = 5,
        Neutralization = 6,
        EquipmentGeneric = 7
    }

    /// <summary>
    /// Discrete anatomical regions tracked by the Locational Injury System (no global HP bar).
    /// </summary>
    public enum LimbRegion : byte
    {
        UpperLimb = 0,
        LowerLimb = 1
    }

    /// <summary>
    /// Discrete injury tiers per limb region driving mechanical capability locks.
    /// </summary>
    public enum LimbInjurySeverity : byte
    {
        Intact = 0,
        Impaired = 1,
        Incapacitated = 2
    }

    /// <summary>
    /// Bitmask of mechanical capabilities gated by discrete Upper/Lower limb injury states.
    /// </summary>
    [Flags]
    public enum MechanicalCapabilityFlags : uint
    {
        None = 0,
        Sprint = 1u << 0,
        VerticalTraversal = 1u << 1,
        CoverLean = 1u << 2,
        CoopBoostAssist = 1u << 3,
        TwoHandedStabilization = 1u << 4,
        SteadyAim = 1u << 5,
        TakedownExecution = 1u << 6,
        BodyCarryOrDrag = 1u << 7,
        SelfFirstAid = 1u << 8,
        PartnerFirstAid = 1u << 9,
        ObstacleJump = 1u << 10,
        FireOrAim = 1u << 11,
        All = 0xFFFFFFFFu
    }

    public enum FirstAidMode : byte
    {
        None = 0,
        SelfAdministered = 1,
        CoopPartnerAssisted = 2
    }

    public enum AIAlertTier : byte
    {
        Unaware = 0,
        Suspicious = 1,
        Alerted = 2,
        Combat = 3
    }

    public enum NeutralizationMethod : byte
    {
        None = 0,
        NonLethal = 1,
        Lethal = 2
    }

    public enum AgentVitalState : byte
    {
        Active = 0,
        Unconscious = 1,
        Deceased = 2
    }

    public enum EvidenceType : byte
    {
        BloodTrail = 0,
        UnconsciousBody = 1,
        DeceasedBody = 2
    }

    public enum ConversationState : byte
    {
        None = 0,
        Active = 1,
        Paused = 2,
        CompletedNormally = 3,
        InterruptedAbruptly = 4
    }

    /// <summary>
    /// Communication medium for AI-to-AI Conversational Continuity (GDO Section 4.3).
    /// </summary>
    public enum ConversationMedium : byte
    {
        FaceToFace = 0,
        Radio = 1
    }

    public enum RadioLinkState : byte
    {
        Unlinked = 0,
        Connected = 1,
        CheckInPending = 2,
        CheckInOverdue = 3,
        ContactLost = 4
    }

    public enum HQAlertState : byte
    {
        Normal = 0,
        CheckInMissed = 1,
        LocalizedSearch = 2,
        FullLockdown = 3
    }

    public enum TakedownSyncState : byte
    {
        None = 0,
        Ready = 1,
        Committed = 2,
        Completed = 3,
        Aborted = 4
    }

    /// <summary>
    /// Situational Awareness minimap base mode. GDO v1.0 mandates topography-only by default.
    /// </summary>
    public enum MinimapDisplayMode : byte
    {
        TopographyOnly = 0
    }

    /// <summary>
    /// Distinguishes why an enemy marker and dynamic FOV cone are currently rendered on the topography minimap:
    /// transient direct visual line-of-sight (untagged) vs. persistent manual target tag.
    /// </summary>
    public enum MinimapVisibilitySource : byte
    {
        None = 0,
        DirectLineOfSight = 1,
        PersistentManualTag = 2
    }

    /// <summary>
    /// Time-sliced update priority tier for distance-LOD AI and sensory scheduling.
    /// </summary>
    public enum UpdateLodTier : byte
    {
        High = 0,
        Medium = 1,
        Low = 2,
        Dormant = 3
    }

    /// <summary>
    /// Purely functional visual silhouette roles for articulated humanoid proxy rigs (GDO v1.0).
    /// </summary>
    public enum HumanoidVisualRole : byte
    {
        Player1 = 0,
        Player2 = 1,
        StandardPatrolAI = 2,
        HQCheckInSentryAI = 3
    }

    /// <summary>
    /// Compact replicated animation telemetry flags synchronized cleanly across 2-Player Co-op.
    /// </summary>
    [Flags]
    public enum CharacterAnimationFlags : ushort
    {
        None = 0,
        IsLimping = 1 << 0,
        IsUpperLimbInjured = 1 << 1,
        IsBlockedActionStagger = 1 << 2,
        IsWeaponRaised = 1 << 3,
        IsConversingFaceToFace = 1 << 4,
        IsRadioGesturing = 1 << 5,
        IsSelfBandaging = 1 << 6,
        IsCoopAssistingFirstAid = 1 << 7,
        IsRecoveringFromUnconscious = 1 << 8,
        IsRevivingUnconsciousAlly = 1 << 9
    }
}
