using System;
using System.Collections.Generic;
using Explorator.Bootstrap;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Spatial;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.AISocialNetwork;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using UnityEngine;

namespace Explorator.MechanicGym
{
    /// <summary>
    /// Tracks a managed AI agent inside the Mechanic Gym for patrol movement and zero-allocation deterministic resets.
    /// </summary>
    public sealed class ManagedGymAgent
    {
        public GymAgentSpec Spec;
        public AIAgentController Controller;
        public bool MovingToWaypointB = true;
        public bool IsReinforcementSpawned;
    }

    /// <summary>
    /// Pure C# deterministic controller managing all 9 GDO v1.0 Mechanic Gym stations, runtime 1P/2P Co-op switching,
    /// patrol loops, Section 7 reserved empty slot, reinforcement spawning, and zero-allocation per-station &amp; full-scene resets.
    /// </summary>
    public sealed class MechanicGymSimulationController : IDisposable
    {
        private readonly List<ManagedGymAgent> _managedAgents = new List<ManagedGymAgent>(32);
        private readonly Dictionary<string, ManagedGymAgent> _agentByLabel = new Dictionary<string, ManagedGymAgent>(32);
        private readonly Dictionary<SimEntityId, ManagedGymAgent> _agentById = new Dictionary<SimEntityId, ManagedGymAgent>(32);
        private readonly Dictionary<string, TraversalAnchorDescriptor> _anchorByLabel = new Dictionary<string, TraversalAnchorDescriptor>(32);
        private readonly List<RadioCheckInStatus> _checkInScratch = new List<RadioCheckInStatus>(16);

        private readonly IAcousticOcclusionQueryBackend _customOcclusionBackend;
        private readonly IAIVisionLosBackend _customVisionBackend;
        private readonly ITagLineOfSightValidator _customTagLosValidator;
        private readonly ITraversalProbeBackend _customTraversalProbeBackend;
        private readonly string _balanceConfigJsonPath;
        private readonly Func<SimEntityId, Vector3> _playerPositionLookupDelegate;
        private readonly Func<Vector3[], int> _allPlayerPositionsDelegate;
        private readonly Func<Vector3[], int> _allPlayerVisualTargetsDelegate;

        private bool _disposed;

        public MechanicGymLayoutBlueprint Blueprint { get; }
        public GameArchitectureContext Context { get; private set; }
        public TacticalPlayerRig Player1 { get; private set; }
        public TacticalPlayerRig Player2 { get; private set; }
        public PlayerSlotId ActiveControlledPlayerSlot { get; private set; } = PlayerSlotId.Player1;
        public TacticalPlayerRig ActiveControlledPlayer => ActiveControlledPlayerSlot == PlayerSlotId.Player2 && Player2 != null ? Player2 : Player1;
        public TacticalPlayerRig InactivePartnerPlayer => ActiveControlledPlayer == Player1 ? Player2 : Player1;
        public EmptyReservedEquipmentSlot ReservedSection7Slot { get; }
        public GameSessionMode ActiveSessionMode { get; private set; }
        public float DebugTimeScale { get; private set; } = 1f;
        public string LatestRadioOrDialogueLog { get; private set; } = "System ready.";
        public int FullResetCount { get; private set; }
        public int StationResetCount { get; private set; }
        public int SpawnedStation8ReinforcementCount { get; private set; }
        public IReadOnlyList<ManagedGymAgent> ManagedAgents => _managedAgents;

        public MechanicGymSimulationController(
            GameSessionMode initialMode = GameSessionMode.TwoPlayerCoop,
            string balanceConfigJsonPath = null,
            IAcousticOcclusionQueryBackend customOcclusionBackend = null,
            IAIVisionLosBackend customVisionBackend = null,
            ITagLineOfSightValidator customTagLosValidator = null,
            ITraversalProbeBackend customTraversalProbeBackend = null)
        {
            Blueprint = MechanicGymLayoutBlueprint.BuildDefault();
            ReservedSection7Slot = new EmptyReservedEquipmentSlot(0);
            _balanceConfigJsonPath = balanceConfigJsonPath;
            _customOcclusionBackend = customOcclusionBackend;
            _customVisionBackend = customVisionBackend;
            _customTagLosValidator = customTagLosValidator;
            _customTraversalProbeBackend = customTraversalProbeBackend;
            _playerPositionLookupDelegate = LookupPlayerPosition;
            _allPlayerPositionsDelegate = FillActivePlayerPositions;
            _allPlayerVisualTargetsDelegate = FillActivePlayerVisualTargets;

            BuildContextAndRegisterStaticBlueprint(initialMode);
        }

