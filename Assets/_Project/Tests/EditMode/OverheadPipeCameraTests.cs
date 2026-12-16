using System.Collections.Generic;
using System.IO;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.MechanicGym;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using NUnit.Framework;
using UnityEngine;

namespace Explorator.Tests.EditMode
{
    public sealed class OverheadPipeCameraTests
    {
        private static string BalanceJsonPath =>
            Path.Combine(Application.streamingAssetsPath, GameBalanceConfigProvider.DefaultRelativeJsonPath);

        private sealed class RoomFloorOnlyCameraBackend : IOtsCameraCollisionBackend
        {
            public bool SphereCastCamera(Vector3 origin, float radius, Vector3 direction, float maxDistance, out float hitDistance)
            {
                hitDistance = maxDistance;
                return false;
            }

            public bool RaycastAim(Vector3 origin, Vector3 direction, float maxDistance, out Vector3 hitPoint, out Vector3 hitNormal)
            {
                if (direction.y < -0.5f && origin.y > 0f)
                {
                    hitPoint = new Vector3(origin.x, 0f, origin.z);
                    hitNormal = Vector3.up;
                    return true;
                }
                hitPoint = origin + direction * maxDistance;
                hitNormal = -direction;
                return false;
            }
        }

        private sealed class CeilingOcclusionTagLosValidator : ITagLineOfSightValidator
        {
            private readonly float _ceilingY;
            public CeilingOcclusionTagLosValidator(float ceilingY) { _ceilingY = ceilingY; }

            public bool CanVisuallySpotTarget(Vector3 viewerEyePosition, Vector3 targetPosition)
            {
                // If eye anchor accidentally sat above ceiling/pipe, sightline would be blocked!
                return viewerEyePosition.y < _ceilingY;
            }
        }

        [Test]
        public void OverheadPipeCamera_AnchorsUnderneathPipe_BlendsSmoothly_AndNeverRisesAbovePipeAtAnyPitch()
        {
            using (var sim = new MechanicGymSimulationController(GameSessionMode.SinglePlayer, BalanceJsonPath))
            {
                OtsCameraAndReticleConfig camCfg = sim.Context.ConfigProvider.Current.OtsCameraAndReticle;
                var backend = new RoomFloorOnlyCameraBackend();
                var camRig = new OtsThirdPersonCameraRig(sim.Context.ConfigProvider, backend, initialYawDegrees: 0f, initialPitchDegrees: 15f);

                const float pipeCenterY = 3.20f;
                const float pipeRadius = 0.13f;
                float pipeUndersideY = pipeCenterY - pipeRadius; // 3.07m
                Vector3 charPosOnPipe = new Vector3(0f, pipeCenterY - 0.62f, 0f); // 2.58m

                // 1. Standard grounded camera starts at normal standing height
                camRig.EvaluateCameraTransform(new Vector3(0f, 0f, 0f), MovementStance.Standing, Vector3.zero, 0.02f);
                Assert.AreEqual(0f, camRig.OverheadPipeBlend, 0.001f);

                // 2. Mount overhead horizontal pipe -> smooth blend over OtsPipeCameraTransitionDurationSec
                var pipeCtx = new OverheadPipeCameraContext(pipeCenterY, pipeRadius, new Vector3(0f, pipeCenterY, 0f));
                camRig.EvaluateCameraTransform(charPosOnPipe, MovementStance.Standing, Vector3.zero, camCfg.OtsPipeCameraTransitionDurationSec * 0.4f, in pipeCtx);
                Assert.IsTrue(camRig.OverheadPipeBlend > 0.1f && camRig.OverheadPipeBlend < 0.9f,
                    $"Mounting overhead pipe must blend camera smoothly (got blend={camRig.OverheadPipeBlend:F2}).");

                // Complete mount transition
                for (int i = 0; i < 15; i++)
                {
                    camRig.EvaluateCameraTransform(charPosOnPipe, MovementStance.Standing, Vector3.zero, 0.03f, in pipeCtx);
                }
                Assert.AreEqual(1f, camRig.OverheadPipeBlend, 0.001f);
                Assert.AreEqual(pipeUndersideY - camCfg.OtsOverheadPipePivotDropOffset, camRig.ShoulderPivotPosition.y, 0.02f,
                    "Sub-pipe camera pivot must anchor cleanly below pipeUndersideY by OtsOverheadPipePivotDropOffset.");
                Assert.IsTrue(camRig.ShoulderPivotPosition.y < charPosOnPipe.y,
                    "Sub-pipe pivot must sit cleanly underneath the suspended character rig.");

                // 3. Hard upper-elevation clamp across EVERY pitch (-70..+75) & yaw (0..270)
                float maxAllowedY = pipeUndersideY - camCfg.OtsOverheadPipeMaxCeilingMargin + 0.001f;
                float[] testPitches = new float[] { -70f, -35f, 0f, 35f, 65f, 75f };
                float[] testYaws = new float[] { 0f, 90f, 180f, 270f };
                bool observedHardClamp = false;

                for (int y = 0; y < testYaws.Length; y++)
                {
                    for (int p = 0; p < testPitches.Length; p++)
                    {
                        camRig.SetYawPitch(testYaws[y], testPitches[p]);
                        camRig.EvaluateCameraTransform(charPosOnPipe, MovementStance.Standing, Vector3.zero, 0.02f, in pipeCtx);

                        Assert.IsTrue(camRig.CameraPosition.y <= maxAllowedY,
                            $"Camera Y ({camRig.CameraPosition.y:F3}) exceeded pipe clamp ({maxAllowedY:F3}) at yaw={testYaws[y]}, pitch={testPitches[p]}.");
                        Assert.IsTrue(camRig.CameraPosition.y >= camCfg.OtsProneMinFloorClearance - 0.001f,
                            "Sub-pipe camera must never clip beneath room floor.");
                        if (camRig.IsClampedBelowOverheadPipe) observedHardClamp = true;
                    }
                }
                Assert.IsTrue(observedHardClamp, "Steep downward look pitch must engage IsClampedBelowOverheadPipe so camera never rises above pipe.");

                // 4. Dismount overhead pipe -> smoothly blends back to 0 over OtsPipeCameraTransitionDurationSec
                OverheadPipeCameraContext noPipe = OverheadPipeCameraContext.None;
                camRig.EvaluateCameraTransform(new Vector3(0f, 1.5f, 0f), MovementStance.Standing, Vector3.zero, camCfg.OtsPipeCameraTransitionDurationSec * 0.4f, in noPipe);
                Assert.IsTrue(camRig.OverheadPipeBlend > 0.1f && camRig.OverheadPipeBlend < 0.9f,
                    "Dismounting overhead pipe must smoothly blend back to standard OTS camera.");

                for (int i = 0; i < 15; i++)
                {
                    camRig.EvaluateCameraTransform(Vector3.zero, MovementStance.Standing, Vector3.zero, 0.03f, in noPipe);
                }
                Assert.AreEqual(0f, camRig.OverheadPipeBlend, 0.001f);
            }
        }

