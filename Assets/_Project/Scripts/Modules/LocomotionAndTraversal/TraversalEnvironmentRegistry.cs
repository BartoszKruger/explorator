using System;
using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Non-allocating Unity Physics shape-cast probe backend (capsule &amp; raycasts) for traversal &amp; cover validation.
    /// Invoked selectively only when airborne, near climbable volumes, or in cover-seek state.
    /// </summary>
    public sealed class UnityPhysicsTraversalProbeBackend : ITraversalProbeBackend
    {
        private readonly int _geometryLayerMask;
        private readonly RaycastHit[] _hitScratch = new RaycastHit[4];

        public UnityPhysicsTraversalProbeBackend(int geometryLayerMask = Physics.DefaultRaycastLayers)
        {
            _geometryLayerMask = geometryLayerMask;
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

        public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
        {
            int hits = Physics.RaycastNonAlloc(
                origin,
                Vector3.down,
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

                groundPoint = closest.point;
                groundNormal = closest.normal;
                surfaceType = SurfaceAcousticType.Default;
                return true;
            }

            groundPoint = origin;
            groundNormal = Vector3.up;
            surfaceType = SurfaceAcousticType.Default;
            return false;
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
        private readonly List<TraversalAnchorSpatialRecord> _queryScratch = new List<TraversalAnchorSpatialRecord>(16);

        public int AnchorCount => _anchorGrid.Count;
        public IReadOnlyList<TraversalAnchorSpatialRecord> AllAnchors => _allAnchors;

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
            return true;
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
                    break;
                }
            }

            return true;
        }

        public bool HasNearbyClimbableVolume(Vector3 actorPosition, float probeRadius)
        {
            return _anchorGrid.QueryRadius(actorPosition, probeRadius, _queryScratch) > 0;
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
            int found = _anchorGrid.QueryRadius(actorPosition, probeRadius, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            float bestScore = float.MinValue;
            bool hasBest = false;
            float maxReachSqr = maxGrabReach * maxGrabReach;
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

                Vector3 closestPt = ClosestPointOnSegment(candidate.SegmentStart, candidate.SegmentEnd, actorPosition);
                float distSqr = (closestPt - actorPosition).sqrMagnitude;
                if (distSqr > maxReachSqr)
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
            float searchRadius = Mathf.Sqrt(maxHorizontalDistance * maxHorizontalDistance + maxVerticalDistance * maxVerticalDistance);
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
        }
    }
}