        public bool TryGetAgentByLabel(string label, out ManagedGymAgent managed)
        {
            return _agentByLabel.TryGetValue(label, out managed);
        }

        public bool TryGetAnchorByLabel(string label, out TraversalAnchorDescriptor anchor)
        {
            return _anchorByLabel.TryGetValue(label, out anchor);
        }

        public void SetDebugTimeScale(float scale)
        {
            DebugTimeScale = Mathf.Clamp(scale, 0.1f, 20f);
        }

        /// <summary>
        /// Runtime Single-Player &lt;-&gt; 2-Player Co-op toggle / Player 2 join without scene reload.
        /// </summary>
        public void SetSessionMode(GameSessionMode targetMode)
        {
            if (targetMode == ActiveSessionMode)
            {
                return;
            }

            if (targetMode == GameSessionMode.TwoPlayerCoop && Context.Authority.SessionMode == GameSessionMode.TwoPlayerCoop)
            {
                if (Player2 == null)
                {
                    Player2 = new TacticalPlayerRig(Context, PlayerSlotId.Player2, false, Blueprint.Player2HubSpawn, _customTraversalProbeBackend);
                }
                ActiveSessionMode = GameSessionMode.TwoPlayerCoop;
                LatestRadioOrDialogueLog = "Session switched to 2-Player Co-op.";
                return;
            }

            // Re-initialize authoritative session when toggling between strict 1P and 2P Co-op
            BuildContextAndRegisterStaticBlueprint(targetMode);
            if (targetMode == GameSessionMode.SinglePlayer)
            {
                ActiveControlledPlayerSlot = PlayerSlotId.Player1;
            }
            LatestRadioOrDialogueLog = targetMode == GameSessionMode.TwoPlayerCoop
                ? "Session initialized: 2-Player Co-op."
                : "Session initialized: Single-Player.";
        }

        /// <summary>
        /// Switches active local input &amp; camera control between Player 1 and Player 2 in 2-Player Co-op mode.
        /// The inactive operative holds their current position, stance, or First Aid state cleanly.
        /// </summary>
        public bool ToggleActiveControlledPlayer()
        {
            if (ActiveSessionMode != GameSessionMode.TwoPlayerCoop || Player2 == null)
            {
                ActiveControlledPlayerSlot = PlayerSlotId.Player1;
                LatestRadioOrDialogueLog = "Switch P1/P2 requires 2-Player Co-op mode (press [F2]).";
                return false;
            }

            ActiveControlledPlayerSlot = ActiveControlledPlayerSlot == PlayerSlotId.Player1
                ? PlayerSlotId.Player2
                : PlayerSlotId.Player1;
            LatestRadioOrDialogueLog = $"Active operative switched to {ActiveControlledPlayerSlot}.";
            return true;
        }

        /// <summary>
        /// Handles [F] Combat First Aid for the active operative:
        /// - If the inactive partner in 2P Co-op is injured and behind cover nearby, initiates accelerated Co-op Medical Support.
        /// - Otherwise signals whether solo First Aid should toggle on the active operative.
        /// </summary>
        public bool TryTriggerCoopMedicalAssistFromActivePlayer()
        {
            TacticalPlayerRig active = ActiveControlledPlayer;
            TacticalPlayerRig partner = InactivePartnerPlayer;
            if (active == null || partner == null || !partner.InjuryController.HasAnyInjury)
            {
                return false;
            }

            if (active.TryAssistPartnerFirstAid(partner))
            {
                LatestRadioOrDialogueLog = $"{active.PlayerSlot} assisting {partner.PlayerSlot} Combat First Aid (accelerated).";
                return true;
            }

            return false;
        }

        /// <summary>
        /// Handles [B] 2P Co-op Vertical Boost from the active operative to elevate their partner onto the high ledge.
        /// </summary>
        public bool TryTriggerCoopBoostFromActivePlayer()
        {
            TacticalPlayerRig active = ActiveControlledPlayer;
            TacticalPlayerRig partner = InactivePartnerPlayer;
            if (active == null || partner == null)
            {
                LatestRadioOrDialogueLog = "Co-op Boost requires 2-Player Co-op mode (press [F2]).";
                return false;
            }

            if (TryGetAnchorByLabel("S2_CoopBoostHighLedge", out TraversalAnchorDescriptor highLedge)
                && active.TryBoostPartnerToAnchor(partner, in highLedge))
            {
                LatestRadioOrDialogueLog = $"{active.PlayerSlot} boosting {partner.PlayerSlot} onto high Co-op ledge!";
                return true;
            }

            LatestRadioOrDialogueLog = "Move both P1 & P2 near the Co-op Boost High Wall (Station 2) to boost.";
            return false;
        }

