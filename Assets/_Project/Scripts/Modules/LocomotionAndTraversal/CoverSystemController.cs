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
    /// Contextual Low/High Cover controller (GDO Section 2.1):
    /// - Queries spatially partitioned CoverNodes ONLY in cover-seek / active cover states.
    /// - Supports smooth, unbroken transitions between adjacent cover objects without exposing the character.
    /// - Supports controlled horizontal/vertical leaning (peek) gated by locational limb capabilities.
    /// </summary>
    public sealed class CoverSystemController : ICoverController
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly ITraversalProbeBackend _probeBackend;
        private readonly List<CoverNodeSpatialRecord> _queryScratch = new List<CoverNodeSpatialRecord>(16);

        private CoverNodeSpatialRecord _attachedNode;
        private CoverNodeSpatialRecord _transitionTargetNode;
        private Vector3 _transitionStartPos;
        private float _transitionElapsed;
        private float _leanBlend;

        public CoverAttachmentState AttachmentState { get; private set; }
        public CoverNodeId AttachedNodeId => _attachedNode != null ? _attachedNode.CoverNodeId : CoverNodeId.Invalid;
        public LeanDirection ActiveLean { get; private set; }
        public bool IsTransitioningBetweenCover => _transitionTargetNode != null;
        public float CoverTransitionProgress { get; private set; }
        public Vector3 CurrentCoverPosition { get; private set; }
        public Vector3 CurrentCoverNormal => _attachedNode != null ? _attachedNode.CoverNormal : Vector3.forward;
        public Vector3 CurrentLeanWorldOffset { get; private set; }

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
            float probeRadius = Mathf.Max(attachDist, cfg.CoverProbeRadius);

            int found = _spatialService.CoverNodes.QueryRadius(actorPosition, probeRadius, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            CoverNodeSpatialRecord best = null;
            float bestDistSqr = attachDist * attachDist;

            for (int i = 0; i < found; i++)
            {
                CoverNodeSpatialRecord candidate = _queryScratch[i];
                if (candidate.CoverHeightType == CoverAttachmentState.None)
                {
                    continue;
                }

                float distSqr = (candidate.Position - actorPosition).sqrMagnitude;
                if (distSqr <= bestDistSqr)
                {
                    // Optional physics geometry validation when a physics backend is present
                    if (_probeBackend != null)
                    {
                        Vector3 toCover = candidate.Position - actorPosition;
                        if (toCover.sqrMagnitude > 0.01f
                            && !_probeBackend.IsPathClear(
                                actorPosition + Vector3.up * 0.35f,
                                actorPosition + Vector3.up * 1.1f,
                                0.25f,
                                toCover.normalized,
                                Mathf.Max(0f, toCover.magnitude - 0.3f)))
                        {
                            continue;
                        }
                    }

                    bestDistSqr = distSqr;
                    best = candidate;
                }
            }

            if (best == null)
            {
                return false;
            }

            _attachedNode = best;
            _transitionTargetNode = null;
            CoverTransitionProgress = 0f;
            AttachmentState = best.CoverHeightType;
            ActiveLean = LeanDirection.None;
            _leanBlend = 0f;
            Vector3 snappedPos = best.Position;
            if (_probeBackend != null)
            {
                float height = best.CoverHeightType == CoverAttachmentState.LowCover ? cfg.CapsuleCrouchHeight : cfg.CapsuleHeight;
                snappedPos = _probeBackend.ResolveCapsuleDepenetration(snappedPos, cfg.CapsuleRadius, height, cfg.CapsuleSkinWidth);
            }
            CurrentCoverPosition = snappedPos;
            CurrentLeanWorldOffset = Vector3.zero;
            return true;
        }

        public bool TryBeginAdjacentCoverTransition(Vector3 desiredWorldDirection)
        {
            if (_attachedNode == null || IsTransitioningBetweenCover || desiredWorldDirection.sqrMagnitude <= 0.01f)
            {
                return false;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;
            float maxTransDist = cfg.CoverTransitionMaxDistance;
            int found = _spatialService.CoverNodes.QueryRadius(_attachedNode.Position, maxTransDist, _queryScratch);
            if (found == 0)
            {
                return false;
            }

            Vector3 dirNorm = new Vector3(desiredWorldDirection.x, 0f, desiredWorldDirection.z).normalized;
            CoverNodeSpatialRecord bestTarget = null;
            float bestScore = float.MinValue;

            for (int i = 0; i < found; i++)
            {
                CoverNodeSpatialRecord candidate = _queryScratch[i];
                if (candidate.CoverNodeId == _attachedNode.CoverNodeId || candidate.CoverHeightType == CoverAttachmentState.None)
                {
                    continue;
                }

                Vector3 delta = candidate.Position - _attachedNode.Position;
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
                }
            }

            if (bestTarget == null)
            {
                return false;
            }

            _transitionTargetNode = bestTarget;
            _transitionStartPos = CurrentCoverPosition;
            _transitionElapsed = 0f;
            CoverTransitionProgress = 0f;
            ActiveLean = LeanDirection.None;
            CurrentLeanWorldOffset = Vector3.zero;
            return true;
        }

        public void TickCover(float deltaTime, out Vector3 desiredActorPosition)
        {
            if (_attachedNode == null)
            {
                desiredActorPosition = CurrentCoverPosition;
                return;
            }

            LocomotionAndTraversalConfig cfg = _configProvider.Current.LocomotionAndTraversal;

            if (_transitionTargetNode != null)
            {
                float duration = Mathf.Max(0.05f, cfg.CoverTransitionDurationSeconds);
                _transitionElapsed += deltaTime;
                CoverTransitionProgress = Mathf.Clamp01(_transitionElapsed / duration);

                // Smoothstep curve for unbroken low-profile cover-to-cover transition clamped against solid geometry
                float t = CoverTransitionProgress * CoverTransitionProgress * (3f - 2f * CoverTransitionProgress);
                Vector3 targetLerp = Vector3.Lerp(_transitionStartPos, _transitionTargetNode.Position, t);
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

                if (CoverTransitionProgress >= 1f)
                {
                    _attachedNode = _transitionTargetNode;
                    AttachmentState = _attachedNode.CoverHeightType;
                    Vector3 finalNodePos = _attachedNode.Position;
                    if (_probeBackend != null)
                    {
                        float h = AttachmentState == CoverAttachmentState.LowCover ? cfg.CapsuleCrouchHeight : cfg.CapsuleHeight;
                        finalNodePos = _probeBackend.ResolveCapsuleDepenetration(finalNodePos, cfg.CapsuleRadius, h, cfg.CapsuleSkinWidth);
                    }
                    CurrentCoverPosition = finalNodePos;
                    _transitionTargetNode = null;
                    CoverTransitionProgress = 0f;
                }

                desiredActorPosition = CurrentCoverPosition;
                return;
            }

            // Update smooth lean offset when peeking out of cover
            float targetLeanBlend = ActiveLean != LeanDirection.None ? 1f : 0f;
            float leanSpeed = 1f / Mathf.Max(0.05f, cfg.LeanTransitionDurationSeconds);
            _leanBlend = Mathf.MoveTowards(_leanBlend, targetLeanBlend, leanSpeed * deltaTime);

            Vector3 leanOffset = Vector3.zero;
            if (_leanBlend > 0.001f && ActiveLean != LeanDirection.None)
            {
                Vector3 right = Vector3.Cross(Vector3.up, _attachedNode.CoverNormal).normalized;
                switch (ActiveLean)
                {
                    case LeanDirection.Left:
                        leanOffset = -right * (cfg.LeanHorizontalOffset * _leanBlend);
                        break;
                    case LeanDirection.Right:
                        leanOffset = right * (cfg.LeanHorizontalOffset * _leanBlend);
                        break;
                    case LeanDirection.Up:
                        leanOffset = Vector3.up * (cfg.LeanVerticalOffset * _leanBlend);
                        break;
                }
            }

            CurrentLeanWorldOffset = leanOffset;
            Vector3 desired = CurrentCoverPosition + leanOffset;
            if (_probeBackend != null && leanOffset.sqrMagnitude > 0.0001f)
            {
                float h = AttachmentState == CoverAttachmentState.LowCover ? cfg.CapsuleCrouchHeight : cfg.CapsuleHeight;
                SweptCapsuleMoveResult leanRes = _probeBackend.MoveAndSlideCapsule(
                    CurrentCoverPosition,
                    leanOffset,
                    Vector3.zero,
                    cfg.CapsuleRadius,
                    h,
                    cfg.CapsuleSkinWidth,
                    cfg.MaxCollisionSlideIterations,
                    cfg.MaxSlopeAngleDegrees);
                desired = leanRes.FinalPosition;
                CurrentLeanWorldOffset = desired - CurrentCoverPosition;
            }
            desiredActorPosition = desired;
        }

        public void DetachCover()
        {
            _attachedNode = null;
            _transitionTargetNode = null;
            AttachmentState = CoverAttachmentState.None;
            ActiveLean = LeanDirection.None;
            CoverTransitionProgress = 0f;
            _leanBlend = 0f;
            CurrentLeanWorldOffset = Vector3.zero;
        }

        public bool TrySetLean(LeanDirection direction, MechanicalCapabilityFlags allowedCapabilities)
        {
            if (_attachedNode == null || IsTransitioningBetweenCover)
            {
                return false;
            }

            if (direction == LeanDirection.None)
            {
                ActiveLean = LeanDirection.None;
                return true;
            }

            if ((allowedCapabilities & MechanicalCapabilityFlags.CoverLean) == 0)
            {
                return false;
            }

            switch (direction)
            {
                case LeanDirection.Left:
                    if (!_attachedNode.SupportsLeftLean) return false;
                    break;
                case LeanDirection.Right:
                    if (!_attachedNode.SupportsRightLean) return false;
                    break;
                case LeanDirection.Up:
                    // Vertical peek is available over Low Cover nodes supporting upward lean
                    if (AttachmentState != CoverAttachmentState.LowCover || !_attachedNode.SupportsUpLean) return false;
                    break;
            }

            ActiveLean = direction;
            return true;
        }
    }
}
