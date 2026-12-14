using System.Collections.Generic;
using Explorator.Bootstrap;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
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
    /// - Uses pre-baked static geometry if present (zero dynamic mesh generation) or builds once at startup.
    /// - Binds Unity Physics backends for traversal, vision LOS, acoustic occlusion, and visual manual tagging.
    /// - Provides keyboard/mouse controls, third-person camera follow, station teleports (0-8),
    ///   per-station reset (R), global zero-GC reset (F5), 1P/2P Co-op toggle (F2), and Gizmo visualizers.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MechanicGymSceneRunner : MonoBehaviour
    {
        private sealed class UnityTagLosValidator : ITagLineOfSightValidator
        {
            private readonly int _mask;
            public UnityTagLosValidator(int mask) { _mask = mask; }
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

        [Header("Camera Settings")]
        [SerializeField]
        private Vector3 _cameraOffset = new Vector3(0f, 3.2f, -5.5f);

        private readonly Dictionary<SimEntityId, GameObject> _agentProxies = new Dictionary<SimEntityId, GameObject>(32);
        private readonly AcousticDebugRay[] _debugRayBuffer = new AcousticDebugRay[64];
        private GameObject _player1Proxy;
        private GameObject _player2Proxy;
        private Camera _mainCamera;
        private float _cameraYaw = 0f;
        private GymStationId _activeStation = GymStationId.CentralHubAndCoreLoop;
        private MovementStance _desiredStance = MovementStance.Standing;
        private bool _wasInTriggerPad;

        public MechanicGymSimulationController Simulation { get; private set; }
        public GymStationId ActiveStation => _activeStation;

        private void Awake()
        {
            var physicsOcclusion = new UnityPhysicsOcclusionBackend(_worldGeometryMask.value);
            var physicsVision = new UnityPhysicsVisionLosBackend(_worldGeometryMask.value);
            var physicsTagLos = new UnityTagLosValidator(_worldGeometryMask.value);
            var physicsTraversal = new UnityPhysicsTraversalProbeBackend(_worldGeometryMask.value);

            Simulation = new MechanicGymSimulationController(
                _initialSessionMode,
                balanceConfigJsonPath: null,
                customOcclusionBackend: physicsOcclusion,
                customVisionBackend: physicsVision,
                customTagLosValidator: physicsTagLos,
                customTraversalProbeBackend: physicsTraversal);

            // Reuse baked static geometry if built via Editor scene baker; otherwise generate once and batch.
            Transform existingStatic = transform.Find(MechanicGymGeometryBuilder.StaticGeometryRootName);
            if (existingStatic == null && GameObject.Find(MechanicGymGeometryBuilder.StaticGeometryRootName) == null)
            {
                MechanicGymGeometryBuilder.BuildGreyboxHierarchy(Simulation.Blueprint, transform);
            }

            _mainCamera = Camera.main;
            CreateCharacterProxies();
        }

        private void Update()
        {
            if (Simulation == null)
            {
                return;
            }

            LocomotionInputSnapshot p1Input = ReadPlayer1InputAndHotkeys();
            Simulation.TickGym(Time.deltaTime, in p1Input);

            CheckProximityTriggers();
            SyncVisualProxies();
            UpdateFollowCamera();
        }

        private void OnDestroy()
        {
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

        private LocomotionInputSnapshot ReadPlayer1InputAndHotkeys()
        {
            Vector2 move = Vector2.zero;
            bool sprint = false;
            bool slowWalk = false;
            bool jump = false;
            bool coverToggle = false;
            bool coverTrans = false;
            bool traversalInteract = false;
            bool dropTraversal = false;
            bool firstAidToggle = false;
            LeanDirection lean = LeanDirection.None;

#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.wKey.isPressed) move.y += 1f;
                if (kb.sKey.isPressed) move.y -= 1f;
                if (kb.dKey.isPressed) move.x += 1f;
                if (kb.aKey.isPressed) move.x -= 1f;

                sprint = kb.leftShiftKey.isPressed;
                slowWalk = kb.leftAltKey.isPressed;
                jump = kb.spaceKey.wasPressedThisFrame;
                coverToggle = kb.cKey.wasPressedThisFrame;
                coverTrans = kb.vKey.wasPressedThisFrame;
                traversalInteract = kb.eKey.wasPressedThisFrame;
                dropTraversal = kb.xKey.wasPressedThisFrame;
                firstAidToggle = kb.hKey.wasPressedThisFrame;

                if (kb.leftCtrlKey.wasPressedThisFrame)
                {
                    _desiredStance = _desiredStance == MovementStance.Crouching
                        ? MovementStance.Standing
                        : MovementStance.Crouching;
                }

                if (kb.qKey.isPressed) lean = LeanDirection.Left;
                else if (kb.zKey.isPressed) lean = LeanDirection.Right;
                else if (kb.rKey.isPressed && Simulation.Player1 != null && Simulation.Player1.HsmController.IsInSafeCover) lean = LeanDirection.Up;

                // Camera yaw keys
                if (kb.leftArrowKey.isPressed) _cameraYaw -= 90f * Time.deltaTime;
                if (kb.rightArrowKey.isPressed) _cameraYaw += 90f * Time.deltaTime;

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
                    CreateCharacterProxies();
                }
                if (kb.f8Key.wasPressedThisFrame)
                {
                    Simulation.ExecuteTrigger(GymTriggerActionType.SpawnStation8Reinforcements, GymStationId.Station8_SituationalAwarenessMinimap);
                }

                // Debug time-scale controls for unconscious & HQ check-in timer verification
                if (kb.leftBracketKey.wasPressedThisFrame) Simulation.SetDebugTimeScale(Mathf.Max(1f, Simulation.DebugTimeScale * 0.5f));
                if (kb.rightBracketKey.wasPressedThisFrame) Simulation.SetDebugTimeScale(Mathf.Min(10f, Simulation.DebugTimeScale * 2f));

                // Manual Threat Tagging (T) & Takedown tests (K = Non-Lethal, L = Lethal)
                if (kb.tKey.wasPressedThisFrame) TryTagNearestVisibleEnemy();
                if (kb.kKey.wasPressedThisFrame) TryNeutralizeNearestEnemy(NeutralizationMethod.NonLethal);
                if (kb.lKey.wasPressedThisFrame) TryNeutralizeNearestEnemy(NeutralizationMethod.Lethal);
            }
#endif

            Quaternion camRot = Quaternion.Euler(0f, _cameraYaw, 0f);
            return new LocomotionInputSnapshot(
                move,
                camRot * Vector3.forward,
                _desiredStance,
                sprint,
                slowWalk,
                coverToggle,
                traversalInteract,
                lean,
                jumpPressed: jump,
                coverTransitionPressed: coverTrans,
                dropFromTraversalPressed: dropTraversal,
                firstAidTogglePressed: firstAidToggle);
        }

        private void TeleportTo(GymStationId station)
        {
            _activeStation = station;
            Simulation.TeleportPlayersToStation(station);
        }

        private void TryTagNearestVisibleEnemy()
        {
            if (Simulation.Player1 == null) return;
            Vector3 eye = Simulation.Player1.HsmController.Position + Vector3.up * 1.6f;

            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            ManagedGymAgent best = null;
            float bestDistSqr = float.MaxValue;
            for (int i = 0; i < agents.Count; i++)
            {
                AIAgentController ai = agents[i].Controller;
                if (ai == null || ai.VitalState != AgentVitalState.Active) continue;
                if (Simulation.Context.SituationalUIModule.ManualTaggingService.IsTargetTagged(ai.AgentId)) continue;

                float dSqr = (ai.WorldPosition - eye).sqrMagnitude;
                if (dSqr < bestDistSqr)
                {
                    bestDistSqr = dSqr;
                    best = agents[i];
                }
            }

            if (best != null)
            {
                Simulation.Context.SituationalUIModule.ManualTaggingService.TryTagTargetWithVisualSpotCheck(
                    PlayerSlotId.Player1,
                    eye,
                    best.Controller.AgentId,
                    best.Controller.WorldPosition,
                    best.Controller.ForwardDirection,
                    out _);
            }
        }

        private void TryNeutralizeNearestEnemy(NeutralizationMethod method)
        {
            if (Simulation.Player1 == null) return;
            Vector3 pPos = Simulation.Player1.HsmController.Position;

            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            ManagedGymAgent nearest = null;
            float bestDistSqr = 9f; // 3m close-quarters test radius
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

        private void CreateCharacterProxies()
        {
            if (_player1Proxy == null)
            {
                _player1Proxy = CreateCapsuleProxy("Player1_Proxy", new Color(0.2f, 0.85f, 0.35f, 1f));
            }

            if (Simulation.Player2 != null && _player2Proxy == null)
            {
                _player2Proxy = CreateCapsuleProxy("Player2_Proxy", new Color(0.25f, 0.65f, 0.95f, 1f));
            }
            else if (Simulation.Player2 == null && _player2Proxy != null)
            {
                _player2Proxy.SetActive(false);
            }
            else if (Simulation.Player2 != null && _player2Proxy != null)
            {
                _player2Proxy.SetActive(true);
            }
        }

        private void SyncVisualProxies()
        {
            if (_player1Proxy != null && Simulation.Player1 != null)
            {
                _player1Proxy.transform.SetPositionAndRotation(
                    Simulation.Player1.HsmController.Position + Vector3.up * 0.9f,
                    Simulation.Player1.HsmController.Rotation);
            }

            if (_player2Proxy != null && Simulation.Player2 != null)
            {
                _player2Proxy.transform.SetPositionAndRotation(
                    Simulation.Player2.HsmController.Position + Vector3.up * 0.9f,
                    Simulation.Player2.HsmController.Rotation);
            }

            IReadOnlyList<ManagedGymAgent> agents = Simulation.ManagedAgents;
            for (int i = 0; i < agents.Count; i++)
            {
                ManagedGymAgent entry = agents[i];
                if (entry.Controller == null) continue;

                if (!_agentProxies.TryGetValue(entry.Controller.AgentId, out GameObject proxy))
                {
                    proxy = CreateCapsuleProxy(entry.Spec.TagLabel, new Color(0.85f, 0.35f, 0.2f, 1f));
                    _agentProxies[entry.Controller.AgentId] = proxy;
                }

                bool visible = !entry.Spec.IsReinforcementReserve || entry.IsReinforcementSpawned;
                proxy.SetActive(visible);
                if (!visible) continue;

                Quaternion rot = entry.Controller.VitalState == AgentVitalState.Active
                    ? Quaternion.LookRotation(entry.Controller.ForwardDirection, Vector3.up)
                    : Quaternion.Euler(90f, 0f, 0f);

                float yOffset = entry.Controller.VitalState == AgentVitalState.Active ? 0.9f : 0.25f;
                proxy.transform.SetPositionAndRotation(entry.Controller.WorldPosition + Vector3.up * yOffset, rot);
            }
        }

        private void UpdateFollowCamera()
        {
            if (_mainCamera == null || Simulation.Player1 == null) return;
            Quaternion rot = Quaternion.Euler(0f, _cameraYaw, 0f);
            Vector3 target = Simulation.Player1.HsmController.Position + Vector3.up * 1.4f;
            _mainCamera.transform.position = target + rot * _cameraOffset;
            _mainCamera.transform.LookAt(target);
        }

        private GameObject CreateCapsuleProxy(string objName, Color color)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = objName;
            go.transform.SetParent(transform, false);
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);

            Renderer rend = go.GetComponent<Renderer>();
            if (rend != null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                var mat = new Material(shader) { enableInstancing = true };
                if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", color);
                else if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
                rend.sharedMaterial = mat;
            }
            return go;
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