        /// <summary>
        /// Advances the Mechanic Gym routing <paramref name="activePlayerInput"/> to <see cref="ActiveControlledPlayer"/>
        /// while keeping <see cref="InactivePartnerPlayer"/> parked stably in their current stance/cover/First Aid state.
        /// </summary>
        public void TickGymForActivePlayer(float deltaTime, in LocomotionInputSnapshot activePlayerInput)
        {
            if (ActiveControlledPlayerSlot == PlayerSlotId.Player2 && Player2 != null)
            {
                LocomotionInputSnapshot p1Idle = BuildParkedIdleInput(Player1);
                TickGym(deltaTime, in p1Idle, in activePlayerInput);
            }
            else
            {
                LocomotionInputSnapshot p2Idle = BuildParkedIdleInput(Player2);
                TickGym(deltaTime, in activePlayerInput, in p2Idle);
            }
        }

        /// <summary>
        /// Builds a zero-allocation 3D sight pose (eye position + 3D look vector) for an operative so both Player 1
        /// and Player 2 can evaluate Direct Line-of-Sight minimap visibility simultaneously in 2-Player Co-op.
        /// </summary>
        public static OperativeSightPose BuildOperativeSightPose(
            TacticalPlayerRig rig,
            Vector3? activeCameraForward3DOverride = null)
        {
            if (rig == null)
            {
                return OperativeSightPose.Inactive;
            }

            TacticalCharacterHsmController hsm = rig.HsmController;
            Vector3 look3D;
            if (activeCameraForward3DOverride.HasValue && activeCameraForward3DOverride.Value.sqrMagnitude > 0.0001f)
            {
                look3D = activeCameraForward3DOverride.Value.normalized;
            }
            else if (Mathf.Abs(hsm.AimYawDegrees) > 0.001f || Mathf.Abs(hsm.AimPitchDegrees) > 0.001f)
            {
                look3D = Quaternion.Euler(hsm.AimPitchDegrees, hsm.AimYawDegrees, 0f) * Vector3.forward;
            }
            else
            {
                look3D = hsm.Rotation * Vector3.forward;
            }

            return new OperativeSightPose(
                rig.PlayerSlot,
                hsm.VisualPerceptionTargetPosition,
                look3D,
                isActive: true);
        }

        private static LocomotionInputSnapshot BuildParkedIdleInput(TacticalPlayerRig rig)
        {
            if (rig == null)
            {
                return default;
            }

            Vector3 fwd = rig.HsmController.Rotation * Vector3.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude <= 0.001f)
            {
                fwd = Vector3.forward;
            }
            else
            {
                fwd.Normalize();
            }

            return new LocomotionInputSnapshot(
                Vector2.zero,
                fwd,
                rig.HsmController.CurrentStance,
                sprintHeld: false,
                slowWalkHeld: false,
                coverTogglePressed: false,
                traversalInteractPressed: false,
                requestedLean: LeanDirection.None,
                aimYawDegrees: rig.HsmController.AimYawDegrees,
                aimPitchDegrees: rig.HsmController.AimPitchDegrees,
                orientTowardAim: false);
        }

        public void TeleportPlayersToStation(GymStationId station)
        {
            if (!Blueprint.StationSpawnPoints.TryGetValue(station, out Vector3 spawn))
            {
                spawn = Blueprint.Player1HubSpawn;
            }

            Player1?.HsmController.ResetToGroundedAt(spawn);
            Player2?.HsmController.ResetToGroundedAt(spawn + new Vector3(1.2f, 0f, 0f));
        }

