using System;
using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Zero-allocation Unity Physics shape-cast &amp; swept capsule collision backend.
    /// Performs deterministic multi-step collide-and-slide resolution and overlap depenetration
    /// so high-speed movement, diagonal strafing, air-steering, cover peeking, and traversal never clip walls.
    /// </summary>
    public sealed class UnityPhysicsTraversalProbeBackend : ILedgeObstacleProbeBackend, IOverheadClearanceProbeBackend, ICoverHeightProbeBackend
    {
        private readonly int _geometryLayerMask;
        private readonly RaycastHit[] _hitScratch = new RaycastHit[8];
        private readonly Collider[] _overlapScratch = new Collider[12];
        private readonly CapsuleCollider _depenetrationCollider;
        private static readonly float[] WallProbeHeights = new float[] { 0.45f, 1.05f, 1.65f, 2.25f };

        public UnityPhysicsTraversalProbeBackend(
            int geometryLayerMask = Physics.DefaultRaycastLayers,
            CapsuleCollider depenetrationCollider = null)
        {
            // Exclude Ignore Raycast layer (layer 2) so character self-colliders never block own sweeps
            _geometryLayerMask = geometryLayerMask & ~(1 << 2);
            _depenetrationCollider = depenetrationCollider;
        }

        public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance)
        {
            if (maxDistance <= 0.001f || direction.sqrMagnitude <= 0.0001f)
            {
                return true;
            }

            int hits = Physics.CapsuleCastNonAlloc(
                capsuleBottom,
                capsuleTop,
                radius,
                direction.normalized,
                _hitScratch,
                maxDistance,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            return hits == 0;
        }

        private const float MinWalkableGroundNormalY = 0.65f;
        private const float FootSupportSphereRadius = 0.24f;

        public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
        {
            // Stage 1: Center raycast for crisp planar ground snapping (skips self collider & triggers)
            int hits = Physics.RaycastNonAlloc(
                origin,
                Vector3.down,
                _hitScratch,
                maxDistance,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            if (TrySelectClosestWalkableHit(hits, origin.y, out RaycastHit centerHit))
            {
                groundPoint = centerHit.point;
                groundNormal = centerHit.normal;
                surfaceType = SurfaceAcousticType.Default;
                return true;
            }

            // Stage 2: Downward foot-support SphereCast (radius slightly smaller than capsuleRadius)
            // Prevents center-ray blindness when standing near block lips while still rejecting steep unwalkable edges
            Vector3 sphereOrigin = origin + Vector3.up * FootSupportSphereRadius;
            int sphereHits = Physics.SphereCastNonAlloc(
                sphereOrigin,
                FootSupportSphereRadius,
                Vector3.down,
                _hitScratch,
                maxDistance,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            if (TrySelectClosestWalkableHit(sphereHits, origin.y, out RaycastHit supportHit))
            {
                groundPoint = new Vector3(origin.x, Mathf.Min(supportHit.point.y, origin.y), origin.z);
                groundNormal = supportHit.normal;
                surfaceType = SurfaceAcousticType.Default;
                return true;
            }

            groundPoint = origin;
            groundNormal = Vector3.up;
            surfaceType = SurfaceAcousticType.Default;
            return false;
        }

        private bool TrySelectClosestWalkableHit(int hitCount, float maxAllowedY, out RaycastHit bestHit)
        {
            bestHit = default;
            float bestDist = float.MaxValue;
            bool found = false;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit candidate = _hitScratch[i];
                Collider col = candidate.collider;
                if (col != null && (col == _depenetrationCollider || col.isTrigger))
                {
                    continue;
                }

                if (candidate.normal.y < MinWalkableGroundNormalY)
                {
                    continue;
                }

                if (candidate.point.y > maxAllowedY + 0.05f)
                {
                    continue;
                }

                if (candidate.distance < bestDist)
                {
                    bestDist = candidate.distance;
                    bestHit = candidate;
                    found = true;
                }
            }

            return found;
        }

        public bool ValidateGeometrySurface(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
        {
            if (direction.sqrMagnitude <= 0.0001f || maxDistance <= 0.001f)
            {
                hitPoint = origin;
                hitNormal = Vector3.up;
                return false;
            }

            int hits = Physics.RaycastNonAlloc(
                origin,
                direction.normalized,
                _hitScratch,
                maxDistance,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            if (hits > 0)
            {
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

            hitPoint = origin;
            hitNormal = Vector3.up;
            return false;
        }

        /// <summary>
        /// Zero-allocation Two-Stage High-Wall Mantle detection:
        /// Stage 1: Multi-height forward probes detect climbable vertical wall/container/roof face.
        /// Stage 2: Downward lip raycast finds walkable top surface + capsule overlap verifies landing headroom.
        /// </summary>
        public bool TryDetectHighWallMantle(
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
            out HighWallMantleCandidate candidate)
        {
            candidate = default;
            Vector3 flatForward = new Vector3(forwardDirection.x, 0f, forwardDirection.z);
            if (flatForward.sqrMagnitude <= 0.0001f || maxClimbHeight <= minClimbHeight)
            {
                return false;
            }
            flatForward.Normalize();

            float radius = Mathf.Max(0.15f, capsuleRadius);
            float probeDist = Mathf.Max(radius + 0.25f, forwardProbeDistance);

            // Stage 1: Multi-height forward wall face probe
            bool foundWall = false;
            RaycastHit wallHit = default;
            float bestWallDist = float.MaxValue;

            for (int h = 0; h < WallProbeHeights.Length; h++)
            {
                float probeY = WallProbeHeights[h];
                if (probeY > maxClimbHeight)
                {
                    break;
                }

                Vector3 rayOrigin = actorPosition + Vector3.up * probeY;
                int hits = Physics.RaycastNonAlloc(
                    rayOrigin,
                    flatForward,
                    _hitScratch,
                    probeDist,
                    _geometryLayerMask,
                    QueryTriggerInteraction.Ignore);

                for (int i = 0; i < hits; i++)
                {
                    RaycastHit hit = _hitScratch[i];
                    if (Mathf.Abs(hit.normal.y) > 0.35f)
                    {
                        continue; // Ignore floors/ceilings; require vertical wall/container face
                    }

                    if (hit.distance < bestWallDist)
                    {
                        bestWallDist = hit.distance;
                        wallHit = hit;
                        foundWall = true;
                    }
                }
            }

            if (!foundWall)
            {
                return false;
            }

            Vector3 flatWallNormal = new Vector3(wallHit.normal.x, 0f, wallHit.normal.z);
            if (flatWallNormal.sqrMagnitude <= 0.0001f)
            {
                flatWallNormal = -flatForward;
            }
            else
            {
                flatWallNormal.Normalize();
            }

            // Stage 2: Downward ledge-lip probe to locate exact top walkable surface elevation
            float inset = Mathf.Max(radius + 0.12f, landingForwardInset);
            Vector3 topProbeXZ = wallHit.point - flatWallNormal * inset;
            float topStartY = actorPosition.y + maxClimbHeight + 0.35f;
            float downCastDistance = (maxClimbHeight - minClimbHeight) + 0.5f;
            Vector3 downOrigin = new Vector3(topProbeXZ.x, topStartY, topProbeXZ.z);

            int topHits = Physics.RaycastNonAlloc(
                downOrigin,
                Vector3.down,
                _hitScratch,
                downCastDistance,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            if (topHits == 0)
            {
                return false;
            }

            bool foundWalkableTop = false;
            RaycastHit topHit = default;
            float closestDown = float.MaxValue;

            for (int i = 0; i < topHits; i++)
            {
                RaycastHit hit = _hitScratch[i];
                if (hit.normal.y < 0.7f)
                {
                    continue;
                }

                float climbHeight = hit.point.y - actorPosition.y;
                if (climbHeight < minClimbHeight || climbHeight > maxClimbHeight)
                {
                    continue;
                }

                if (hit.distance < closestDown)
                {
                    closestDown = hit.distance;
                    topHit = hit;
                    foundWalkableTop = true;
                }
            }

            if (!foundWalkableTop)
            {
                return false;
            }

            Vector3 landingPos = new Vector3(topProbeXZ.x, topHit.point.y + skinWidth, topProbeXZ.z);
            Vector3 lipClearancePos = new Vector3(
                wallHit.point.x + flatWallNormal.x * (radius + skinWidth),
                topHit.point.y + skinWidth,
                wallHit.point.z + flatWallNormal.z * (radius + skinWidth));

            // Verify standing or crouching headroom clearance at landing spot (zero geometry intersection!)
            bool standingClear = IsCapsuleSpaceClear(landingPos, radius - skinWidth, standingHeight);
            bool crouchClear = !standingClear && IsCapsuleSpaceClear(landingPos, radius - skinWidth, crouchHeight);
            if (!standingClear && !crouchClear)
            {
                return false;
            }

            // Also verify upward clearance at lip elevation so player does not clip into an overhanging ceiling
            if (!IsCapsuleSpaceClear(lipClearancePos, radius - skinWidth, crouchHeight))
            {
                return false;
            }

            // Derive exact physical wall-face endpoints (P0, P1) from the solid backing wall's BoxCollider/mesh bounds
            bool hasFaceBounds = false;
            Vector3 faceLeft = Vector3.zero;
            Vector3 faceRight = Vector3.zero;
            if (wallHit.collider != null)
            {
                Bounds wb = wallHit.collider.bounds;
                Vector3 rightTangent = Vector3.Cross(Vector3.up, -flatWallNormal);
                if (rightTangent.sqrMagnitude > 0.0001f)
                {
                    rightTangent.Normalize();
                    // Project collider AABB extents onto rightTangent for exact physical wall width
                    float halfWidthAlongTangent =
                        Mathf.Abs(rightTangent.x) * wb.extents.x +
                        Mathf.Abs(rightTangent.z) * wb.extents.z;

                    if (halfWidthAlongTangent > 0.05f)
                    {
                        Vector3 faceCenterAtLip = new Vector3(
                            wallHit.point.x + rightTangent.x * Vector3.Dot(wb.center - wallHit.point, rightTangent),
                            topHit.point.y,
                            wallHit.point.z + rightTangent.z * Vector3.Dot(wb.center - wallHit.point, rightTangent));
                        faceLeft = faceCenterAtLip - rightTangent * halfWidthAlongTangent;
                        faceRight = faceCenterAtLip + rightTangent * halfWidthAlongTangent;
                        hasFaceBounds = true;
                    }
                }
            }

            candidate = new HighWallMantleCandidate(
                wallHit.point,
                flatWallNormal,
                lipClearancePos,
                landingPos,
                topHit.point.y - actorPosition.y,
                requiresCrouchAtLanding: !standingClear,
                hasWallFaceBounds: hasFaceBounds,
                wallFaceLeftEndpoint: faceLeft,
                wallFaceRightEndpoint: faceRight);
            return true;
        }

        private static void ComputeEffectiveCapsuleDimensions(float requestedRadius, float requestedHeight, out float radius, out float height)
        {
            height = Mathf.Max(0.36f, requestedHeight);
            float maxRadiusForHeight = Mathf.Max(0.15f, (height - 0.04f) * 0.5f);
            radius = Mathf.Clamp(requestedRadius, 0.15f, maxRadiusForHeight);
            if (height < radius * 2f + 0.02f)
            {
                height = radius * 2f + 0.02f;
            }
        }

        public bool TrySampleCoverTopY(
            Vector3 coverStandPosition,
            Vector3 coverNormal,
            float maxProbeHeight,
            out float coverTopY)
        {
            coverTopY = coverStandPosition.y;
            Vector3 flatN = new Vector3(coverNormal.x, 0f, coverNormal.z);
            if (flatN.sqrMagnitude <= 0.0001f)
            {
                return false;
            }
            flatN.Normalize();

            // Probe directly into the solid cover block face in front of the operative (-flatN) from above
            float probeTopOffset = Mathf.Max(2.5f, maxProbeHeight);
            Vector3 probeOrigin = new Vector3(
                coverStandPosition.x - flatN.x * 0.50f,
                coverStandPosition.y + probeTopOffset,
                coverStandPosition.z - flatN.z * 0.50f);

            int hits = Physics.RaycastNonAlloc(
                probeOrigin,
                Vector3.down,
                _hitScratch,
                probeTopOffset + 0.2f,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            float bestTopY = float.MinValue;
            bool found = false;
            for (int i = 0; i < hits; i++)
            {
                RaycastHit h = _hitScratch[i];
                Collider c = h.collider;
                if (c != null && (c == _depenetrationCollider || c.isTrigger))
                {
                    continue;
                }

                if (h.normal.y < 0.65f)
                {
                    continue;
                }

                float localH = h.point.y - coverStandPosition.y;
                if (localH >= 0.40f && localH <= probeTopOffset && h.point.y > bestTopY)
                {
                    bestTopY = h.point.y;
                    found = true;
                }
            }

            if (found)
            {
                coverTopY = bestTopY;
            }
            return found;
        }

        public bool CheckOverheadClearance(Vector3 feetPosition, float capsuleRadius, float targetHeight, float skinWidth)
        {
            ComputeEffectiveCapsuleDimensions(capsuleRadius, targetHeight, out float radius, out float height);
            float checkRadius = Mathf.Max(0.12f, radius - Mathf.Clamp(skinWidth, 0.005f, radius * 0.25f));
            if (!IsCapsuleSpaceClear(feetPosition, checkRadius, height))
            {
                return false;
            }

            // Secondary upward sphere-cast guarantees thin ceilings / beams directly overhead are never missed
            float startY = checkRadius + 0.05f;
            float castDistance = Mathf.Max(0f, (height - checkRadius) - startY);
            if (castDistance > 0.02f)
            {
                int hits = Physics.SphereCastNonAlloc(
                    feetPosition + Vector3.up * startY,
                    checkRadius,
                    Vector3.up,
                    _hitScratch,
                    castDistance,
                    _geometryLayerMask,
                    QueryTriggerInteraction.Ignore);

                for (int i = 0; i < hits; i++)
                {
                    Collider c = _hitScratch[i].collider;
                    if (c != null && c != _depenetrationCollider && !c.isTrigger)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private bool IsCapsuleSpaceClear(Vector3 feetPosition, float radius, float height)
        {
            ComputeEffectiveCapsuleDimensions(radius, height, out float r, out float h);
            Vector3 bottom = feetPosition + Vector3.up * (r + 0.04f);
            Vector3 top = feetPosition + Vector3.up * Mathf.Max(r + 0.05f, h - r);

            int count = Physics.OverlapCapsuleNonAlloc(
                bottom,
                top,
                r,
                _overlapScratch,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                Collider c = _overlapScratch[i];
                if (c != null && c != _depenetrationCollider && !c.isTrigger)
                {
                    return false;
                }
            }

            return true;
        }

        public SweptCapsuleMoveResult MoveAndSlideCapsule(
            Vector3 startPosition,
            Vector3 displacement,
            Vector3 currentVelocity,
            float capsuleRadius,
            float capsuleHeight,
            float skinWidth,
            int maxIterations,
            float maxSlopeAngleDegrees)
        {
            ComputeEffectiveCapsuleDimensions(capsuleRadius, capsuleHeight, out float radius, out float height);
            float skin = Mathf.Clamp(skinWidth, 0.005f, radius * 0.25f);
            float castRadius = Mathf.Max(0.05f, radius - skin);
            float minWalkableY = Mathf.Cos(Mathf.Clamp(maxSlopeAngleDegrees, 5f, 85f) * (Mathf.PI / 180f));
            int iterations = Math.Max(1, Math.Min(8, maxIterations));

            Vector3 pos = ResolveCapsuleDepenetration(startPosition, radius, height, skin);
            Vector3 remaining = displacement;
            Vector3 vel = currentVelocity;
            bool hitWall = false;
            bool hitGround = false;
            bool hitCeiling = false;
            Vector3 lastWallNormal = Vector3.zero;
            Vector3 groundNormal = Vector3.up;

            for (int iter = 0; iter < iterations; iter++)
            {
                float dist = remaining.magnitude;
                if (dist <= 0.0001f)
                {
                    break;
                }

                Vector3 dir = remaining / dist;
                // Lift bottom hemisphere by skin above supporting floor/wall-top collider to eliminate floor-plane & seam snagging
                Vector3 bottom = pos + Vector3.up * (radius + skin);
                Vector3 top = pos + Vector3.up * (height - radius);

                int hitCount = Physics.CapsuleCastNonAlloc(
                    bottom,
                    top,
                    castRadius,
                    dir,
                    _hitScratch,
                    dist + skin,
                    _geometryLayerMask,
                    QueryTriggerInteraction.Ignore);

                if (hitCount == 0)
                {
                    pos += remaining;
                    break;
                }

                RaycastHit closest = default;
                float closestDist = float.MaxValue;
                bool foundSolidHit = false;
                for (int i = 0; i < hitCount; i++)
                {
                    Collider hitCol = _hitScratch[i].collider;
                    if (hitCol != null && (hitCol == _depenetrationCollider || hitCol.isTrigger))
                    {
                        continue;
                    }
                    if (_hitScratch[i].distance < closestDist)
                    {
                        closestDist = _hitScratch[i].distance;
                        closest = _hitScratch[i];
                        foundSolidHit = true;
                    }
                }

                if (!foundSolidHit)
                {
                    pos += remaining;
                    break;
                }

                Vector3 n = closest.normal.sqrMagnitude > 0.0001f ? closest.normal.normalized : -dir;

                // Smooth micro-seam / low-step clearance (prevents mid-wall-top or bridge-joint snagging!)
                const float maxStepHeight = 0.32f;
                if (n.y < minWalkableY && n.y > -0.5f && closest.point.y <= pos.y + maxStepHeight)
                {
                    Vector3 flatStepDir = new Vector3(dir.x, 0f, dir.z);
                    if (flatStepDir.sqrMagnitude > 0.001f)
                    {
                        flatStepDir.Normalize();
                        float stepTravel = Mathf.Max(dist, 0.08f);
                        Vector3 liftedBottom = bottom + Vector3.up * maxStepHeight;
                        Vector3 liftedTop = top + Vector3.up * maxStepHeight;
                        int stepHits = Physics.CapsuleCastNonAlloc(
                            liftedBottom,
                            liftedTop,
                            castRadius,
                            flatStepDir,
                            _hitScratch,
                            stepTravel + skin,
                            _geometryLayerMask,
                            QueryTriggerInteraction.Ignore);

                        bool stepClear = true;
                        for (int s = 0; s < stepHits; s++)
                        {
                            Collider sc = _hitScratch[s].collider;
                            if (sc != null && sc != _depenetrationCollider && !sc.isTrigger)
                            {
                                stepClear = false;
                                break;
                            }
                        }

                        if (stepClear)
                        {
                            Vector3 steppedPos = pos + flatStepDir * dist + Vector3.up * maxStepHeight;
                            if (CheckGround(steppedPos + Vector3.up * 0.1f, maxStepHeight + 0.25f, out Vector3 steppedGround, out Vector3 steppedNormal, out _)
                                && steppedNormal.y >= minWalkableY
                                && steppedGround.y <= pos.y + maxStepHeight + 0.02f)
                            {
                                pos = new Vector3(steppedPos.x, steppedGround.y, steppedPos.z);
                                hitGround = true;
                                groundNormal = steppedNormal;
                                break;
                            }
                        }
                    }
                }

                float safeTravel = Mathf.Max(0f, closest.distance - skin);
                pos += dir * safeTravel;
                float leftoverDist = Mathf.Max(0f, dist - safeTravel);
                Vector3 leftover = dir * leftoverDist;

                if (n.y >= minWalkableY)
                {
                    hitGround = true;
                    groundNormal = n;
                    remaining = Vector3.ProjectOnPlane(leftover, n);
                    float vn = Vector3.Dot(vel, n);
                    if (vn < 0f) vel -= n * vn;
                }
                else if (n.y <= -0.5f)
                {
                    hitCeiling = true;
                    remaining = Vector3.ProjectOnPlane(leftover, n);
                    if (vel.y > 0f) vel.y = 0f;
                }
                else
                {
                    // Steep wall or sharp block corner edge
                    hitWall = true;
                    Vector3 flatWallNormal = new Vector3(n.x, 0f, n.z);
                    if (flatWallNormal.sqrMagnitude > 0.0001f)
                    {
                        flatWallNormal.Normalize();
                    }
                    else
                    {
                        flatWallNormal = n;
                    }

                    lastWallNormal = flatWallNormal;

                    // When falling onto an unwalkable steep corner/edge bevel (0.05 < n.y < minWalkableY),
                    // slide along the true 3D edge normal and impart outward slide-off velocity so the capsule
                    // never wedges motionless on a 90-degree block corner in Airborne/Falling!
                    if (vel.y < -0.05f && n.y > 0.05f)
                    {
                        remaining = Vector3.ProjectOnPlane(leftover, n);
                        vel = Vector3.ProjectOnPlane(vel, n) + flatWallNormal * 2.4f;
                        pos += flatWallNormal * 0.02f;
                    }
                    else
                    {
                        remaining = Vector3.ProjectOnPlane(leftover, flatWallNormal);
                        float vn = Vector3.Dot(vel, flatWallNormal);
                        if (vn < 0f)
                        {
                            vel -= flatWallNormal * vn;
                        }
                    }
                }
            }

            // Final depenetration pass guarantees zero corner or crease clipping
            pos = ResolveCapsuleDepenetration(pos, radius, height, skin);

            return new SweptCapsuleMoveResult(
                pos,
                vel,
                hitWall,
                hitGround,
                hitCeiling,
                lastWallNormal,
                groundNormal,
                SurfaceAcousticType.Default);
        }

        public Vector3 ResolveCapsuleDepenetration(
            Vector3 candidatePosition,
            float capsuleRadius,
            float capsuleHeight,
            float skinWidth)
        {
            ComputeEffectiveCapsuleDimensions(capsuleRadius, capsuleHeight, out float radius, out float height);
            float skin = Mathf.Clamp(skinWidth, 0.005f, radius * 0.25f);
            float overlapRadius = Mathf.Max(0.12f, radius - skin * 0.5f);
            Vector3 pos = candidatePosition;

            for (int pass = 0; pass < 3; pass++)
            {
                // Keep bottom sphere slightly above supporting floor/wall-top collider so standing flush never causes sideways ejection!
                Vector3 bottom = pos + Vector3.up * (radius + skin * 1.5f);
                Vector3 top = pos + Vector3.up * Mathf.Max(radius + skin * 1.6f, height - radius);

                int overlapCount = Physics.OverlapCapsuleNonAlloc(
                    bottom,
                    top,
                    overlapRadius,
                    _overlapScratch,
                    _geometryLayerMask,
                    QueryTriggerInteraction.Ignore);

                if (overlapCount == 0)
                {
                    break;
                }

                bool movedAny = false;
                if (_depenetrationCollider != null)
                {
                    _depenetrationCollider.radius = overlapRadius;
                    _depenetrationCollider.height = Mathf.Max(overlapRadius * 2f + 0.05f, height - skin * 1.5f);
                    _depenetrationCollider.center = new Vector3(0f, (height + skin * 1.5f) * 0.5f, 0f);
                }

                for (int i = 0; i < overlapCount; i++)
                {
                    Collider other = _overlapScratch[i];
                    if (other == null || other == _depenetrationCollider || other.isTrigger)
                    {
                        continue;
                    }

                    if (_depenetrationCollider != null)
                    {
                        if (Physics.ComputePenetration(
                            _depenetrationCollider,
                            pos,
                            Quaternion.identity,
                            other,
                            other.transform.position,
                            other.transform.rotation,
                            out Vector3 pushDir,
                            out float pushDist))
                        {
                            // Preserve vertical stability when resolving floor/deck contact; never eject sideways off a wall top
                            if (pushDir.y > 0.7f)
                            {
                                pos.y += pushDir.y * (pushDist + 0.002f);
                            }
                            else
                            {
                                pos += pushDir * (pushDist + 0.002f);
                            }
                            movedAny = true;
                        }
                    }
                    else
                    {
                        Vector3 capsuleCenter = pos + Vector3.up * (height * 0.5f);
                        Vector3 closest = other.ClosestPoint(capsuleCenter);
                        Vector3 delta = capsuleCenter - closest;
                        delta.y = 0f;
                        float d = delta.magnitude;
                        if (d < radius && d > 0.0001f)
                        {
                            pos += (delta / d) * (radius - d + skinWidth);
                            movedAny = true;
                        }
                    }
                }

                if (!movedAny)
                {
                    break;
                }
            }

            return pos;
        }

        /// <summary>
        /// Zero-allocation lateral shimmy sweep checking ONLY for perpendicular blocking walls
        /// opposing <paramref name="shimmyDirection"/> while strictly ignoring the active backing wall
        /// (preventing micro-seam / backing-wall snagging during ledge shimmying).
        /// </summary>
        public bool IsLateralShimmyBlocked(
            Vector3 actorFeetPosition,
            Vector3 shimmyDirection,
            Vector3 backingWallNormal,
            float capsuleRadius,
            float capsuleHeight,
            float checkDistance,
            out float safeAdvanceDistance)
        {
            safeAdvanceDistance = checkDistance;
            if (checkDistance <= 0.001f || shimmyDirection.sqrMagnitude <= 0.0001f)
            {
                return false;
            }

            Vector3 dir = new Vector3(shimmyDirection.x, 0f, shimmyDirection.z);
            if (dir.sqrMagnitude <= 0.0001f)
            {
                return false;
            }
            dir.Normalize();

            Vector3 backingN = new Vector3(backingWallNormal.x, 0f, backingWallNormal.z);
            if (backingN.sqrMagnitude > 0.0001f)
            {
                backingN.Normalize();
            }

            float checkRadius = Mathf.Max(0.12f, capsuleRadius * 0.65f);
            float bottomY = checkRadius + 0.25f;
            float topY = Mathf.Max(bottomY + 0.15f, capsuleHeight - checkRadius - 0.20f);
            // Offset probe slightly outward along backing wall normal N so backing-wall micro-seams & bevels NEVER snag
            Vector3 standoffOrigin = actorFeetPosition + backingN * 0.12f;
            Vector3 bottom = standoffOrigin + Vector3.up * bottomY;
            Vector3 top = standoffOrigin + Vector3.up * topY;

            int hits = Physics.CapsuleCastNonAlloc(
                bottom,
                top,
                checkRadius,
                dir,
                _hitScratch,
                checkDistance + 0.06f,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            bool blocked = false;
            float closestDist = checkDistance;
            for (int i = 0; i < hits; i++)
            {
                RaycastHit hit = _hitScratch[i];
                if (hit.collider == null || hit.collider == _depenetrationCollider || hit.collider.isTrigger)
                {
                    continue;
                }

                Vector3 flatHitN = new Vector3(hit.normal.x, 0f, hit.normal.z);
                if (flatHitN.sqrMagnitude <= 0.0001f)
                {
                    continue;
                }
                flatHitN.Normalize();

                // Ignore the wall the ledge is mounted on and any angled seams/bevels along it
                if (backingN.sqrMagnitude > 0.0001f && Vector3.Dot(flatHitN, backingN) > 0.35f)
                {
                    continue;
                }

                // Block ONLY on true perpendicular walls opposing shimmy tangent T
                if (Vector3.Dot(flatHitN, dir) < -0.75f && hit.distance < closestDist)
                {
                    closestDist = hit.distance;
                    blocked = true;
                }
            }

            if (blocked)
            {
                safeAdvanceDistance = Mathf.Max(0f, closestDist - 0.05f);
            }
            return blocked;
        }

        /// <summary>
        /// Swept two-segment capsule clearance check along a corner wrap arc (from -> cornerPivot -> to)
        /// plus destination space check to guarantee corner transitions never clip through blocking walls.
        /// </summary>
        public bool IsCornerWrapArcClear(
            Vector3 fromFeetPosition,
            Vector3 cornerPivotFeetPosition,
            Vector3 toFeetPosition,
            float capsuleRadius,
            float capsuleHeight)
        {
            float checkRadius = Mathf.Max(0.14f, capsuleRadius * 0.76f);
            float bottomY = checkRadius + 0.24f;
            float topY = Mathf.Max(bottomY + 0.15f, capsuleHeight - checkRadius - 0.20f);

            if (!IsSegmentCapsuleClear(fromFeetPosition, cornerPivotFeetPosition, checkRadius, bottomY, topY))
            {
                return false;
            }

            if (!IsSegmentCapsuleClear(cornerPivotFeetPosition, toFeetPosition, checkRadius, bottomY, topY))
            {
                return false;
            }

            return IsCapsuleSpaceClear(toFeetPosition + Vector3.up * 0.12f, checkRadius, capsuleHeight - 0.24f);
        }

        private bool IsSegmentCapsuleClear(Vector3 a, Vector3 b, float checkRadius, float bottomY, float topY)
        {
            Vector3 delta = b - a;
            float dist = delta.magnitude;
            if (dist <= 0.01f)
            {
                return true;
            }

            int hits = Physics.CapsuleCastNonAlloc(
                a + Vector3.up * bottomY,
                a + Vector3.up * topY,
                checkRadius,
                delta / dist,
                _hitScratch,
                dist,
                _geometryLayerMask,
                QueryTriggerInteraction.Ignore);

            for (int i = 0; i < hits; i++)
            {
                Collider c = _hitScratch[i].collider;
                if (c != null && c != _depenetrationCollider && !c.isTrigger)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// Spatial-partitioned registry of climbable geometry volumes/anchors (high walls, vertical facade pipes,
    /// horizontal ceiling pipes, architectural ledges, and 2P co-op boost ledges).
    /// Enables fast O(1) spatial pre-filtering so physics shape-casts never spam per frame in open terrain.
    /// </summary>
    public sealed class TraversalEnvironmentRegistry
    {
        private readonly SpatialHashGrid<TraversalAnchorSpatialRecord> _anchorGrid;
        private readonly List<TraversalAnchorSpatialRecord> _allAnchors = new List<TraversalAnchorSpatialRecord>(64);
        private readonly List<TraversalAnchorSpatialRecord> _queryScratch = new List<TraversalAnchorSpatialRecord>(24);
        private readonly LedgeGraphBuilder _ledgeGraph = new LedgeGraphBuilder();
        private float _maxRegisteredAnchorHalfLength;

        public int AnchorCount => _anchorGrid.Count;
        public IReadOnlyList<TraversalAnchorSpatialRecord> AllAnchors => _allAnchors;
        public LedgeGraphBuilder LedgeGraph => _ledgeGraph;

        public TraversalEnvironmentRegistry(float spatialCellSize = 6f)
        {
            _anchorGrid = new SpatialHashGrid<TraversalAnchorSpatialRecord>(spatialCellSize);
        }

        public bool RegisterAnchor(in TraversalAnchorDescriptor descriptor)
        {
            if (!descriptor.AnchorEntityId.IsValid)
            {
                return false;
            }

            var record = new TraversalAnchorSpatialRecord { Descriptor = descriptor };
            if (!_anchorGrid.Insert(record))
            {
                return false;
            }

            _allAnchors.Add(record);
            float halfLen = Vector3.Distance(descriptor.SegmentStart, descriptor.SegmentEnd) * 0.5f;
            if (halfLen > _maxRegisteredAnchorHalfLength)
            {
                _maxRegisteredAnchorHalfLength = halfLen;
            }
            if (descriptor.SupportedMode == TraversalMode.LedgeHang || descriptor.SupportedMode == TraversalMode.LedgeShimmy)
            {
                _ledgeGraph.MarkDirty();
            }
            return true;
        }

        public void RebuildLedgeGraph(
            float cornerConnectionRadius,
            float verticalTolerance,
            float wallStandoffOffset,
            float verticalHangOffset,
            float handSpanHalfWidth,
            float capsuleRadius,
            float capsuleHeight,
            ITraversalProbeBackend probeBackend = null)
        {
            _ledgeGraph.BuildGraph(
                _allAnchors,
                cornerConnectionRadius,
                verticalTolerance,
                wallStandoffOffset,
                verticalHangOffset,
                handSpanHalfWidth,
                capsuleRadius,
                capsuleHeight,
                probeBackend);
        }

        public void EnsureLedgeGraphBuilt(
            float cornerConnectionRadius,
            float verticalTolerance,
            float wallStandoffOffset,
            float verticalHangOffset,
            float handSpanHalfWidth,
            float capsuleRadius,
            float capsuleHeight,
            ITraversalProbeBackend probeBackend = null)
        {
            if (_ledgeGraph.IsDirty)
            {
                RebuildLedgeGraph(
                    cornerConnectionRadius,
                    verticalTolerance,
                    wallStandoffOffset,
                    verticalHangOffset,
                    handSpanHalfWidth,
                    capsuleRadius,
                    capsuleHeight,
                    probeBackend);
            }
        }

        public bool UnregisterAnchor(SimEntityId anchorEntityId)
        {
            if (!_anchorGrid.Remove(anchorEntityId))
            {
                return false;
            }

            for (int i = _allAnchors.Count - 1; i >= 0; i--)
            {
                if (_allAnchors[i].SpatialId == anchorEntityId)
                {
                    int last = _allAnchors.Count - 1;
                    _allAnchors[i] = _allAnchors[last];
                    _allAnchors.RemoveAt(last);
                    _ledgeGraph.MarkDirty();
                    break;
                }
            }

            return true;
        }

        public bool HasNearbyClimbableVolume(Vector3 actorPosition, float probeRadius)
        {
            return _anchorGrid.QueryRadius(actorPosition, probeRadius + _maxRegisteredAnchorHalfLength, _queryScratch) > 0;
        }

        /// <summary>
        /// Spatially filters vertical and overhead horizontal pipes using dedicated reach thresholds
        /// (<c>verticalPipeGrabRadius</c> and <c>overheadPipeGrabReach</c>).
        /// </summary>
        public bool TryFindBestPipeAnchor(
            Vector3 actorPosition,
            float verticalGrabRadius,
            float overheadGrabReach,
            out TraversalAnchorDescriptor bestPipe)
        {
            bestPipe = default;
            float queryRadius = Mathf.Max(verticalGrabRadius, overheadGrabReach) + _maxRegisteredAnchorHalfLength + 2.0f;
            int found = _anchorGrid.QueryRadius(actorPosition, queryRadius, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            float bestDistSqr = float.MaxValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode == TraversalMode.PipeClimb)
                {
                    Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, actorPosition + Vector3.up * 1.0f);
                    Vector3 delta = closestPt - (actorPosition + Vector3.up * 1.0f);
                    float horizDistSqr = delta.x * delta.x + delta.z * delta.z;
                    if (horizDistSqr <= verticalGrabRadius * verticalGrabRadius && Mathf.Abs(delta.y) <= 1.35f)
                    {
                        if (!hasBest || horizDistSqr < bestDistSqr)
                        {
                            hasBest = true;
                            bestDistSqr = horizDistSqr;
                            bestPipe = candidate;
                        }
                    }
                }
                else if (candidate.SupportedMode == TraversalMode.HorizontalPipeHang)
                {
                    Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, actorPosition);
                    Vector3 delta = closestPt - actorPosition;
                    float horizDistSqr = delta.x * delta.x + delta.z * delta.z;
                    // Pipe must be overhead above character's torso and within overhead hand reach
                    bool withinVerticalReach = delta.y >= 1.15f && delta.y <= overheadGrabReach;
                    if (withinVerticalReach && horizDistSqr <= verticalGrabRadius * verticalGrabRadius)
                    {
                        float scoreDist = horizDistSqr + Mathf.Abs(delta.y - 1.75f);
                        if (!hasBest || scoreDist < bestDistSqr)
                        {
                            hasBest = true;
                            bestDistSqr = scoreDist;
                            bestPipe = candidate;
                        }
                    }
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Spatially filters climbable anchors and selects the best reachable candidate matching facing &amp; mode rules.
        /// </summary>
        public bool TryFindBestAnchor(
            Vector3 actorPosition,
            Vector3 actorForward,
            float probeRadius,
            float maxGrabReach,
            bool allowCoopOnlyAnchors,
            out TraversalAnchorDescriptor bestAnchor)
        {
            bestAnchor = default;
            int found = _anchorGrid.QueryRadius(actorPosition, probeRadius + _maxRegisteredAnchorHalfLength, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            bool hasBest = false;
            float maxReachSqr = maxGrabReach * maxGrabReach;
            Vector3 reachReference = actorPosition + Vector3.up * 1.0f;
            Vector3 flatForward = new Vector3(actorForward.x, 0f, actorForward.z);
            if (flatForward.sqrMagnitude > 0.0001f)
            {
                flatForward.Normalize();
            }

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.RequiresCoopBoost && !allowCoopOnlyAnchors)
                {
                    continue;
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, reachReference);
                // Measure grab reach from upper-body/hand reference so standing in front of a 1.8m-2.2m ledge grabs reliably
                float distSqr = (closestPt - reachReference).sqrMagnitude;
                float heightAboveFeet = closestPt.y - actorPosition.y;
                if (distSqr > maxReachSqr || heightAboveFeet > maxGrabReach + 0.95f)
                {
                    continue;
                }

                Vector3 toAnchor = closestPt - actorPosition;
                Vector3 flatToAnchor = new Vector3(toAnchor.x, 0f, toAnchor.z);
                float facingAlignment = flatToAnchor.sqrMagnitude > 0.001f && flatForward.sqrMagnitude > 0.001f
                    ? Vector3.Dot(flatForward, flatToAnchor.normalized)
                    : 1f;

                // Horizontal ceiling pipes above the actor should be grab-eligible regardless of yaw.
                if (candidate.SupportedMode != TraversalMode.HorizontalPipeHang && facingAlignment < -0.25f)
                {
                    continue;
                }

                float score = facingAlignment * 2f - Mathf.Sqrt(distSqr);
                if (!hasBest || score > bestScore)
                {
                    hasBest = true;
                    bestScore = score;
                    bestAnchor = candidate;
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Priority A (Backward Ledge Jump): Probes behind the character (away from wall along <paramref name="awayFromWallNormal"/>)
        /// for a catchable opposite ledge or pipe within <paramref name="maxBackwardRange"/>.
        /// Invoked strictly on the <c>OnSpaceDown</c> frame while in <c>LedgeHang</c>.
        /// </summary>
        public bool TryFindBackwardLedgeOrPipeTarget(
            SimEntityId currentAnchorId,
            Vector3 currentLedgePosition,
            Vector3 awayFromWallNormal,
            float maxBackwardRange,
            float catchRadius,
            out TraversalAnchorDescriptor targetAnchor)
        {
            targetAnchor = default;
            Vector3 backDir = new Vector3(awayFromWallNormal.x, 0f, awayFromWallNormal.z);
            if (backDir.sqrMagnitude <= 0.0001f || maxBackwardRange <= 0.2f)
            {
                return false;
            }
            backDir.Normalize();

            int found = _anchorGrid.QueryRadius(currentLedgePosition, maxBackwardRange + catchRadius + _maxRegisteredAnchorHalfLength, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.AnchorEntityId == currentAnchorId || candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang
                    && candidate.SupportedMode != TraversalMode.LedgeShimmy
                    && candidate.SupportedMode != TraversalMode.PipeClimb
                    && candidate.SupportedMode != TraversalMode.HorizontalPipeHang)
                {
                    continue;
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, currentLedgePosition);
                Vector3 delta = closestPt - currentLedgePosition;
                float forwardAlongBack = Vector3.Dot(new Vector3(delta.x, 0f, delta.z), backDir);
                if (forwardAlongBack < 0.55f || forwardAlongBack > maxBackwardRange)
                {
                    continue;
                }

                Vector3 lateralDelta = new Vector3(delta.x, 0f, delta.z) - backDir * forwardAlongBack;
                if (lateralDelta.magnitude > catchRadius || Mathf.Abs(delta.y) > catchRadius * 1.25f)
                {
                    continue;
                }

                float score = 4f - forwardAlongBack - lateralDelta.magnitude;
                if (!hasBest || score > bestScore)
                {
                    hasBest = true;
                    bestScore = score;
                    targetAnchor = candidate;
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Finds an adjacent angled corner ledge (~90° outer/convex or inner/concave wall corner)
        /// within <paramref name="cornerWrapReach"/> of the current ledge position in <paramref name="shimmyDirection"/>.
        /// Zero per-frame heap allocations.
        /// </summary>
        public bool TryFindCornerLedgeTarget(
            SimEntityId currentAnchorId,
            Vector3 currentAnchorPoint,
            Vector3 currentWallNormal,
            Vector3 shimmyDirection,
            float cornerWrapReach,
            float verticalTolerance,
            out TraversalAnchorDescriptor targetAnchor,
            out Vector3 targetCatchPoint,
            out Vector3 targetClosestPoint,
            out bool isOuterCorner)
        {
            targetAnchor = default;
            targetCatchPoint = currentAnchorPoint;
            targetClosestPoint = currentAnchorPoint;
            isOuterCorner = true;

            Vector3 n1 = new Vector3(currentWallNormal.x, 0f, currentWallNormal.z);
            Vector3 dir = new Vector3(shimmyDirection.x, 0f, shimmyDirection.z);
            if (n1.sqrMagnitude <= 0.0001f || dir.sqrMagnitude <= 0.0001f || cornerWrapReach <= 0.1f)
            {
                return false;
            }
            n1.Normalize();
            dir.Normalize();

            int found = _anchorGrid.QueryRadius(
                currentAnchorPoint,
                cornerWrapReach + _maxRegisteredAnchorHalfLength + 0.5f,
                _queryScratch);

            if (found == 0)
            {
                return false;
            }

            float bestDist = float.MaxValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.AnchorEntityId == currentAnchorId || candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang && candidate.SupportedMode != TraversalMode.LedgeShimmy)
                {
                    continue;
                }

                Vector3 n2 = new Vector3(candidate.SurfaceNormal.x, 0f, candidate.SurfaceNormal.z);
                if (n2.sqrMagnitude <= 0.0001f)
                {
                    continue;
                }
                n2.Normalize();

                // Must be an angled corner (~90°, tolerating 63°-117°)
                if (Mathf.Abs(Vector3.Dot(n1, n2)) > 0.45f)
                {
                    continue;
                }

                // Directionality: Outer corner normal aligns with shimmyDir; Inner corner normal opposes shimmyDir
                float dirDotN2 = Vector3.Dot(dir, n2);
                bool candidateOuter;
                if (dirDotN2 > 0.55f)
                {
                    candidateOuter = true;
                }
                else if (dirDotN2 < -0.55f)
                {
                    candidateOuter = false;
                }
                else
                {
                    continue;
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, currentAnchorPoint);
                if (Mathf.Abs(closestPt.y - currentAnchorPoint.y) > verticalTolerance)
                {
                    continue;
                }

                Vector3 flatDelta = new Vector3(closestPt.x - currentAnchorPoint.x, 0f, closestPt.z - currentAnchorPoint.z);
                float flatDist = flatDelta.magnitude;
                if (flatDist > cornerWrapReach)
                {
                    continue;
                }

                // Target corner ledge must be ahead (or right at) the corner in shimmyDirection, not behind the player
                if (Vector3.Dot(flatDelta, dir) < -0.35f)
                {
                    continue;
                }

                if (flatDist < bestDist)
                {
                    bestDist = flatDist;
                    hasBest = true;
                    targetAnchor = candidate;
                    targetClosestPoint = closestPt;
                    isOuterCorner = candidateOuter;

                    // Compute a clean inset catch point along the candidate ledge away from the corner seam
                    Vector3 seg = candidate.SegmentEnd - candidate.SegmentStart;
                    float segLen = seg.magnitude;
                    if (segLen > 0.05f)
                    {
                        Vector3 segMid = (candidate.SegmentStart + candidate.SegmentEnd) * 0.5f;
                        Vector3 toMid = segMid - closestPt;
                        float inset = candidateOuter
                            ? Mathf.Min(0.32f, segLen * 0.25f)
                            : Mathf.Min(0.55f, segLen * 0.30f);
                        targetCatchPoint = toMid.sqrMagnitude > 0.0001f
                            ? ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, closestPt + toMid.normalized * inset)
                            : closestPt;
                    }
                    else
                    {
                        targetCatchPoint = closestPt;
                    }
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Priority 1 (Horizontal Ledge-to-Ledge Jump): Probes horizontally in the held A (left) or D (right) direction
        /// within [<paramref name="minHorizontalGap"/>, <paramref name="maxHorizontalRange"/>] and
        /// vertical band <paramref name="verticalTolerance"/>.
        /// </summary>
        public bool TryFindHorizontalLedgeTarget(
            SimEntityId currentAnchorId,
            Vector3 currentLedgePosition,
            Vector3 horizontalDirection,
            float minHorizontalGap,
            float maxHorizontalRange,
            float verticalTolerance,
            out TraversalAnchorDescriptor targetAnchor,
            out Vector3 targetCatchPoint)
        {
            targetAnchor = default;
            targetCatchPoint = currentLedgePosition;
            Vector3 dir = new Vector3(horizontalDirection.x, 0f, horizontalDirection.z);
            if (dir.sqrMagnitude <= 0.0001f || maxHorizontalRange <= minHorizontalGap)
            {
                return false;
            }
            dir.Normalize();

            int found = _anchorGrid.QueryRadius(
                currentLedgePosition,
                maxHorizontalRange + verticalTolerance + _maxRegisteredAnchorHalfLength,
                _queryScratch);
            if (found == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.AnchorEntityId == currentAnchorId || candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang
                    && candidate.SupportedMode != TraversalMode.LedgeShimmy
                    && candidate.SupportedMode != TraversalMode.PipeClimb)
                {
                    continue;
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, currentLedgePosition);
                Vector3 delta = closestPt - currentLedgePosition;
                if (Mathf.Abs(delta.y) > verticalTolerance)
                {
                    continue;
                }

                Vector3 flatDelta = new Vector3(delta.x, 0f, delta.z);
                float dist = flatDelta.magnitude;
                if (dist < minHorizontalGap || dist > maxHorizontalRange)
                {
                    continue;
                }

                float align = Vector3.Dot(dir, flatDelta / dist);
                if (align < 0.60f)
                {
                    continue;
                }

                float score = align * 3.5f - dist * 0.6f;
                if (!hasBest || score > bestScore)
                {
                    hasBest = true;
                    bestScore = score;
                    targetAnchor = candidate;

                    Vector3 seg = candidate.SegmentEnd - candidate.SegmentStart;
                    float segLen = seg.magnitude;
                    if (segLen > 0.1f && candidate.SupportedMode != TraversalMode.PipeClimb)
                    {
                        Vector3 segMid = (candidate.SegmentStart + candidate.SegmentEnd) * 0.5f;
                        Vector3 toMid = segMid - closestPt;
                        float inset = Mathf.Min(0.25f, segLen * 0.2f);
                        targetCatchPoint = toMid.sqrMagnitude > 0.0001f
                            ? ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, closestPt + toMid.normalized * inset)
                            : closestPt;
                    }
                    else
                    {
                        targetCatchPoint = closestPt;
                    }
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Priority C1 (Upward Ledge-to-Ledge Jump): Probes directly above the current ledge for a higher
        /// catchable ledge/handhold within <paramref name="maxVerticalRange"/>.
        /// </summary>
        public bool TryFindUpwardLedgeTarget(
            SimEntityId currentAnchorId,
            Vector3 currentLedgePosition,
            float maxVerticalRange,
            float lateralCatchRadius,
            out TraversalAnchorDescriptor targetAnchor)
        {
            targetAnchor = default;
            if (maxVerticalRange <= 0.35f)
            {
                return false;
            }

            int found = _anchorGrid.QueryRadius(currentLedgePosition + Vector3.up * (maxVerticalRange * 0.5f), maxVerticalRange + lateralCatchRadius + _maxRegisteredAnchorHalfLength, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            float bestVerticalDist = float.MaxValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.AnchorEntityId == currentAnchorId || candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang
                    && candidate.SupportedMode != TraversalMode.LedgeShimmy
                    && candidate.SupportedMode != TraversalMode.HorizontalPipeHang)
                {
                    continue;
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, currentLedgePosition);
                Vector3 delta = closestPt - currentLedgePosition;
                if (delta.y < 0.45f || delta.y > maxVerticalRange)
                {
                    continue;
                }

                float flatDist = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
                if (flatDist > lateralCatchRadius)
                {
                    continue;
                }

                if (delta.y < bestVerticalDist)
                {
                    bestVerticalDist = delta.y;
                    hasBest = true;
                    targetAnchor = candidate;
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Zero-allocation downward vertical ledge probe executed strictly on a <c>Tap Control</c> while in <c>LedgeHang</c>.
        /// Finds the closest parallel/aligned lower catchable ledge directly beneath <paramref name="currentLedgePosition"/>
        /// within [<paramref name="minDropOffset"/>, <paramref name="maxDropDistance"/>].
        /// </summary>
        public bool TryFindLowerLedgeTarget(
            SimEntityId currentAnchorId,
            Vector3 currentLedgePosition,
            Vector3 currentWallNormal,
            float minDropOffset,
            float maxDropDistance,
            float lateralTolerance,
            out TraversalAnchorDescriptor targetAnchor,
            out Vector3 targetCatchPoint)
        {
            targetAnchor = default;
            targetCatchPoint = currentLedgePosition;
            if (maxDropDistance <= minDropOffset)
            {
                return false;
            }

            Vector3 n1 = new Vector3(currentWallNormal.x, 0f, currentWallNormal.z);
            if (n1.sqrMagnitude > 0.0001f) n1.Normalize();

            int found = _anchorGrid.QueryRadius(
                currentLedgePosition - Vector3.up * (maxDropDistance * 0.5f),
                maxDropDistance + lateralTolerance + _maxRegisteredAnchorHalfLength,
                _queryScratch);

            if (found == 0)
            {
                return false;
            }

            float bestDropY = float.MaxValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.AnchorEntityId == currentAnchorId || candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang && candidate.SupportedMode != TraversalMode.LedgeShimmy)
                {
                    continue;
                }

                if (n1.sqrMagnitude > 0.0001f)
                {
                    Vector3 n2 = new Vector3(candidate.SurfaceNormal.x, 0f, candidate.SurfaceNormal.z);
                    if (n2.sqrMagnitude <= 0.0001f || Vector3.Dot(n1, n2.normalized) < 0.65f)
                    {
                        continue;
                    }
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, currentLedgePosition);
                float dropY = currentLedgePosition.y - closestPt.y;
                if (dropY < minDropOffset || dropY > maxDropDistance)
                {
                    continue;
                }

                float dx = closestPt.x - currentLedgePosition.x;
                float dz = closestPt.z - currentLedgePosition.z;
                float flatDist = Mathf.Sqrt(dx * dx + dz * dz);
                if (flatDist > lateralTolerance)
                {
                    continue;
                }

                if (dropY < bestDropY)
                {
                    bestDropY = dropY;
                    hasBest = true;
                    targetAnchor = candidate;
                    targetCatchPoint = closestPt;
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Zero-allocation top-edge mount probe executed when grounded on an elevated walkable surface
        /// near an outer drop-off edge while holding <c>Control</c>.
        /// </summary>
        public bool TryFindTopEdgeLedgeMountTarget(
            Vector3 actorFeetPosition,
            Vector3 approachDirection,
            float topEdgeMountForwardReach,
            out TraversalAnchorDescriptor targetAnchor,
            out Vector3 lipEntryPoint)
        {
            targetAnchor = default;
            lipEntryPoint = actorFeetPosition;
            if (topEdgeMountForwardReach <= 0.1f)
            {
                return false;
            }

            Vector3 flatApproach = new Vector3(approachDirection.x, 0f, approachDirection.z);
            if (flatApproach.sqrMagnitude > 0.0001f) flatApproach.Normalize();

            int found = _anchorGrid.QueryRadius(
                actorFeetPosition,
                topEdgeMountForwardReach + _maxRegisteredAnchorHalfLength + 1.6f,
                _queryScratch);

            if (found == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang && candidate.SupportedMode != TraversalMode.LedgeShimmy)
                {
                    continue;
                }

                Vector3 outwardN = new Vector3(candidate.SurfaceNormal.x, 0f, candidate.SurfaceNormal.z);
                if (outwardN.sqrMagnitude <= 0.0001f)
                {
                    continue;
                }
                outwardN.Normalize();

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, actorFeetPosition);
                // Ledge lip must be flush with or just below the elevated walkable top surface (0.0m to 1.45m below feet)
                float feetAboveLip = actorFeetPosition.y - closestPt.y;
                if (feetAboveLip < -0.25f || feetAboveLip > 1.45f)
                {
                    continue;
                }

                Vector3 flatFromLipToActor = new Vector3(actorFeetPosition.x - closestPt.x, 0f, actorFeetPosition.z - closestPt.z);
                float flatDist = flatFromLipToActor.magnitude;
                if (flatDist > topEdgeMountForwardReach + 0.35f)
                {
                    continue;
                }

                // Actor must be standing on top/behind the drop-off edge (not already outside in front of the wall)
                float outwardProjection = Vector3.Dot(flatFromLipToActor, outwardN);
                if (outwardProjection > 0.35f)
                {
                    continue;
                }

                // Prefer ledges in the direction the player is moving/facing toward the drop-off
                float approachAlign = flatApproach.sqrMagnitude > 0.0001f
                    ? Vector3.Dot(flatApproach, outwardN)
                    : 0.5f;
                if (approachAlign < -0.15f)
                {
                    continue;
                }

                // Strongly prefer the highest top-most perimeter ledge closest to the top surface
                float score = approachAlign * 2.0f - flatDist * 1.4f - Mathf.Abs(feetAboveLip) * 1.2f;
                if (!hasBest || score > bestScore)
                {
                    hasBest = true;
                    bestScore = score;
                    targetAnchor = candidate;
                    lipEntryPoint = closestPt;
                }
            }

            return hasBest;
        }

        /// <summary>
        /// Finds the best adjacent ledge/pipe target for a dynamic horizontal or vertical ledge-to-ledge jump.
        /// </summary>
        public bool TryFindDynamicJumpTarget(
            SimEntityId currentAnchorId,
            Vector3 currentPosition,
            Vector3 desiredJumpDirection,
            float maxHorizontalDistance,
            float maxVerticalDistance,
            out TraversalAnchorDescriptor targetAnchor)
        {
            targetAnchor = default;
            float searchRadius = Mathf.Sqrt(maxHorizontalDistance * maxHorizontalDistance + maxVerticalDistance * maxVerticalDistance) + _maxRegisteredAnchorHalfLength;
            int found = _anchorGrid.QueryRadius(currentPosition, searchRadius, _queryScratch);
            if (found == 0 || desiredJumpDirection.sqrMagnitude <= 0.0001f)
            {
                return false;
            }

            Vector3 dirNorm = desiredJumpDirection.normalized;
            float bestScore = float.MinValue;
            bool hasBest = false;

            for (int i = 0; i < found; i++)
            {
                TraversalAnchorDescriptor candidate = _queryScratch[i].Descriptor;
                if (candidate.AnchorEntityId == currentAnchorId || candidate.RequiresCoopBoost)
                {
                    continue;
                }

                if (candidate.SupportedMode != TraversalMode.LedgeHang
                    && candidate.SupportedMode != TraversalMode.LedgeShimmy
                    && candidate.SupportedMode != TraversalMode.PipeClimb
                    && candidate.SupportedMode != TraversalMode.HorizontalPipeHang)
                {
                    continue;
                }

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, currentPosition);
                Vector3 delta = closestPt - currentPosition;
                float verticalDelta = Mathf.Abs(delta.y);
                float horizontalDist = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);

                if (horizontalDist > maxHorizontalDistance || verticalDelta > maxVerticalDistance)
                {
                    continue;
                }

                float dist = delta.magnitude;
                if (dist < 0.25f)
                {
                    continue;
                }

                float alignment = Vector3.Dot(dirNorm, delta / dist);
                if (alignment < 0.45f)
                {
                    continue;
                }

                float score = alignment * 3f - dist * 0.5f;
                if (!hasBest || score > bestScore)
                {
                    hasBest = true;
                    bestScore = score;
                    targetAnchor = candidate;
                }
            }

            return hasBest;
        }

        public static Vector3 ClosestPointOnSegment(Vector3 a, Vector3 b, Vector3 point)
        {
            Vector3 ab = b - a;
            float lenSqr = ab.sqrMagnitude;
            if (lenSqr <= 0.00001f)
            {
                return a;
            }

            float t = Mathf.Clamp01(Vector3.Dot(point - a, ab) / lenSqr);
            return a + ab * t;
        }

        public void Clear()
        {
            _anchorGrid.Clear();
            _allAnchors.Clear();
            _ledgeGraph.Clear();
            _maxRegisteredAnchorHalfLength = 0f;
        }
    }
}
