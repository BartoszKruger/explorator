using System.Collections.Generic;
using Explorator.Bootstrap;
using Explorator.CharacterVisuals;
using Explorator.Config;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using UnityEngine;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace Explorator.MechanicGym
{
    /// <summary>
    /// Runtime Unity MonoBehaviour orchestrating the Mechanic Gym scene:
    /// - Fixed-timestep deterministic swept capsule collision (zero wall clipping).
    /// - True Over-the-Shoulder (OTS) mouse-controlled third-person camera with spring-arm wall avoidance &amp; cursor lock.
    /// - Center-screen reticle raycast alignment for aiming, cover peeking, and Manual Target Tagging.
    /// - Station teleports (0-8), per-station reset (F4), global zero-GC reset (F5), and 1P/2P Co-op toggle (F2).
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MechanicGymSceneRunner : MonoBehaviour
    {
        private sealed class UnityTagLosValidator : ITagLineOfSightValidator
        {
            private readonly int _mask;
            public UnityTagLosValidator(int mask) { _mask = mask & ~(1 << 2); }
            public bool CanVisuallySpotTarget(Vector3 viewerEyePosition, Vector3 targetPosition)
            {
                return !Physics.Linecast(viewerEyePosition, targetPosition + Vector3.up * 1.4f, _mask, QueryTriggerInteraction.Ignore);
            }
        }

        [Header("Initial Session Configuration")]
        [SerializeField]
        private GameSessionMode _initialSessionMode = GameSessionMode.TwoPlayerCoop;

        [SerializeField]
        private LayerMask _worldGeometryMask = Physics.DefaultRaycastLayers;

        private sealed class AgentVisualBundle
        {
            public ArticulatedHumanoidRig Rig;
            public HumanoidProceduralAnimator Animator;
            public AnimationLodThrottler LodThrottler;
            public Vector3 PreviousPosition;
        }

        private readonly Dictionary<SimEntityId, AgentVisualBundle> _agentVisuals = new Dictionary<SimEntityId, AgentVisualBundle>(32);
        private readonly AcousticDebugRay[] _debugRayBuffer = new AcousticDebugRay[64];
        private HumanoidRigMaterialPalette _rigPalette;
        private ArticulatedHumanoidRig _player1Rig;
        private HumanoidProceduralAnimator _player1Animator;
        private ArticulatedHumanoidRig _player2Rig;
        private HumanoidProceduralAnimator _player2Animator;
        private CapsuleCollider _player1DepenetrationCollider;
        private Camera _mainCamera;
        private GymStationId _activeStation = GymStationId.CentralHubAndCoreLoop;
        private MovementStance _desiredStance = MovementStance.Standing;
        private bool _wasInTriggerPad;
        private bool _isCursorLocked;

        // Buffered inputs captured in Update and deterministically consumed on FixedUpdate
        private Vector2 _heldMoveAxis;
        private bool _heldSprint;
        private bool _heldSlowWalk;
        private bool _heldSpace;
        private bool _heldControl;
        private LeanDirection _heldLean;
        private bool _queuedJump;
        private bool _queuedSpaceReleased;
        private bool _queuedControlPressed;
        private bool _queuedControlReleased;
        private bool _queuedCoverToggle;
        private bool _queuedCoverTransition;
        private bool _queuedTraversalInteract;
        private bool _queuedDropTraversal;
        private bool _queuedFirstAidToggle;

        public MechanicGymSimulationController Simulation { get; private set; }
        public OtsThirdPersonCameraRig CameraRig { get; private set; }
        public CenterAimRayResult LatestCenterAimRay { get; private set; }
        public GymStationId ActiveStation => _activeStation;
        public bool IsCursorLocked => _isCursorLocked;

        private void Awake()
        {
            // Reuse baked static geometry if built via Editor scene baker and up-to-date; otherwise generate once and batch.
            Transform existingStatic = transform.Find(MechanicGymGeometryBuilder.StaticGeometryRootName);
            GameObject existingStaticObj = existingStatic != null
                ? existingStatic.gameObject
                : GameObject.Find(MechanicGymGeometryBuilder.StaticGeometryRootName);

            bool hasLatestGauntlet = existingStaticObj != null
                && GameObject.Find("Gauntlet_S2_SquareBlock") != null
                && GameObject.Find("Bridge_Hub_To_S1") != null;
            if (existingStaticObj == null || !hasLatestGauntlet)
            {
                if (existingStaticObj != null)
                {
                    Destroy(existingStaticObj);
                }
                MechanicGymGeometryBuilder.BuildGreyboxHierarchy(MechanicGymLayoutBlueprint.BuildDefault(), transform);
            }

            // Create shared GPU-instanced humanoid palette & Player 1 articulated humanoid rig (with self depenetration collider on layer 2)
            _rigPalette = new HumanoidRigMaterialPalette();
            _player1Rig = ArticulatedHumanoidRig.CreateWithCollider(
                "Player1_HumanoidRig",
                HumanoidVisualRole.Player1,
                _rigPalette,
                transform,
                addSelfDepenetrationCollider: true,
                out _player1DepenetrationCollider);
            _player1Animator = new HumanoidProceduralAnimator(_player1Rig);

            int solidMask = _worldGeometryMask.value & ~(1 << 2);
            var physicsOcclusion = new UnityPhysicsOcclusionBackend(solidMask);
            var physicsVision = new UnityPhysicsVisionLosBackend(solidMask);
            var physicsTagLos = new UnityTagLosValidator(solidMask);
            var physicsTraversal = new UnityPhysicsTraversalProbeBackend(solidMask, _player1DepenetrationCollider);

            Simulation = new MechanicGymSimulationController(
                _initialSessionMode,
                balanceConfigJsonPath: null,
                customOcclusionBackend: physicsOcclusion,
                customVisionBackend: physicsVision,
                customTagLosValidator: physicsTagLos,
                customTraversalProbeBackend: physicsTraversal);

            var cameraCollision = new UnityPhysicsOtsCameraCollisionBackend(solidMask);
            CameraRig = new OtsThirdPersonCameraRig(Simulation.Context.ConfigProvider, cameraCollision, initialYawDegrees: 0f, initialPitchDegrees: 10f);

            _mainCamera = Camera.main;
            SyncPlayer2ProxyVisibility();
            SetCursorLocked(true);
        }

        private void Update()
        {
            if (Simulation == null)
            {
                return;
            }

            PollCursorLockAndMouseLook();
            PollControlsAndHotkeys();
        }

        private void FixedUpdate()
        {
            if (Simulation == null)
            {
                return;
            }

            Vector3 camForwardPlanar = CameraRig != null ? CameraRig.CameraForwardPlanar : Vector3.forward;
            float aimYaw = CameraRig != null ? CameraRig.YawDegrees : 0f;
            float aimPitch = CameraRig != null ? CameraRig.PitchDegrees : 0f;

            var p1Input = new LocomotionInputSnapshot(
                _heldMoveAxis,
                camForwardPlanar,
                _desiredStance,
                _heldSprint,
                _heldSlowWalk,
                _queuedCoverToggle,
                _queuedTraversalInteract,
                _heldLean,
                jumpPressed: _queuedJump,
                coverTransitionPressed: _queuedCoverTransition,
                dropFromTraversalPressed: _queuedDropTraversal,
                firstAidTogglePressed: _queuedFirstAidToggle,
                aimYawDegrees: aimYaw,
                aimPitchDegrees: aimPitch,
                orientTowardAim: true,
                spaceHeld: _heldSpace,
                spaceReleased: _queuedSpaceReleased,
                controlPressed: _queuedControlPressed,
                controlHeld: _heldControl,
                controlReleased: _queuedControlReleased);

            // Clear one-shot edge-triggered inputs after consumption
            _queuedJump = false;
            _queuedSpaceReleased = false;
            _queuedControlPressed = false;
            _queuedControlReleased = false;
            _queuedCoverToggle = false;
            _queuedCoverTransition = false;
            _queuedTraversalInteract = false;
            _queuedDropTraversal = false;
            _queuedFirstAidToggle = false;

            Simulation.TickGym(Time.fixedDeltaTime, in p1Input);
            CheckProximityTriggers();
        }

        private void LateUpdate()
        {
            if (Simulation == null)
            {
                return;
            }

            SyncVisualProxies();
            UpdateOtsCameraAndCenterAimRay();
        }

        private void OnDisable()
        {
            SetCursorLocked(false);
        }

        private void OnDestroy()
        {
            SetCursorLocked(false);
            Simulation?.Dispose();
            Simulation = null;
        }

        private void OnDrawGizmos()
        {
            if (Simulation == null || Simulation.Context == null)
            {
                return;
            }

            // Draw active acoustic propagation rays & portals
            int rayCount = Simulation.Context.AcousticModule.CopyRecentDebugRays(
                _debugRayBuffer,
                Simulation.Context.Authority.AuthoritativeTime,
                maxAgeSeconds: 1.5f);

            for (int i = 0; i < rayCount; i++)
            {
                AcousticDebugRay ray = _debugRayBuffer[i];
                Gizmos.color = ray.UsedPortalDiffraction
                    ? Color.cyan
                    : (ray.IsOccluded ? Color.red : Color.yellow);
                Gizmos.DrawLine(ray.Origin + Vector3.up * 0.5f, ray.Target + Vector3.up * 0.5f);
            }

            // Draw active movement noise ring for Player 1
            if (Simulation.Player1 != null && Simulation.Player1.HsmController.LastEmittedNoiseRadius > 0.05f)
            {
                Gizmos.color = new Color(1f, 0.45f, 0.1f, 0.9f);
                DrawWireCircleXZ(
                    Simulation.Player1.HsmController.Position + Vector3.up * 0.06f,
                    Simulation.Player1.HsmController.LastEmittedNoiseRadius,
                    32);
            }

            // Draw precomputed Ledge Wall-Face Bounds (White) & Safe Clamped [sMin, sMax] Range (Green) in Scene View
            IReadOnlyList<LedgeGraphNode> ledgeNodes = Simulation.Context.LocomotionModule.EnvironmentRegistry.LedgeGraph.AllNodes;
            for (int i = 0; i < ledgeNodes.Count; i++)
            {
                LedgeGraphNode node = ledgeNodes[i];
                if (node.Length <= 0.05f) continue;

                Vector3 nOffset = node.OutwardNormal * 0.05f;
                // (a) Full physical wall face width in White
                Gizmos.color = Color.white;
                Gizmos.DrawLine(node.P0 + nOffset, node.P1 + nOffset);

                // (b) Safe clamped [sMin, sMax] character center range in Green (zero corner overhang!)
                Vector3 safeStart = node.EvaluateLipPoint(node.PrecomputedSMin) + nOffset + Vector3.up * 0.04f;
                Vector3 safeEnd = node.EvaluateLipPoint(node.PrecomputedSMax) + nOffset + Vector3.up * 0.04f;
                Gizmos.color = Color.green;
                Gizmos.DrawLine(safeStart, safeEnd);
            }

            // Draw AI vision cones in Scene View
            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            for (int i = 0; i < agents.Count; i++)
            {
                AIAgentController ai = agents[i].Controller;
                if (ai == null || ai.VitalState != AgentVitalState.Active)
                {
                    continue;
                }

                Gizmos.color = ai.CurrentAlertTier >= AIAlertTier.Alerted ? Color.red : new Color(1f, 0.9f, 0.2f, 0.6f);
                Vector3 origin = ai.WorldPosition + Vector3.up * 1.4f;
                Gizmos.DrawRay(origin, ai.ForwardDirection * Mathf.Min(ai.VisionRangeMeters, 10f));
            }
        }

        private void PollCursorLockAndMouseLook()
        {
#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            Mouse mouse = Mouse.current;

            if (kb != null && (kb.escapeKey.wasPressedThisFrame || kb.tabKey.wasPressedThisFrame))
            {
                SetCursorLocked(!_isCursorLocked);
            }
            else if (!_isCursorLocked && mouse != null && mouse.leftButton.wasPressedThisFrame)
            {
                SetCursorLocked(true);
            }

            if (_isCursorLocked && mouse != null && CameraRig != null)
            {
                Vector2 rawDelta = mouse.delta.ReadValue();
                if (rawDelta.sqrMagnitude > 0f)
                {
                    CameraRig.ApplyRawMouseDelta(rawDelta);
                }
            }
#endif
        }

        private void SetCursorLocked(bool locked)
        {
            _isCursorLocked = locked;
            Cursor.lockState = locked ? CursorLockMode.Locked : CursorLockMode.None;
            Cursor.visible = !locked;
        }

        private void PollControlsAndHotkeys()
        {
            Vector2 move = Vector2.zero;
            bool sprint = false;
            bool slowWalk = false;
            bool spaceHeld = false;
            bool ctrlHeld = false;
            LeanDirection lean = LeanDirection.None;

#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed) move.y += 1f;
                if (kb.sKey.isPressed) move.y -= 1f;
                if (kb.dKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed) move.x -= 1f;
                if (move.sqrMagnitude > 1f) move = move / move.magnitude;

                sprint = kb.leftShiftKey.isPressed;
                slowWalk = kb.leftAltKey.isPressed;
                spaceHeld = kb.spaceKey.isPressed;

                if (kb.spaceKey.wasPressedThisFrame) _queuedJump = true;
                if (kb.spaceKey.wasReleasedThisFrame) _queuedSpaceReleased = true;
                if (kb.cKey.wasPressedThisFrame) _queuedCoverToggle = true;
                if (kb.vKey.wasPressedThisFrame) _queuedCoverTransition = true;
                if (kb.eKey.wasPressedThisFrame) _queuedTraversalInteract = true;
                if (kb.xKey.wasPressedThisFrame) _queuedDropTraversal = true;
                if (kb.hKey.wasPressedThisFrame) _queuedFirstAidToggle = true;

                ctrlHeld = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
                bool ctrlDown = kb.leftCtrlKey.wasPressedThisFrame || kb.rightCtrlKey.wasPressedThisFrame;
                bool ctrlUp = kb.leftCtrlKey.wasReleasedThisFrame || kb.rightCtrlKey.wasReleasedThisFrame;
                if (ctrlUp) _queuedControlReleased = true;

                if (ctrlDown)
                {
                    bool onPipeOrLedge = Simulation.Player1 != null
                        && (Simulation.Player1.TraversalController.IsAttachedToPipe
                            || Simulation.Player1.TraversalController.IsHangingOnLedge);
                    bool nearElevatedEdge = Simulation.Player1 != null
                        && Simulation.Player1.HsmController.IsGrounded
                        && Simulation.Player1.HsmController.Position.y >= 0.85f;
                    if (onPipeOrLedge || nearElevatedEdge)
                    {
                        // Control while on a pipe/ledge or elevated roof edge drives descent without toggling crouch
                        _queuedControlPressed = true;
                    }
                    else
                    {
                        _desiredStance = _desiredStance == MovementStance.Crouching
                            ? MovementStance.Standing
                            : MovementStance.Crouching;
                    }
                }

                if (kb.qKey.isPressed) lean = LeanDirection.Left;
                else if (kb.zKey.isPressed) lean = LeanDirection.Right;
                else if (kb.rKey.isPressed && Simulation.Player1 != null && Simulation.Player1.HsmController.IsInSafeCover) lean = LeanDirection.Up;

                // Optional arrow-key fallback yaw for accessibility
                if (CameraRig != null)
                {
                    if (kb.leftArrowKey.isPressed) CameraRig.SetYawPitch(CameraRig.YawDegrees - 120f * Time.deltaTime, CameraRig.PitchDegrees);
                    if (kb.rightArrowKey.isPressed) CameraRig.SetYawPitch(CameraRig.YawDegrees + 120f * Time.deltaTime, CameraRig.PitchDegrees);
                }

                // Station teleport hotkeys (0 = Hub, 1-8 = Stations 1..8)
                if (kb.digit0Key.wasPressedThisFrame) TeleportTo(GymStationId.CentralHubAndCoreLoop);
                if (kb.digit1Key.wasPressedThisFrame) TeleportTo(GymStationId.Station1_LocomotionAcoustics);
                if (kb.digit2Key.wasPressedThisFrame) TeleportTo(GymStationId.Station2_VerticalTraversalParkour);
                if (kb.digit3Key.wasPressedThisFrame) TeleportTo(GymStationId.Station3_CoverAndPeeking);
                if (kb.digit4Key.wasPressedThisFrame) TeleportTo(GymStationId.Station4_LocationalInjuryAndFirstAid);
                if (kb.digit5Key.wasPressedThisFrame) TeleportTo(GymStationId.Station5_AcousticsOcclusionPropagation);
                if (kb.digit6Key.wasPressedThisFrame) TeleportTo(GymStationId.Station6_NeutralizationAftermath);
                if (kb.digit7Key.wasPressedThisFrame) TeleportTo(GymStationId.Station7_LivingAICommunication);
                if (kb.digit8Key.wasPressedThisFrame) TeleportTo(GymStationId.Station8_SituationalAwarenessMinimap);

                // Deterministic resets & session toggles
                if (kb.f5Key.wasPressedThisFrame)
                {
                    Simulation.ResetEntireGym();
                    SyncVisualProxies();
                }
                if (kb.f4Key.wasPressedThisFrame)
                {
                    Simulation.ResetStation(_activeStation);
                }
                if (kb.f2Key.wasPressedThisFrame)
                {
                    Simulation.ExecuteTrigger(GymTriggerActionType.ToggleCoopMode, _activeStation);
                    SyncPlayer2ProxyVisibility();
                }
                if (kb.f8Key.wasPressedThisFrame)
                {
                    Simulation.ExecuteTrigger(GymTriggerActionType.SpawnStation8Reinforcements, GymStationId.Station8_SituationalAwarenessMinimap);
                }

                // Debug time-scale controls
                if (kb.leftBracketKey.wasPressedThisFrame) Simulation.SetDebugTimeScale(Mathf.Max(1f, Simulation.DebugTimeScale * 0.5f));
                if (kb.rightBracketKey.wasPressedThisFrame) Simulation.SetDebugTimeScale(Mathf.Min(10f, Simulation.DebugTimeScale * 2f));

                // Center-screen reticle aligned Manual Target Tagging (T) & Takedown tests (K / L)
                if (kb.tKey.wasPressedThisFrame) TryTagTargetUnderCenterReticle();
                if (kb.kKey.wasPressedThisFrame) TryNeutralizeNearestEnemy(NeutralizationMethod.NonLethal);
                if (kb.lKey.wasPressedThisFrame) TryNeutralizeNearestEnemy(NeutralizationMethod.Lethal);
            }
#endif

            _heldMoveAxis = move;
            _heldSprint = sprint;
            _heldSlowWalk = slowWalk;
            _heldSpace = spaceHeld;
            _heldControl = ctrlHeld;
            _heldLean = lean;
        }

        private void TeleportTo(GymStationId station)
        {
            _activeStation = station;
            Simulation.TeleportPlayersToStation(station);
        }

        /// <summary>
        /// Traces Manual Target Tagging directly along the exact center-screen reticle ray
        /// with parallax-corrected visual spotting from the character's eye position.
        /// </summary>
        private void TryTagTargetUnderCenterReticle()
        {
            if (Simulation.Player1 == null || CameraRig == null) return;

            OtsCameraAndReticleConfig camCfg = Simulation.Context.ConfigProvider.Current.OtsCameraAndReticle;
            float maxTagRange = Simulation.Context.ConfigProvider.Current.SituationalAwarenessUI.MaxTagRangeMeters;
            float cosCone = Mathf.Cos(camCfg.ManualTagReticleConeDegrees * (Mathf.PI / 180f));

            Vector3 eyePos = Simulation.Player1.HsmController.Position + Vector3.up * 1.6f;
            Vector3 rayOrigin = CameraRig.CameraPosition;
            Vector3 rayDir = CameraRig.CameraForward;

            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            ManagedGymAgent bestMatch = null;
            float bestDot = cosCone;

            for (int i = 0; i < agents.Count; i++)
            {
                AIAgentController ai = agents[i].Controller;
                if (ai == null || ai.VitalState != AgentVitalState.Active) continue;
                if (Simulation.Context.SituationalUIModule.ManualTaggingService.IsTargetTagged(ai.AgentId)) continue;

                Vector3 targetCenter = ai.WorldPosition + Vector3.up * 1.1f;
                Vector3 toTargetFromCam = targetCenter - rayOrigin;
                float distFromCam = toTargetFromCam.magnitude;
                if (distFromCam <= 0.1f || distFromCam > maxTagRange + camCfg.OtsCameraDistance)
                {
                    continue;
                }

                float dot = Vector3.Dot(rayDir, toTargetFromCam / distFromCam);
                if (dot >= bestDot)
                {
                    bestDot = dot;
                    bestMatch = agents[i];
                }
            }

            if (bestMatch != null)
            {
                Simulation.Context.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                    PlayerSlotId.Player1,
                    eyePos,
                    bestMatch.Controller.AgentId,
                    bestMatch.Controller.WorldPosition,
                    bestMatch.Controller.ForwardDirection,
                    out _);
            }
        }

        private void TryNeutralizeNearestEnemy(NeutralizationMethod method)
        {
            if (Simulation.Player1 == null) return;
            Vector3 pPos = Simulation.Player1.HsmController.Position;

            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            ManagedGymAgent nearest = null;
            float bestDistSqr = 9f;
            for (int i = 0; i < agents.Count; i++)
            {
                AIAgentController ai = agents[i].Controller;
                if (ai == null || ai.VitalState != AgentVitalState.Active) continue;

                float dSqr = (ai.WorldPosition - pPos).sqrMagnitude;
                if (dSqr < bestDistSqr)
                {
                    bestDistSqr = dSqr;
                    nearest = agents[i];
                }
            }

            if (nearest != null)
            {
                float acousticMult = method == NeutralizationMethod.Lethal ? 1f : 0f;
                nearest.Controller.ApplyNeutralization(
                    Simulation.Player1.EntityId,
                    method,
                    Simulation.Context.Authority.AuthoritativeTime,
                    acousticMult);
            }
        }

        private void CheckProximityTriggers()
        {
            if (Simulation.Player1 == null) return;
            Vector3 pos = Simulation.Player1.HsmController.Position;
            bool insideAny = false;

            IReadOnlyList<GymTriggerSpec> triggers = Simulation.Blueprint.TriggerSpecs;
            for (int i = 0; i < triggers.Count; i++)
            {
                GymTriggerSpec trg = triggers[i];
                if ((pos - trg.Position).sqrMagnitude <= trg.Radius * trg.Radius)
                {
                    insideAny = true;
                    if (!_wasInTriggerPad)
                    {
                        Simulation.ExecuteTrigger(trg.ActionType, trg.Station, Simulation.Player1);
                    }
                    break;
                }
            }

            _wasInTriggerPad = insideAny;
        }

        private void SyncPlayer2ProxyVisibility()
        {
            if (Simulation.Player2 != null && _player2Rig == null)
            {
                _player2Rig = ArticulatedHumanoidRig.Create(
                    "Player2_HumanoidRig",
                    HumanoidVisualRole.Player2,
                    _rigPalette,
                    transform);
                _player2Animator = new HumanoidProceduralAnimator(_player2Rig);
            }
            else if (_player2Rig != null)
            {
                _player2Rig.RootObject.SetActive(Simulation.Player2 != null);
            }
        }

        private void SyncVisualProxies()
        {
            float dt = Time.deltaTime;
            PerformanceBudgetsConfig perfCfg = Simulation.Context.ConfigProvider.Current.PerformanceBudgets;
            Vector3 p1Pos = Simulation.Player1 != null ? Simulation.Player1.HsmController.Position : Vector3.zero;
            bool hasP2 = Simulation.Player2 != null;
            Vector3 p2Pos = hasP2 ? Simulation.Player2.HsmController.Position : Vector3.zero;

            // 1. Player 1 Full-Body IK Procedural Animation
            if (_player1Animator != null && Simulation.Player1 != null)
            {
                HumanoidAnimationInput p1AnimInput = BuildPlayerAnimationInput(Simulation.Player1, isCoopAssistingPartner: false);
                _player1Animator.Evaluate(in p1AnimInput, dt);
            }

            // 2. Player 2 Full-Body IK Procedural Animation (including synchronized 2P Co-op First Aid assist)
            if (_player2Animator != null && Simulation.Player2 != null)
            {
                bool p2AssistingP1 = Simulation.Player1 != null
                    && Simulation.Context.InjuryModule.FirstAidCoordinator.TryGetActiveSession(Simulation.Player1.EntityId, out var aidSession)
                    && aidSession.IsActive
                    && aidSession.Mode == FirstAidMode.CoopPartnerAssisted
                    && aidSession.ProviderEntityId == Simulation.Player2.EntityId;

                HumanoidAnimationInput p2AnimInput = BuildPlayerAnimationInput(Simulation.Player2, p2AssistingP1);
                _player2Animator.Evaluate(in p2AnimInput, dt);
            }

            // 3. AI Guards (Standard Patrol + HQ Check-In Sentry with Radio Antenna) with Animation Distance LOD
            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            for (int i = 0; i < agents.Count; i++)
            {
                ManagedGymAgent entry = agents[i];
                if (entry.Controller == null) continue;

                if (!_agentVisuals.TryGetValue(entry.Controller.AgentId, out AgentVisualBundle visual))
                {
                    HumanoidVisualRole role = entry.Spec.EnrollHQCheckIn
                        ? HumanoidVisualRole.HQCheckInSentryAI
                        : HumanoidVisualRole.StandardPatrolAI;

                    ArticulatedHumanoidRig rig = ArticulatedHumanoidRig.Create(entry.Spec.TagLabel, role, _rigPalette, transform);
                    visual = new AgentVisualBundle
                    {
                        Rig = rig,
                        Animator = new HumanoidProceduralAnimator(rig),
                        LodThrottler = new AnimationLodThrottler(),
                        PreviousPosition = entry.Controller.WorldPosition
                    };
                    _agentVisuals[entry.Controller.AgentId] = visual;
                }

                bool visible = !entry.Spec.IsReinforcementReserve || entry.IsReinforcementSpawned;
                visual.Rig.RootObject.SetActive(visible);
                if (!visible) continue;

                // Distance-based Animation LOD throttling for distant guards (authoritative AI logic unaffected)
                if (!visual.LodThrottler.ShouldUpdateThisFrame(
                    entry.Controller.WorldPosition,
                    p1Pos,
                    hasP2,
                    p2Pos,
                    dt,
                    perfCfg,
                    out float animDt))
                {
                    continue;
                }

                Vector3 aiPos = entry.Controller.WorldPosition;
                Vector3 estimatedVel = animDt > 0.0001f ? (aiPos - visual.PreviousPosition) / animDt : Vector3.zero;
                visual.PreviousPosition = aiPos;

                CharacterAnimationFlags aiFlags = CharacterAnimationFlags.None;
                if (Simulation.Context.AISocialModule.ConversationCoordinator.TryGetActiveConversation(entry.Controller.AgentId, out ConversationSessionDescriptor conv))
                {
                    aiFlags |= conv.Medium == ConversationMedium.Radio
                        ? CharacterAnimationFlags.IsRadioGesturing
                        : CharacterAnimationFlags.IsConversingFaceToFace;
                }

                if (entry.Controller.RadioLinkState == RadioLinkState.CheckInPending
                    || entry.Controller.RadioLinkState == RadioLinkState.CheckInOverdue)
                {
                    aiFlags |= CharacterAnimationFlags.IsRadioGesturing;
                }

                var aiInput = new HumanoidAnimationInput
                {
                    WorldPosition = aiPos,
                    WorldRotation = Quaternion.LookRotation(entry.Controller.ForwardDirection, Vector3.up),
                    WorldVelocity = estimatedVel,
                    RootState = CharacterRootState.Grounded,
                    SubState = estimatedVel.sqrMagnitude > 0.04f ? CharacterSubState.StandardWalk : CharacterSubState.Idle,
                    Stance = MovementStance.Standing,
                    Gait = estimatedVel.sqrMagnitude > 0.04f ? LocomotionGait.Walk : LocomotionGait.Idle,
                    VitalState = entry.Controller.VitalState,
                    AlertTier = entry.Controller.CurrentAlertTier,
                    Flags = aiFlags,
                    IsPlayerCharacter = false
                };

                visual.Animator.Evaluate(in aiInput, animDt);
            }
        }

        private HumanoidAnimationInput BuildPlayerAnimationInput(TacticalPlayerRig rig, bool isCoopAssistingPartner)
        {
            TacticalCharacterHsmController hsm = rig.HsmController;
            LocationalInjuryController inj = rig.InjuryController;
            CharacterAnimationFlags flags = CharacterAnimationFlags.None;

            if (inj.LowerLimbSeverity != LimbInjurySeverity.Intact) flags |= CharacterAnimationFlags.IsLimping;
            if (inj.UpperLimbSeverity != LimbInjurySeverity.Intact) flags |= CharacterAnimationFlags.IsUpperLimbInjured;
            if (hsm.IsBlockedActionStaggerActive) flags |= CharacterAnimationFlags.IsBlockedActionStagger;
            if (isCoopAssistingPartner) flags |= CharacterAnimationFlags.IsCoopAssistingFirstAid;

            LimbRegion aidRegion = inj.LowerLimbSeverity != LimbInjurySeverity.Intact
                ? LimbRegion.LowerLimb
                : LimbRegion.UpperLimb;

            LedgeGraphNode activeLedge = rig.TraversalController.ActiveLedgeNode;
            bool hasLedgeFaceBounds = (rig.TraversalController.IsHangingOnLedge
                    || hsm.CurrentSubState == CharacterSubState.LedgeTopEdgeMount
                    || hsm.CurrentSubState == CharacterSubState.LedgeDropToLower)
                && activeLedge.Length > 0.05f;
            float handIkMargin = Simulation.Context.ConfigProvider.Current.LocomotionAndTraversal.HandIKVisualMargin;

            return new HumanoidAnimationInput
            {
                WorldPosition = hsm.Position,
                WorldRotation = hsm.Rotation,
                WorldVelocity = hsm.Velocity,
                RootState = isCoopAssistingPartner ? CharacterRootState.FirstAid : hsm.CurrentRootState,
                SubState = isCoopAssistingPartner ? CharacterSubState.CoopAssistedBandaging : hsm.CurrentSubState,
                Stance = hsm.CurrentStance,
                Gait = hsm.CurrentGait,
                CoverState = rig.CoverController.AttachmentState,
                CoverNormal = rig.CoverController.CurrentCoverNormal,
                LeanDirection = rig.CoverController.ActiveLean,
                AimPitchDegrees = hsm.AimPitchDegrees,
                NormalizedActionProgress = hsm.NormalizedActionProgress,
                IkAnchorWorldPosition = hsm.ActiveIkAnchorPosition,
                TraversalSurfaceNormal = rig.TraversalController.ActiveAnchor.SurfaceNormal,
                TraversalSpeed = rig.TraversalController.CurrentTraversalSpeed,
                HasLedgeWallFaceBounds = hasLedgeFaceBounds,
                LedgeWallP0 = activeLedge.P0,
                LedgeWallP1 = activeLedge.P1,
                HandIkVisualMargin = handIkMargin,
                UpperLimbSeverity = inj.UpperLimbSeverity,
                LowerLimbSeverity = inj.LowerLimbSeverity,
                FirstAidTargetRegion = aidRegion,
                VitalState = AgentVitalState.Active,
                AlertTier = AIAlertTier.Unaware,
                Flags = flags,
                IsPlayerCharacter = true
            };
        }

        private void UpdateOtsCameraAndCenterAimRay()
        {
            if (CameraRig == null || Simulation.Player1 == null) return;

            TacticalCharacterHsmController hsm = Simulation.Player1.HsmController;
            Vector3 leanOffset = Simulation.Player1.CoverController.CurrentLeanWorldOffset;

            CameraRig.EvaluateCameraTransform(
                hsm.Position,
                hsm.CurrentStance,
                leanOffset,
                Time.deltaTime);

            // OTS Camera Near-Clip Safety: prevent local player head/right shoulder from clipping camera near plane
            float nearFadeDist = Simulation.Context.ConfigProvider.Current.OtsCameraAndReticle.OtsCameraNearFadeDistance;
            _player1Rig?.ApplyOtsCameraNearClipSafety(CameraRig.CameraPosition, nearFadeDist);

            Vector3 eyePos = hsm.Position + Vector3.up * (hsm.CurrentStance == MovementStance.Standing ? 1.55f : 1.05f);
            LatestCenterAimRay = CameraRig.EvaluateCenterScreenAimRay(eyePos);

            if (_mainCamera != null)
            {
                _mainCamera.transform.SetPositionAndRotation(CameraRig.CameraPosition, CameraRig.CameraRotation);
            }
        }

        private static void DrawWireCircleXZ(Vector3 center, float radius, int segments)
        {
            float step = (Mathf.PI * 2f) / segments;
            Vector3 prev = center + new Vector3(radius, 0f, 0f);
            for (int i = 1; i <= segments; i++)
            {
                float angle = step * i;
                Vector3 next = center + new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
                Gizmos.DrawLine(prev, next);
                prev = next;
            }
        }
    }
}