        /// <summary>
        /// Advances all Mechanic Gym subsystems deterministically by <paramref name="deltaTime"/> * <see cref="DebugTimeScale"/>.
        /// </summary>
        public void TickGym(float deltaTime, in LocomotionInputSnapshot p1Input, in LocomotionInputSnapshot p2Input = default)
        {
            if (_disposed || deltaTime <= 0f)
            {
                return;
            }

            float scaledDt = deltaTime * DebugTimeScale;

            Player1?.TickPlayer(in p1Input, scaledDt);
            if (Player2 != null)
            {
                Player2.TickPlayer(in p2Input, scaledDt);
                TacticalPlayerRig.TickCoopBoostPair(Context, Player1, Player2, scaledDt);
                TacticalPlayerRig.TickCoopBoostPair(Context, Player2, Player1, scaledDt);
            }

            TickPatrolLoops(scaledDt);
            Context.TickFrame(scaledDt, _playerPositionLookupDelegate);
        }

        /// <summary>
        /// Executes a named Mechanic Gym interactive trigger (Station 4 injury pads, Core Loop phases,
        /// Station 8 Spawn Reinforcements, Co-op Boost / First Aid, or Per-Station Reset).
        /// </summary>
        public bool ExecuteTrigger(GymTriggerActionType actionType, GymStationId station, TacticalPlayerRig actor = null)
        {
            TacticalPlayerRig targetPlayer = actor ?? Player1;
            switch (actionType)
            {
                case GymTriggerActionType.ResetStation:
                    ResetStation(station);
                    return true;

                case GymTriggerActionType.ToggleCoopMode:
                    SetSessionMode(ActiveSessionMode == GameSessionMode.SinglePlayer
                        ? GameSessionMode.TwoPlayerCoop
                        : GameSessionMode.SinglePlayer);
                    return true;

                case GymTriggerActionType.CoreLoopReconVantage:
                    Context.MissionLoop.ResetToReconnaissance();
                    return true;

                case GymTriggerActionType.CoreLoopInfiltration:
                    return Context.MissionLoop.TryTransitionTo(MissionLoopPhase.SilentInfiltration);

                case GymTriggerActionType.CoreLoopObjectiveAction:
                    return Context.MissionLoop.TryTransitionTo(MissionLoopPhase.TacticalNeutralizationOrBypass);

                case GymTriggerActionType.CoreLoopExtraction:
                    return Context.MissionLoop.TryTransitionTo(MissionLoopPhase.ExtractionOrRepositioning);

                case GymTriggerActionType.ApplyLowerLimbInjury:
                    if (targetPlayer == null) return false;
                    Context.InjuryModule.ApplyTrauma(targetPlayer.EntityId, new LimbTraumaImpact(
                        SimEntityId.Invalid, LimbRegion.LowerLimb, LimbInjurySeverity.Impaired, causesBleeding: true, targetPlayer.HsmController.Position, InjuryDamageSource.Gunshot));
                    return true;

                case GymTriggerActionType.ApplyUpperLimbInjury:
                    if (targetPlayer == null) return false;
                    Context.InjuryModule.ApplyTrauma(targetPlayer.EntityId, new LimbTraumaImpact(
                        SimEntityId.Invalid, LimbRegion.UpperLimb, LimbInjurySeverity.Impaired, causesBleeding: true, targetPlayer.HsmController.Position, InjuryDamageSource.Gunshot));
                    return true;

                case GymTriggerActionType.CoopFirstAidAssist:
                    return Player2 != null && Player1 != null && Player2.TryAssistPartnerFirstAid(Player1);

                case GymTriggerActionType.CoopBoostLaunch:
                    if (Player1 == null || Player2 == null) return false;
                    if (!TryGetAnchorByLabel("S2_CoopBoostHighLedge", out TraversalAnchorDescriptor highLedge)) return false;
                    return Player1.TryBoostPartnerToAnchor(Player2, in highLedge);

                case GymTriggerActionType.SpawnStation8Reinforcements:
                    return SpawnStation8Reinforcements() > 0;

                default:
                    return false;
            }
        }

