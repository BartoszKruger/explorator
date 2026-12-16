using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Overhauled GDO v1.0 Contextual Cover Controller (Section 2.1, 2.2, 3, 6):
    /// 1. Dynamic Cover Height Matching (Zero Protrusion): continuously samples exact local cover top height
    ///    at lateral position <c>s</c>, adapting between High Cover (upright) and Low/Extra-Low Cover (compressed
    ///    strictly below <c>coverTopY - coverHeadSafetyMargin</c>).
    /// 2. Smooth Parametric Lateral Traversal (A/D) &amp; Directional Body Turning (Left/Right facing preserved when idle)
    ///    with <c>[coverEdgeSafeInset, L - coverEdgeSafeInset]</c> clamping and seamless stepped/corner segment handoff.
    /// 3. Camera-Directed Automatic Cover-to-Cover Transition within <c>maxCoverToCoverRange</c> and
    ///    <c>coverToCoverAimConeDeg</c> with clear ground-path validation, low-profile concealed movement,
    ///    Lower Limb injury speed capping, and proportional acoustic emission.
    /// </summary>
    public sealed class CoverSystemController : ICoverController
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly ITraversalProbeBackend _probeBackend;
        private readonly List<CoverNodeSpatialRecord> _queryScratch = new List<CoverNodeSpatialRecord>(24);

        private CoverNodeSpatialRecord _attachedNode;
        private CoverNodeSpatialRecord _transitionTargetNode;
        private Vector3 _transitionStartPos;
        private Vector3 _transitionTargetLandingPos;
        private float _transitionDuration;
        private float _transitionElapsed;
        private float _transitionNoiseTimer;
        private float _leanBlend;

        // Active 1D parametric segment along the attached cover face
        private Vector3 _segP0;
        private Vector3 _segP1;
        private Vector3 _segTangent; // Right-hand tangent when facing the cover wall (-CoverNormal)
        private float _segLength;
        private float _currentS;

        public CoverAttachmentState AttachmentState { get; private set; }
        public CoverNodeId AttachedNodeId => _attachedNode != null ? _attachedNode.CoverNodeId : CoverNodeId.Invalid;
        public CoverFacingDirection CurrentCoverFacing { get; private set; } = CoverFacingDirection.Right;
        public float CurrentLocalCoverHeightMeters { get; private set; }
        public float CurrentCompressedHeightMeters { get; private set; } = 1.8f;
        public float CurrentLateralSpeed { get; private set; }
        public LeanDirection ActiveLean { get; private set; }
        public bool IsTransitioningBetweenCover => _transitionTargetNode != null;
        public float CoverTransitionProgress { get; private set; }
        public Vector3 CurrentCoverPosition { get; private set; }
        public Vector3 CurrentCoverNormal => _attachedNode != null ? _attachedNode.CoverNormal : Vector3.forward;
        public Vector3 CurrentCoverTangent => _segTangent.sqrMagnitude > 0.001f ? _segTangent : Vector3.right;
        public Vector3 CurrentLeanWorldOffset { get; private set; }
        public bool HasCameraCoverTarget { get; private set; }
        public CoverTransferTarget ActiveCameraCoverTarget { get; private set; }

        public CoverSystemController(
            IGameBalanceConfigProvider configProvider,
            ISpatialPartitioningService spatialService,
            ITraversalProbeBackend probeBackend = null)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _spatialService = spatialService ?? throw new ArgumentNullException(nameof(spatialService));
            _probeBackend = probeBackend;
        }

        public bool TryAttachNearestCover(Vector3 actorPosition, Vector3 actorForward, float maxAttachDistance)
        {
            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
            float attachDist = maxAttachDistance > 0f ? maxAttachDistance : cfg.CoverAttachMaxDistance;
            float probeRadius = Mathf.Max(attachDist + 3.5f, cfg.CoverProbeRadius + 3.5f);

            int found = _spatialService.CoverNodes.QueryRadius(actorPosition, probeRadius, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            CoverNodeSpatialRecord best = null;
            Vector3 bestClosestPt = Vector3.zero;
            float bestS = 0f;
            float bestDistSqr = attachDist * attachDist;

            for (int i = 0; i < found; i++)
            {
                CoverNodeSpatialRecord candidate = _queryScratch[i];
                if (candidate.CoverHeightType == CoverAttachmentState.None)
                {
                    continue;
                }

                ResolveSegmentBounds(candidate, cfg, out Vector3 p0, out Vector3 p1, out Vector3 tangent, out float len, out float sMin, out float sMax);
                float projectedS = Mathf.Clamp(Vector3.Dot(actorPosition - p0, tangent), sMin, sMax);
                Vector3 closestPt = p0 + tangent * projectedS;
                closestPt.y = candidate.Position.y;

                float distSqr = (closestPt - actorPosition).sqrMagnitude;
                if (distSqr <= bestDistSqr)
                {
                    if (_probeBackend != null)
                    {
                        Vector3 toCover = closestPt - actorPosition;
                        if (toCover.sqrMagnitude > 0.04f
                            && !_probeBackend.IsPathClear(
                                actorPosition + Vector3.up * 0.35f,
                                actorPosition + Vector3.up * 1.05f,
                                0.24f,
                                toCover.normalized,
                                Mathf.Max(0f, toCover.magnitude - 0.3f)))
                        {
                            continue;
                        }
                    }

                    bestDistSqr = distSqr;
                    best = candidate;
                    bestClosestPt = closestPt;
                    bestS = projectedS;
                }
            }

            if (best == null)
            {
                return false;
            }

            AttachToSegmentInternal(best, bestClosestPt, bestS, cfg, snapHeightImmediately: true);

            // Set initial facing toward actor's existing lateral orientation relative to cover tangent
            Vector3 flatFwd = new Vector3(actorForward.x, 0f, actorForward.z);
            if (flatFwd.sqrMagnitude > 0.01f)
            {
                float dot = Vector3.Dot(flatFwd.normalized, _segTangent);
                if (Mathf.Abs(dot) > 0.15f)
                {
                    CurrentCoverFacing = dot >= 0f ? CoverFacingDirection.Right : CoverFacingDirection.Left;
                }
            }

            return true;
        }

        /// <summary>
        /// Zero-allocation camera-directed cover targeting: highlights the best valid destination cover
        /// within <c>MaxCoverToCoverRange</c> and <c>CoverToCoverAimConeDeg</c> of the OTS camera look ray
        /// with a verified clear, unobstructed ground path.
        /// </summary>
        public bool UpdateCameraCoverTarget(Vector3 cameraOrigin, Vector3 cameraForward3D)
        {
            HasCameraCoverTarget = false;
            ActiveCameraCoverTarget = default;

            if (_attachedNode == null || IsTransitioningBetweenCover || cameraForward3D.sqrMagnitude <= 0.0001f)
            {
                return false;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
            float maxRange = cfg.MaxCoverToCoverRange > 1f ? cfg.MaxCoverToCoverRange : 8.5f;
            float aimConeDeg = cfg.CoverToCoverAimConeDeg > 1f ? cfg.CoverToCoverAimConeDeg : 22f;
            float cosCone = Mathf.Cos(Mathf.Clamp(aimConeDeg, 2f, 75f) * (Mathf.PI / 180f));
            Vector3 lookDir = cameraForward3D.normalized;

            int found = _spatialService.CoverNodes.QueryRadius(CurrentCoverPosition, maxRange + 3.5f, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            CoverNodeSpatialRecord bestCandidate = null;
            Vector3 bestLandingPos = Vector3.zero;
            Vector3 bestIndicatorPos = Vector3.zero;
            float bestDist = 0f;
            float bestScore = float.MinValue;

            for (int i = 0; i < found; i++)
            {
                CoverNodeSpatialRecord candidate = _queryScratch[i];
                if (candidate.CoverNodeId == _attachedNode.CoverNodeId || candidate.CoverHeightType == CoverAttachmentState.None)
                {
                    continue;
                }

                ResolveSegmentBounds(candidate, cfg, out Vector3 p0, out Vector3 p1, out Vector3 tangent, out float len, out float sMin, out float sMax);

                // Select best aim-aligned point along the candidate cover segment
                float midS = Mathf.Clamp(Vector3.Dot(CurrentCoverPosition - p0, tangent), sMin, sMax);
                Vector3 candidateLanding = p0 + tangent * midS;
                candidateLanding.y = candidate.Position.y;

                // Also evaluate segment midpoint if camera aims closer to center of long cover
                Vector3 segMid = p0 + tangent * (len * 0.5f);
                segMid.y = candidate.Position.y;
                float dotClosest = ComputeCameraRayAlignment(cameraOrigin, lookDir, candidateLanding + Vector3.up * 0.75f);
                float dotMid = ComputeCameraRayAlignment(cameraOrigin, lookDir, segMid + Vector3.up * 0.75f);
                if (dotMid > dotClosest)
                {
                    candidateLanding = segMid;
                    dotClosest = dotMid;
                }

                if (dotClosest < cosCone)
                {
                    continue;
                }

                Vector3 delta = candidateLanding - CurrentCoverPosition;
                Vector3 flatDelta = new Vector3(delta.x, 0f, delta.z);
                float dist = flatDelta.magnitude;
                if (dist < 0.6f || dist > maxRange)
                {
                    continue;
                }

                // Validate clear, unobstructed walkable ground path between current cover and candidate landing point
                if (_probeBackend != null)
                {
                    Vector3 travelDir = flatDelta / dist;
                    float checkDist = Mathf.Max(0.1f, dist - 0.55f);
                    Vector3 sweepStart = CurrentCoverPosition + travelDir * 0.35f;
                    if (!_probeBackend.IsPathClear(
                        sweepStart + Vector3.up * 0.35f,
                        sweepStart + Vector3.up * 0.95f,
                        Mathf.Max(0.20f, cfg.CapsuleRadius * 0.75f),
                        travelDir,
                        checkDist))
                    {
                        continue;
                    }
                }

                float score = (dotClosest * 4.0f) - (dist * 0.08f);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestCandidate = candidate;
                    bestLandingPos = candidateLanding;
                    float coverH = ResolveRecordNominalHeight(candidate, cfg);
                    bestIndicatorPos = candidateLanding - candidate.CoverNormal * 0.25f + Vector3.up * Mathf.Clamp(coverH, 0.75f, 1.55f);
                    bestDist = dist;
                }
            }

            if (bestCandidate == null)
            {
                return false;
            }

            HasCameraCoverTarget = true;
            ActiveCameraCoverTarget = new CoverTransferTarget(
                bestCandidate.CoverNodeId,
                bestLandingPos,
                bestIndicatorPos,
                bestCandidate.CoverNormal,
                bestCandidate.CoverHeightType,
                bestDist);
            return true;
        }

        /// <summary>
        /// Initiates automatic concealed Cover-to-Cover movement (<c>CoverToCoverMove</c>) to the currently
        /// highlighted camera target cover, scaling speed by <paramref name="moveSpeedMultiplier"/> (GDO Section 3).
        /// </summary>
        public bool TryBeginCameraDirectedCoverTransition(float moveSpeedMultiplier = 1f)
        {
            if (_attachedNode == null || IsTransitioningBetweenCover || !HasCameraCoverTarget || !ActiveCameraCoverTarget.IsValid)
            {
                return false;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
            CoverNodeSpatialRecord targetNode = FindCoverNodeById(ActiveCameraCoverTarget.TargetNodeId, cfg.MaxCoverToCoverRange + 5f);
            if (targetNode == null)
            {
                return false;
            }

            StartCoverTransitionInternal(targetNode, ActiveCameraCoverTarget.LandingPosition, moveSpeedMultiplier, cfg);
            return true;
        }

        public bool TryBeginAdjacentCoverTransition(Vector3 desiredWorldDirection)
        {
            if (_attachedNode == null || IsTransitioningBetweenCover || desiredWorldDirection.sqrMagnitude <= 0.01f)
            {
                return false;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
            float maxTransDist = Mathf.Max(cfg.CoverTransitionMaxDistance, cfg.MaxCoverToCoverRange);
            int found = _spatialService.CoverNodes.QueryRadius(CurrentCoverPosition, maxTransDist + 3f, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            Vector3 dirNorm = new Vector3(desiredWorldDirection.x, 0f, desiredWorldDirection.z).normalized;
            CoverNodeSpatialRecord bestTarget = null;
            Vector3 bestLanding = Vector3.zero;
            float bestScore = float.MinValue;

            for (int i = 0; i < found; i++)
            {
                CoverNodeSpatialRecord candidate = _queryScratch[i];
                if (candidate.CoverNodeId == _attachedNode.CoverNodeId || candidate.CoverHeightType == CoverAttachmentState.None)
                {
                    continue;
                }

                Vector3 delta = candidate.Position - CurrentCoverPosition;
                Vector3 flatDelta = new Vector3(delta.x, 0f, delta.z);
                float dist = flatDelta.magnitude;
                if (dist < 0.25f || dist > maxTransDist)
                {
                    continue;
                }

                float alignment = Vector3.Dot(dirNorm, flatDelta / dist);
                if (alignment < 0.5f)
                {
                    continue;
                }

                float score = alignment * 2.5f - dist * 0.35f;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestTarget = candidate;
                    bestLanding = candidate.Position;
                }
            }

            if (bestTarget == null)
            {
                return false;
            }

            StartCoverTransitionInternal(bestTarget, bestLanding, 1f, cfg, capToLegacyDuration: true);
            return true;
        }

        public void TickCover(float deltaTime, out Vector3 desiredActorPosition)
        {
            TickCover(deltaTime, Vector3.zero, 1f, out desiredActorPosition, out _);
        }

        public void TickCover(
            float deltaTime,
            Vector3 desiredPlanarMoveDirection,
            float moveSpeedMultiplier,
            out Vector3 desiredActorPosition,
            out bool emittedTransitionNoise)
        {
            emittedTransitionNoise = false;
            CurrentLateralSpeed = 0f;

            if (_attachedNode == null)
            {
                desiredActorPosition = CurrentCoverPosition;
                return;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;

            // 1. Active Cover-to-Cover Transition (low concealed posture + injury speed cap + acoustic impulse)
            if (_transitionTargetNode != null)
            {
                float duration = Mathf.Max(0.05f, _transitionDuration);
                _transitionElapsed += deltaTime;
                CoverTransitionProgress = Mathf.Clamp01(_transitionElapsed / duration);

                // Emit proportional low-profile transition noise periodically during CoverToCoverMove
                _transitionNoiseTimer += deltaTime;
                if (_transitionNoiseTimer >= 0.28f || _transitionElapsed <= deltaTime * 1.5f)
                {
                    _transitionNoiseTimer = 0f;
                    emittedTransitionNoise = true;
                }

                // Smoothstep concealed movement clamped against solid geometry
                float t = CoverTransitionProgress * CoverTransitionProgress * (3f - 2f * CoverTransitionProgress);
                Vector3 targetLerp = Vector3.Lerp(_transitionStartPos, _transitionTargetLandingPos, t);
                if (_probeBackend != null)
                {
                    SweptCapsuleMoveResult moveRes = _probeBackend.MoveAndSlideCapsule(
                        CurrentCoverPosition,
                        targetLerp - CurrentCoverPosition,
                        Vector3.zero,
                        cfg.CapsuleRadius,
                        cfg.CapsuleCrouchHeight,
                        cfg.CapsuleSkinWidth,
                        cfg.MaxCollisionSlideIterations,
                        cfg.MaxSlopeAngleDegrees);
                    CurrentCoverPosition = moveRes.FinalPosition;
                }
                else
                {
                    CurrentCoverPosition = targetLerp;
                }

                // Keep low crouched profile during Cover-to-Cover movement
                CurrentCompressedHeightMeters = Mathf.MoveTowards(CurrentCompressedHeightMeters, cfg.CapsuleCrouchHeight * 0.9f, 5f * deltaTime);

                if (CoverTransitionProgress >= 1f)
                {
                    CoverNodeSpatialRecord dest = _transitionTargetNode;
                    ResolveSegmentBounds(dest, cfg, out Vector3 p0, out Vector3 p1, out Vector3 tangent, out float len, out float sMin, out float sMax);
                    float destS = Mathf.Clamp(Vector3.Dot(_transitionTargetLandingPos - p0, tangent), sMin, sMax);
                    Vector3 finalPos = p0 + tangent * destS;
                    finalPos.y = dest.Position.y;

                    AttachToSegmentInternal(dest, finalPos, destS, cfg, snapHeightImmediately: false);
                }

                desiredActorPosition = CurrentCoverPosition;
                return;
            }

            // 2. Smooth Parametric Lateral A/D Movement along cover tangent T with directional Left/Right facing
            if (ActiveLean == LeanDirection.None && desiredPlanarMoveDirection.sqrMagnitude > 0.002f)
            {
                float tangentInput = Vector3.Dot(desiredPlanarMoveDirection, _segTangent);
                if (Mathf.Abs(tangentInput) > 0.06f)
                {
                    // Automatically turn character body orientation to match lateral travel direction (preserved when idle!)
                    CurrentCoverFacing = tangentInput >= 0f ? CoverFacingDirection.Right : CoverFacingDirection.Left;

                    float baseLateralSpeed = cfg.CoverLateralMoveSpeed > 0.1f ? cfg.CoverLateralMoveSpeed : 1.85f;
                    float clampedMult = Mathf.Clamp(moveSpeedMultiplier, 0.2f, 1f);
                    float stepSpeed = baseLateralSpeed * clampedMult * Mathf.Clamp(Mathf.Abs(tangentInput), 0f, 1f);
                    float signedStep = (tangentInput >= 0f ? 1f : -1f) * stepSpeed * deltaTime;

                    float edgeInset = cfg.CoverEdgeSafeInset > 0.05f ? cfg.CoverEdgeSafeInset : 0.42f;
                    float sMin = Mathf.Min(edgeInset, _segLength * 0.5f);
                    float sMax = Mathf.Max(sMin, _segLength - edgeInset);

                    // Lightweight perpendicular blocking wall check (ignoring the cover wall itself -> zero self-snagging!)
                    bool blockedByPerpWall = false;
                    if (_probeBackend is ILedgeObstacleProbeBackend obsProbe)
                    {
                        Vector3 moveDir = signedStep >= 0f ? _segTangent : -_segTangent;
                        if (obsProbe.IsLateralShimmyBlocked(
                            CurrentCoverPosition,
                            moveDir,
                            _attachedNode.CoverNormal,
                            cfg.CapsuleRadius,
                            Mathf.Max(0.6f, CurrentCompressedHeightMeters),
                            Mathf.Abs(signedStep) + 0.12f,
                            out float safeAdvance))
                        {
                            if (safeAdvance <= 0.01f)
                            {
                                blockedByPerpWall = true;
                            }
                            else
                            {
                                signedStep = (signedStep >= 0f ? 1f : -1f) * Mathf.Min(Mathf.Abs(signedStep), safeAdvance);
                            }
                        }
                    }

                    if (!blockedByPerpWall)
                    {
                        float candidateS = _currentS + signedStep;

                        // Check seamless continuation onto an adjacent stepped or 90-degree cover segment at boundary
                        if ((candidateS <= sMin && signedStep < 0f) || (candidateS >= sMax && signedStep > 0f))
                        {
                            Vector3 boundaryEndpoint = signedStep < 0f ? _segP0 : _segP1;
                            if (TryHandoffToContiguousCoverSegment(boundaryEndpoint, signedStep < 0f, cfg))
                            {
                                CurrentLateralSpeed = stepSpeed;
                            }
                            else
                            {
                                _currentS = Mathf.Clamp(candidateS, sMin, sMax);
                                Vector3 clampedPos = _segP0 + _segTangent * _currentS;
                                clampedPos.y = _attachedNode.Position.y;
                                CurrentCoverPosition = clampedPos;
                                CurrentLateralSpeed = Mathf.Abs(candidateS - _currentS) < 0.001f ? stepSpeed : 0f;
                            }
                        }
                        else
                        {
                            _currentS = candidateS;
                            Vector3 nextPos = _segP0 + _segTangent * _currentS;
                            nextPos.y = _attachedNode.Position.y;
                            CurrentCoverPosition = nextPos;
                            CurrentLateralSpeed = stepSpeed;
                        }
                    }
                }
            }

            // 3. Continuous Local Cover Height Sampling & Smooth Posture/Collider Compression (Zero Protrusion!)
            UpdateDynamicCoverHeightMatching(cfg, deltaTime, snapImmediately: false);

            // 4. Update smooth lean offset when peeking out of cover
            float targetLeanBlend = ActiveLean != LeanDirection.None ? 1f : 0f;
            float leanSpeed = 1f / Mathf.Max(0.05f, cfg.LeanTransitionDurationSeconds);
            _leanBlend = Mathf.MoveTowards(_leanBlend, targetLeanBlend, leanSpeed * deltaTime);

            Vector3 leanOffset = Vector3.zero;
            if (_leanBlend > 0.001f && ActiveLean != LeanDirection.None)
            {
                switch (ActiveLean)
                {
                    case LeanDirection.Left:
                        leanOffset = -_segTangent * (cfg.LeanHorizontalOffset * _leanBlend);
                        break;
                    case LeanDirection.Right:
                        leanOffset = _segTangent * (cfg.LeanHorizontalOffset * _leanBlend);
                        break;
                    case LeanDirection.Up:
                        leanOffset = Vector3.up * (cfg.LeanVerticalOffset * _leanBlend);
                        break;
                }
            }

            CurrentLeanWorldOffset = leanOffset;
            desiredActorPosition = CurrentCoverPosition;
        }

        public void DetachCover()
        {
            _attachedNode = null;
            _transitionTargetNode = null;
            AttachmentState = CoverAttachmentState.None;
            ActiveLean = LeanDirection.None;
            HasCameraCoverTarget = false;
            ActiveCameraCoverTarget = default;
            _leanBlend = 0f;
            CoverTransitionProgress = 0f;
            CurrentLateralSpeed = 0f;
            CurrentLeanWorldOffset = Vector3.zero;
        }

        public bool TrySetLean(LeanDirection direction, MechanicalCapabilityFlags allowedCapabilities)
        {
            if (_attachedNode == null || IsTransitioningBetweenCover)
            {
                ActiveLean = LeanDirection.None;
                return false;
            }

            if (direction == LeanDirection.None)
            {
                ActiveLean = LeanDirection.None;
                return true;
            }

            if ((allowedCapabilities & MechanicalCapabilityFlags.CoverLean) != MechanicalCapabilityFlags.CoverLean)
            {
                ActiveLean = LeanDirection.None;
                return false;
            }

            switch (direction)
            {
                case LeanDirection.Left:
                    if (!_attachedNode.SupportsLeftLean) return false;
                    CurrentCoverFacing = CoverFacingDirection.Left;
                    break;
                case LeanDirection.Right:
                    if (!_attachedNode.SupportsRightLean) return false;
                    CurrentCoverFacing = CoverFacingDirection.Right;
                    break;
                case LeanDirection.Up:
                    if (!_attachedNode.SupportsUpLean && AttachmentState != CoverAttachmentState.LowCover) return false;
                    break;
            }

            ActiveLean = direction;
            return true;
        }

        private void AttachToSegmentInternal(
            CoverNodeSpatialRecord node,
            Vector3 worldPos,
            float s,
            LocomotionAndTraversalConfig cfg,
            bool snapHeightImmediately)
        {
            _attachedNode = node;
            _transitionTargetNode = null;
            CoverTransitionProgress = 0f;
            ActiveLean = LeanDirection.None;
            _leanBlend = 0f;
            CurrentLeanWorldOffset = Vector3.zero;
            HasCameraCoverTarget = false;
            ActiveCameraCoverTarget = default;

            ResolveSegmentBounds(node, cfg, out _segP0, out _segP1, out _segTangent, out _segLength, out float sMin, out float sMax);
            _currentS = Mathf.Clamp(s, sMin, sMax);
            Vector3 snappedPos = _segP0 + _segTangent * _currentS;
            snappedPos.y = worldPos.y;

            if (_probeBackend != null)
            {
                float depenHeight = node.CoverHeightType == CoverAttachmentState.LowCover ? cfg.CapsuleCrouchHeight : cfg.CapsuleHeight;
                snappedPos = _probeBackend.ResolveCapsuleDepenetration(snappedPos, cfg.CapsuleRadius, depenHeight, cfg.CapsuleSkinWidth);
            }

            CurrentCoverPosition = snappedPos;

            UpdateDynamicCoverHeightMatching(cfg, deltaTime: 0.02f, snapImmediately: snapHeightImmediately);
        }

        private void StartCoverTransitionInternal(
            CoverNodeSpatialRecord targetNode,
            Vector3 targetLandingPos,
            float moveSpeedMultiplier,
            LocomotionAndTraversalConfig cfg,
            bool capToLegacyDuration = false)
        {
            _transitionTargetNode = targetNode;
            _transitionStartPos = CurrentCoverPosition;
            _transitionTargetLandingPos = targetLandingPos;

            float dist = Vector3.Distance(_transitionStartPos, _transitionTargetLandingPos);
            float baseSpeed = cfg.CoverToCoverMoveSpeed > 0.2f ? cfg.CoverToCoverMoveSpeed : 3.2f;
            float speedMult = Mathf.Clamp(moveSpeedMultiplier, 0.25f, 1f);
            float effectiveSpeed = baseSpeed * speedMult;

            float speedDuration = Mathf.Max(0.18f, dist / Mathf.Max(0.25f, effectiveSpeed));
            _transitionDuration = capToLegacyDuration && cfg.CoverTransitionDurationSeconds > 0.05f
                ? Mathf.Min(speedDuration, cfg.CoverTransitionDurationSeconds)
                : speedDuration;
            _transitionElapsed = 0f;
            _transitionNoiseTimer = 0f;
            CoverTransitionProgress = 0f;
            ActiveLean = LeanDirection.None;
            HasCameraCoverTarget = false;
            ActiveCameraCoverTarget = default;
            CurrentLeanWorldOffset = Vector3.zero;
        }

        private bool TryHandoffToContiguousCoverSegment(
            Vector3 currentEndpoint,
            bool movingLeft,
            LocomotionAndTraversalConfig cfg)
        {
            int found = _spatialService.CoverNodes.QueryRadius(currentEndpoint, 5.5f, _queryScratch);
            float edgeInset = cfg.CoverEdgeSafeInset > 0.05f ? cfg.CoverEdgeSafeInset : 0.42f;
            const float maxEndpointGap = 0.85f;

            CoverNodeSpatialRecord bestNext = null;
            float bestEndpointDist = maxEndpointGap;
            bool enterAtP0 = true;

            for (int i = 0; i < found; i++)
            {
                CoverNodeSpatialRecord candidate = _queryScratch[i];
                if (candidate.CoverNodeId == _attachedNode.CoverNodeId || candidate.CoverHeightType == CoverAttachmentState.None)
                {
                    continue;
                }

                ResolveSegmentBounds(candidate, cfg, out Vector3 cp0, out Vector3 cp1, out _, out _, out _, out _);
                float dP0 = Vector3.Distance(currentEndpoint, cp0);
                float dP1 = Vector3.Distance(currentEndpoint, cp1);

                // Must share similar elevation (same floor)
                if (Mathf.Abs(candidate.Position.y - _attachedNode.Position.y) > 0.35f)
                {
                    continue;
                }

                if (dP0 < bestEndpointDist)
                {
                    bestEndpointDist = dP0;
                    bestNext = candidate;
                    enterAtP0 = true;
                }
                if (dP1 < bestEndpointDist)
                {
                    bestEndpointDist = dP1;
                    bestNext = candidate;
                    enterAtP0 = false;
                }
            }

            if (bestNext == null)
            {
                return false;
            }

            ResolveSegmentBounds(bestNext, cfg, out Vector3 np0, out Vector3 np1, out Vector3 nTan, out float nLen, out float nSMin, out float nSMax);
            float entryS = enterAtP0 ? nSMin : nSMax;
            Vector3 entryPos = np0 + nTan * entryS;
            entryPos.y = bestNext.Position.y;

            // Switch seamlessly without snapping height abruptly (smooth real-time stepped height adaptation!)
            _attachedNode = bestNext;
            _segP0 = np0;
            _segP1 = np1;
            _segTangent = nTan;
            _segLength = nLen;
            _currentS = entryS;
            CurrentCoverPosition = entryPos;
            CurrentCoverFacing = movingLeft ? CoverFacingDirection.Left : CoverFacingDirection.Right;
            return true;
        }

        private void UpdateDynamicCoverHeightMatching(
            LocomotionAndTraversalConfig cfg,
            float deltaTime,
            bool snapImmediately)
        {
            if (_attachedNode == null)
            {
                return;
            }

            float highMin = cfg.HighCoverMinHeight > 0.5f ? cfg.HighCoverMinHeight : 1.55f;
            float safetyMargin = cfg.CoverHeadSafetyMargin > 0.01f ? cfg.CoverHeadSafetyMargin : 0.12f;
            float minCompressedH = cfg.ProneCapsuleHeight > 0.25f ? cfg.ProneCapsuleHeight : 0.55f;

            // Sample exact local cover top height at current lateral position s
            float localHeight = SampleLocalCoverHeight(cfg);
            CurrentLocalCoverHeightMeters = localHeight;

            float targetCompressedHeight;
            if (localHeight >= highMin)
            {
                AttachmentState = CoverAttachmentState.HighCover;
                targetCompressedHeight = cfg.CapsuleHeight > 0.5f ? cfg.CapsuleHeight : 1.8f;
            }
            else
            {
                AttachmentState = CoverAttachmentState.LowCover;
                // Strictly keep highest head point at or below coverTopY - coverHeadSafetyMargin (ZERO protrusion!)
                float maxAllowedHeadY = Mathf.Max(minCompressedH, localHeight - safetyMargin);
                targetCompressedHeight = Mathf.Min(cfg.CapsuleCrouchHeight, maxAllowedHeadY);
            }

            if (snapImmediately || deltaTime <= 0f)
            {
                CurrentCompressedHeightMeters = targetCompressedHeight;
            }
            else
            {
                CurrentCompressedHeightMeters = Mathf.MoveTowards(CurrentCompressedHeightMeters, targetCompressedHeight, 4.2f * deltaTime);
            }
        }

        private float SampleLocalCoverHeight(LocomotionAndTraversalConfig cfg)
        {
            // 1. Authoritative Unity Physics top-surface raycast directly in front of s (adapts to stepped/sloped meshes!)
            if (_probeBackend is ICoverHeightProbeBackend heightProbe
                && heightProbe.TrySampleCoverTopY(CurrentCoverPosition, _attachedNode.CoverNormal, 3.0f, out float sampledTopY))
            {
                return Mathf.Max(0.45f, sampledTopY - CurrentCoverPosition.y);
            }

            // 2. Parametric height profile sampler (for stepped/sloped cover walls in headless/EditMode simulation)
            if (_attachedNode.LocalHeightSampler != null && _segLength > 0.01f)
            {
                float sNorm = Mathf.Clamp01(_currentS / _segLength);
                float sampled = _attachedNode.LocalHeightSampler(sNorm);
                if (sampled > 0.3f)
                {
                    return sampled;
                }
            }

            // 3. Explicit record cover height or fallback from CoverHeightType
            return ResolveRecordNominalHeight(_attachedNode, cfg);
        }

        private static float ResolveRecordNominalHeight(CoverNodeSpatialRecord node, LocomotionAndTraversalConfig cfg)
        {
            if (node.CoverHeightMeters > 0.3f)
            {
                return node.CoverHeightMeters;
            }

            return node.CoverHeightType == CoverAttachmentState.HighCover
                ? Mathf.Max(2.0f, cfg.HighCoverMinHeight + 0.45f)
                : 1.05f;
        }

        private static void ResolveSegmentBounds(
            CoverNodeSpatialRecord node,
            LocomotionAndTraversalConfig cfg,
            out Vector3 p0,
            out Vector3 p1,
            out Vector3 tangent,
            out float length,
            out float sMin,
            out float sMax)
        {
            Vector3 normal = new Vector3(node.CoverNormal.x, 0f, node.CoverNormal.z);
            if (normal.sqrMagnitude <= 0.0001f)
            {
                normal = Vector3.back;
            }
            normal.Normalize();

            // Right-hand tangent when the player faces INTO the cover wall (-normal):
            // Cross(Up, -normal) points to the player's RIGHT (holding D moves +tangent, holding A moves -tangent)
            Vector3 coverRight = Vector3.Cross(Vector3.up, -normal).normalized;

            Vector3 rawSeg = node.SegmentEnd - node.SegmentStart;
            rawSeg.y = 0f;
            if (rawSeg.sqrMagnitude > 0.04f)
            {
                // Orient P0 -> P1 along coverRight so +tangent ALWAYS aligns with Right (D)
                if (Vector3.Dot(rawSeg, coverRight) >= 0f)
                {
                    p0 = node.SegmentStart;
                    p1 = node.SegmentEnd;
                }
                else
                {
                    p0 = node.SegmentEnd;
                    p1 = node.SegmentStart;
                }
            }
            else
            {
                // Synthesize a clean 2.4m segment centered at legacy point cover nodes
                p0 = node.Position - coverRight * 1.2f;
                p1 = node.Position + coverRight * 1.2f;
            }

            Vector3 seg = p1 - p0;
            seg.y = 0f;
            length = Mathf.Max(0.1f, seg.magnitude);
            tangent = seg / length;

            float edgeInset = cfg.CoverEdgeSafeInset > 0.05f ? cfg.CoverEdgeSafeInset : 0.42f;
            sMin = Mathf.Min(edgeInset, length * 0.5f);
            sMax = Mathf.Max(sMin, length - edgeInset);
        }

        private CoverNodeSpatialRecord FindCoverNodeById(CoverNodeId id, float searchRadius)
        {
            int found = _spatialService.CoverNodes.QueryRadius(CurrentCoverPosition, searchRadius, _queryScratch);
            for (int i = 0; i < found; i++)
            {
                if (_queryScratch[i].CoverNodeId == id)
                {
                    return _queryScratch[i];
                }
            }
            return null;
        }

        private static float ComputeCameraRayAlignment(Vector3 rayOrigin, Vector3 normalizedRayDir, Vector3 targetPoint)
        {
            Vector3 toTarget = targetPoint - rayOrigin;
            float dist = toTarget.magnitude;
            if (dist <= 0.05f)
            {
                return -1f;
            }
            return Vector3.Dot(normalizedRayDir, toTarget / dist);
        }
    }
}
