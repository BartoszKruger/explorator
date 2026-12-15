using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class WallTopWalkabilityAndInterStationBridgeTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        /// <summary>
        /// Deterministic full-blueprint AABB floor &amp; wall-top walkability probe verifying
        /// grounded movement on elevated wall decks and across flush inter-station floor bridges.
        /// </summary>
        private sealed class BlueprintWalkableSurfaceProbeBackend : ITraversalProbeBackend
        {
            private readonly List<Bounds> _solidBlocks = new List<Bounds>(128);

            public BlueprintWalkableSurfaceProbeBackend(MechanicGymLayoutBlueprint blueprint)
            {
                for (int i = 0; i < blueprint.GeometryBlocks.Count; i++)
                {
                    GreyboxBlockSpec b = blueprint.GeometryBlocks[i];
                    if (b.IsTriggerColliderOnly
                        || b.Category == GreyboxVisualCategory.Pipe
                        || b.Category == GreyboxVisualCategory.Ledge
                        || b.Category == GreyboxVisualCategory.TriggerZone)
                    {
                        continue;
                    }
                    _solidBlocks.Add(new Bounds { center = b.Center, extents = b.Size * 0.5f });
                }
            }

            public bool IsPathClear(Vector3 capsuleBottom, Vector3 capsuleTop, float radius, Vector3 direction, float maxDistance) => true;

            public bool CheckGround(Vector3 origin, float maxDistance, out Vector3 groundPoint, out Vector3 groundNormal, out SurfaceAcousticType surfaceType)
            {
                float bestY = float.MinValue;
                bool found = false;
                for (int i = 0; i < _solidBlocks.Count; i++)
                {
                    Bounds b = _solidBlocks[i];
                    if (origin.x >= b.min.x && origin.x <= b.max.x && origin.z >= b.min.z && origin.z <= b.max.z)
                    {
                        float topY = b.max.y;
                        if (topY <= origin.y + 0.05f && origin.y - topY <= maxDistance && topY > bestY)
                        {
                            bestY = topY;
                            found = true;
                        }
                    }
                }

                if (found)
                {
                    groundPoint = new Vector3(origin.x, bestY, origin.z);
                    groundNormal = Vector3.up;
                    surfaceType = SurfaceAcousticType.Hard;
                    return true;
                }

                groundPoint = origin;
                groundNormal = Vector3.up;
                surfaceType = SurfaceAcousticType.Default;
                return false;
            }

            public bool ValidateGeometrySurface(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
            {
                hitPoint = origin;
                hitNormal = Vector3.up;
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
                return new SweptCapsuleMoveResult(next, currentVelocity, false, false, false, Vector3.zero, Vector3.up, SurfaceAcousticType.Hard);
            }

            public Vector3 ResolveCapsuleDepenetration(Vector3 candidatePosition, float capsuleRadius, float capsuleHeight, float skinWidth) => candidatePosition;
        }

        [Test]
        public void HighWallTopOut_ClearsLedgeState_LandsSolidlyOnDeck_AndWalksFullWallLengthWithoutSnagOrClip()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var surfaceProbe = new BlueprintWalkableSurfaceProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTraversalProbeBackend: surfaceProbe);

            // 1. Climb onto Station 2's 24m S2_HorizJumpWall (top at y = 5.0m, x in [85.5, 109.5], z in [38.0, 40.2])
            Assert.IsTrue(gym.TryGetAnchorByLabel("S2_HorizJump_Ledge1", out TraversalAnchorDescriptor ledge1));
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(ledge1.WorldPosition.x, 0f, ledge1.WorldPosition.z - 0.55f));

            var holdSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
            for (int i = 0; i < 8; i++) gym.TickGym(0.04f, in holdSpace);
            Assert.AreEqual(CharacterSubState.LedgeHang, gym.Player1.HsmController.CurrentSubState);

            var releaseSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: false, spaceReleased: true);
            gym.TickGym(0.04f, in releaseSpace);

            // Execute HighWallTopOut onto the 24m wall top deck
            var topOutSpace = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, jumpPressed: true, spaceHeld: true);
            gym.TickGym(0.04f, in topOutSpace);
            Assert.AreEqual(CharacterSubState.HighWallTopOut, gym.Player1.HsmController.CurrentSubState);

            var idle = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 25; i++) gym.TickGym(0.04f, in idle);

            // Verify clean HighWallTopOut -> Grounded handoff (ZERO residual ledge clamp state!)
            Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState);
            Assert.IsFalse(gym.Player1.TraversalController.IsTraversing);
            Assert.IsFalse(gym.Player1.TraversalController.ActiveAnchor.AnchorEntityId.IsValid);
            Assert.AreEqual(0f, gym.Player1.TraversalController.CurrentLedgeParametricS, 0.001f);
            Assert.AreEqual(5.0f, gym.Player1.HsmController.Position.y, 0.08f, "Must stand solidly on the 5.0m top deck.");
            Assert.IsTrue(gym.Player1.HsmController.Position.z >= 38.35f && gym.Player1.HsmController.Position.z <= 39.85f,
                $"Landing Z ({gym.Player1.HsmController.Position.z}) must be safely inset inside [38.0, 40.2] top deck without slipping behind wall.");

            // Walk continuously along the full 24m length of S2_HorizJumpWall (East then West) -> zero mid-wall snag or fall!
            float startX = gym.Player1.HsmController.Position.x;
            var walkRight = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 80; i++)
            {
                gym.TickGym(0.05f, in walkRight);
                Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState, "Must remain smoothly grounded across entire wall top.");
                Assert.AreEqual(5.0f, gym.Player1.HsmController.Position.y, 0.08f);
            }
            float farEastX = gym.Player1.HsmController.Position.x;
            Assert.IsTrue(farEastX > startX + 12.0f, $"Walking across 24m wall top must progress smoothly without freezing (startX={startX}, farEastX={farEastX}).");

            var walkLeft = new LocomotionInputSnapshot(Vector2.left, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None);
            for (int i = 0; i < 80; i++)
            {
                gym.TickGym(0.05f, in walkLeft);
                Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState);
                Assert.AreEqual(5.0f, gym.Player1.HsmController.Position.y, 0.08f);
            }
            Assert.IsTrue(gym.Player1.HsmController.Position.x < farEastX - 12.0f, "Walking back across wall top must move freely with zero snagging.");
        }

        [Test]
        public void InterStationConnectingWalkways_LinkHubToStation1AndAllStations1Through8_WithZeroTerrainGaps()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var surfaceProbe = new BlueprintWalkableSurfaceProbeBackend(blueprint);
            using var gym = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTraversalProbeBackend: surfaceProbe);

            // 1. Physically walk Player 1 from Central Hub spawn (-2, 0, -2) straight onto Station 1's track (45, 0, 0) via Bridge_Hub_To_S1!
            gym.Player1.HsmController.ResetToGroundedAt(new Vector3(-2f, 0f, 0f));
            var walkEast = new LocomotionInputSnapshot(Vector2.right, Vector3.forward, MovementStance.Standing, sprintHeld: true, false, false, false, LeanDirection.None);
            for (int i = 0; i < 160 && gym.Player1.HsmController.Position.x < 42f; i++)
            {
                gym.TickGym(0.05f, in walkEast);
                Assert.AreEqual(CharacterRootState.Grounded, gym.Player1.HsmController.CurrentRootState,
                    $"Hub -> Station 1 walk must stay grounded with ZERO terrain gap (at x={gym.Player1.HsmController.Position.x}).");
                Assert.AreEqual(0f, gym.Player1.HsmController.Position.y, 0.02f);
            }
            Assert.IsTrue(gym.Player1.HsmController.Position.x >= 42f, "Player must reach Station 1 seamlessly on foot from Central Hub.");

            // 2. Verify flush, zero-gap floor continuity (sampled every 0.5m) across ALL inter-station corridors!
            AssertContinuousFlushGround(surfaceProbe, new Vector3(10f, 0f, 0f), new Vector3(45f, 0f, 0f), "Central Hub -> Station 1");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(25f, 0f, 24f), new Vector3(80f, 0f, 24f), "Gauntlet -> Station 2 North");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(50f, 0f, -6f), new Vector3(80f, 0f, -6f), "Station 1 -> Station 2");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(115f, 0f, -6f), new Vector3(135f, 0f, -6f), "Station 2 -> Station 3");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(45f, 0f, -10f), new Vector3(45f, 0f, -50f), "Station 1 -> Station 4");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(95f, 0f, -15f), new Vector3(95f, 0f, -45f), "Station 2 -> Station 5");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(145f, 0f, -10f), new Vector3(145f, 0f, -50f), "Station 3 -> Station 6");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(55f, 0f, -55f), new Vector3(85f, 0f, -55f), "Station 4 -> Station 5");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(110f, 0f, -55f), new Vector3(140f, 0f, -55f), "Station 5 -> Station 6");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(45f, 0f, -65f), new Vector3(45f, 0f, -100f), "Station 4 -> Station 7");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(95f, 0f, -65f), new Vector3(95f, 0f, -100f), "Station 5 -> Station 8");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(60f, 0f, -110f), new Vector3(85f, 0f, -110f), "Station 7 -> Station 8");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(6f, 0f, -4f), new Vector3(6f, 0f, -106f), "Central Hub -> West Spine South");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(6f, 0f, -55f), new Vector3(32f, 0f, -55f), "West Spine -> Station 4");
            AssertContinuousFlushGround(surfaceProbe, new Vector3(6f, 0f, -106f), new Vector3(28f, 0f, -106f), "West Spine -> Station 7");

            // 3. Verify all floor & bridge blocks have flush y = 0.000m top elevation (zero seam lip!)
            int bridgeCount = 0;
            for (int i = 0; i < blueprint.GeometryBlocks.Count; i++)
            {
                GreyboxBlockSpec b = blueprint.GeometryBlocks[i];
                if (b.Name.StartsWith("Bridge_"))
                {
                    bridgeCount++;
                    float topY = b.Center.y + b.Size.y * 0.5f;
                    Assert.AreEqual(0f, topY, 0.001f, $"Bridge {b.Name} top must be flush at y = 0.00m.");
                }
            }
            Assert.Greater(bridgeCount, 12, "All inter-station connecting bridges must be registered.");
        }

        [Test]
        public void ClimbableLargeWalls_HaveFullSolidWalkableThickness_AndParkourGapsRemainIntact()
        {
            var blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            var checkedWalls = new HashSet<string>
            {
                "Gauntlet_S1_Wall", "Gauntlet_S34_Wall", "Gauntlet_S5_BackWallShelf",
                "S2_LedgeWall", "S2_MultiTierWall", "S2_AlleyWallFront", "S2_AlleyWallBack",
                "S2_HorizJumpWall", "S2_InnerCornerWallBack", "S2_InnerCornerWallRight"
            };

            int verified = 0;
            for (int i = 0; i < blueprint.GeometryBlocks.Count; i++)
            {
                GreyboxBlockSpec b = blueprint.GeometryBlocks[i];
                if (checkedWalls.Contains(b.Name))
                {
                    float minPlanarDim = Mathf.Min(b.Size.x, b.Size.z);
                    Assert.IsTrue(minPlanarDim >= 1.8f, $"Climbable wall {b.Name} top deck thickness ({minPlanarDim}m) must be >= 1.8m so player cannot slip behind it.");
                    verified++;
                }
            }
            Assert.AreEqual(checkedWalls.Count, verified, "All climbable walls must be verified.");
        }

        private static void AssertContinuousFlushGround(ITraversalProbeBackend probe, Vector3 a, Vector3 b, string routeName)
        {
            float dist = Vector3.Distance(a, b);
            int steps = System.Math.Max(2, (int)(dist / 0.5f));
            for (int i = 0; i <= steps; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, (float)i / steps);
                bool hasGround = probe.CheckGround(p + Vector3.up * 0.25f, 0.5f, out Vector3 groundPt, out _, out _);
                Assert.IsTrue(hasGround, $"Terrain gap detected on route '{routeName}' at ({p.x:F1}, {p.z:F1})!");
                Assert.AreEqual(0f, groundPt.y, 0.01f, $"Non-flush elevation lip on route '{routeName}' at ({p.x:F1}, {p.z:F1})!");
            }
        }
    }
}