        /// <summary>
        /// Spawns Station 8 reserve reinforcement guards. Per GDO Section 5, newly arrived reinforcements
        /// remain completely invisible on the minimap until manually spotted and tagged.
        /// </summary>
        public int SpawnStation8Reinforcements()
        {
            int newlySpawned = 0;
            for (int i = 0; i < _managedAgents.Count; i++)
            {
                ManagedGymAgent entry = _managedAgents[i];
                if (entry.Spec.Station != GymStationId.Station8_SituationalAwarenessMinimap
                    || !entry.Spec.IsReinforcementReserve
                    || entry.IsReinforcementSpawned)
                {
                    continue;
                }

                if (entry.Controller == null)
                {
                    entry.Controller = Context.SpawnAIUnit(
                        entry.Spec.SpawnPosition,
                        entry.Spec.SpawnForward,
                        entry.Spec.RoomId,
                        _customVisionBackend,
                        _allPlayerPositionsDelegate,
                        enrollInScheduledHQCheckIns: false);
                    entry.Controller.SetPlayerVisualTargetsProvider(_allPlayerVisualTargetsDelegate);
                    _agentById[entry.Controller.AgentId] = entry;
                }
                else
                {
                    entry.Controller.ResetToInitialState(
                        entry.Spec.SpawnPosition,
                        entry.Spec.SpawnForward,
                        entry.Spec.RoomId,
                        Context.Authority.AuthoritativeTime);
                    Context.AISocialModule.RegisterAgent(entry.Controller);
                }

                entry.IsReinforcementSpawned = true;
                entry.MovingToWaypointB = true;
                SpawnedStation8ReinforcementCount++;
                newlySpawned++;
            }

            if (newlySpawned > 0)
            {
                LatestRadioOrDialogueLog = $"Station 8: Spawned {newlySpawned} untagged reinforcements.";
            }

            return newlySpawned;
        }

        /// <summary>
        /// Zero-allocation deterministic reset for a single Mechanic Gym station (no scene reload, returns pooled records cleanly).
        /// </summary>
        public void ResetStation(GymStationId station)
        {
            double now = Context.Authority.AuthoritativeTime;
            float checkInInterval = Context.ConfigProvider.Current.AISocialNetwork.CheckInIntervalSeconds;

            for (int i = 0; i < _managedAgents.Count; i++)
            {
                ManagedGymAgent entry = _managedAgents[i];
                if (entry.Spec.Station != station)
                {
                    continue;
                }

                if (entry.Spec.IsReinforcementReserve)
                {
                    if (entry.Controller != null && entry.IsReinforcementSpawned)
                    {
                        Context.SituationalUIModule.ManualTaggingService.TryUntagTarget(entry.Controller.AgentId);
                        entry.Controller.ReturnSpawnedBloodMarkersToPool();
                        Context.AISocialModule.UnregisterAgent(entry.Controller.AgentId);
                        entry.IsReinforcementSpawned = false;
                    }
                    continue;
                }

                if (entry.Controller != null)
                {
                    entry.Controller.ResetToInitialState(entry.Spec.SpawnPosition, entry.Spec.SpawnForward, entry.Spec.RoomId, now);
                    entry.MovingToWaypointB = true;
                    Context.SituationalUIModule.ManualTaggingService.TryUntagTarget(entry.Controller.AgentId);

                    if (entry.Spec.EnrollHQCheckIn)
                    {
                        Context.AISocialModule.HQCheckInScheduler.ResetAgentCheckIn(entry.Controller.AgentId, now + checkInInterval);
                    }
                }
            }

            if (station == GymStationId.Station8_SituationalAwarenessMinimap)
            {
                SpawnedStation8ReinforcementCount = 0;
            }

            if (station == GymStationId.Station7_LivingAICommunication)
            {
                Context.AISocialModule.ConversationCoordinator.ResetAllConversations();
                StartConfiguredConversationsForStation(station);
                Context.AISocialModule.HQCheckInScheduler.ResetGlobalHQAlertState(now);
            }

            if (station == GymStationId.CentralHubAndCoreLoop)
            {
                Context.MissionLoop.ResetToReconnaissance();
                Context.AISocialModule.HQCheckInScheduler.ResetGlobalHQAlertState(now);
            }

            if (station == GymStationId.Station4_LocationalInjuryAndFirstAid)
            {
                ResetPlayerInjuriesAndFirstAid();
            }

            Context.AcousticModule.ClearDebugRays();
            StationResetCount++;
            LatestRadioOrDialogueLog = $"Reset {station} (zero-alloc).";
        }

        /// <summary>
        /// Zero-allocation deterministic full-scene reset restoring every station, AI agent, Blackboard,
        /// HQ check-in timer, pooled blood decal, limb injury, and minimap tag without reloading the scene.
        /// </summary>
        public void ResetEntireGym()
        {
            double now = Context.Authority.AuthoritativeTime;

            Context.InjuryModule.ReturnAllBloodMarkersToPool();
            Context.AISocialModule.ReturnAllBloodMarkersToPool();
            Context.SituationalUIModule.ManualTaggingService.ClearAllTags();
            Context.AISocialModule.ConversationCoordinator.ResetAllConversations();
            Context.AISocialModule.HQCheckInScheduler.ResetGlobalHQAlertState(now);
            Context.AcousticModule.ClearDebugRays();
            Context.MissionLoop.ResetToReconnaissance();

            ResetPlayerInjuriesAndFirstAid();
            TeleportPlayersToStation(GymStationId.CentralHubAndCoreLoop);

            for (int s = 0; s <= (int)GymStationId.Station8_SituationalAwarenessMinimap; s++)
            {
                ResetStation((GymStationId)s);
            }

            FullResetCount++;
            LatestRadioOrDialogueLog = "Full Mechanic Gym reset complete (zero scene reload).";
        }

