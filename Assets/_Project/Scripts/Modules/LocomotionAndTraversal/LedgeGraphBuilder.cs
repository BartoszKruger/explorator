using System;
using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Precomputed O(1) topological link from one ledge endpoint (<c>P0</c> left or <c>P1</c> right)
    /// to an adjacent angled corner ledge (~90-degree outer/convex or inner/concave wall corner).
    /// </summary>
    public readonly struct LedgeCornerLink
    {
        public readonly bool IsValid;
        public readonly SimEntityId TargetAnchorId;
        public readonly TraversalAnchorDescriptor TargetDescriptor;
        public readonly bool EnterAtTargetLeftEnd;
        public readonly bool IsOuterCorner;
        public readonly Vector3 CornerVertexWorld;

        public LedgeCornerLink(
            SimEntityId targetAnchorId,
            in TraversalAnchorDescriptor targetDescriptor,
            bool enterAtTargetLeftEnd,
            bool isOuterCorner,
            Vector3 cornerVertexWorld)
        {
            IsValid = targetAnchorId.IsValid;
            TargetAnchorId = targetAnchorId;
            TargetDescriptor = targetDescriptor;
            EnterAtTargetLeftEnd = enterAtTargetLeftEnd;
            IsOuterCorner = isOuterCorner;
            CornerVertexWorld = cornerVertexWorld;
        }
    }

    /// <summary>
    /// Canonical parametric representation of a registered architectural ledge segment:
    /// <c>P0</c> = Left (A) endpoint, <c>P1</c> = Right (D) endpoint,
    /// <c>Tangent = (P1 - P0) / Length</c> (always aligned with player Right <c>Cross(Up, -N)</c>),
    /// and precomputed O(1) <see cref="LeftCornerNeighbor"/> / <see cref="RightCornerNeighbor"/> links.
    /// </summary>
    public struct LedgeGraphNode
    {
        public SimEntityId AnchorId;
        public TraversalAnchorDescriptor Descriptor;
        public Vector3 P0;
        public Vector3 P1;
        public Vector3 Tangent;
        public Vector3 OutwardNormal;
        public float Length;
        public float PrecomputedSMin;
        public float PrecomputedSMax;
        public bool IsLateralShimmyLocked;
        public LedgeCornerLink LeftCornerNeighbor;
        public LedgeCornerLink RightCornerNeighbor;

        public float ComputeSMin(float safeEndInset)
        {
            if (PrecomputedSMax > 0f && PrecomputedSMin >= 0f && safeEndInset <= 0f)
            {
                return PrecomputedSMin;
            }
            float inset = Mathf.Max(0.05f, safeEndInset);
            if (Length < inset * 2.0f)
            {
                return Length * 0.5f;
            }
            return inset;
        }

        public float ComputeSMax(float safeEndInset)
        {
            if (PrecomputedSMax > 0f && safeEndInset <= 0f)
            {
                return PrecomputedSMax;
            }
            float inset = Mathf.Max(0.05f, safeEndInset);
            if (Length < inset * 2.0f)
            {
                return Length * 0.5f;
            }
            return Length - inset;
        }

        public bool IsTooNarrowToShimmy(float safeEndInset)
        {
            return Length < Mathf.Max(0.05f, safeEndInset) * 2.0f;
        }

        public float ProjectPointToClampedS(Vector3 worldPoint, float safeEndInset)
        {
            float sMin = ComputeSMin(safeEndInset);
            float sMax = ComputeSMax(safeEndInset);
            if (Length <= 0.001f || sMax <= sMin)
            {
                return sMin;
            }

            float rawS = Vector3.Dot(worldPoint - P0, Tangent);
            return Mathf.Clamp(rawS, sMin, sMax);
        }

        public Vector3 EvaluateLipPoint(float s)
        {
            return P0 + Tangent * Mathf.Clamp(s, 0f, Length);
        }

        public Vector3 EvaluateHangFeetPosition(float s, float wallStandoffOffset, float verticalHangOffset)
        {
            Vector3 lip = EvaluateLipPoint(s);
            return lip + (OutwardNormal * wallStandoffOffset) - (Vector3.up * verticalHangOffset);
        }

        public static LedgeGraphNode FromDescriptor(in TraversalAnchorDescriptor descriptor)
        {
            Vector3 flatN = new Vector3(descriptor.SurfaceNormal.x, 0f, descriptor.SurfaceNormal.z);
            if (flatN.sqrMagnitude <= 0.0001f)
            {
                flatN = Vector3.back;
            }
            else
            {
                flatN.Normalize();
            }

            Vector3 canonicalRight = Vector3.Cross(Vector3.up, -flatN);
            if (canonicalRight.sqrMagnitude <= 0.0001f)
            {
                canonicalRight = Vector3.right;
            }
            else
            {
                canonicalRight.Normalize();
            }

            Vector3 p0 = descriptor.SegmentStart;
            Vector3 p1 = descriptor.SegmentEnd;
            Vector3 seg = p1 - p0;
            float len = seg.magnitude;

            // Canonicalize endpoint order so Tangent (P1 - P0) / L ALWAYS points in player's RIGHT (D) direction!
            if (len > 0.001f && Vector3.Dot(seg, canonicalRight) < 0f)
            {
                Vector3 tmp = p0;
                p0 = p1;
                p1 = tmp;
                seg = p1 - p0;
            }

            Vector3 tangent = len > 0.001f ? (seg / len) : canonicalRight;

            return new LedgeGraphNode
            {
                AnchorId = descriptor.AnchorEntityId,
                Descriptor = descriptor,
                P0 = p0,
                P1 = p1,
                Tangent = tangent,
                OutwardNormal = flatN,
                Length = len
            };
        }
    }

    /// <summary>
    /// Precomputes the topological Ledge Corner Adjacency Graph once at scene initialization
    /// (or whenever ledges register), storing O(1) <c>LeftCornerNeighbor</c> and <c>RightCornerNeighbor</c>
    /// links directly per ledge so runtime corner transitions allocate zero memory and run in O(1).
    /// </summary>
    public sealed class LedgeGraphBuilder
    {
        private readonly Dictionary<SimEntityId, int> _idToIndex = new Dictionary<SimEntityId, int>(64);
        private readonly List<LedgeGraphNode> _nodes = new List<LedgeGraphNode>(64);
        private bool _isDirty = true;

        public int NodeCount => _nodes.Count;
        public bool IsDirty => _isDirty;
        public IReadOnlyList<LedgeGraphNode> AllNodes => _nodes;

        public void MarkDirty()
        {
            _isDirty = true;
        }

        public void Clear()
        {
            _idToIndex.Clear();
            _nodes.Clear();
            _isDirty = true;
        }

        public bool TryGetNode(SimEntityId anchorId, out LedgeGraphNode node)
        {
            if (anchorId.IsValid && _idToIndex.TryGetValue(anchorId, out int idx) && idx >= 0 && idx < _nodes.Count)
            {
                node = _nodes[idx];
                return true;
            }

            node = default;
            return false;
        }

        /// <summary>
        /// Rebuilds the topological ledge adjacency graph across all registered ledge anchors in O(M^2)
        /// once at scene load, pairing every endpoint (<c>P0</c> left and <c>P1</c> right) with its closest
        /// unobstructed angled corner neighbor within <paramref name="cornerConnectionRadius"/>.
        /// </summary>
        public void BuildGraph(
            IReadOnlyList<TraversalAnchorSpatialRecord> allAnchors,
            float cornerConnectionRadius,
            float verticalTolerance,
            float wallStandoffOffset,
            float verticalHangOffset,
            float handSpanHalfWidth,
            float capsuleRadius,
            float capsuleHeight,
            ITraversalProbeBackend probeBackend = null)
        {
            _idToIndex.Clear();
            _nodes.Clear();

            if (allAnchors == null || allAnchors.Count == 0)
            {
                _isDirty = false;
                return;
            }

            float radius = Mathf.Max(0.15f, cornerConnectionRadius);
            float vertTol = Mathf.Max(0.15f, verticalTolerance);

            for (int i = 0; i < allAnchors.Count; i++)
            {
                TraversalAnchorDescriptor desc = allAnchors[i].Descriptor;
                if (!desc.AnchorEntityId.IsValid || desc.RequiresCoopBoost)
                {
                    continue;
                }

                if (desc.SupportedMode != TraversalMode.LedgeHang && desc.SupportedMode != TraversalMode.LedgeShimmy)
                {
                    continue;
                }

                LedgeGraphNode node = LedgeGraphNode.FromDescriptor(in desc);
                if (node.Length <= 0.05f)
                {
                    continue;
                }

                // Precompute [sMin, sMax] and narrow-sliver lock once at initialization (zero per-frame recalculation!)
                node.PrecomputedSMin = node.ComputeSMin(handSpanHalfWidth);
                node.PrecomputedSMax = node.ComputeSMax(handSpanHalfWidth);
                node.IsLateralShimmyLocked = node.IsTooNarrowToShimmy(handSpanHalfWidth);

                _idToIndex[node.AnchorId] = _nodes.Count;
                _nodes.Add(node);
            }

            // Pair left (P0) and right (P1) endpoints with angled neighboring ledges (~90° outer & inner corners)
            for (int i = 0; i < _nodes.Count; i++)
            {
                LedgeGraphNode current = _nodes[i];
                current.LeftCornerNeighbor = FindBestEndpointLink(
                    i,
                    in current,
                    isRightEndpoint: false,
                    radius,
                    vertTol,
                    wallStandoffOffset,
                    verticalHangOffset,
                    handSpanHalfWidth,
                    capsuleRadius,
                    capsuleHeight,
                    probeBackend);

                current.RightCornerNeighbor = FindBestEndpointLink(
                    i,
                    in current,
                    isRightEndpoint: true,
                    radius,
                    vertTol,
                    wallStandoffOffset,
                    verticalHangOffset,
                    handSpanHalfWidth,
                    capsuleRadius,
                    capsuleHeight,
                    probeBackend);

                _nodes[i] = current;
            }

            _isDirty = false;
        }

        private LedgeCornerLink FindBestEndpointLink(
            int selfIndex,
            in LedgeGraphNode current,
            bool isRightEndpoint,
            float cornerConnectionRadius,
            float verticalTolerance,
            float wallStandoffOffset,
            float verticalHangOffset,
            float handSpanHalfWidth,
            float capsuleRadius,
            float capsuleHeight,
            ITraversalProbeBackend probeBackend)
        {
            Vector3 myEndpoint = isRightEndpoint ? current.P1 : current.P0;
            Vector3 shimmyDir = isRightEndpoint ? current.Tangent : -current.Tangent;
            float myExitS = isRightEndpoint ? current.ComputeSMax(handSpanHalfWidth) : current.ComputeSMin(handSpanHalfWidth);
            Vector3 myExitFeet = current.EvaluateHangFeetPosition(myExitS, wallStandoffOffset, verticalHangOffset);

            LedgeCornerLink bestLink = default;
            float bestDist = float.MaxValue;

            for (int j = 0; j < _nodes.Count; j++)
            {
                if (j == selfIndex)
                {
                    continue;
                }

                LedgeGraphNode other = _nodes[j];

                // Must be an angled corner (~90°, tolerating 63°..117°)
                if (Mathf.Abs(Vector3.Dot(current.OutwardNormal, other.OutwardNormal)) > 0.45f)
                {
                    continue;
                }

                // Directional consistency:
                // Outer/convex corner -> N_next aligns with shimmyDir (> +0.55)
                // Inner/concave corner -> N_next opposes shimmyDir (< -0.55)
                float dirDotNextNormal = Vector3.Dot(shimmyDir, other.OutwardNormal);
                bool isOuterCorner;
                if (dirDotNextNormal > 0.55f)
                {
                    isOuterCorner = true;
                }
                else if (dirDotNextNormal < -0.55f)
                {
                    isOuterCorner = false;
                }
                else
                {
                    continue;
                }

                // Compare against both endpoints of candidate ledge; canonical continuity prefers P0 when exiting right, P1 when exiting left
                float distToOtherP0 = FlatDistanceXZ(myEndpoint, other.P0);
                float distToOtherP1 = FlatDistanceXZ(myEndpoint, other.P1);
                bool enterAtLeft = distToOtherP0 <= distToOtherP1;
                Vector3 matchedOtherEnd = enterAtLeft ? other.P0 : other.P1;
                float endpointDist = enterAtLeft ? distToOtherP0 : distToOtherP1;

                if (endpointDist > cornerConnectionRadius)
                {
                    continue;
                }

                if (Mathf.Abs(matchedOtherEnd.y - myEndpoint.y) > verticalTolerance)
                {
                    continue;
                }

                if (endpointDist >= bestDist)
                {
                    continue;
                }

                // Validate physical corner-arc clearance if a physics/geometry backend is attached at build time
                Vector3 cornerVertex = (myEndpoint + matchedOtherEnd) * 0.5f;
                if (probeBackend != null)
                {
                    float targetEntryS = enterAtLeft
                        ? other.ComputeSMin(handSpanHalfWidth)
                        : other.ComputeSMax(handSpanHalfWidth);
                    if (!isOuterCorner)
                    {
                        float innerSafeMargin = Mathf.Max(handSpanHalfWidth, wallStandoffOffset + 0.10f);
                        targetEntryS = enterAtLeft
                            ? Mathf.Min(innerSafeMargin, other.Length * 0.45f)
                            : Mathf.Max(other.Length * 0.55f, other.Length - innerSafeMargin);
                    }

                    Vector3 targetFeet = other.EvaluateHangFeetPosition(targetEntryS, wallStandoffOffset, verticalHangOffset);
                    Vector3 pivot = ComputeCornerWrapPivot(myExitFeet, targetFeet, cornerVertex, current.OutwardNormal, other.OutwardNormal, wallStandoffOffset, isOuterCorner);

                    bool clear = probeBackend is ILedgeObstacleProbeBackend ledgeProbe
                        ? ledgeProbe.IsCornerWrapArcClear(myExitFeet, pivot, targetFeet, capsuleRadius, capsuleHeight)
                        : true;

                    if (!clear)
                    {
                        continue;
                    }
                }

                bestDist = endpointDist;
                bestLink = new LedgeCornerLink(
                    other.AnchorId,
                    in other.Descriptor,
                    enterAtLeft,
                    isOuterCorner,
                    cornerVertex);
            }

            return bestLink;
        }

        public static Vector3 ComputeCornerWrapPivot(
            Vector3 fromFeet,
            Vector3 toFeet,
            Vector3 cornerVertex,
            Vector3 n1,
            Vector3 n2,
            float wallStandoffOffset,
            bool isOuterCorner)
        {
            float midY = (fromFeet.y + toFeet.y) * 0.5f;
            if (isOuterCorner)
            {
                Vector3 pivotXZ = cornerVertex + (n1 + n2) * (wallStandoffOffset + 0.14f);
                return new Vector3(pivotXZ.x, midY, pivotXZ.z);
            }
            else
            {
                Vector3 mid = (fromFeet + toFeet) * 0.5f + (n1 + n2) * 0.06f;
                return new Vector3(mid.x, midY, mid.z);
            }
        }

        private static float FlatDistanceXZ(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }
    }
}
