using System;
using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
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
    /// Excludes Ignore Raycast layer (layer 2) so the player's own collider never occludes the camera or reticle.
    /// </summary>
    public sealed class UnityPhysicsOtsCameraCollisionBackend : IOtsCameraCollisionBackend
    {
        private readonly int _layerMask;
        private readonly RaycastHit[] _hitScratch = new RaycastHit[8];

        public UnityPhysicsOtsCameraCollisionBackend(int worldGeometryMask = Physics.DefaultRaycastLayers)
        {
            _layerMask = worldGeometryMask & ~(1 << 2);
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
            for (int i = 0; i < hits; i++)
            {
                if (_hitScratch[i].distance < closest)
                {
                    closest = _hitScratch[i].distance;
                }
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

            RaycastHit closest = _hitScratch[0];
            for (int i = 1; i < hits; i++)
            {
                if (_hitScratch[i].distance < closest.distance)
                {
                    closest = _hitScratch[i];
                }
            }

            hitPoint = closest.point;
            hitNormal = closest.normal;
            return true;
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
        private bool _initializedDistance;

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
        public bool IsPulledInByWall { get; private set; }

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
            OtsCameraAndReticleConfig cfg = _configProvider.Current.OtsCameraAndReticle;
            if (!_initializedDistance)
            {
                _currentArmDistance = cfg.OtsCameraDistance;
                _initializedDistance = true;
            }

            CameraRotation = Quaternion.Euler(PitchDegrees, YawDegrees, 0f);
            Quaternion yawRot = Quaternion.Euler(0f, YawDegrees, 0f);
            Vector3 yawRight = yawRot * Vector3.right;

            float height = cfg.OtsCameraHeight + (stance == MovementStance.Standing ? 0f : cfg.OtsCrouchHeightOffset);
            Vector3 headAnchor = characterPosition + Vector3.up * height + (leanWorldOffset * cfg.OtsLeanCameraOffsetMultiplier);

            // Offset cleanly to right shoulder, checking shoulder sweep so right-shoulder offset doesn't clip a right wall
            Vector3 shoulderOffset = yawRight * cfg.OtsCameraOffsetX;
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
            float targetDistance = cfg.OtsCameraDistance;
            IsPulledInByWall = false;

            if (_collisionBackend != null)
            {
                if (_collisionBackend.SphereCastCamera(
                    pivot,
                    cfg.OtsCameraCollisionRadius,
                    backDir,
                    cfg.OtsCameraDistance,
                    out float hitDist))
                {
                    targetDistance = Mathf.Clamp(
                        hitDist - cfg.OtsCameraCollisionPadding,
                        cfg.OtsCameraMinDistance,
                        cfg.OtsCameraDistance);
                    IsPulledInByWall = targetDistance < (cfg.OtsCameraDistance - 0.02f);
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

            CameraPosition = pivot + backDir * _currentArmDistance;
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
