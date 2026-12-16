using System;
using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Zero-allocation context describing the currently occupied overhead horizontal pipe so the OTS camera
    /// anchors underneath the pipe/character and never rises above the pipe underside or clips into ceilings.
    /// </summary>
    public readonly struct OverheadPipeCameraContext
    {
        public readonly bool IsOnOverheadPipe;
        public readonly float PipeCenterY;
        public readonly float PipeRadius;
        public readonly Vector3 PipeAxisPoint;

        public float PipeUndersideY => PipeCenterY - Mathf.Max(0.05f, PipeRadius);

        public static OverheadPipeCameraContext None => default;

        public OverheadPipeCameraContext(float pipeCenterY, float pipeRadius, Vector3 pipeAxisPoint)
        {
            IsOnOverheadPipe = true;
            PipeCenterY = pipeCenterY;
            PipeRadius = Mathf.Max(0.05f, pipeRadius);
            PipeAxisPoint = pipeAxisPoint;
        }
    }

    /// <summary>
    /// Abstraction for zero-allocation camera spring-arm sphere-casts and center-screen aim raycasts.
    /// </summary>
    public interface IOtsCameraCollisionBackend
    {
        bool SphereCastCamera(Vector3 origin, float radius, Vector3 direction, float maxDistance, out float hitDistance);
        bool RaycastAim(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal);
    }

    /// <summary>
    /// Zero-allocation Unity Physics backend for OTS camera spring-arm avoidance and center-screen aim raycasts.
    /// Excludes Ignore Raycast layer (layer 2) and optionally excludes the currently occupied horizontal pipe
    /// collider so hanging/crawling beneath a pipe never causes camera jitter or reticle self-occlusion.
    /// </summary>
    public sealed class UnityPhysicsOtsCameraCollisionBackend : IOtsCameraCollisionBackend
    {
        private readonly int _layerMask;
        private readonly RaycastHit[] _hitScratch = new RaycastHit[8];
        private bool _hasIgnoredPipeZone;
        private float _ignoredPipeCenterY;
        private float _ignoredPipeExclusionHalfHeight;

        public UnityPhysicsOtsCameraCollisionBackend(int worldGeometryMask = Physics.DefaultRaycastLayers)
        {
            _layerMask = worldGeometryMask & ~(1 << 2);
        }

        /// <summary>
        /// Excludes hits on the currently occupied horizontal pipe mesh during camera sweeps and aim raycasts
        /// while preserving full solid-wall, pillar, and floor collision.
        /// </summary>
        public void SetOccupiedOverheadPipeExclusion(in OverheadPipeCameraContext pipeContext)
        {
            _hasIgnoredPipeZone = pipeContext.IsOnOverheadPipe;
            _ignoredPipeCenterY = pipeContext.PipeCenterY;
            _ignoredPipeExclusionHalfHeight = Mathf.Max(0.15f, pipeContext.PipeRadius + 0.14f);
        }

        public bool SphereCastCamera(Vector3 origin, float radius, Vector3 direction, float maxDistance, out float hitDistance)
        {
            hitDistance = maxDistance;
            if (maxDistance <= 0.001f || direction.sqrMagnitude <= 0.0001f)
            {
                return false;
            }

            int hits = Physics.SphereCastNonAlloc(
                origin,
                radius,
                direction.normalized,
                _hitScratch,
                maxDistance,
                _layerMask,
                QueryTriggerInteraction.Ignore);

            if (hits == 0)
            {
                return false;
            }

            float closest = maxDistance;
            bool foundValid = false;
            for (int i = 0; i < hits; i++)
            {
                if (IsOccupiedPipeHit(_hitScratch[i]))
                {
                    continue;
                }

                if (_hitScratch[i].distance < closest)
                {
                    closest = _hitScratch[i].distance;
                    foundValid = true;
                }
            }

            if (!foundValid)
            {
                return false;
            }

            hitDistance = closest;
            return true;
        }

        public bool RaycastAim(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
        {
            if (maxDistance <= 0.001f || direction.sqrMagnitude <= 0.0001f)
            {
                hitPoint = origin;
                hitNormal = -direction;
                return false;
            }

            Vector3 dirNorm = direction.normalized;
            int hits = Physics.RaycastNonAlloc(
                origin,
                dirNorm,
                _hitScratch,
                maxDistance,
                _layerMask,
                QueryTriggerInteraction.Ignore);

            if (hits == 0)
            {
                hitPoint = origin + dirNorm * maxDistance;
                hitNormal = -dirNorm;
                return false;
            }

            RaycastHit closest = default;
            float closestDist = float.MaxValue;
            bool foundValid = false;
            for (int i = 0; i < hits; i++)
            {
                if (IsOccupiedPipeHit(_hitScratch[i]))
                {
                    continue;
                }

                if (_hitScratch[i].distance < closestDist)
                {
                    closestDist = _hitScratch[i].distance;
                    closest = _hitScratch[i];
                    foundValid = true;
                }
            }

            if (!foundValid)
            {
                hitPoint = origin + dirNorm * maxDistance;
                hitNormal = -dirNorm;
                return false;
            }

            hitPoint = closest.point;
            hitNormal = closest.normal;
            return true;
        }

        private bool IsOccupiedPipeHit(in RaycastHit hit)
        {
            if (!_hasIgnoredPipeZone)
            {
                return false;
            }

            // Exclude thin horizontal pipe colliders centered at the occupied pipe elevation without ignoring ceilings/walls
            Collider col = hit.collider;
            if (col == null)
            {
                return false;
            }

            Bounds b = col.bounds;
            bool thinHorizontalTube = b.size.y <= (_ignoredPipeExclusionHalfHeight * 2.2f);
            bool atPipeElevation = Mathf.Abs(b.center.y - _ignoredPipeCenterY) <= _ignoredPipeExclusionHalfHeight;
            return thinHorizontalTube && atPipeElevation;
        }
    }

    /// <summary>
    /// Result of evaluating the center-screen reticle ray with parallax correction from character eyes/muzzle.
    /// </summary>
    public readonly struct CenterAimRayResult
    {
        public readonly Vector3 CameraOrigin;
        public readonly Vector3 CameraDirection;
        public readonly Vector3 WorldAimPoint;
        public readonly Vector3 ParallaxCorrectedDirection;
        public readonly bool HitWorldGeometry;

        public CenterAimRayResult(
            Vector3 cameraOrigin,
            Vector3 cameraDirection,
            Vector3 worldAimPoint,
            Vector3 parallaxCorrectedDirection,
            bool hitWorldGeometry)
        {
            CameraOrigin = cameraOrigin;
            CameraDirection = cameraDirection;
            WorldAimPoint = worldAimPoint;
            ParallaxCorrectedDirection = parallaxCorrectedDirection;
            HitWorldGeometry = hitWorldGeometry;
        }
    }

    /// <summary>
    /// Per-local-player Over-the-Shoulder (OTS) Third-Person Camera rig:
    /// - Zero-lag unrestricted 360-degree yaw and clamped pitch from raw mouse delta.
    /// - Right-shoulder OTS offset keeping screen center unobstructed.
    /// - Zero-allocation swept sphere-cast spring-arm collision avoidance pulling in smoothly near walls.
    /// - Center-screen aim raycast with muzzle/eye parallax correction for shots and Manual Target Tagging.
    /// </summary>
    public sealed class OtsThirdPersonCameraRig
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IOtsCameraCollisionBackend _collisionBackend;

        private float _currentArmDistance;
        private float _currentHeightOffset;
        private float _overheadPipeBlend;
        private float _lastPipeUndersideY;
        private bool _initializedDistance;
        private bool _initializedHeightOffset;

        public float YawDegrees { get; private set; }
        public float PitchDegrees { get; private set; }
        public Vector3 ShoulderPivotPosition { get; private set; }
        public Vector3 CameraPosition { get; private set; }
        public Quaternion CameraRotation { get; private set; } = Quaternion.identity;
        public Vector3 CameraForward => CameraRotation * Vector3.forward;
        public Vector3 CameraForwardPlanar
        {
            get
            {
                Quaternion yawOnly = Quaternion.Euler(0f, YawDegrees, 0f);
                return yawOnly * Vector3.forward;
            }
        }
        public float CurrentArmDistance => _currentArmDistance;
        public float OverheadPipeBlend => _overheadPipeBlend;
        public bool IsPulledInByWall { get; private set; }
        public bool IsClampedAboveFloor { get; private set; }
        public bool IsClampedBelowOverheadPipe { get; private set; }

        public OtsThirdPersonCameraRig(
            IGameBalanceConfigProvider configProvider,
            IOtsCameraCollisionBackend collisionBackend = null,
            float initialYawDegrees = 0f,
            float initialPitchDegrees = 10f)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _collisionBackend = collisionBackend;
            SetYawPitch(initialYawDegrees, initialPitchDegrees);
        }

        public void SetYawPitch(float yawDegrees, float pitchDegrees)
        {
            OtsCameraAndReticleConfig cfg = _configProvider.Current.OtsCameraAndReticle;
            YawDegrees = WrapAngle360(yawDegrees);
            PitchDegrees = Mathf.Clamp(pitchDegrees, cfg.CameraMinPitchDegrees, cfg.CameraMaxPitchDegrees);
            CameraRotation = Quaternion.Euler(PitchDegrees, YawDegrees, 0f);
        }

        /// <summary>
        /// Applies raw mouse delta immediately with zero input smoothing lag.
        /// </summary>
        public void ApplyRawMouseDelta(Vector2 rawMouseDelta)
        {
            OtsCameraAndReticleConfig cfg = _configProvider.Current.OtsCameraAndReticle;
            float dx = rawMouseDelta.x * cfg.MouseSensitivityX;
            float dy = rawMouseDelta.y * cfg.MouseSensitivityY * (cfg.InvertMouseY ? 1f : -1f);

            YawDegrees = WrapAngle360(YawDegrees + dx);
            PitchDegrees = Mathf.Clamp(PitchDegrees + dy, cfg.CameraMinPitchDegrees, cfg.CameraMaxPitchDegrees);
            CameraRotation = Quaternion.Euler(PitchDegrees, YawDegrees, 0f);
        }

        /// <summary>
        /// Evaluates shoulder pivot, desired right-shoulder OTS offset, and swept sphere-cast spring-arm
        /// wall-collision avoidance so the camera never clips behind walls.
        /// </summary>
        public void EvaluateCameraTransform(
            Vector3 characterPosition,
            MovementStance stance,
            Vector3 leanWorldOffset,
            float deltaTime)
        {
            OverheadPipeCameraContext noPipe = OverheadPipeCameraContext.None;
            EvaluateCameraTransform(characterPosition, stance, leanWorldOffset, deltaTime, in noPipe);
        }

        /// <summary>
        /// Evaluates the OTS camera transform with sub-pipe anchoring, smooth mount/dismount transitions,
        /// pipe self-collision exclusion, and hard upper-elevation ceiling clamping when suspended beneath
        /// an overhead horizontal pipe (<c>OverheadPipeHang</c> / <c>OverheadPipeCrawl</c>).
        /// </summary>
        public void EvaluateCameraTransform(
            Vector3 characterPosition,
            MovementStance stance,
            Vector3 leanWorldOffset,
            float deltaTime,
            in OverheadPipeCameraContext overheadPipeContext)
        {
            OtsCameraAndReticleConfig cfg = _configProvider.Current.OtsCameraAndReticle;
            if (!_initializedDistance)
            {
                _currentArmDistance = cfg.OtsCameraDistance;
                _initializedDistance = true;
            }

            if (_collisionBackend is UnityPhysicsOtsCameraCollisionBackend unityBackend)
            {
                unityBackend.SetOccupiedOverheadPipeExclusion(in overheadPipeContext);
            }

            // Smooth mount / dismount blend for overhead horizontal pipes (zero snapping!)
            float pipeTransSec = cfg.OtsPipeCameraTransitionDurationSec > 0.02f ? cfg.OtsPipeCameraTransitionDurationSec : 0.24f;
            if (overheadPipeContext.IsOnOverheadPipe)
            {
                _lastPipeUndersideY = overheadPipeContext.PipeUndersideY;
                _overheadPipeBlend = deltaTime > 0f
                    ? Mathf.MoveTowards(_overheadPipeBlend, 1f, deltaTime / pipeTransSec)
                    : 1f;
            }
            else
            {
                _overheadPipeBlend = deltaTime > 0f
                    ? Mathf.MoveTowards(_overheadPipeBlend, 0f, deltaTime / pipeTransSec)
                    : 0f;
            }
            float smoothPipeT = _overheadPipeBlend * _overheadPipeBlend * (3f - 2f * _overheadPipeBlend);

            CameraRotation = Quaternion.Euler(PitchDegrees, YawDegrees, 0f);
            Quaternion yawRot = Quaternion.Euler(0f, YawDegrees, 0f);
            Vector3 yawRight = yawRot * Vector3.right;

            float targetHeightOffset = stance == MovementStance.Prone
                ? cfg.OtsProneCameraHeightOffset
                : (stance == MovementStance.Crouching ? cfg.OtsCrouchHeightOffset : 0f);

            if (!_initializedHeightOffset || deltaTime <= 0f)
            {
                _currentHeightOffset = targetHeightOffset;
                _initializedHeightOffset = true;
            }
            else
            {
                float transSec = Mathf.Max(0.05f, _configProvider.Current.LocomotionAndTraversal.ProneStanceTransitionDurationSec);
                float heightLerpSpeed = Mathf.Max(2f, Mathf.Abs(cfg.OtsProneCameraHeightOffset) / transSec);
                _currentHeightOffset = Mathf.MoveTowards(_currentHeightOffset, targetHeightOffset, heightLerpSpeed * deltaTime);
            }

            float minFloorClearance = cfg.OtsProneMinFloorClearance > 0.05f ? cfg.OtsProneMinFloorClearance : 0.28f;
            float standardHeadY = characterPosition.y + Mathf.Max(minFloorClearance, cfg.OtsCameraHeight + _currentHeightOffset);

            // Sub-pipe pivot anchoring: anchor cleanly underneath the pipe underside and below the suspended body
            float pipePivotDrop = cfg.OtsOverheadPipePivotDropOffset > 0.05f ? cfg.OtsOverheadPipePivotDropOffset : 0.82f;
            float subPipePivotY = _lastPipeUndersideY - pipePivotDrop;
            float blendedAnchorY = smoothPipeT > 0.0001f
                ? Mathf.Lerp(standardHeadY, subPipePivotY, smoothPipeT)
                : standardHeadY;

            Vector3 headAnchor = new Vector3(characterPosition.x, blendedAnchorY, characterPosition.z)
                + (leanWorldOffset * cfg.OtsLeanCameraOffsetMultiplier);

            // Subtle horizontal offset keeps suspended character rig clear of center-screen reticle
            float pipeSideOffset = cfg.OtsOverheadPipeSideOffset > 0.01f ? cfg.OtsOverheadPipeSideOffset : 0.55f;
            float activeOffsetX = Mathf.Lerp(cfg.OtsCameraOffsetX, pipeSideOffset, smoothPipeT);
            Vector3 shoulderOffset = yawRight * activeOffsetX;
            Vector3 pivot = headAnchor + shoulderOffset;
            if (_collisionBackend != null && shoulderOffset.sqrMagnitude > 0.0001f)
            {
                float offsetDist = shoulderOffset.magnitude;
                if (_collisionBackend.SphereCastCamera(
                    headAnchor,
                    cfg.OtsCameraCollisionRadius,
                    shoulderOffset / offsetDist,
                    offsetDist,
                    out float hitDist))
                {
                    float safeOffset = Mathf.Max(0f, hitDist - cfg.OtsCameraCollisionPadding);
                    pivot = headAnchor + (shoulderOffset / offsetDist) * safeOffset;
                }
            }

            ShoulderPivotPosition = pivot;

            Vector3 backDir = -(CameraRotation * Vector3.forward);
            float pipeArmDist = cfg.OtsOverheadPipeCameraDistance > 0.5f ? cfg.OtsOverheadPipeCameraDistance : 2.35f;
            float desiredMaxDistance = Mathf.Lerp(cfg.OtsCameraDistance, pipeArmDist, smoothPipeT);
            float targetDistance = desiredMaxDistance;
            IsPulledInByWall = false;

            if (_collisionBackend != null)
            {
                if (_collisionBackend.SphereCastCamera(
                    pivot,
                    cfg.OtsCameraCollisionRadius,
                    backDir,
                    desiredMaxDistance,
                    out float hitDist))
                {
                    targetDistance = Mathf.Clamp(
                        hitDist - cfg.OtsCameraCollisionPadding,
                        cfg.OtsCameraMinDistance,
                        desiredMaxDistance);
                    IsPulledInByWall = targetDistance < (desiredMaxDistance - 0.02f);
                }
            }

            // Pull in immediately when hitting a wall; ease back smoothly when space opens up
            float lerpSpeed = targetDistance < _currentArmDistance
                ? cfg.OtsCameraPullInSpeed
                : cfg.OtsCameraReturnSpeed;

            if (deltaTime > 0f && lerpSpeed > 0f)
            {
                _currentArmDistance = Mathf.MoveTowards(_currentArmDistance, targetDistance, lerpSpeed * deltaTime);
            }
            else
            {
                _currentArmDistance = targetDistance;
            }

            Vector3 desiredCamPos = pivot + backDir * _currentArmDistance;

            // Hard upper-elevation clamp while on overhead horizontal pipe:
            // camera MUST stay strictly <= pipeUndersideY - otsOverheadPipeMaxCeilingMargin at ALL pitch angles!
            IsClampedBelowOverheadPipe = false;
            if (overheadPipeContext.IsOnOverheadPipe)
            {
                float maxCeilingMargin = cfg.OtsOverheadPipeMaxCeilingMargin > 0.05f ? cfg.OtsOverheadPipeMaxCeilingMargin : 0.32f;
                float maxAllowedY = overheadPipeContext.PipeUndersideY - maxCeilingMargin;
                if (desiredCamPos.y > maxAllowedY)
                {
                    desiredCamPos.y = maxAllowedY;
                    IsClampedBelowOverheadPipe = true;
                }
            }

            // Floor-safety clamp: prevent clipping below actual floor geometry (do NOT push camera up to elevated pipe characterPosition.y!)
            float floorMinY = overheadPipeContext.IsOnOverheadPipe ? float.MinValue : (characterPosition.y + minFloorClearance);
            if (_collisionBackend != null)
            {
                Vector3 floorProbeStart = new Vector3(desiredCamPos.x, Mathf.Max(pivot.y, desiredCamPos.y) + 0.35f, desiredCamPos.z);
                float probeDist = overheadPipeContext.IsOnOverheadPipe ? 6.0f : 2.0f;
                if (_collisionBackend.RaycastAim(floorProbeStart, Vector3.down, probeDist, out Vector3 floorHitPt, out Vector3 floorHitN)
                    && floorHitN.y >= 0.65f)
                {
                    floorMinY = Mathf.Max(floorMinY, floorHitPt.y + minFloorClearance);
                }
            }

            IsClampedAboveFloor = false;
            if (floorMinY > float.MinValue * 0.5f && desiredCamPos.y < floorMinY)
            {
                desiredCamPos.y = floorMinY;
                IsClampedAboveFloor = true;
            }

            CameraPosition = desiredCamPos;
        }

        /// <summary>
        /// Traces directly through the exact center-screen reticle world ray with parallax correction
        /// from the character's eye/muzzle position.
        /// </summary>
        public CenterAimRayResult EvaluateCenterScreenAimRay(Vector3 characterEyeOrMuzzlePosition)
        {
            OtsCameraAndReticleConfig cfg = _configProvider.Current.OtsCameraAndReticle;
            Vector3 camDir = CameraRotation * Vector3.forward;
            float maxDist = Mathf.Max(10f, cfg.MaxAimRayDistanceMeters);

            Vector3 worldAimPoint = CameraPosition + camDir * maxDist;
            bool hitGeo = false;

            if (_collisionBackend != null)
            {
                hitGeo = _collisionBackend.RaycastAim(CameraPosition, camDir, maxDist, out Vector3 hitPt, out _);
                if (hitGeo)
                {
                    worldAimPoint = hitPt;
                }
            }

            Vector3 toAim = worldAimPoint - characterEyeOrMuzzlePosition;
            Vector3 parallaxDir = toAim.sqrMagnitude > 0.0001f ? toAim.normalized : camDir;

            return new CenterAimRayResult(CameraPosition, camDir, worldAimPoint, parallaxDir, hitGeo);
        }

        private static float WrapAngle360(float angle)
        {
            angle %= 360f;
            if (angle < 0f) angle += 360f;
            return angle;
        }
    }
}