        public int CopyCheckInStatuses(List<RadioCheckInStatus> destination)
        {
            return Context.AISocialModule.HQCheckInScheduler.CopyAllStatuses(destination, clearDestination: true);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisposeCurrentContext();
        }

        private void BuildContextAndRegisterStaticBlueprint(GameSessionMode mode)
        {
            DisposeCurrentContext();

            ActiveSessionMode = mode;
            AuthorityRole role = mode == GameSessionMode.TwoPlayerCoop
                ? AuthorityRole.AuthoritativeHost
                : AuthorityRole.LocalSinglePlayer;

            Context = new GameArchitectureContext(
                mode,
                role,
                _balanceConfigJsonPath,
                fallbackConfigAsset: null,
                customReplicator: null,
                customOcclusionBackend: _customOcclusionBackend,
                customTagLosValidator: _customTagLosValidator);

            // Subscribe event-driven functional radio/dialogue telemetry placeholders
            Context.EventBus.Subscribe<ConversationStateChangedEvent>(HandleConversationStateChanged);
            Context.EventBus.Subscribe<HQCheckInStatusChangedEvent>(HandleHQCheckInStatusChanged);
            Context.EventBus.Subscribe<HQAlertStateChangedEvent>(HandleHQAlertStateChanged);

            // 1. Register static topography bounds & obstacles (minimap topography-only layer)
            Context.SituationalUIModule.TopographyProvider.SetTopography(
                new TopographyLayerDescriptor(Blueprint.GymTopographyBounds, elevationFloorIndex: 0, metersPerMapUnit: 1f));
            for (int i = 0; i < Blueprint.GeometryBlocks.Count; i++)
            {
                GreyboxBlockSpec block = Blueprint.GeometryBlocks[i];
                if (block.IncludeOnMinimapTopography)
                {
                    Context.SituationalUIModule.TopographyProvider.RegisterStaticObstacle(
                        new TopographyObstacleDescriptor(block.Center, block.Size, 0f, 0));
                }
            }

            // 2. Register static baked acoustic room-portal graph ONCE at load
            for (int i = 0; i < Blueprint.AcousticRooms.Count; i++)
            {
                AcousticRoomDescriptor room = Blueprint.AcousticRooms[i];
                Context.AcousticGraphCache.RegisterRoom(in room);
            }
            for (int i = 0; i < Blueprint.AcousticPortals.Count; i++)
            {
                AcousticPortalDescriptor portal = Blueprint.AcousticPortals[i];
                Context.AcousticGraphCache.RegisterPortal(in portal);
            }

            // 3. Register static cover nodes into SpatialPartitioningService
            for (int i = 0; i < Blueprint.CoverNodes.Count; i++)
            {
                GymCoverNodeSpec c = Blueprint.CoverNodes[i];
                Context.SpatialService.CoverNodes.Insert(new CoverNodeSpatialRecord
                {
                    NodeEntityId = Context.Authority.AllocateAuthoritativeEntityId(),
                    CoverNodeId = c.CoverNodeId,
                    Position = c.Position,
                    CoverNormal = c.Normal,
                    SegmentStart = c.SegmentStart,
                    SegmentEnd = c.SegmentEnd,
                    CoverHeightMeters = c.CoverHeightMeters,
                    CoverHeightType = c.HeightType,
                    SupportsLeftLean = c.LeftLean,
                    SupportsRightLean = c.RightLean,
                    SupportsUpLean = c.UpLean
                });
            }

            // 4. Register static traversal anchors/splines into TraversalEnvironmentRegistry
            _anchorByLabel.Clear();
            for (int i = 0; i < Blueprint.TraversalAnchors.Count; i++)
            {
                GymTraversalSpec t = Blueprint.TraversalAnchors[i];
                var descriptor = new TraversalAnchorDescriptor(
                    Context.Authority.AllocateAuthoritativeEntityId(),
                    t.Mode,
                    t.WorldPosition,
                    t.SurfaceNormal,
                    t.HeightMeters,
                    t.RequiresCoopBoost,
                    t.SegmentStart,
                    t.SegmentEnd,
                    t.MantleDestination);
                Context.LocomotionModule.EnvironmentRegistry.RegisterAnchor(in descriptor);
                _anchorByLabel[t.Label] = descriptor;
            }

            // 4b. Precompute O(1) Topological Ledge Corner Adjacency Graph & [sMin, sMax] Safe Inset Bounds once at scene load
            var locoCfg = Context.ConfigProvider.Current.LocomotionAndTraversal;
            float standoff = locoCfg.WallStandoffOffset > 0.1f
                ? locoCfg.WallStandoffOffset
                : locoCfg.CapsuleRadius + locoCfg.CapsuleSkinWidth + locoCfg.LedgeWallStandoffBuffer;
            float safeEndInset = Mathf.Max(
                locoCfg.LedgeEndSafeInset > 0.1f ? locoCfg.LedgeEndSafeInset : 0.55f,
                locoCfg.CapsuleRadius + (locoCfg.HandSpanHalfWidth > 0.05f ? locoCfg.HandSpanHalfWidth : 0.20f));
            Context.LocomotionModule.EnvironmentRegistry.RebuildLedgeGraph(
                locoCfg.CornerConnectionRadius > 0.15f ? locoCfg.CornerConnectionRadius : 0.85f,
                locoCfg.HorizontalLedgeVerticalTolerance > 0.05f ? locoCfg.HorizontalLedgeVerticalTolerance : 0.95f,
                standoff,
                locoCfg.LedgeHangVerticalOffset,
                safeEndInset,
                locoCfg.CapsuleRadius,
                locoCfg.CapsuleHeight,
                _customTraversalProbeBackend);

            // 5. Spawn Player 1 (and Player 2 in Co-op)
            Player1 = new TacticalPlayerRig(Context, PlayerSlotId.Player1, true, Blueprint.Player1HubSpawn, _customTraversalProbeBackend);
            if (mode == GameSessionMode.TwoPlayerCoop)
            {
                Player2 = new TacticalPlayerRig(Context, PlayerSlotId.Player2, false, Blueprint.Player2HubSpawn, _customTraversalProbeBackend);
            }

            // 6. Spawn all station AI agents (leaving Station 8 reinforcement reserves unspawned until triggered)
            _managedAgents.Clear();
            _agentByLabel.Clear();
            _agentById.Clear();
            SpawnedStation8ReinforcementCount = 0;

            for (int i = 0; i < Blueprint.AgentSpecs.Count; i++)
            {
                GymAgentSpec spec = Blueprint.AgentSpecs[i];
                var managed = new ManagedGymAgent
                {
                    Spec = spec,
                    MovingToWaypointB = true,
                    IsReinforcementSpawned = !spec.IsReinforcementReserve
                };

                if (!spec.IsReinforcementReserve)
                {
                    managed.Controller = Context.SpawnAIUnit(
                        spec.SpawnPosition,
                        spec.SpawnForward,
                        spec.RoomId,
                        _customVisionBackend,
                        _allPlayerPositionsDelegate,
                        spec.EnrollHQCheckIn);
                    managed.Controller.SetPlayerVisualTargetsProvider(_allPlayerVisualTargetsDelegate);
                    _agentById[managed.Controller.AgentId] = managed;
                }

                _managedAgents.Add(managed);
                _agentByLabel[spec.TagLabel] = managed;
            }

            // 7. Start Station 7A face-to-face and radio conversations
            StartConfiguredConversationsForStation(GymStationId.Station7_LivingAICommunication);
        }

