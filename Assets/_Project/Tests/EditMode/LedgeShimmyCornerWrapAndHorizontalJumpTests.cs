using System.Collections.Generic;
using System.IO;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class LedgeShimmyCornerWrapAndHorizontalJumpTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        /// <summary>
        /// Deterministic swept-capsule vs solid-AABB obstacle probe backed directly by
        /// <see cref="MechanicGymLayoutBlueprint.GeometryBlocks"/>, validating real Station 2
        /// corner walls, solid partition blockers, and backing-wall filtering without Unity PlayMode.
        /// </summary>
        private sealed class BlueprintAabbLedgeProbeBackend : ILedgeObstacleProbeBackend
        {
            private readonly List<Bounds> _solidWalls = new List<Bounds>(64);

            public BlueprintAabbLedgeProbeBackend(MechanicGymLayoutBlueprint blueprint)
            {
                for (int i = 0; i < blueprint.GeometryBlocks.Count; i++)
                {
                    GreyboxBlockSpec block = blueprint.GeometryBlocks[i];
                    if (block.IsTriggerColliderOnly
                        || block.Category == GreyboxVisualCategory.Pipe
                        || block.Category == GreyboxVisualCategory.Ledge
                        || block.Category == GreyboxVisualCategory.Floor
                        || block.Category == GreyboxVisualCategory.TriggerZone)
                    {
                        continue;
                    }

                    _solidWalls.Add(new Bounds { center = block.Center, extents = block.Size * 0.5f });
                }
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance)
            {
                if (maxDistance <= 0.001f) return true;
                Vector3 dir = direction.normalized;
                float minY = Mathf.Min(capsuleBottom.y, capsuleTop.y) - radius;
                float maxY = Mathf.Max(capsuleBottom.y, capsuleTop.y) + radius;
                return !IntersectsAnySolidWall(capsuleBottom, dir, maxDistance, radius, minY, maxY, Vector3.zero, ignoreBackingWall: false, out _);
            }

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
                if (checkDistance <= 0.001f || shimmyDirection.sqrMagnitude <= 0.0001f) return false;

                Vector3 dir = new Vector3(shimmyDirection.x, 0f, shimmyDirection.z).normalized;
                float checkRadius = Mathf.Max(0.14f, capsuleRadius * 0.78f);
                float minY = actorFeetPosition.y + 0.25f;
                float maxY = actorFeetPosition.y + capsuleHeight - 0.15f;

                if (IntersectsAnySolidWall(actorFeetPosition, dir, checkDistance + 0.06f, checkRadius, minY, maxY, backingWallNormal, ignoreBackingWall: true, out float hitDist))
                {
                    safeAdvanceDistance = Mathf.Max(0f, hitDist - 0.05f);
                    return true;
                }

                return false;
            }

            public bool IsCornerWrapArcClear(
                Vector3 fromFeetPosition,
                Vector3 cornerPivotFeetPosition,
                Vector3 toFeetPosition,
                float capsuleRadius,
                float capsuleHeight)
            {
                float checkRadius = Mathf.Max(0.14f, capsuleRadius * 0.76f);
                float minY = Mathf.Min(fromFeetPosition.y, toFeetPosition.y) + 0.25f;
                float maxY = Mathf.Max(fromFeetPosition.y, toFeetPosition.y) + capsuleHeight - 0.18f;

                if (!IsSegmentClear(fromFeetPosition, cornerPivotFeetPosition, checkRadius, minY, maxY))
                {
                    return false;
                }

                if (!IsSegmentClear(cornerPivotFeetPosition, toFeetPosition, checkRadius, minY, maxY))
                {
                    return false;
                }

                return !OverlapsAnySolidWall(toFeetPosition, checkRadius, minY, maxY);
            }

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                groundPoint = new Vector3(origin.x, 0f, origin.z);
                groundNormal = Vector3.up;
                surfaceType = SurfaceAcousticType.Hard;
                return origin.y <= maxDistance;
            }

            public bool ValidateGeometrySurface(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
            {
                hitPoint = origin;
                hitNormal = Vector3.back;
                return false;
            }

            public bool TryDetectHighWallMantle(
                Vector3 actorPosition, Vector3 forwardDirection, float capsuleRadius, float standingHeight, float crouchHeight,
                float skinWidth, float minClimbHeight, float maxClimbHeight, float forwardProbeDistance, float landingForwardInset,
                out HighWallMantleCandidate candidate)
            {
                candidate = default;
                return false;
            }

            public SweptCapsuleMoveResult MoveAndSlideCapsule(
                Vector3 startPosition, Vector3 displacement, Vector3 currentVelocity, float capsuleRadius, float capsuleHeight,
                float skinWidth, int maxIterations, float maxSlopeAngleDegrees)
            {
                Vector3 next = startPosition + displacement;
                if (next.y < 0f) next.y = 0f;
                return new SweptCapsuleMoveResult(next, currentVelocity, false, next.y <= 0.001f, false, Vector3.zero, Vector3.up, SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => candidatePosition;

            private bool IsSegmentClear(Vector3 a, Vector3 b, float radius, float minY, float maxY)
            {
                Vector3 delta = b - a;
                float dist = delta.magnitude;
                if (dist <= 0.01f) return !OverlapsAnySolidWall(a, radius, minY, maxY);
                return !IntersectsAnySolidWall(a, delta / dist, dist, radius, minY, maxY, Vector3.zero, ignoreBackingWall: false, out _);
            }

            private bool OverlapsAnySolidWall(Vector3 pos, float radius, float minY, float maxY)
            {
                for (int i = 0; i < _solidWalls.Count; i++)
                {
                    Bounds b = _solidWalls[i];
                    if (maxY < b.min.y || minY > b.max.y) continue;
                    if (pos.x + radius > b.min.x && pos.x - radius < b.max.x
                        && pos.z + radius > b.min.z && pos.z - radius < b.max.z)
                    {
                        return true;
                    }
                }
                return false;
            }

            private bool IntersectsAnySolidWall(
                Vector3 origin,
                Vector3 dir,
                float maxDist,
                float radius,
                float minY,
                float maxY,
                Vector3 backingNormal,
                bool ignoreBackingWall,
                out float closestHitDist)
            {
                closestHitDist = maxDist;
                bool hitAny = false;
                Vector3 flatBacking = new Vector3(backingNormal.x, 0f, backingNormal.z);
                if (flatBacking.sqrMagnitude > 0.0001f) flatBacking.Normalize();

                int steps = 12;
                for (int s = 1; s <= steps; s++)
                {
                    float d = (maxDist * s) / steps;
                    Vector3 sample = origin + dir * d;
                    for (int i = 0; i < _solidWalls.Count; i++)
                    {
                        Bounds b = _solidWalls[i];
                        if (maxY < b.min.y || minY > b.max.y) continue;

                        if (sample.x + radius > b.min.x && sample.x - radius < b.max.x
                            && sample.z + radius > b.min.z && sample.z - radius < b.max.z)
                        {
                            // Determine approximate hit face normal to apply backing-wall filter accurately
                            Vector3 hitNormal = ComputeExitNormalXZ(origin, b);
                            if (ignoreBackingWall && flatBacking.sqrMagnitude > 0.0001f)
                            {
                                if (Vector3.Dot(hitNormal, flatBacking) > 0.45f) continue;
                                if (Vector3.Dot(hitNormal, new Vector3(dir.x, 0f, dir.z).normalized) >= -0.55f) continue;
                            }

                            closestHitDist = Mathf.Max(0f, (maxDist * (s - 1)) / steps);
                            hitAny = true;
                            return true;
                        }
                    }
                }

                return hitAny;
            }

            private static Vector3 ComputeExitNormalXZ(Vector3 point, Bounds b)
            {
                float dxMin = Mathf.Abs(point.x - b.min.x);
                float dxMax = Mathf.Abs(point.x - b.max.x);
                float dzMin = Mathf.Abs(point.z - b.min.z);
                float dzMax = Mathf.Abs(point.z - b.max.z);
                float m = Mathf.Min(Mathf.Min(dxMin, dxMax), Mathf.Min(dzMin, dzMax));
                if (m == dxMin) return Vector3.left;
                if (m == dxMax) return Vector3.right;
                if (m == dzMin) return Vector3.back;
                return Vector3.forward;
            }
        }

        [Test]
        public void OuterConvexCornerPillar_ShimmyWrapsSeamlesslyRightToFrontToLeftAndBack_WithCoopSyncAndIK()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var aabbProbe = new BlueprintAabbLedgeProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTraversalProbeBackend: aabbProbe);

            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_OuterCorner_RightLedge", out TraversalAnchorDescriptor rightLedge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_OuterCorner_FrontLedge", out TraversalAnchorDescriptor frontLedge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_OuterCorner_LeftLedge", out TraversalAnchorDescriptor leftLedge));

            // Grab S2_OuterCorner_RightLedge (facing West into pillar; A shimmies South toward front corner)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(rightLedge.WorldPosition.x + 0.55f, 0f, rightLedge.WorldPosition.z));
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.left, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);
            Assert.AreEqual(rightLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // Continuously hold A (shimmy Left) -> seamlessly wraps Right Ledge -> Front Ledge -> Left Ledge!
            var shimmyLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.left, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            bool sawCornerWrapState = false;
            bool reachedFrontLedge = false;
            bool reachedLeftLedge = false;

            var palette = new HumanoidRigMaterialPalette();
            ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create("P1_CornerWrapAnim", HumanoidVisualRole.Player1, palette);
            var animator = new HumanoidProceduralAnimator(rig);
            bool verifiedWrapIk = false;

            try
            {
                for (int i = 0; i < 160; i++)
                {
                    gym.TickGym(0.05f, in shimmyLeft);
                    if (gym.Player1.HsmController.CurrentSubState == CharacterSubState.LedgeCornerWrap)
                    {
                        sawCornerWrapState = true;
                        TraversalReplicationState rep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
                        Assert.AreEqual(CharacterSubState.LedgeCornerWrap, rep.SubState, "LedgeCornerWrap must replicate cleanly in 2P Co-op.");

                        var animIn = new HumanoidAnimationInput
                        {
                            WorldPosition = gym.Player1.HsmController.Position,
                            WorldRotation = gym.Player1.HsmController.Rotation,
                            RootState = CharacterRootState.Traversal,
                            SubState = CharacterSubState.LedgeCornerWrap,
                            NormalizedActionProgress = gym.Player1.HsmController.NormalizedActionProgress,
                            IkAnchorWorldPosition = gym.Player1.HsmController.ActiveIkAnchorPosition,
                            VitalState = AgentVitalState.Active,
                            IsPlayerCharacter = true
                        };
                        animator.Evaluate(in animIn, 0.05f);
                        if (animator.UsedHandIkLastUpdate && animator.UsedFootIkLastUpdate) verifiedWrapIk = true;
                    }

                    if (gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId == frontLedge.AnchorEntityId) reachedFrontLedge = true;
                    if (gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId == leftLedge.AnchorEntityId)
                    {
                        reachedLeftLedge = true;
                        break;
                    }
                }
            }
            finally
            {
                Object.DestroyImmediate(rig.RootObject);
            }

            Assert.IsTrue(sawCornerWrapState, "Outer corner transition must enter LedgeCornerWrap sub-state.");
            Assert.IsTrue(verifiedWrapIk, "LedgeCornerWrap must drive both Hand & Foot IK cleanly.");
            Assert.IsTrue(reachedFrontLedge, "Must wrap seamlessly from Right Ledge onto Front Ledge without dropping.");
            Assert.IsTrue(reachedLeftLedge, "Continuing A must wrap seamlessly from Front Ledge onto Left Ledge.");

            // Reverse to D (shimmy Right) -> wraps cleanly back from Left Ledge -> Front Ledge!
            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.right, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            bool wrappedBackToFront = false;
            for (int i = 0; i < 120; i++)
            {
                gym.TickGym(0.05f, in shimmyRight);
                if (gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId == frontLedge.AnchorEntityId)
                {
                    wrappedBackToFront = true;
                    break;
                }
            }
            Assert.IsTrue(wrappedBackToFront, "Reversing shimmy (D) must wrap back around outer corner onto Front Ledge.");
        }

        [Test]
        public void InnerConcaveCornerWall_ShimmyWrapsSeamlesslyBetweenPerpendicularWalls_AndBack()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var aabbProbe = new BlueprintAabbLedgeProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: aabbProbe);

            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_InnerCorner_BackLedge", out TraversalAnchorDescriptor backLedge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_InnerCorner_RightWallLedge", out TraversalAnchorDescriptor rightWallLedge));

            // Grab S2_InnerCorner_BackLedge and hold D (shimmy East into the 90-degree concave corner)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(backLedge.WorldPosition.x, 0f, backLedge.WorldPosition.z - 0.55f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(backLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            bool wrappedInnerCorner = false;
            for (int i = 0; i < 100; i++)
            {
                gym.TickGym(0.05f, in shimmyRight);
                if (gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId == rightWallLedge.AnchorEntityId)
                {
                    wrappedInnerCorner = true;
                    break;
                }
            }
            Assert.IsTrue(wrappedInnerCorner, "Shimmying D into unobstructed inner 90-degree corner must wrap onto perpendicular wall ledge.");

            // Hold A (shimmy Left) -> wraps cleanly back onto BackLedge
            var shimmyLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.right, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            bool wrappedBack = false;
            for (int i = 0; i < 100; i++)
            {
                gym.TickGym(0.05f, in shimmyLeft);
                if (gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId == backLedge.AnchorEntityId)
                {
                    wrappedBack = true;
                    break;
                }
            }
            Assert.IsTrue(wrappedBack, "Shimmying A back into inner corner must wrap seamlessly onto the original ledge.");
        }

        [Test]
        public void ObstructedCornerWall_SolidPartitionBlocksWrap_AndClampsSafelyWithoutClipping()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var aabbProbe = new BlueprintAabbLedgeProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath, customTraversalProbeBackend: aabbProbe);

            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_ObstructedCorner_FrontLedge", out TraversalAnchorDescriptor frontLedge));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_ObstructedCorner_RightLedge", out TraversalAnchorDescriptor rightLedge));

            // Partition wall sits at o.x + [7.9, 8.5] = [102.9, 103.5]
            float partitionMinX = 95f + 7.9f;

            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(frontLedge.WorldPosition.x, 0f, frontLedge.WorldPosition.z - 0.55f));
            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(frontLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            // Shimmy D toward the obstructed corner for a sustained duration -> MUST clamp cleanly before partition wall & NEVER wrap!
            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            bool sawBlockedFlag = false;
            for (int i = 0; i < 90; i++)
            {
                gym.TickGym(0.05f, in shimmyRight);
                if (gym.Player1.TraversalController.LastCornerWrapBlockedByWall) sawBlockedFlag = true;
                Assert.AreNotEqual(CharacterSubState.LedgeCornerWrap, gym.Player1.HsmController.CurrentSubState, "Must NEVER wrap through a solid blocking partition wall.");
                Assert.IsTrue(gym.Player1.HsmController.Position.x < partitionMinX, $"Character must stay outside blocking wall X={partitionMinX}, got {gym.Player1.HsmController.Position.x}");
            }

            Assert.AreEqual(frontLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Must remain safely hanging on Front Ledge.");
            Assert.AreNotEqual(rightLedge.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);
            Assert.IsTrue(sawBlockedFlag, "Obstructed corner arc check must report solid-wall block.");
        }

        [Test]
        public void HorizontalLedgeJumpWall_DSpaceJumpsRight_ASpaceJumpsLeft_AcrossAllGaps_AndNeverMistakenlyTopsOut()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var aabbProbe = new BlueprintAabbLedgeProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTraversalProbeBackend: aabbProbe);

            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_HorizJump_Ledge1", out TraversalAnchorDescriptor l1));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_HorizJump_Ledge2", out TraversalAnchorDescriptor l2));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_HorizJump_Ledge3", out TraversalAnchorDescriptor l3));
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_HorizJump_Ledge4", out TraversalAnchorDescriptor l4));

            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            var shimmyRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            var shimmyLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            var jumpRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            var jumpLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);

            // Grab Ledge 1 -> shimmy right to edge (verifying zero snagging across entire 3.5m segment!)
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(l1.SegmentStart.x + 0.3f, 0f, l1.WorldPosition.z - 0.55f));
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(l1.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);
            gym.TickGym(0.04f, in releaseSpace);

            for (int i = 0; i < 65; i++) gym.TickGym(0.05f, in shimmyRight);
            var locoCfg = gym.Context.ConfigProvider.Current.LocomotionAndTraversal;
            float handSpan = Mathf.Max(locoCfg.LedgeEndSafeInset, locoCfg.CapsuleRadius + locoCfg.HandSpanHalfWidth);
            Assert.AreEqual(l1.SegmentEnd.x - handSpan, gym.Player1.HsmController.ActiveIkAnchorPosition.x, 0.08f, "Shimmy must clamp strictly at sMax = L - ledgeEndSafeInset with zero snagging or floating.");

            // D + Space across 1.2m Short Gap (Ledge 1 -> Ledge 2)
            gym.TickGym(0.04f, in jumpRight);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState, "D + Space must trigger LedgeHorizontalJump (never top-out).");
            TraversalReplicationState jumpRep = gym.Player1.HsmController.CaptureAuthoritativeState(gym.Context.Authority.CurrentSimulationTick);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, jumpRep.SubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(l2.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Must catch Ledge 2 across 1.2m Short Gap.");

            // Shimmy to right end of Ledge 2 -> D + Space across 2.2m Medium Gap (Ledge 2 -> Ledge 3)
            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in shimmyRight);
            gym.TickGym(0.04f, in jumpRight);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(l3.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Must catch Ledge 3 across 2.2m Medium Gap.");

            // Shimmy to right end of Ledge 3 -> D + Space across 3.1m Max Gap (Ledge 3 -> Ledge 4)
            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in shimmyRight);
            gym.TickGym(0.04f, in jumpRight);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(l4.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "Must catch Ledge 4 across 3.1m Max-Range Gap.");

            // At right end of Ledge 4 (NO ledge further right!), pressing D + Space MUST NOT trigger HighWallTopOut!
            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in shimmyRight);
            gym.TickGym(0.04f, in jumpRight);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState, "D + Space with no ledge to the right must NOT mistakenly trigger HighWallTopOut.");
            gym.TickGym(0.04f, in releaseSpace);

            // Now reverse ALL THE WAY BACK LEFT using A + Space: Ledge 4 -> Ledge 3 -> Ledge 2 -> Ledge 1!
            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in shimmyLeft);
            gym.TickGym(0.04f, in jumpLeft);
            Assert.AreEqual(CharacterSubState.LedgeHorizontalJump, gym.Player1.HsmController.CurrentSubState, "A + Space must jump LEFT across 3.1m gap.");
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(l3.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in shimmyLeft);
            gym.TickGym(0.04f, in jumpLeft);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(l2.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId);

            for (int i = 0; i < 70; i++) gym.TickGym(0.05f, in shimmyLeft);
            gym.TickGym(0.04f, in jumpLeft);
            for (int i = 0; i < 20; i++) gym.TickGym(0.04f, in idle);
            Assert.AreEqual(l1.AnchorEntityId, gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId, "A + Space must reliably jump all the way back to Ledge 1.");

            // Neutral Space (neither A/D/S held, no upper ledge) cleanly tops out onto the wall roof
            var neutralSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in neutralSpace);
            Assert.AreEqual(CharacterSubState.HighWallTopOut, gym.Player1.HsmController.CurrentSubState, "Neutral Space with no upper ledge must still execute HighWallTopOut.");
        }
    }
}
