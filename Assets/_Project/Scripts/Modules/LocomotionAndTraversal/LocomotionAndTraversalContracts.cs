using System;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Frame input snapshot consumed by locomotion, cover, vertical traversal, and First Aid HSM controllers.
    /// Analog MoveAxis magnitude scales Stealth movement speed and noise emission smoothly.
    /// </summary>
    public readonly struct LocomotionInputSnapshot
    {
        public readonly Vector2 MoveAxis;
        public readonly Vector3 CameraForwardPlanar;
        public readonly MovementStance RequestedStance;
        public readonly bool SprintHeld;
        public readonly bool SlowWalkHeld;
        public readonly bool JumpPressed;
        public readonly bool CoverTogglePressed;
        public readonly bool CoverTransitionPressed;
        public readonly bool TraversalInteractPressed;
        public readonly bool DropFromTraversalPressed;
        public readonly bool CoopBoostInteractPressed;
        public readonly bool FirstAidTogglePressed;
        public readonly LeanDirection RequestedLean;
        public readonly float AimYawDegrees;
        public readonly float AimPitchDegrees;
        public readonly bool OrientTowardAim;
        public readonly bool SpaceHeld;
        public readonly bool SpaceReleased;
        public readonly bool ControlPressed;
        public readonly bool ControlHeld;
        public readonly bool ControlReleased;

        public LocomotionInputSnapshot(
            Vector2 moveAxis,
            Vector3 cameraForwardPlanar,
            MovementStance requestedStance,
            bool sprintHeld,
            bool slowWalkHeld,
            bool coverTogglePressed,
            bool traversalInteractPressed,
            LeanDirection requestedLean,
            bool jumpPressed = false,
            bool coverTransitionPressed = false,
            bool dropFromTraversalPressed = false,
            bool coopBoostInteractPressed = false,
            bool firstAidTogglePressed = false,
            float aimYawDegrees = 0f,
            float aimPitchDegrees = 0f,
            bool orientTowardAim = false,
            bool spaceHeld = false,
            bool spaceReleased = false,
            bool controlPressed = false,
            bool controlHeld = false,
            bool controlReleased = false)
        {
            MoveAxis = moveAxis;
            CameraForwardPlanar = cameraForwardPlanar;
            RequestedStance = requestedStance;
            SprintHeld = sprintHeld;
            SlowWalkHeld = slowWalkHeld;
            JumpPressed = jumpPressed;
            CoverTogglePressed = coverTogglePressed;
            CoverTransitionPressed = coverTransitionPressed;
            TraversalInteractPressed = traversalInteractPressed;
            DropFromTraversalPressed = dropFromTraversalPressed;
            CoopBoostInteractPressed = coopBoostInteractPressed;
            FirstAidTogglePressed = firstAidTogglePressed;
            RequestedLean = requestedLean;
            AimYawDegrees = aimYawDegrees;
            AimPitchDegrees = aimPitchDegrees;
            OrientTowardAim = orientTowardAim;
            SpaceHeld = spaceHeld;
            SpaceReleased = spaceReleased;
            ControlPressed = controlPressed;
            ControlHeld = controlHeld;
            ControlReleased = controlReleased;
        }
    }

    /// <summary>
    /// Decoupled biomechanical state snapshot passed into locomotion/traversal each tick from LocationalInjury.
    /// Keeps Explorator.Locomotion assembly-decoupled from Explorator.Injury.
    /// </summary>
    public readonly struct CharacterCapabilityContext
    {
        public readonly MechanicalCapabilityFlags AllowedCapabilities;
        public readonly float MoveSpeedMultiplier;
        public readonly float ClimbSpeedMultiplier;
        public readonly float ClimbNoiseMultiplier;
        public readonly float ProneSpeedMultiplier;
        public readonly float ProneNoiseMultiplier;
        public readonly bool IsLimping;
        public readonly bool IsInFirstAid;
        public readonly FirstAidMode ActiveFirstAidMode;
        public readonly float FirstAidNormalizedProgress;

        public static CharacterCapabilityContext HealthyDefault => new CharacterCapabilityContext(
            MechanicalCapabilityFlags.All,
            1f,
            1f,
            1f,
            false,
            false,
            FirstAidMode.None,
            0f,
            1f,
            1f);

        public CharacterCapabilityContext(
            MechanicalCapabilityFlags allowedCapabilities,
            float moveSpeedMultiplier,
            float climbSpeedMultiplier,
            float climbNoiseMultiplier,
            bool isLimping,
            bool isInFirstAid,
            FirstAidMode activeFirstAidMode,
            float firstAidNormalizedProgress,
            float proneSpeedMultiplier = 1f,
            float proneNoiseMultiplier = 1f)
        {
            AllowedCapabilities = allowedCapabilities;
            MoveSpeedMultiplier = moveSpeedMultiplier;
            ClimbSpeedMultiplier = climbSpeedMultiplier;
            ClimbNoiseMultiplier = climbNoiseMultiplier;
            ProneSpeedMultiplier = proneSpeedMultiplier;
            ProneNoiseMultiplier = proneNoiseMultiplier;
            IsLimping = isLimping;
            IsInFirstAid = isInFirstAid;
            ActiveFirstAidMode = activeFirstAidMode;
            FirstAidNormalizedProgress = firstAidNormalizedProgress;
        }

        public bool HasCapability(MechanicalCapabilityFlags flag) => (AllowedCapabilities & flag) == flag;
    }

    /// <summary>
    /// Decoupled acoustic emission payload raised by locomotion/traversal and routed to AcousticPropagationModule.
    /// </summary>
    public readonly struct CharacterNoiseEmission
    {
        public readonly SimEntityId SourceEntityId;
        public readonly Vector3 WorldPosition;
        public readonly MovementAcousticProfile Profile;
        public readonly AcousticImpulseCategory Category;
        public readonly SurfaceAcousticType SurfaceType;
        public readonly float BaseNoiseRadius;
        public readonly float Intensity;

        public CharacterNoiseEmission(
            SimEntityId sourceEntityId,
            Vector3 worldPosition,
            MovementAcousticProfile profile,
            AcousticImpulseCategory category,
            SurfaceAcousticType surfaceType,
            float baseNoiseRadius,
            float intensity = 1f)
        {
            SourceEntityId = sourceEntityId;
            WorldPosition = worldPosition;
            Profile = profile;
            Category = category;
            SurfaceType = surfaceType;
            BaseNoiseRadius = baseNoiseRadius;
            Intensity = intensity;
        }
    }

    /// <summary>
    /// Geometry anchor / spline segment for walls, mantles, architectural ledges, vertical facade pipes,
    /// horizontal ceiling pipes, and 2-player co-op boost points.
    /// </summary>
    public readonly struct TraversalAnchorDescriptor
    {
        public readonly SimEntityId AnchorEntityId;
        public readonly TraversalMode SupportedMode;
        public readonly Vector3 WorldPosition;
        public readonly Vector3 SegmentStart;
        public readonly Vector3 SegmentEnd;
        public readonly Vector3 SurfaceNormal;
        public readonly Vector3 MantleDestination;
        public readonly float HeightMeters;
        public readonly bool RequiresCoopBoost;

        public TraversalAnchorDescriptor(
            SimEntityId anchorEntityId,
            TraversalMode supportedMode,
            Vector3 worldPosition,
            Vector3 surfaceNormal,
            float heightMeters,
            bool requiresCoopBoost,
            Vector3? segmentStart = null,
            Vector3? segmentEnd = null,
            Vector3? mantleDestination = null)
        {
            AnchorEntityId = anchorEntityId;
            SupportedMode = supportedMode;
            WorldPosition = worldPosition;
            SegmentStart = segmentStart ?? worldPosition;
            SegmentEnd = segmentEnd ?? worldPosition;
            SurfaceNormal = surfaceNormal.sqrMagnitude > 0.0001f ? surfaceNormal.normalized : Vector3.forward;
            MantleDestination = mantleDestination ?? (worldPosition + Vector3.up * 0.9f - SurfaceNormal * 0.6f);
            HeightMeters = heightMeters;
            RequiresCoopBoost = requiresCoopBoost;
        }
    }

    /// <summary>
    /// Spatial index entry for fast O(1) climbable volume/anchor lookup before running physics shape-casts.
    /// </summary>
    public sealed class TraversalAnchorSpatialRecord : ISpatialEntry
    {
        public TraversalAnchorDescriptor Descriptor;
        public SimEntityId SpatialId => Descriptor.AnchorEntityId;
        public Vector3 SpatialPosition => Descriptor.WorldPosition;
    }

    /// <summary>
    /// Output of a deterministic multi-step swept capsule collide-and-slide resolution pass.
    /// </summary>
    public readonly struct SweptCapsuleMoveResult
    {
        public readonly Vector3 FinalPosition;
        public readonly Vector3 ResultingVelocity;
        public readonly bool HitWall;
        public readonly bool HitGround;
        public readonly bool HitCeiling;
        public readonly Vector3 LastWallNormal;
        public readonly Vector3 GroundNormal;
        public readonly SurfaceAcousticType GroundSurface;

        public SweptCapsuleMoveResult(
            Vector3 finalPosition,
            Vector3 resultingVelocity,
            bool hitWall,
            bool hitGround,
            bool hitCeiling,
            Vector3 lastWallNormal,
            Vector3 groundNormal,
            SurfaceAcousticType groundSurface)
        {
            FinalPosition = finalPosition;
            ResultingVelocity = resultingVelocity;
            HitWall = hitWall;
            HitGround = hitGround;
            HitCeiling = hitCeiling;
            LastWallNormal = lastWallNormal;
            GroundNormal = groundNormal;
            GroundSurface = groundSurface;
        }
    }

    /// <summary>
    /// Validated two-stage high-wall mantle geometry target (wall face hit + top walkable landing spot with headroom clearance).
    /// </summary>
    public readonly struct HighWallMantleCandidate
    {
        public readonly Vector3 WallHitPoint;
        public readonly Vector3 WallNormal;
        public readonly Vector3 LipClearancePosition;
        public readonly Vector3 LandingPosition;
        public readonly float ClimbHeightMeters;
        public readonly bool RequiresCrouchAtLanding;
        public readonly bool HasWallFaceBounds;
        public readonly Vector3 WallFaceLeftEndpoint;
        public readonly Vector3 WallFaceRightEndpoint;

        public HighWallMantleCandidate(
            Vector3 wallHitPoint,
            Vector3 wallNormal,
            Vector3 lipClearancePosition,
            Vector3 landingPosition,
            float climbHeightMeters,
            bool requiresCrouchAtLanding,
            bool hasWallFaceBounds = false,
            Vector3 wallFaceLeftEndpoint = default,
            Vector3 wallFaceRightEndpoint = default)
        {
            WallHitPoint = wallHitPoint;
            WallNormal = wallNormal;
            LipClearancePosition = lipClearancePosition;
            LandingPosition = landingPosition;
            ClimbHeightMeters = climbHeightMeters;
            RequiresCrouchAtLanding = requiresCrouchAtLanding;
            HasWallFaceBounds = hasWallFaceBounds;
            WallFaceLeftEndpoint = wallFaceLeftEndpoint;
            WallFaceRightEndpoint = wallFaceRightEndpoint;
        }
    }

    /// <summary>
    /// Physics shape-cast abstraction (capsule/ray/depenetration/high-wall mantle detection) allowing
    /// zero-allocation Unity Physics probes at runtime and deterministic verification in EditMode tests.
    /// </summary>
    public interface ITraversalProbeBackend
    {
        bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance);
        bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType);
        bool ValidateGeometrySurface(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal);

        bool TryDetectHighWallMantle(
            Vector3 actorPosition,
            Vector3 forwardDirection,
            float capsuleRadius,
            float standingHeight,
            float crouchHeight,
            float skinWidth,
            float minClimbHeight,
            float maxClimbHeight,
            float forwardProbeDistance,
            float landingForwardInset,
            out HighWallMantleCandidate candidate);

        SweptCapsuleMoveResult MoveAndSlideCapsule(
            Vector3 startPosition,
            Vector3 displacement,
            Vector3 currentVelocity,
            float capsuleRadius,
            float capsuleHeight,
            float skinWidth,
            int maxIterations,
            float maxSlopeAngleDegrees);

        Vector3 ResolveCapsuleDepenetration(
            Vector3 candidatePosition,
            float capsuleRadius,
            float capsuleHeight,
            float skinWidth);
    }

    /// <summary>
    /// Zero-allocation overhead ceiling clearance contract verifying headroom before rising from Prone/Crouch.
    /// </summary>
    public interface IOverheadClearanceProbeBackend : ITraversalProbeBackend
    {
        bool CheckOverheadClearance(
            Vector3 feetPosition,
            float capsuleRadius,
            float targetHeight,
            float skinWidth);
    }

    /// <summary>
    /// Zero-allocation cover height sampling probe returning the exact world-space top Y elevation
    /// of the solid cover geometry directly in front of the operative's lateral cover position.
    /// </summary>
    public interface ICoverHeightProbeBackend : ITraversalProbeBackend
    {
        bool TrySampleCoverTopY(
            Vector3 coverStandPosition,
            Vector3 coverNormal,
            float maxProbeHeight,
            out float coverTopY);
    }

    /// <summary>
    /// Highlighted destination cover candidate selected by the OTS camera center-screen look ray.
    /// </summary>
    public readonly struct CoverTransferTarget
    {
        public readonly CoverNodeId TargetNodeId;
        public readonly Vector3 LandingPosition;
        public readonly Vector3 SurfaceIndicatorPosition;
        public readonly Vector3 CoverNormal;
        public readonly CoverAttachmentState TargetHeightType;
        public readonly float DistanceMeters;
        public readonly bool IsValid;

        public CoverTransferTarget(
            CoverNodeId targetNodeId,
            Vector3 landingPosition,
            Vector3 surfaceIndicatorPosition,
            Vector3 coverNormal,
            CoverAttachmentState targetHeightType,
            float distanceMeters)
        {
            TargetNodeId = targetNodeId;
            LandingPosition = landingPosition;
            SurfaceIndicatorPosition = surfaceIndicatorPosition;
            CoverNormal = coverNormal;
            TargetHeightType = targetHeightType;
            DistanceMeters = distanceMeters;
            IsValid = targetNodeId.IsValid;
        }
    }

    /// <summary>
    /// Extended zero-allocation ledge obstacle probe contract for perpendicular blocking wall sweeps
    /// (ignoring the active backing wall) and swept corner-arc clearance checks.
    /// </summary>
    public interface ILedgeObstacleProbeBackend : ITraversalProbeBackend
    {
        bool IsLateralShimmyBlocked(
            Vector3 actorFeetPosition,
            Vector3 shimmyDirection,
            Vector3 backingWallNormal,
            float capsuleRadius,
            float capsuleHeight,
            float checkDistance,
            out float safeAdvanceDistance);

        bool IsCornerWrapArcClear(
            Vector3 fromFeetPosition,
            Vector3 cornerPivotFeetPosition,
            Vector3 toFeetPosition,
            float capsuleRadius,
            float capsuleHeight);
    }

    /// <summary>
    /// Handshake payload for a 2-player co-op vertical boost maneuver.
    /// </summary>
    public readonly struct CoopBoostRequest
    {
        public readonly SimEntityId BoosterEntityId;
        public readonly SimEntityId ClimberEntityId;
        public readonly Vector3 BoosterPosition;
        public readonly Vector3 ClimberPosition;
        public readonly TraversalAnchorDescriptor TargetAnchor;

        public CoopBoostRequest(
            SimEntityId boosterEntityId,
            SimEntityId climberEntityId,
            TraversalAnchorDescriptor targetAnchor,
            Vector3 boosterPosition = default,
            Vector3 climberPosition = default)
        {
            BoosterEntityId = boosterEntityId;
            ClimberEntityId = climberEntityId;
            BoosterPosition = boosterPosition;
            ClimberPosition = climberPosition;
            TargetAnchor = targetAnchor;
        }
    }

    public interface ILocomotionController : IAuthoritativeState<TraversalReplicationState>
    {
        CharacterRootState CurrentRootState { get; }
        CharacterSubState CurrentSubState { get; }
        MovementStance CurrentStance { get; }
        LocomotionGait CurrentGait { get; }
        Vector3 Position { get; }
        Quaternion Rotation { get; }
        Vector3 Velocity { get; }
        bool IsGrounded { get; }
        bool IsInSafeCover { get; }
        float NormalizedActionProgress { get; }
        SurfaceAcousticType CurrentGroundSurface { get; }

        void TickLocomotion(
            in LocomotionInputSnapshot input,
            MechanicalCapabilityFlags allowedCapabilities,
            float limbSpeedMultiplier,
            float deltaTime);

        void TickCharacterHsm(
            in LocomotionInputSnapshot input,
            in CharacterCapabilityContext capabilityContext,
            float deltaTime);
    }

    public interface ITraversalController
    {
        TraversalMode ActiveTraversalMode { get; }
        CharacterSubState ActiveTraversalSubState { get; }
        TraversalAnchorDescriptor ActiveAnchor { get; }
        bool IsTraversing { get; }
        float NormalizedTraversalProgress { get; }
        float CurrentTraversalSpeed { get; }
        Vector3 CurrentAnchorPosition { get; }

        bool TryBeginTraversal(
            in TraversalAnchorDescriptor anchor,
            MechanicalCapabilityFlags allowedCapabilities);

        bool TryBeginTraversalAt(
            in TraversalAnchorDescriptor anchor,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext);

        bool TryBeginHighWallMantle(
            in HighWallMantleCandidate candidate,
            Vector3 actorPosition,
            in CharacterCapabilityContext capabilityContext);

        bool TryDynamicLedgeJump(
            Vector2 jumpDirectionInput,
            Vector3 actorForward,
            in CharacterCapabilityContext capabilityContext);

        void TickTraversal(Vector2 climbInput, float deltaTime);
        void TickTraversal(Vector2 climbInput, bool mantlePressed, in CharacterCapabilityContext capabilityContext, float deltaTime, out Vector3 updatedPosition, out bool completedTraversal);
        void AbortTraversal();
    }

    public interface ICoverController
    {
        CoverAttachmentState AttachmentState { get; }
        CoverNodeId AttachedNodeId { get; }
        CoverFacingDirection CurrentCoverFacing { get; }
        float CurrentLocalCoverHeightMeters { get; }
        float CurrentCompressedHeightMeters { get; }
        float CurrentLateralSpeed { get; }
        LeanDirection ActiveLean { get; }
        bool IsTransitioningBetweenCover { get; }
        float CoverTransitionProgress { get; }
        Vector3 CurrentCoverPosition { get; }
        Vector3 CurrentCoverNormal { get; }
        Vector3 CurrentCoverTangent { get; }
        Vector3 CurrentLeanWorldOffset { get; }
        bool HasCameraCoverTarget { get; }
        CoverTransferTarget ActiveCameraCoverTarget { get; }

        bool TryAttachNearestCover(Vector3 actorPosition, Vector3 actorForward, float maxAttachDistance);
        bool UpdateCameraCoverTarget(Vector3 cameraOrigin, Vector3 cameraForward3D);
        bool TryBeginCameraDirectedCoverTransition(float moveSpeedMultiplier = 1f);
        bool TryBeginAdjacentCoverTransition(Vector3 desiredWorldDirection);
        void TickCover(float deltaTime, out Vector3 desiredActorPosition);
        void TickCover(
            float deltaTime,
            Vector3 desiredPlanarMoveDirection,
            float moveSpeedMultiplier,
            out Vector3 desiredActorPosition,
            out bool emittedTransitionNoise);
        void DetachCover();
        bool TrySetLean(LeanDirection direction, MechanicalCapabilityFlags allowedCapabilities);
    }

    public interface ICoopBoostCoordinator
    {
        bool IsBoostActiveFor(SimEntityId entityId);
        float GetNormalizedProgress(SimEntityId entityId);
        bool CanInitiateBoost(
            in CoopBoostRequest request,
            MechanicalCapabilityFlags boosterCapabilities,
            MechanicalCapabilityFlags climberCapabilities);

        bool TryBeginCoopBoost(
            in CoopBoostRequest request,
            MechanicalCapabilityFlags boosterCapabilities,
            MechanicalCapabilityFlags climberCapabilities);

        bool TryBeginCoopBoost(in CoopBoostRequest request);
        void TickBoosts(float deltaTime, Action<SimEntityId, TraversalAnchorDescriptor> onClimberElevated);
        void CancelCoopBoost(SimEntityId participantEntityId);
    }

    /// <summary>
    /// Top-level facade for the GDO v1.0 Locomotion &amp; Vertical/Cover Traversal subsystem.
    /// </summary>
    public interface ILocomotionAndTraversalModule
    {
        ICoopBoostCoordinator CoopBoostCoordinator { get; }
        TraversalEnvironmentRegistry EnvironmentRegistry { get; }
        bool RegisterActor(SimEntityId entityId, ILocomotionController locomotion, ITraversalController traversal, ICoverController cover);
        bool UnregisterActor(SimEntityId entityId);
        bool TryGetTraversalState(SimEntityId entityId, out TraversalReplicationState state);
    }
}