        private void StartConfiguredConversationsForStation(GymStationId station)
        {
            for (int i = 0; i < Blueprint.ConversationSpecs.Count; i++)
            {
                GymConversationSpec conv = Blueprint.ConversationSpecs[i];
                if (conv.Station != station)
                {
                    continue;
                }

                if (_agentByLabel.TryGetValue(conv.AgentALabel, out ManagedGymAgent a)
                    && _agentByLabel.TryGetValue(conv.AgentBLabel, out ManagedGymAgent b)
                    && a.Controller != null && b.Controller != null)
                {
                    Context.AISocialModule.ConversationCoordinator.TryStartConversation(
                        a.Controller.AgentId,
                        b.Controller.AgentId,
                        conv.Medium,
                        out _);
                }
            }
        }

        private void ResetPlayerInjuriesAndFirstAid()
        {
            if (Player1 != null)
            {
                Context.InjuryModule.FirstAidCoordinator.CancelFirstAid(Player1.EntityId);
                Player1.InjuryController.ResetToHealthy();
            }
            if (Player2 != null)
            {
                Context.InjuryModule.FirstAidCoordinator.CancelFirstAid(Player2.EntityId);
                Player2.InjuryController.ResetToHealthy();
            }
        }

        private void TickPatrolLoops(float deltaTime)
        {
            for (int i = 0; i < _managedAgents.Count; i++)
            {
                ManagedGymAgent entry = _managedAgents[i];
                if (entry.Controller == null
                    || !entry.Spec.HasPatrolLoop
                    || entry.Controller.VitalState != AgentVitalState.Active
                    || entry.Controller.CurrentAlertTier >= AIAlertTier.Alerted)
                {
                    continue;
                }

                Vector3 target = entry.MovingToWaypointB ? entry.Spec.PatrolWaypointB : entry.Spec.SpawnPosition;
                Vector3 current = entry.Controller.WorldPosition;
                Vector3 next = Vector3.MoveTowards(current, target, entry.Spec.PatrolSpeed * deltaTime);
                Vector3 delta = target - current;
                Vector3 forward = delta.sqrMagnitude > 0.001f ? delta.normalized : entry.Controller.ForwardDirection;

                entry.Controller.SetPose(next, forward, entry.Spec.RoomId);

                if ((next - target).sqrMagnitude <= 0.01f)
                {
                    entry.MovingToWaypointB = !entry.MovingToWaypointB;
                }
            }
        }