        [Test]
        public void OverheadPipeRecon_SubPipeEyeAnchor_SupportsDirectSightMinimapAndManualTaggingBelow()
        {
            // Pipe center is at 2.95m (underside ~2.82m), ceiling beam above sits at ~3.10m+
            var ceilingLos = new CeilingOcclusionTagLosValidator(ceilingY: 3.10f);
            using (var sim = new MechanicGymSimulationController(GameSessionMode.TwoPlayerCoop, BalanceJsonPath, customTagLosValidator: ceilingLos))
            {
                Assert.IsTrue(sim.TryGetAnchorByLabel("S2_CeilingPipeHang", out TraversalAnchorDescriptor overheadPipe));
                Assert.IsTrue(sim.TryGetAgentByLabel("S2_UnderPipePatrol", out ManagedGymAgent guardBelow));

                // Mount Player 1 directly onto Station 2's overhead ceiling pipe above the patrol route
                Vector3 underPipePos = new Vector3(overheadPipe.WorldPosition.x, overheadPipe.WorldPosition.y - 1.2f, overheadPipe.WorldPosition.z);
                sim.Player1.HsmController.ResetToGroundedAt(underPipePos);
                var holdSpaceMount = new LocomotionInputSnapshot(Vector2.zero, Vector3.forward, MovementStance.Standing, false, false, false, false, LeanDirection.None, spaceHeld: true);
                for (int i = 0; i < 15; i++)
                {
                    sim.TickGym(0.02f, in holdSpaceMount);
                    if (sim.Player1.TraversalController.ActiveTraversalMode == TraversalMode.HorizontalPipeHang) break;
                }

                Assert.IsTrue(sim.Player1.TraversalController.ActiveTraversalMode == TraversalMode.HorizontalPipeHang, "Player 1 must attach to Station 2 overhead horizontal pipe.");
                Vector3 eyePos = sim.Player1.HsmController.VisualPerceptionTargetPosition;
                Assert.IsTrue(eyePos.y < overheadPipe.WorldPosition.y - 0.10f,
                    $"Sub-pipe eye anchor ({eyePos.y:F2}m) must sit strictly below overhead pipe ({overheadPipe.WorldPosition.y:F2}m) so ceiling never occludes sight.");

                // Aim OTS sub-pipe camera downward at patrolling guard below
                Vector3 guardTarget = guardBelow.Controller.WorldPosition + Vector3.up * 1.25f;
                Vector3 lookDown = (guardTarget - eyePos).normalized;

                // Direct Line-of-Sight minimap projection works cleanly from beneath the overhead pipe!
                var p1Sight = new OperativeSightPose(PlayerSlotId.Player1, eyePos, lookDown, isActive: true);
                OperativeSightPose p2Inactive = OperativeSightPose.Inactive;
                var markers = new List<PooledMinimapMarker>(16);
                float zoom = sim.Context.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;

                sim.Context.SituationalUIModule.FovProjector.SyncPooledMinimapMarkersForTeamDirectSight(
                    in p1Sight, in p2Inactive, sim.Player1.HsmController.Position, zoom, currentTimeSeconds: 2.0, markers);

                bool spottedFromPipe = false;
                for (int i = 0; i < markers.Count; i++)
                {
                    if (markers[i].TargetEntityId == guardBelow.Controller.AgentId
                        && markers[i].VisibilitySource == MinimapVisibilitySource.DirectLineOfSight)
                    {
                        spottedFromPipe = true;
                        break;
                    }
                }
                Assert.IsTrue(spottedFromPipe, "Looking down from overhead horizontal pipe must project patrolling guard via Direct Line-of-Sight.");

                // Manual Target Tagging succeeds cleanly from beneath the overhead pipe!
                bool tagged = sim.Context.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                    PlayerSlotId.Player1,
                    eyePos,
                    guardBelow.Controller.AgentId,
                    guardBelow.Controller.WorldPosition,
                    guardBelow.Controller.ForwardDirection,
                    out _);
                Assert.IsTrue(tagged, "Manual Target Tagging must succeed cleanly from underneath an overhead horizontal pipe.");
            }
        }
    }
}