        private Vector3 LookupPlayerPosition(SimEntityId entityId)
        {
            if (Player1 != null && Player1.EntityId == entityId) return Player1.HsmController.Position;
            if (Player2 != null && Player2.EntityId == entityId) return Player2.HsmController.Position;
            return Vector3.zero;
        }

        private int FillActivePlayerPositions(Vector3[] buffer)
        {
            int count = 0;
            if (Player1 != null && count < buffer.Length) buffer[count++] = Player1.HsmController.Position;
            if (Player2 != null && count < buffer.Length) buffer[count++] = Player2.HsmController.Position;
            return count;
        }

        private int FillActivePlayerVisualTargets(Vector3[] buffer)
        {
            int count = 0;
            if (Player1 != null && count < buffer.Length) buffer[count++] = Player1.HsmController.VisualPerceptionTargetPosition;
            if (Player2 != null && count < buffer.Length) buffer[count++] = Player2.HsmController.VisualPerceptionTargetPosition;
            return count;
        }

        private void HandleConversationStateChanged(in ConversationStateChangedEvent evt)
        {
            if (evt.CurrentState == ConversationState.InterruptedAbruptly)
            {
                LatestRadioOrDialogueLog = "AI Hail: \"Hey, do you copy? What's going on?\" [ALERTED]";
            }
        }

        private void HandleHQCheckInStatusChanged(in HQCheckInStatusChangedEvent evt)
        {
            if (evt.CurrentState == RadioLinkState.CheckInOverdue)
            {
                LatestRadioOrDialogueLog = "HQ Hail: \"Check-in post alpha, report status.\" [OVERDUE]";
            }
            else if (evt.CurrentState == RadioLinkState.ContactLost)
            {
                LatestRadioOrDialogueLog = "HQ Alarm: \"Post alpha contact lost! Dispatching QRF.\"";
            }
        }

        private void HandleHQAlertStateChanged(in HQAlertStateChangedEvent evt)
        {
            LatestRadioOrDialogueLog = $"HQ Posture Escalated: {evt.CurrentState}";
        }

        private void DisposeCurrentContext()
        {
            if (Context != null)
            {
                Context.EventBus.Unsubscribe<ConversationStateChangedEvent>(HandleConversationStateChanged);
                Context.EventBus.Unsubscribe<HQCheckInStatusChangedEvent>(HandleHQCheckInStatusChanged);
                Context.EventBus.Unsubscribe<HQAlertStateChangedEvent>(HandleHQAlertStateChanged);
            }

            Player2?.Dispose();
            Player2 = null;
            Player1?.Dispose();
            Player1 = null;

            Context?.Dispose();
            Context = null;
        }
    }
}
