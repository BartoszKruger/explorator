using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.LocomotionAndTraversal;
using Explorator.Modules.SituationalAwarenessUI;
using UnityEngine;

namespace Explorator.MechanicGym
{
    public enum GymStationId : byte
    {
        CentralHubAndCoreLoop = 0,
        Station1_LocomotionAcoustics = 1,
        Station2_VerticalTraversalParkour = 2,
        Station3_CoverAndPeeking = 3,
        Station4_LocationalInjuryAndFirstAid = 4,
        Station5_AcousticsOcclusionPropagation = 5,
        Station6_NeutralizationAftermath = 6,
        Station7_LivingAICommunication = 7,
        Station8_SituationalAwarenessMinimap = 8
    }

    public enum GreyboxVisualCategory : byte
    {
        Floor = 0,
        Wall = 1,
        CoverLow = 2,
        CoverHigh = 3,
        Pipe = 4,
        Ledge = 5,
        CoopBoostAnchor = 6,
        TriggerZone = 7,
        ReservedPedestal = 8,
        Platform = 9
    }

    public enum GymTriggerActionType : byte
    {
        ResetStation = 0,
        ToggleCoopMode = 1,
        CoreLoopReconVantage = 2,
        CoreLoopInfiltration = 3,
        CoreLoopObjectiveAction = 4,
        CoreLoopExtraction = 5,
        ApplyLowerLimbInjury = 6,
        ApplyUpperLimbInjury = 7,
        CoopFirstAidAssist = 8,
        CoopBoostLaunch = 9,
        SpawnStation8Reinforcements = 10
    }

    public readonly struct GreyboxBlockSpec
    {
        public readonly GymStationId Station;
        public readonly string Name;
        public readonly Vector3 Center;
        public readonly Vector3 Size;
        public readonly GreyboxVisualCategory Category;
        public readonly bool IncludeOnMinimapTopography;
        public readonly bool IsTriggerColliderOnly;

        public GreyboxBlockSpec(
            GymStationId station,
            string name,
            Vector3 center,
            Vector3 size,
            GreyboxVisualCategory category,
            bool includeOnMinimapTopography = false,
            bool isTriggerColliderOnly = false)
        {
            Station = station;
            Name = name;
            Center = center;
            Size = size;
            Category = category;
            IncludeOnMinimapTopography = includeOnMinimapTopography;
            IsTriggerColliderOnly = isTriggerColliderOnly;
        }
    }

    public readonly struct GymSignageSpec
    {
        public readonly GymStationId Station;
        public readonly Vector3 Position;
        public readonly string Label;

        public GymSignageSpec(GymStationId station, Vector3 position, string label)
        {
            Station = station;
            Position = position;
            Label = label;
        }
    }

    public readonly struct GymCoverNodeSpec
    {
        public readonly GymStationId Station;
        public readonly CoverNodeId CoverNodeId;
        public readonly Vector3 Position;
        public readonly Vector3 Normal;
        public readonly Vector3 SegmentStart;
        public readonly Vector3 SegmentEnd;
        public readonly float CoverHeightMeters;
        public readonly CoverAttachmentState HeightType;
        public readonly bool LeftLean;
        public readonly bool RightLean;
        public readonly bool UpLean;

        public GymCoverNodeSpec(
            GymStationId station,
            int coverId,
            Vector3 position,
            Vector3 normal,
            CoverAttachmentState heightType,
            bool leftLean,
            bool rightLean,
            bool upLean,
            Vector3 segmentStart = default,
            Vector3 segmentEnd = default,
            float coverHeightMeters = 0f)
        {
            Station = station;
            CoverNodeId = new CoverNodeId(coverId);
            Position = position;
            Normal = normal.normalized;
            SegmentStart = segmentStart;
            SegmentEnd = segmentEnd;
            CoverHeightMeters = coverHeightMeters;
            HeightType = heightType;
            LeftLean = leftLean;
            RightLean = rightLean;
            UpLean = upLean;
        }
    }

    public readonly struct GymTraversalSpec
    {
        public readonly GymStationId Station;
        public readonly string Label;
        public readonly TraversalMode Mode;
        public readonly Vector3 WorldPosition;
        public readonly Vector3 SegmentStart;
        public readonly Vector3 SegmentEnd;
        public readonly Vector3 SurfaceNormal;
        public readonly Vector3 MantleDestination;
        public readonly float HeightMeters;
        public readonly bool RequiresCoopBoost;

        public GymTraversalSpec(
            GymStationId station,
            string label,
            TraversalMode mode,
            Vector3 worldPosition,
            Vector3 segmentStart,
            Vector3 segmentEnd,
            Vector3 surfaceNormal,
            Vector3 mantleDestination,
            float heightMeters,
            bool requiresCoopBoost)
        {
            Station = station;
            Label = label;
            Mode = mode;
            WorldPosition = worldPosition;
            SegmentStart = segmentStart;
            SegmentEnd = segmentEnd;
            SurfaceNormal = surfaceNormal.normalized;
            MantleDestination = mantleDestination;
            HeightMeters = heightMeters;
            RequiresCoopBoost = requiresCoopBoost;
        }
    }

    public readonly struct GymAgentSpec
    {
        public readonly GymStationId Station;
        public readonly string TagLabel;
        public readonly Vector3 SpawnPosition;
        public readonly Vector3 SpawnForward;
        public readonly RoomId RoomId;
        public readonly Vector3 PatrolWaypointB;
        public readonly bool HasPatrolLoop;
        public readonly float PatrolSpeed;
        public readonly bool EnrollHQCheckIn;
        public readonly bool IsReinforcementReserve;
        public readonly string RadioCallsignPlaceholder;

        public GymAgentSpec(
            GymStationId station,
            string tagLabel,
            Vector3 spawnPosition,
            Vector3 spawnForward,
            RoomId roomId,
            bool hasPatrolLoop = false,
            Vector3? patrolWaypointB = null,
            float patrolSpeed = 1.6f,
            bool enrollHQCheckIn = false,
            bool isReinforcementReserve = false,
            string radioCallsignPlaceholder = null)
        {
            Station = station;
            TagLabel = tagLabel;
            SpawnPosition = spawnPosition;
            SpawnForward = spawnForward.normalized;
            RoomId = roomId;
            HasPatrolLoop = hasPatrolLoop;
            PatrolWaypointB = patrolWaypointB ?? spawnPosition;
            PatrolSpeed = patrolSpeed;
            EnrollHQCheckIn = enrollHQCheckIn;
            IsReinforcementReserve = isReinforcementReserve;
            RadioCallsignPlaceholder = radioCallsignPlaceholder ?? string.Empty;
        }
    }

    public readonly struct GymConversationSpec
    {
        public readonly GymStationId Station;
        public readonly string AgentALabel;
        public readonly string AgentBLabel;
        public readonly ConversationMedium Medium;
        public readonly string ActivePlaceholderLine;
        public readonly string InterruptedHailPlaceholder;

        public GymConversationSpec(
            GymStationId station,
            string agentALabel,
            string agentBLabel,
            ConversationMedium medium,
            string activePlaceholderLine,
            string interruptedHailPlaceholder)
        {
            Station = station;
            AgentALabel = agentALabel;
            AgentBLabel = agentBLabel;
            Medium = medium;
            ActivePlaceholderLine = activePlaceholderLine;
            InterruptedHailPlaceholder = interruptedHailPlaceholder;
        }
    }

    public readonly struct GymTriggerSpec
    {
        public readonly GymStationId Station;
        public readonly GymTriggerActionType ActionType;
        public readonly Vector3 Position;
        public readonly float Radius;
        public readonly string Label;

        public GymTriggerSpec(
            GymStationId station,
            GymTriggerActionType actionType,
            Vector3 position,
            float radius,
            string label)
        {
            Station = station;
            ActionType = actionType;
            Position = position;
            Radius = radius;
            Label = label;
        }
    }

    /// <summary>
    /// Deterministic architectural &amp; systemic blueprint for the complete GDO v1.0 Mechanic Gym:
    /// Central Hub + 4-Phase Core Loop Micro-Arena + Section 7 Reserved Pedestal + Stations 1 through 8.
    /// Shared identically by the Unity Editor static scene baker and headless/runtime verification tests.
    /// </summary>
    public sealed class MechanicGymLayoutBlueprint
    {
        public readonly Dictionary<GymStationId, Vector3> StationSpawnPoints = new Dictionary<GymStationId, Vector3>(10);
        public readonly List<GreyboxBlockSpec> GeometryBlocks = new List<GreyboxBlockSpec>(160);
        public readonly List<GymSignageSpec> Signage = new List<GymSignageSpec>(40);
        public readonly List<AcousticRoomDescriptor> AcousticRooms = new List<AcousticRoomDescriptor>(16);
        public readonly List<AcousticPortalDescriptor> AcousticPortals = new List<AcousticPortalDescriptor>(16);
        public readonly List<GymCoverNodeSpec> CoverNodes = new List<GymCoverNodeSpec>(32);
        public readonly List<GymTraversalSpec> TraversalAnchors = new List<GymTraversalSpec>(32);
        public readonly List<GymAgentSpec> AgentSpecs = new List<GymAgentSpec>(32);
        public readonly List<GymConversationSpec> ConversationSpecs = new List<GymConversationSpec>(8);
        public readonly List<GymTriggerSpec> TriggerSpecs = new List<GymTriggerSpec>(32);

        public Vector3 Player1HubSpawn => new Vector3(-2f, 0f, -2f);
        public Vector3 Player2HubSpawn => new Vector3(2f, 0f, -2f);
        public Vector3 ReservedSection7PedestalPosition => new Vector3(-10f, 0f, 4f);
        public Bounds GymTopographyBounds => new Bounds
        {
            center = new Vector3(70f, 5f, -45f),
            extents = new Vector3(110f, 20f, 100f)
        };

        public static MechanicGymLayoutBlueprint BuildDefault()
        {
            var bp = new MechanicGymLayoutBlueprint();
            bp.BuildCentralHubAndCoreLoop();
            bp.BuildStation1_LocomotionAndAcoustics();
            bp.BuildStation2_VerticalTraversalAndParkour();
            bp.BuildStation3_CoverAndPeeking();
            bp.BuildStation4_LocationalInjuryAndFirstAid();
            bp.BuildStation5_AcousticsOcclusionAndPropagation();
            bp.BuildStation6_NeutralizationAftermath();
            bp.BuildStation7_LivingAICommunication();
            bp.BuildStation8_SituationalAwarenessMinimap();
            bp.BuildInterStationConnectingWalkways();
            return bp;
        }

        private void BuildCentralHubAndCoreLoop()
        {
            const GymStationId st = GymStationId.CentralHubAndCoreLoop;
            StationSpawnPoints[st] = Player1HubSpawn;

            // Ground slab (extended cleanly eastward to host the 5-Stage Tactical Traversal Test Gauntlet in plain sight of spawn)
            AddBlock(st, "Hub_Floor", new Vector3(6f, -0.5f, 14f), new Vector3(48f, 1f, 44f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, new Vector3(0f, 4.5f, -6f), "CENTRAL HUB & CORE GAMEPLAY LOOP ARENA (GDO SEC 1 & 6)"));

            // Section 7 Reserved Pedestal (strictly inactive & empty)
            AddBlock(st, "Section7_Reserved_Pedestal", ReservedSection7PedestalPosition + new Vector3(0f, 0.6f, 0f), new Vector3(2.2f, 1.2f, 1.4f), GreyboxVisualCategory.ReservedPedestal, true);
            Signage.Add(new GymSignageSpec(st, ReservedSection7PedestalPosition + new Vector3(0f, 2.3f, 0f), EmptyReservedEquipmentSlot.PedestalLabel));

            // 1P / 2P Co-op toggle pad & Hub reset pad
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ToggleCoopMode, new Vector3(8f, 0f, -2f), 1.6f, "TOGGLE 1P / 2P CO-OP"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, new Vector3(-8f, 0f, -2f), 1.6f, "RESET HUB & CORE LOOP"));

            // Core Loop Phase 1: Elevated Recon Vantage Point
            AddBlock(st, "CoreLoop_ReconVantage", new Vector3(0f, 3.5f, 8f), new Vector3(8f, 0.5f, 4f), GreyboxVisualCategory.Platform, true);
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.CoreLoopReconVantage, new Vector3(0f, 3.8f, 8f), 2.5f, "PHASE 1: RECON & MANUAL TAGGING"));
            Signage.Add(new GymSignageSpec(st, new Vector3(0f, 5.5f, 8f), "PHASE 1: RECON VANTAGE (MANUAL TAG)"));

            // Core Loop Phase 2: Infiltration Path (Cover + Overhead Pipe)
            AddBlock(st, "CoreLoop_CoverLow", new Vector3(-3f, 0.55f, 15f), new Vector3(3.2f, 1.1f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            AddBlock(st, "CoreLoop_CoverHigh", new Vector3(3f, 1.1f, 18f), new Vector3(3.2f, 2.2f, 0.8f), GreyboxVisualCategory.CoverHigh, true);
            CoverNodes.Add(new GymCoverNodeSpec(st, 1001, new Vector3(-3f, 0f, 14.3f), Vector3.back, CoverAttachmentState.LowCover, true, true, true));
            CoverNodes.Add(new GymCoverNodeSpec(st, 1002, new Vector3(3f, 0f, 17.3f), Vector3.back, CoverAttachmentState.HighCover, true, true, false));

            AddBlock(st, "CoreLoop_OverheadPipe", new Vector3(0f, 3.1f, 17f), new Vector3(0.3f, 0.3f, 8f), GreyboxVisualCategory.Pipe, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "CoreLoop_OverheadPipeAnchor", TraversalMode.HorizontalPipeHang,
                new Vector3(0f, 3.0f, 17f), new Vector3(0f, 3.0f, 13f), new Vector3(0f, 3.0f, 21f),
                Vector3.down, new Vector3(0f, 3.6f, 21f), 3.0f, false));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.CoreLoopInfiltration, new Vector3(0f, 0f, 17f), 4f, "PHASE 2: SILENT INFILTRATION"));

            // Core Loop Phase 3: Guarded Objective Room (radio-linked sentry)
            var hubRoom = new RoomId(10);
            AcousticRooms.Add(new AcousticRoomDescriptor(hubRoom, AcousticEnvironmentType.SemiEnclosed, new Vector3(0f, 0f, 24f)));
            AddBlock(st, "CoreLoop_ObjWallL", new Vector3(-6f, 1.8f, 24f), new Vector3(0.6f, 3.6f, 8f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "CoreLoop_ObjWallR", new Vector3(6f, 1.8f, 24f), new Vector3(0.6f, 3.6f, 8f), GreyboxVisualCategory.Wall, true);
            AgentSpecs.Add(new GymAgentSpec(
                st, "CoreLoop_Sentry", new Vector3(0f, 0f, 24f), Vector3.back, hubRoom,
                hasPatrolLoop: true, patrolWaypointB: new Vector3(3.5f, 0f, 24f), patrolSpeed: 1.4f,
                enrollHQCheckIn: true, radioCallsignPlaceholder: "Check-in post core-alpha"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.CoreLoopObjectiveAction, new Vector3(0f, 0f, 24f), 3.5f, "PHASE 3: TACTICAL ACTION"));

            // Core Loop Phase 4: Extraction Zone
            AddBlock(st, "CoreLoop_ExtractionPad", new Vector3(0f, 0.05f, 31f), new Vector3(5f, 0.1f, 4f), GreyboxVisualCategory.TriggerZone, false, true);
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.CoreLoopExtraction, new Vector3(0f, 0f, 31f), 2.5f, "PHASE 4: EXTRACTION ZONE"));
            Signage.Add(new GymSignageSpec(st, new Vector3(0f, 3.0f, 31f), "PHASE 4: EXTRACTION / REPOSITIONING"));

            // =========================================================================================
            // TACTICAL TRAVERSAL TEST GAUNTLET (STAGES 1-5) — VISIBLE IMMEDIATELY BESIDE HUB SPAWN
            // Placed at x = [13..25], z = [3..21] in plain sight of Player 1 spawn (-2, 0, -2)
            // =========================================================================================
            Signage.Add(new GymSignageSpec(st, new Vector3(16.5f, 7.6f, 1.5f), "TACTICAL TRAVERSAL GAUNTLET\n(STAGES 1 - 5)"));

            // STAGE 1 — Wall-Mounted Vertical Pipe to Adjacent Upper Architectural Ledge (2.0m solid walkable top deck!)
            AddBlock(st, "Gauntlet_S1_Wall", new Vector3(16.5f, 2.5f, 5.0f), new Vector3(6.8f, 5.0f, 2.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "Gauntlet_S1_PipeMesh", new Vector3(14.0f, 2.55f, 3.85f), new Vector3(0.26f, 4.3f, 0.26f), GreyboxVisualCategory.Pipe, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S1_UpperLedgeMesh", new Vector3(17.3f, 3.0f, 3.9f), new Vector3(3.4f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S1_VerticalPipe", TraversalMode.PipeClimb,
                new Vector3(14.0f, 1.8f, 3.85f), new Vector3(14.0f, 0.5f, 3.85f), new Vector3(14.0f, 4.6f, 3.85f),
                Vector3.back, new Vector3(14.0f, 5.05f, 5.0f), 4.6f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S1_UpperLedge", TraversalMode.LedgeHang,
                new Vector3(17.3f, 3.0f, 3.9f), new Vector3(15.6f, 3.0f, 3.9f), new Vector3(19.0f, 3.0f, 3.9f),
                Vector3.back, new Vector3(17.3f, 5.05f, 5.0f), 3.0f, false));
            Signage.Add(new GymSignageSpec(st, new Vector3(14.5f, 5.75f, 3.8f), "STAGE 1: PIPE -> LEDGE\n[Hold Space+W] Climb | [D+Space] Jump"));

            // STAGE 2 — 4-Sided Square Ledge Block (Unobstructed 360-Degree Corner-to-Corner Wrap)
            AddBlock(st, "Gauntlet_S2_SquareBlock", new Vector3(16.0f, 2.2f, 11.5f), new Vector3(4.0f, 4.4f, 4.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "Gauntlet_S2_Ledge_SouthMesh", new Vector3(16.0f, 2.0f, 9.45f), new Vector3(4.0f, 0.2f, 0.24f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S2_Ledge_EastMesh", new Vector3(18.05f, 2.0f, 11.5f), new Vector3(0.24f, 0.2f, 4.0f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S2_Ledge_NorthMesh", new Vector3(16.0f, 2.0f, 13.55f), new Vector3(4.0f, 0.2f, 0.24f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S2_Ledge_WestMesh", new Vector3(13.95f, 2.0f, 11.5f), new Vector3(0.24f, 0.2f, 4.0f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S2_Ledge_South", TraversalMode.LedgeHang,
                new Vector3(16.0f, 2.0f, 9.45f), new Vector3(14.0f, 2.0f, 9.45f), new Vector3(18.0f, 2.0f, 9.45f),
                Vector3.back, new Vector3(16.0f, 4.5f, 11.5f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S2_Ledge_East", TraversalMode.LedgeHang,
                new Vector3(18.05f, 2.0f, 11.5f), new Vector3(18.05f, 2.0f, 9.5f), new Vector3(18.05f, 2.0f, 13.5f),
                Vector3.right, new Vector3(16.0f, 4.5f, 11.5f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S2_Ledge_North", TraversalMode.LedgeHang,
                new Vector3(16.0f, 2.0f, 13.55f), new Vector3(18.0f, 2.0f, 13.55f), new Vector3(14.0f, 2.0f, 13.55f),
                Vector3.forward, new Vector3(16.0f, 4.5f, 11.5f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S2_Ledge_West", TraversalMode.LedgeHang,
                new Vector3(13.95f, 2.0f, 11.5f), new Vector3(13.95f, 2.0f, 13.5f), new Vector3(13.95f, 2.0f, 9.5f),
                Vector3.left, new Vector3(16.0f, 4.5f, 11.5f), 2.0f, false));
            Signage.Add(new GymSignageSpec(st, new Vector3(16.0f, 5.15f, 9.2f), "STAGE 2: 4-SIDED BLOCK\n[Hold A/D] Wrap All 4 Corners"));

            // STAGES 3 & 4 — Horizontal Left/Right Ledge Jumps + Upward Overhead Ledge Jump (2.0m solid walkable top deck!)
            AddBlock(st, "Gauntlet_S34_Wall", new Vector3(18.5f, 3.0f, 21.0f), new Vector3(11.6f, 6.0f, 2.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "Gauntlet_S3_LedgeLeftMesh", new Vector3(15.25f, 2.0f, 19.9f), new Vector3(3.5f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S3_LedgeRightMesh", new Vector3(21.0f, 2.0f, 19.9f), new Vector3(4.0f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S4_LedgeUpperMesh", new Vector3(21.0f, 3.6f, 19.9f), new Vector3(4.0f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S3_LedgeLeft", TraversalMode.LedgeHang,
                new Vector3(15.25f, 2.0f, 19.9f), new Vector3(13.5f, 2.0f, 19.9f), new Vector3(17.0f, 2.0f, 19.9f),
                Vector3.back, new Vector3(15.25f, 6.05f, 21.0f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S3_LedgeRight", TraversalMode.LedgeHang,
                new Vector3(21.0f, 2.0f, 19.9f), new Vector3(19.0f, 2.0f, 19.9f), new Vector3(23.0f, 2.0f, 19.9f),
                Vector3.back, new Vector3(21.0f, 6.05f, 21.0f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S4_LedgeUpper", TraversalMode.LedgeHang,
                new Vector3(21.0f, 3.6f, 19.9f), new Vector3(19.0f, 3.6f, 19.9f), new Vector3(23.0f, 3.6f, 19.9f),
                Vector3.back, new Vector3(21.0f, 6.05f, 21.0f), 3.6f, false));
            Signage.Add(new GymSignageSpec(st, new Vector3(14.6f, 6.85f, 19.8f), "STAGE 3: HORIZONTAL JUMPS\n[D+Space] Right | [A+Space] Left"));
            Signage.Add(new GymSignageSpec(st, new Vector3(22.0f, 6.85f, 19.8f), "STAGE 4: OVERHEAD LEDGE\n[Space] Jump Up"));

            // STAGE 5 — Opposing Wall Behind Stage 4 with Walkable Top Shelf (y = 4.5m) & 3 Vertically Stacked Ledges
            // Tests: S+Space Backward Jump -> Top-Out Shelf -> Hold Ctrl Top-Edge Mount -> Tap Ctrl 1-Tier Drops -> Hold Ctrl Bypass to Ground!
            AddBlock(st, "Gauntlet_S5_BackWallShelf", new Vector3(21.0f, 2.25f, 16.5f), new Vector3(5.0f, 4.5f, 2.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "Gauntlet_S5_BackLedgeMesh", new Vector3(21.0f, 3.6f, 17.55f), new Vector3(4.0f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S5_MidLedgeMesh", new Vector3(21.0f, 2.45f, 17.55f), new Vector3(4.0f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "Gauntlet_S5_LowLedgeMesh", new Vector3(21.0f, 1.35f, 17.55f), new Vector3(4.0f, 0.2f, 0.26f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S5_BackLedge", TraversalMode.LedgeHang,
                new Vector3(21.0f, 3.6f, 17.55f), new Vector3(23.0f, 3.6f, 17.55f), new Vector3(19.0f, 3.6f, 17.55f),
                Vector3.forward, new Vector3(21.0f, 4.55f, 16.5f), 3.6f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S5_MidLedge", TraversalMode.LedgeHang,
                new Vector3(21.0f, 2.45f, 17.55f), new Vector3(23.0f, 2.45f, 17.55f), new Vector3(19.0f, 2.45f, 17.55f),
                Vector3.forward, new Vector3(21.0f, 4.55f, 16.5f), 2.45f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "Gauntlet_S5_LowLedge", TraversalMode.LedgeHang,
                new Vector3(21.0f, 1.35f, 17.55f), new Vector3(23.0f, 1.35f, 17.55f), new Vector3(19.0f, 1.35f, 17.55f),
                Vector3.forward, new Vector3(21.0f, 4.55f, 16.5f), 1.35f, false));
            Signage.Add(new GymSignageSpec(st, new Vector3(21.2f, 5.35f, 15.2f), "STAGE 5: BACK JUMP & CTRL DESCENT\n[S+Space] Shelf | [Ctrl] Mount/Tap/Hold"));
        }

        private void BuildStation1_LocomotionAndAcoustics()
        {
            const GymStationId st = GymStationId.Station1_LocomotionAcoustics;
            Vector3 o = new Vector3(45f, 0f, 0f);
            StationSpawnPoints[st] = o + new Vector3(0f, 0f, -12f);

            AddBlock(st, "S1_FloorTrack", o + new Vector3(0f, -0.5f, 0f), new Vector3(24f, 1f, 34f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 4.2f, -14f), "STATION 1: LOCOMOTION & ACOUSTIC PROFILES (GDO SEC 2.2)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-8f, 0f, -12f), 1.6f, "RESET STATION 1"));

            // Calibrated distance markers (5m, 10m, 15m, 20m, 25m)
            for (int d = 5; d <= 25; d += 5)
            {
                AddBlock(st, $"S1_Marker_{d}m", o + new Vector3(0f, 0.02f, -12f + d), new Vector3(6f, 0.04f, 0.25f), GreyboxVisualCategory.TriggerZone, false, true);
                Signage.Add(new GymSignageSpec(st, o + new Vector3(-4.5f, 1.0f, -12f + d), $"{d}m"));
            }

            var s1Room = new RoomId(101);
            AcousticRooms.Add(new AcousticRoomDescriptor(s1Room, AcousticEnvironmentType.OpenSpace, o));

            // Stationary AI listeners at calibrated lateral distances (3m = Stealth, 8m = Walk, 16m = Sprint)
            AgentSpecs.Add(new GymAgentSpec(st, "S1_Listener_3m", o + new Vector3(3f, 0f, 0f), Vector3.left, s1Room));
            AgentSpecs.Add(new GymAgentSpec(st, "S1_Listener_8m", o + new Vector3(8f, 0f, 0f), Vector3.left, s1Room));
            AgentSpecs.Add(new GymAgentSpec(st, "S1_Listener_16m", o + new Vector3(11.5f, 0f, 11f), Vector3.left, s1Room));

            // Low-Clearance Prone Crawl Barrier / Underpass (0.85m opening: blocks Stand 1.8m & Crouch 1.2m; fits Prone 0.55m!)
            AddBlock(st, "S1_ProneUnderpass_PillarL", o + new Vector3(-9.4f, 1.05f, -2.0f), new Vector3(0.8f, 2.1f, 3.2f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S1_ProneUnderpass_PillarR", o + new Vector3(-5.0f, 1.05f, -2.0f), new Vector3(0.8f, 2.1f, 3.2f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S1_ProneUnderpass_Beam", o + new Vector3(-7.2f, 1.475f, -2.0f), new Vector3(5.2f, 1.25f, 3.2f), GreyboxVisualCategory.Wall, true);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-7.2f, 2.95f, -3.8f), "PRONE CRAWL UNDERPASS (0.85m)\n[X] Crawl Under | Stand/Crouch Blocked"));
        }

        private void BuildStation2_VerticalTraversalAndParkour()
        {
            const GymStationId st = GymStationId.Station2_VerticalTraversalParkour;
            Vector3 o = new Vector3(95f, 0f, 0f);
            StationSpawnPoints[st] = o + new Vector3(0f, 0f, -12f);

            AddBlock(st, "S2_Floor", o + new Vector3(0f, -0.5f, 12f), new Vector3(52f, 1f, 64f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 5.4f, -15f), "STATION 2: VERTICAL TRAVERSAL & TACTICAL PARKOUR (GDO SEC 2.1 & 6)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-14f, 0f, -12f), 1.6f, "RESET STATION 2"));

            var s2Room = new RoomId(201);
            AcousticRooms.Add(new AcousticRoomDescriptor(s2Room, AcousticEnvironmentType.OpenSpace, o));

            // Low Obstacle Vault test block (Tap Space -> immediate vault)
            AddBlock(st, "S2_LowVaultObstacle", o + new Vector3(-10f, 0.5f, -7.5f), new Vector3(3.6f, 1.0f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-10f, 2.0f, -7.5f), "LOW OBSTACLE VAULT (TAP SPACE)"));

            // High Wall / Shipping Container for Hold-Space LedgeHang -> Space Top-Out
            AddBlock(st, "S2_ShippingContainer", o + new Vector3(-10f, 1.2f, 0f), new Vector3(4f, 2.4f, 7f), GreyboxVisualCategory.Wall, true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_ContainerMantle", TraversalMode.WallScale,
                o + new Vector3(-10f, 2.3f, -3.5f), o + new Vector3(-12f, 2.3f, -3.5f), o + new Vector3(-8f, 2.3f, -3.5f),
                Vector3.back, o + new Vector3(-10f, 2.5f, -2.5f), 2.4f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-10f, 3.6f, -3.5f), "HIGH WALL / CONTAINER (HOLD SPACE HANG -> SPACE TOP-OUT)"));

            // Long Multi-Story Vertical Climb Pipe (W climbs up, S climbs down, Space/Ctrl drops)
            AddBlock(st, "S2_TallPipeTower", o + new Vector3(-18f, 5.0f, 4f), new Vector3(4.0f, 10.0f, 4.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_LongVerticalPipeMesh", o + new Vector3(-18f, 5.0f, 1.85f), new Vector3(0.26f, 9.6f, 0.26f), GreyboxVisualCategory.Pipe, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_LongVerticalClimbPipe", TraversalMode.PipeClimb,
                o + new Vector3(-18f, 1.6f, 1.80f), o + new Vector3(-18f, 0.6f, 1.80f), o + new Vector3(-18f, 9.7f, 1.80f),
                Vector3.back, o + new Vector3(-18f, 10.1f, 3.2f), 9.7f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-18f, 11.2f, 1.8f), "LONG VERTICAL CLIMB PIPE (HOLD SPACE / W-S / SPACE-CTRL DROP)"));

            // Vertical Facade Pipe leading to Elevated Walkway
            AddBlock(st, "S2_FacadeWall", o + new Vector3(-2f, 2.5f, 6f), new Vector3(6f, 5f, 1f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_VerticalPipe", o + new Vector3(-2f, 2.5f, 5.3f), new Vector3(0.25f, 4.6f, 0.25f), GreyboxVisualCategory.Pipe, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_ElevatedWalkway", o + new Vector3(-2f, 4.8f, 8.5f), new Vector3(8f, 0.4f, 4f), GreyboxVisualCategory.Platform, true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_VerticalFacadePipe", TraversalMode.PipeClimb,
                o + new Vector3(-2f, 1.8f, 5.2f), o + new Vector3(-2f, 0.5f, 5.2f), o + new Vector3(-2f, 4.8f, 5.2f),
                Vector3.back, o + new Vector3(-2f, 5.1f, 7.0f), 4.8f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-2f, 5.8f, 5.2f), "VERTICAL FACADE PIPE (W/S CLIMB)"));

            // Extended Overhead Horizontal Pipe Course suspended beneath ceiling walkway over active AI patrol route
            AddBlock(st, "S2_OverheadPipeCeilingBeam", o + new Vector3(6f, 3.75f, 2f), new Vector3(2.4f, 0.35f, 12.8f), GreyboxVisualCategory.Platform, true);
            AddBlock(st, "S2_OverheadPipePillarS", o + new Vector3(7.4f, 1.85f, -4.2f), new Vector3(0.6f, 3.7f, 0.6f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_OverheadPipePillarN", o + new Vector3(7.4f, 1.85f, 8.2f), new Vector3(0.6f, 3.7f, 0.6f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_OverheadCeilingPipe", o + new Vector3(6f, 3.0f, 2f), new Vector3(0.25f, 0.25f, 12.0f), GreyboxVisualCategory.Pipe, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_CeilingPipeHang", TraversalMode.HorizontalPipeHang,
                o + new Vector3(6f, 2.95f, 2.0f), o + new Vector3(6f, 2.95f, -3.8f), o + new Vector3(6f, 2.95f, 7.8f),
                Vector3.down, o + new Vector3(6f, 3.95f, 7.8f), 2.95f, false));
            AgentSpecs.Add(new GymAgentSpec(
                st, "S2_UnderPipePatrol", o + new Vector3(6f, 0f, -2.5f), Vector3.forward, s2Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(6f, 0f, 6.5f), patrolSpeed: 1.5f));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(6f, 4.6f, -3.5f), "OVERHEAD HORIZONTAL PIPE CRAWL (W/S ARM-LEG WRAP / SPACE-CTRL DROP)"));

            // Multi-Ledge Course 1: Horizontal Ledge-Gap Wall (2.0m solid full-thickness walkable top deck!)
            AddBlock(st, "S2_LedgeWall", o + new Vector3(14.6f, 2.5f, 2f), new Vector3(2.0f, 5f, 12f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_LedgeA", o + new Vector3(13.4f, 1.5f, -2f), new Vector3(0.4f, 0.2f, 4f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_LedgeB_Horiz", o + new Vector3(13.4f, 1.5f, 4f), new Vector3(0.4f, 0.2f, 4f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_LedgeC_Vert", o + new Vector3(13.4f, 3.0f, 4f), new Vector3(0.4f, 0.2f, 4f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_LedgeShimmyA", TraversalMode.LedgeHang,
                o + new Vector3(13.2f, 1.5f, -2f), o + new Vector3(13.2f, 1.5f, -4f), o + new Vector3(13.2f, 1.5f, 0f),
                Vector3.left, o + new Vector3(14.6f, 5.05f, -2f), 1.5f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_LedgeHorizJumpB", TraversalMode.LedgeHang,
                o + new Vector3(13.2f, 1.5f, 4f), o + new Vector3(13.2f, 1.5f, 2f), o + new Vector3(13.2f, 1.5f, 6f),
                Vector3.left, o + new Vector3(14.6f, 5.05f, 4f), 1.5f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_LedgeVertJumpC", TraversalMode.LedgeHang,
                o + new Vector3(13.2f, 3.0f, 4f), o + new Vector3(13.2f, 3.0f, 2f), o + new Vector3(13.2f, 3.0f, 6f),
                Vector3.left, o + new Vector3(14.6f, 5.05f, 4f), 3.0f, false));
            AgentSpecs.Add(new GymAgentSpec(st, "S2_LedgeAcousticGuard", o + new Vector3(10.5f, 0f, 1f), Vector3.right, s2Room));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(13.2f, 5.6f, 1f), "HORIZONTAL LEDGE-GAP WALL (A/D SHIMMY + A/D+SPACE JUMP)"));

            // Multi-Ledge Course 2: Vertical Multi-Tier Ledge Wall (2.4m solid full-thickness walkable roof!)
            AddBlock(st, "S2_MultiTierWall", o + new Vector3(16f, 3.1f, 17.5f), new Vector3(6.4f, 6.2f, 2.4f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_TierLedge1Mesh", o + new Vector3(16f, 1.8f, 16.15f), new Vector3(5.6f, 0.2f, 0.35f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_TierLedge2Mesh", o + new Vector3(16f, 3.5f, 16.15f), new Vector3(5.6f, 0.2f, 0.35f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_TierLedge3Mesh", o + new Vector3(16f, 5.2f, 16.15f), new Vector3(5.6f, 0.2f, 0.35f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_TierLedge1", TraversalMode.LedgeHang,
                o + new Vector3(16f, 1.8f, 16.1f), o + new Vector3(13.4f, 1.8f, 16.1f), o + new Vector3(18.6f, 1.8f, 16.1f),
                Vector3.back, o + new Vector3(16f, 6.25f, 17.5f), 1.8f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_TierLedge2", TraversalMode.LedgeHang,
                o + new Vector3(16f, 3.5f, 16.1f), o + new Vector3(13.4f, 3.5f, 16.1f), o + new Vector3(18.6f, 3.5f, 16.1f),
                Vector3.back, o + new Vector3(16f, 6.25f, 17.5f), 3.5f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_TierLedge3", TraversalMode.LedgeHang,
                o + new Vector3(16f, 5.2f, 16.1f), o + new Vector3(13.4f, 5.2f, 16.1f), o + new Vector3(18.6f, 5.2f, 16.1f),
                Vector3.back, o + new Vector3(16f, 6.25f, 17.5f), 5.2f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(16f, 7.0f, 16.1f), "VERTICAL MULTI-TIER LEDGE WALL (3 TIERS -> TOP-OUT / CTRL DROP)"));

            // Multi-Ledge Course 3: Parallel Alley Ledge Corridor (1.8m solid walls preserving exact 2.6m inner alley gap!)
            AddBlock(st, "S2_AlleyWallFront", o + new Vector3(4f, 2.2f, 15.1f), new Vector3(6.0f, 4.4f, 1.8f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_AlleyWallBack", o + new Vector3(4f, 2.2f, 19.5f), new Vector3(6.0f, 4.4f, 1.8f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_AlleyLedgeAMesh", o + new Vector3(4f, 2.0f, 16.15f), new Vector3(5.2f, 0.2f, 0.35f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_AlleyLedgeBMesh", o + new Vector3(4f, 2.0f, 18.45f), new Vector3(5.2f, 0.2f, 0.35f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_AlleyLedgeA", TraversalMode.LedgeHang,
                o + new Vector3(4f, 2.0f, 16.15f), o + new Vector3(1.5f, 2.0f, 16.15f), o + new Vector3(6.5f, 2.0f, 16.15f),
                Vector3.forward, o + new Vector3(4f, 4.45f, 15.1f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_AlleyLedgeB", TraversalMode.LedgeHang,
                o + new Vector3(4f, 2.0f, 18.45f), o + new Vector3(1.5f, 2.0f, 18.45f), o + new Vector3(6.5f, 2.0f, 18.45f),
                Vector3.back, o + new Vector3(4f, 4.45f, 19.5f), 2.0f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(4f, 5.2f, 17.3f), "PARALLEL ALLEY LEDGE CORRIDOR (S + SPACE BACKWARD JUMP)"));

            // Cooperative Boost Wall/Ledge (unreachable by single player: y = 3.3m, RequiresCoopBoost = true)
            AddBlock(st, "S2_CoopBoostWall", o + new Vector3(-10f, 1.8f, 10f), new Vector3(4f, 3.6f, 2f), GreyboxVisualCategory.CoopBoostAnchor, true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_CoopBoostHighLedge", TraversalMode.LedgeHang,
                o + new Vector3(-10f, 3.3f, 8.9f), o + new Vector3(-11.5f, 3.3f, 8.9f), o + new Vector3(-8.5f, 3.3f, 8.9f),
                Vector3.back, o + new Vector3(-10f, 3.7f, 10f), 3.3f, requiresCoopBoost: true));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.CoopBoostLaunch, o + new Vector3(-10f, 0f, 7.8f), 2.0f, "2P CO-OP BOOST WALL"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-10f, 4.4f, 8.9f), "2P CO-OP BOOST LEDGE (OUT OF SOLO REACH)"));

            // STRUCTURE A — Outer (Convex) Corner Ledge Pillar (unobstructed 90-degree front/right/left corner wrap)
            AddBlock(st, "S2_OuterCornerPillar", o + new Vector3(-16f, 2.2f, 27f), new Vector3(4.0f, 4.4f, 4.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_OuterCorner_FrontLedgeMesh", o + new Vector3(-16f, 2.0f, 24.9f), new Vector3(4.0f, 0.2f, 0.25f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_OuterCorner_RightLedgeMesh", o + new Vector3(-13.9f, 2.0f, 27f), new Vector3(0.25f, 0.2f, 4.0f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_OuterCorner_LeftLedgeMesh", o + new Vector3(-18.1f, 2.0f, 27f), new Vector3(0.25f, 0.2f, 4.0f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_OuterCorner_FrontLedge", TraversalMode.LedgeHang,
                o + new Vector3(-16f, 2.0f, 24.9f), o + new Vector3(-18.0f, 2.0f, 24.9f), o + new Vector3(-14.0f, 2.0f, 24.9f),
                Vector3.back, o + new Vector3(-16f, 4.5f, 27f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_OuterCorner_RightLedge", TraversalMode.LedgeHang,
                o + new Vector3(-13.9f, 2.0f, 27f), o + new Vector3(-13.9f, 2.0f, 25.0f), o + new Vector3(-13.9f, 2.0f, 29.0f),
                Vector3.right, o + new Vector3(-16f, 4.5f, 27f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_OuterCorner_LeftLedge", TraversalMode.LedgeHang,
                o + new Vector3(-18.1f, 2.0f, 27f), o + new Vector3(-18.1f, 2.0f, 25.0f), o + new Vector3(-18.1f, 2.0f, 29.0f),
                Vector3.left, o + new Vector3(-16f, 4.5f, 27f), 2.0f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-16f, 5.2f, 24.9f), "STRUCTURE A: OUTER (CONVEX) CORNER PILLAR (A/D WRAP)"));

            // STRUCTURE B — Inner (Concave) Corner Ledge Wall (1.8m solid walls preserving exact inner faces at z=29.0 & x=-2.8!)
            AddBlock(st, "S2_InnerCornerWallBack", o + new Vector3(-5.0f, 2.2f, 29.9f), new Vector3(4.4f, 4.4f, 1.8f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_InnerCornerWallRight", o + new Vector3(-1.9f, 2.2f, 27.5f), new Vector3(1.8f, 4.4f, 6.6f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_InnerCorner_BackLedgeMesh", o + new Vector3(-5.0f, 2.0f, 28.9f), new Vector3(4.2f, 0.2f, 0.25f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_InnerCorner_RightLedgeMesh", o + new Vector3(-2.9f, 2.0f, 26.8f), new Vector3(0.25f, 0.2f, 4.4f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_InnerCorner_BackLedge", TraversalMode.LedgeHang,
                o + new Vector3(-5.0f, 2.0f, 28.9f), o + new Vector3(-7.0f, 2.0f, 28.9f), o + new Vector3(-2.9f, 2.0f, 28.9f),
                Vector3.back, o + new Vector3(-5.0f, 4.45f, 29.9f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_InnerCorner_RightWallLedge", TraversalMode.LedgeHang,
                o + new Vector3(-2.9f, 2.0f, 26.8f), o + new Vector3(-2.9f, 2.0f, 24.6f), o + new Vector3(-2.9f, 2.0f, 28.9f),
                Vector3.left, o + new Vector3(-1.9f, 4.45f, 27.5f), 2.0f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-5.0f, 5.2f, 28.9f), "STRUCTURE B: INNER (CONCAVE) CORNER WALL (A/D INNER WRAP)"));

            // STRUCTURE C — Obstructed Corner Ledge Test (solid perpendicular partition blocks wrap without clipping)
            AddBlock(st, "S2_ObstructedCornerPillar", o + new Vector3(6.0f, 2.2f, 27.0f), new Vector3(4.0f, 4.4f, 4.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_ObstructedCorner_PartitionWall", o + new Vector3(8.2f, 2.2f, 23.6f), new Vector3(0.6f, 4.4f, 3.0f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_ObstructedCorner_FrontLedgeMesh", o + new Vector3(6.0f, 2.0f, 24.9f), new Vector3(4.0f, 0.2f, 0.25f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_ObstructedCorner_RightLedgeMesh", o + new Vector3(8.1f, 2.0f, 27.0f), new Vector3(0.25f, 0.2f, 4.0f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_ObstructedCorner_FrontLedge", TraversalMode.LedgeHang,
                o + new Vector3(6.0f, 2.0f, 24.9f), o + new Vector3(4.0f, 2.0f, 24.9f), o + new Vector3(8.0f, 2.0f, 24.9f),
                Vector3.back, o + new Vector3(6.0f, 4.45f, 27.0f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_ObstructedCorner_RightLedge", TraversalMode.LedgeHang,
                o + new Vector3(8.1f, 2.0f, 27.0f), o + new Vector3(8.1f, 2.0f, 25.0f), o + new Vector3(8.1f, 2.0f, 29.0f),
                Vector3.right, o + new Vector3(6.0f, 4.45f, 27.0f), 2.0f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(6.0f, 5.2f, 24.9f), "STRUCTURE C: OBSTRUCTED CORNER (SOLID WALL BLOCKS WRAP)"));

            // STRUCTURE D — Left & Right Horizontal Ledge-Jump Wall (single continuous 24m x 2.2m solid flush top deck!)
            AddBlock(st, "S2_HorizJumpWall", o + new Vector3(2.5f, 2.5f, 39.1f), new Vector3(24.0f, 5.0f, 2.2f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S2_HorizJump_Ledge1Mesh", o + new Vector3(-6.25f, 2.0f, 37.9f), new Vector3(3.5f, 0.2f, 0.28f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_HorizJump_Ledge2Mesh", o + new Vector3(-1.55f, 2.0f, 37.9f), new Vector3(3.5f, 0.2f, 0.28f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_HorizJump_Ledge3Mesh", o + new Vector3(4.15f, 2.0f, 37.9f), new Vector3(3.5f, 0.2f, 0.28f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            AddBlock(st, "S2_HorizJump_Ledge4Mesh", o + new Vector3(10.75f, 2.0f, 37.9f), new Vector3(3.5f, 0.2f, 0.28f), GreyboxVisualCategory.Ledge, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_HorizJump_Ledge1", TraversalMode.LedgeHang,
                o + new Vector3(-6.25f, 2.0f, 37.9f), o + new Vector3(-8.0f, 2.0f, 37.9f), o + new Vector3(-4.5f, 2.0f, 37.9f),
                Vector3.back, o + new Vector3(-6.25f, 5.05f, 39.1f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_HorizJump_Ledge2", TraversalMode.LedgeHang,
                o + new Vector3(-1.55f, 2.0f, 37.9f), o + new Vector3(-3.3f, 2.0f, 37.9f), o + new Vector3(0.2f, 2.0f, 37.9f),
                Vector3.back, o + new Vector3(-1.55f, 5.05f, 39.1f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_HorizJump_Ledge3", TraversalMode.LedgeHang,
                o + new Vector3(4.15f, 2.0f, 37.9f), o + new Vector3(2.4f, 2.0f, 37.9f), o + new Vector3(5.9f, 2.0f, 37.9f),
                Vector3.back, o + new Vector3(4.15f, 5.05f, 39.1f), 2.0f, false));
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S2_HorizJump_Ledge4", TraversalMode.LedgeHang,
                o + new Vector3(10.75f, 2.0f, 37.9f), o + new Vector3(9.0f, 2.0f, 37.9f), o + new Vector3(12.5f, 2.0f, 37.9f),
                Vector3.back, o + new Vector3(10.75f, 5.05f, 39.1f), 2.0f, false));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(2.5f, 5.8f, 37.9f), "STRUCTURE D: LEFT/RIGHT HORIZONTAL LEDGE-JUMP WALL (A/D+SPACE | 1.2m / 2.2m / 3.1m)"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-3.9f, 3.2f, 37.9f), "1.2m SHORT GAP"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(1.3f, 3.2f, 37.9f), "2.2m MED GAP"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(7.45f, 3.2f, 37.9f), "3.1m MAX GAP"));
        }

        private void BuildStation3_CoverAndPeeking()
        {
            const GymStationId st = GymStationId.Station3_CoverAndPeeking;
            Vector3 o = new Vector3(145f, 0f, 0f);
            StationSpawnPoints[st] = o + new Vector3(-8f, 0f, -12f);

            AddBlock(st, "S3_Floor", o + new Vector3(0f, -0.5f, 0f), new Vector3(36f, 1f, 34f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 4.4f, -14.5f), "STATION 3: DYNAMIC COVER, LATERAL A/D & CAMERA TRANSFER (GDO SEC 2.1)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-13f, 0f, -12f), 1.6f, "RESET STATION 3"));

            // 1. CONTINUOUS STEPPED COVER WALL (High 2.0m -> Low 1.0m -> Extra-Low 0.75m; zero head protrusion!)
            AddBlock(st, "S3_SteppedCover_High", o + new Vector3(-10f, 1.0f, -7.5f), new Vector3(4.0f, 2.0f, 0.8f), GreyboxVisualCategory.CoverHigh, true);
            AddBlock(st, "S3_SteppedCover_Low", o + new Vector3(-6f, 0.50f, -7.5f), new Vector3(4.0f, 1.0f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            AddBlock(st, "S3_SteppedCover_ExtraLow", o + new Vector3(-2f, 0.375f, -7.5f), new Vector3(4.0f, 0.75f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            CoverNodes.Add(new GymCoverNodeSpec(st, 3010, o + new Vector3(-10f, 0f, -8.2f), Vector3.back, CoverAttachmentState.HighCover, true, true, false,
                o + new Vector3(-12f, 0f, -8.2f), o + new Vector3(-8f, 0f, -8.2f), 2.0f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3011, o + new Vector3(-6f, 0f, -8.2f), Vector3.back, CoverAttachmentState.LowCover, true, true, true,
                o + new Vector3(-8f, 0f, -8.2f), o + new Vector3(-4f, 0f, -8.2f), 1.0f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3012, o + new Vector3(-2f, 0f, -8.2f), Vector3.back, CoverAttachmentState.LowCover, true, true, true,
                o + new Vector3(-4f, 0f, -8.2f), o + new Vector3(0f, 0f, -8.2f), 0.75f));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-6f, 2.8f, -7.5f), "STEPPED COVER (2.0m -> 1.0m -> 0.75m)\n[C] Attach | [A/D] Auto-Duck Zero Protrusion"));

            // 2. LONG STRAIGHT + 90-DEGREE ANGLED COVER WALLS (Smooth A/D Lateral Movement & Left/Right Turning)
            AddBlock(st, "S3_LongCoverWall", o + new Vector3(7.0f, 0.525f, -7.5f), new Vector3(6.0f, 1.05f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            AddBlock(st, "S3_AngledCoverWing", o + new Vector3(10.4f, 1.0f, -5.5f), new Vector3(0.8f, 2.0f, 4.8f), GreyboxVisualCategory.CoverHigh, true);
            CoverNodes.Add(new GymCoverNodeSpec(st, 3013, o + new Vector3(7.0f, 0f, -8.2f), Vector3.back, CoverAttachmentState.LowCover, true, true, true,
                o + new Vector3(4.0f, 0f, -8.2f), o + new Vector3(10.0f, 0f, -8.2f), 1.05f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3014, o + new Vector3(11.1f, 0f, -5.5f), Vector3.right, CoverAttachmentState.HighCover, true, true, false,
                o + new Vector3(11.1f, 0f, -7.9f), o + new Vector3(11.1f, 0f, -3.1f), 2.0f));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(7.5f, 2.8f, -7.5f), "LONG & ANGLED COVER\n[A/D] Left/Right Turn & Edge Inset"));

            // 3. SEPARATED MULTI-DISTANCE / MULTI-ANGLE COVER BLOCKS (Camera-Directed Cover-to-Cover [Space] / [V])
            AddBlock(st, "S3_CoverLow_1", o + new Vector3(-8f, 0.55f, -2f), new Vector3(2.8f, 1.1f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            AddBlock(st, "S3_CoverHigh_2", o + new Vector3(-3.4f, 1.1f, -2f), new Vector3(2.8f, 2.2f, 0.8f), GreyboxVisualCategory.CoverHigh, true);
            AddBlock(st, "S3_CoverLow_3", o + new Vector3(2.0f, 0.55f, -2f), new Vector3(2.8f, 1.1f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            AddBlock(st, "S3_CoverHigh_4", o + new Vector3(8.0f, 1.1f, -2f), new Vector3(2.8f, 2.2f, 0.8f), GreyboxVisualCategory.CoverHigh, true);
            AddBlock(st, "S3_CoverTransfer_FarLow", o + new Vector3(-2.5f, 0.50f, 2.5f), new Vector3(3.2f, 1.0f, 0.8f), GreyboxVisualCategory.CoverLow, true);
            AddBlock(st, "S3_CoverTransfer_AngledHigh", o + new Vector3(5.0f, 1.0f, 2.5f), new Vector3(3.0f, 2.0f, 0.8f), GreyboxVisualCategory.CoverHigh, true);

            CoverNodes.Add(new GymCoverNodeSpec(st, 3001, o + new Vector3(-8f, 0f, -2.7f), Vector3.back, CoverAttachmentState.LowCover, true, true, true,
                o + new Vector3(-9.4f, 0f, -2.7f), o + new Vector3(-6.6f, 0f, -2.7f), 1.1f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3002, o + new Vector3(-3.4f, 0f, -2.7f), Vector3.back, CoverAttachmentState.HighCover, true, true, false,
                o + new Vector3(-4.8f, 0f, -2.7f), o + new Vector3(-2.0f, 0f, -2.7f), 2.2f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3003, o + new Vector3(2.0f, 0f, -2.7f), Vector3.back, CoverAttachmentState.LowCover, true, true, true,
                o + new Vector3(0.6f, 0f, -2.7f), o + new Vector3(3.4f, 0f, -2.7f), 1.1f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3004, o + new Vector3(8.0f, 0f, -2.7f), Vector3.back, CoverAttachmentState.HighCover, true, true, false,
                o + new Vector3(6.6f, 0f, -2.7f), o + new Vector3(9.4f, 0f, -2.7f), 2.2f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3015, o + new Vector3(-2.5f, 0f, 1.8f), Vector3.back, CoverAttachmentState.LowCover, true, true, true,
                o + new Vector3(-4.1f, 0f, 1.8f), o + new Vector3(-0.9f, 0f, 1.8f), 1.0f));
            CoverNodes.Add(new GymCoverNodeSpec(st, 3016, o + new Vector3(5.0f, 0f, 1.8f), Vector3.back, CoverAttachmentState.HighCover, true, true, false,
                o + new Vector3(3.5f, 0f, 1.8f), o + new Vector3(6.5f, 0f, 1.8f), 2.0f));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(1.0f, 3.0f, 2.5f), "CAMERA-DIRECTED COVER-TO-COVER\nAim at Next Cover + Press [Space] or [V]"));

            var s3Room = new RoomId(301);
            AcousticRooms.Add(new AcousticRoomDescriptor(s3Room, AcousticEnvironmentType.Corridor, o + new Vector3(0f, 0f, 7f)));
            AgentSpecs.Add(new GymAgentSpec(
                st, "S3_CorridorSentry", o + new Vector3(-6f, 0f, 8f), Vector3.right, s3Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(8f, 0f, 8f), patrolSpeed: 1.5f));
        }

        private void BuildStation4_LocationalInjuryAndFirstAid()
        {
            const GymStationId st = GymStationId.Station4_LocationalInjuryAndFirstAid;
            Vector3 o = new Vector3(45f, 0f, -55f);
            StationSpawnPoints[st] = o + new Vector3(0f, 0f, -12f);

            AddBlock(st, "S4_Floor", o + new Vector3(0f, -0.5f, 0f), new Vector3(34f, 1f, 32f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 4.5f, -14f), "STATION 4: LOCATIONAL INJURY & COMBAT FIRST AID (GDO SEC 3 & 6)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-13f, 0f, -12f), 1.6f, "RESET STATION 4"));

            // Controlled Lower Limb & Upper Limb damage triggers
            AddBlock(st, "S4_LowerLimbPad", o + new Vector3(-6f, 0.05f, -4f), new Vector3(2.5f, 0.1f, 2.5f), GreyboxVisualCategory.TriggerZone, false, true);
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ApplyLowerLimbInjury, o + new Vector3(-6f, 0f, -4f), 1.5f, "INFLICT LOWER LIMB INJURY (LEGS)"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-6f, 1.8f, -4f), "TRIGGER: LEG INJURY (LIMP + HARD LOCKS)"));

            AddBlock(st, "S4_UpperLimbPad", o + new Vector3(6f, 0.05f, -4f), new Vector3(2.5f, 0.1f, 2.5f), GreyboxVisualCategory.TriggerZone, false, true);
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ApplyUpperLimbInjury, o + new Vector3(6f, 0f, -4f), 1.5f, "INFLICT UPPER LIMB INJURY (ARMS)"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(6f, 1.8f, -4f), "TRIGGER: ARM INJURY (SWAY/RECOIL/SLOW CLIMB)"));

            // High Drop Platform (5.0m > MinFallHeightForLegInjuryMeters)
            AddBlock(st, "S4_HighDropPlatform", o + new Vector3(0f, 5.0f, 8f), new Vector3(5f, 0.4f, 4f), GreyboxVisualCategory.Platform, true);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 6.4f, 8f), "5m HIGH DROP PLATFORM (FALL LEG INJURY)"));

            // Safe Cover Blocks for Combat First Aid & 2P Co-op Medical Support
            AddBlock(st, "S4_FirstAidCover_L", o + new Vector3(-6f, 1.0f, 2f), new Vector3(3.2f, 2.0f, 0.8f), GreyboxVisualCategory.CoverHigh, true);
            AddBlock(st, "S4_FirstAidCover_R", o + new Vector3(6f, 1.0f, 2f), new Vector3(3.2f, 2.0f, 0.8f), GreyboxVisualCategory.CoverHigh, true);
            CoverNodes.Add(new GymCoverNodeSpec(st, 4001, o + new Vector3(-6f, 0f, 1.3f), Vector3.back, CoverAttachmentState.HighCover, true, true, false));
            CoverNodes.Add(new GymCoverNodeSpec(st, 4002, o + new Vector3(6f, 0f, 1.3f), Vector3.back, CoverAttachmentState.HighCover, true, true, false));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.CoopFirstAidAssist, o + new Vector3(-6f, 0f, 1.3f), 2.2f, "SAFE COVER: FIRST AID / 2P ASSIST"));

            // Test Climb Wall & Pipe right beside injury pads to verify hard locks vs slower/noisier climb
            AddBlock(st, "S4_TestClimbWall", o + new Vector3(12f, 1.8f, 2f), new Vector3(0.8f, 3.6f, 5f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S4_TestClimbPipe", o + new Vector3(11.4f, 1.8f, 2f), new Vector3(0.25f, 3.4f, 0.25f), GreyboxVisualCategory.Pipe, false, isTriggerColliderOnly: true);
            TraversalAnchors.Add(new GymTraversalSpec(
                st, "S4_InjuryTestPipe", TraversalMode.PipeClimb,
                o + new Vector3(11.2f, 1.0f, 2f), o + new Vector3(11.2f, 0.5f, 2f), o + new Vector3(11.2f, 3.4f, 2f),
                Vector3.left, o + new Vector3(12f, 3.7f, 2f), 3.4f, false));
        }

        private void BuildStation5_AcousticsOcclusionAndPropagation()
        {
            const GymStationId st = GymStationId.Station5_AcousticsOcclusionPropagation;
            Vector3 o = new Vector3(95f, 0f, -55f);
            StationSpawnPoints[st] = o + new Vector3(-8f, 0f, -10f);

            AddBlock(st, "S5_Floor", o + new Vector3(0f, -0.5f, 0f), new Vector3(42f, 1f, 36f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 5.2f, -15f), "STATION 5: ACOUSTIC OCCLUSION (5A) & CORRIDOR PROPAGATION (5B) (GDO SEC 4.1)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-16f, 0f, -12f), 1.6f, "RESET STATION 5"));

            // Sub-zone 5A: Solid Obstacle Occlusion (sealed thick wall + ceiling separating player room 501 from guard room 502)
            var room5A_Player = new RoomId(501);
            var room5A_Guard = new RoomId(502);
            AcousticRooms.Add(new AcousticRoomDescriptor(room5A_Player, AcousticEnvironmentType.EnclosedRoom, o + new Vector3(-10f, 0f, 0f)));
            AcousticRooms.Add(new AcousticRoomDescriptor(room5A_Guard, AcousticEnvironmentType.EnclosedRoom, o + new Vector3(-10f, 0f, 6f)));

            AddBlock(st, "S5A_ThickPartitionWall", o + new Vector3(-10f, 2.0f, 3f), new Vector3(8f, 4f, 1.2f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S5A_SideWallL", o + new Vector3(-14f, 2.0f, 3f), new Vector3(0.8f, 4f, 12f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S5A_SideWallR", o + new Vector3(-6f, 2.0f, 3f), new Vector3(0.8f, 4f, 12f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S5A_CeilingSlab", o + new Vector3(-10f, 4.2f, 3f), new Vector3(8.8f, 0.5f, 12f), GreyboxVisualCategory.Wall, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-10f, 5.0f, 3f), "5A: SOLID WALL OCCLUSION (ZERO HEARING THROUGH WALL)"));
            AgentSpecs.Add(new GymAgentSpec(st, "S5A_OccludedGuard", o + new Vector3(-10f, 0f, 5.5f), Vector3.forward, room5A_Guard));

            // Sub-zone 5B: Open Warehouse Hall (503) connected via open portals to Reverberant Corridor (504 -> 505)
            var room5B_Hall = new RoomId(503);
            var room5B_CorridorMid = new RoomId(504);
            var room5B_CorridorFar = new RoomId(505);
            AcousticRooms.Add(new AcousticRoomDescriptor(room5B_Hall, AcousticEnvironmentType.OpenSpace, o + new Vector3(6f, 0f, -6f)));
            AcousticRooms.Add(new AcousticRoomDescriptor(room5B_CorridorMid, AcousticEnvironmentType.Corridor, o + new Vector3(6f, 0f, 4f)));
            AcousticRooms.Add(new AcousticRoomDescriptor(room5B_CorridorFar, AcousticEnvironmentType.Corridor, o + new Vector3(14f, 0f, 10f)));

            AcousticPortals.Add(new AcousticPortalDescriptor { PortalId = new PortalId(510), RoomA = room5B_Hall, RoomB = room5B_CorridorMid, WorldPosition = o + new Vector3(6f, 1f, 0f), Transmittance = 0.95f });
            AcousticPortals.Add(new AcousticPortalDescriptor { PortalId = new PortalId(511), RoomA = room5B_CorridorMid, RoomB = room5B_CorridorFar, WorldPosition = o + new Vector3(10f, 1f, 8f), Transmittance = 0.92f });

            AddBlock(st, "S5B_CorridorWallL", o + new Vector3(2f, 2f, 4f), new Vector3(0.6f, 4f, 14f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S5B_CorridorWallR", o + new Vector3(10f, 2f, 2f), new Vector3(0.6f, 4f, 10f), GreyboxVisualCategory.Wall, true);
            AddBlock(st, "S5B_DropPlatform", o + new Vector3(6f, 3.2f, -6f), new Vector3(4f, 0.3f, 3f), GreyboxVisualCategory.Platform, true);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(6f, 4.6f, -6f), "5B: OPEN HALL + PORTAL CORRIDOR PROPAGATION"));

            AgentSpecs.Add(new GymAgentSpec(st, "S5B_CorridorGuardNear", o + new Vector3(6f, 0f, 5f), Vector3.back, room5B_CorridorMid));
            AgentSpecs.Add(new GymAgentSpec(st, "S5B_CorridorGuardFar", o + new Vector3(13f, 0f, 10f), Vector3.left, room5B_CorridorFar));
        }

        private void BuildStation6_NeutralizationAftermath()
        {
            const GymStationId st = GymStationId.Station6_NeutralizationAftermath;
            Vector3 o = new Vector3(145f, 0f, -55f);
            StationSpawnPoints[st] = o + new Vector3(0f, 0f, -10f);

            AddBlock(st, "S6_Floor", o + new Vector3(0f, -0.5f, 0f), new Vector3(28f, 1f, 28f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 4.2f, -12f), "STATION 6: LETHAL VS NON-LETHAL AFTERMATH (GDO SEC 4.2)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-10f, 0f, -10f), 1.6f, "RESET STATION 6"));

            var s6Room = new RoomId(601);
            AcousticRooms.Add(new AcousticRoomDescriptor(s6Room, AcousticEnvironmentType.OpenSpace, o));

            // Two sequential patrolling guards to verify:
            // (a) Non-Lethal knockout: silent, zero blood, wake-up timer OR discovery/wake-up by Guard 6B -> alarm
            // (b) Lethal kill: permanent, pooled blood trails detected by Guard 6B FOV cone -> alarm
            AgentSpecs.Add(new GymAgentSpec(st, "S6_TargetGuardA", o + new Vector3(0f, 0f, 2f), Vector3.forward, s6Room));
            AgentSpecs.Add(new GymAgentSpec(
                st, "S6_PatrolGuardB", o + new Vector3(0f, 0f, -4f), Vector3.forward, s6Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(0f, 0f, 7f), patrolSpeed: 1.5f));
        }

        private void BuildStation7_LivingAICommunication()
        {
            const GymStationId st = GymStationId.Station7_LivingAICommunication;
            Vector3 o = new Vector3(45f, 0f, -110f);
            StationSpawnPoints[st] = o + new Vector3(0f, 0f, -12f);

            AddBlock(st, "S7_Floor", o + new Vector3(0f, -0.5f, 0f), new Vector3(44f, 1f, 34f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 4.6f, -14f), "STATION 7: LIVING AI NETWORK — DIALOGUE (7A) & HQ CHECK-INS (7B) (GDO SEC 4.3, 4.4 & 6)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-18f, 0f, -12f), 1.6f, "RESET STATION 7"));

            var room7A_Post = new RoomId(701);
            var room7A_RadioA = new RoomId(702);
            var room7A_RadioB = new RoomId(703);
            var room7B_CheckIn = new RoomId(704);

            AcousticRooms.Add(new AcousticRoomDescriptor(room7A_Post, AcousticEnvironmentType.OpenSpace, o + new Vector3(-12f, 0f, 0f)));
            AcousticRooms.Add(new AcousticRoomDescriptor(room7A_RadioA, AcousticEnvironmentType.EnclosedRoom, o + new Vector3(-1f, 0f, 4f)));
            AcousticRooms.Add(new AcousticRoomDescriptor(room7A_RadioB, AcousticEnvironmentType.EnclosedRoom, o + new Vector3(8f, 0f, 4f)));
            AcousticRooms.Add(new AcousticRoomDescriptor(room7B_CheckIn, AcousticEnvironmentType.OpenSpace, o + new Vector3(17f, 0f, 2f)));

            // Sub-zone 7A Pair 1: Face-to-Face conversants
            Signage.Add(new GymSignageSpec(st, o + new Vector3(-12f, 3.2f, 2f), "7A PAIR 1: FACE-TO-FACE DIALOGUE"));
            AgentSpecs.Add(new GymAgentSpec(st, "S7A_FaceA", o + new Vector3(-13.5f, 0f, 2f), Vector3.right, room7A_Post));
            AgentSpecs.Add(new GymAgentSpec(st, "S7A_FaceB", o + new Vector3(-10.5f, 0f, 2f), Vector3.left, room7A_Post));
            ConversationSpecs.Add(new GymConversationSpec(
                st, "S7A_FaceA", "S7A_FaceB", ConversationMedium.FaceToFace,
                "Post status nominal.", "Hey, do you copy? What's going on?"));

            // Sub-zone 7A Pair 2: Adjacent-room Radio conversants + dual 2P Co-op approach lanes
            AddBlock(st, "S7A_DividerWall", o + new Vector3(3.5f, 2f, 4f), new Vector3(0.8f, 4f, 10f), GreyboxVisualCategory.Wall, true);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(3.5f, 4.5f, 4f), "7A PAIR 2: RADIO DIALOGUE & 2P SYNC ELIMINATION"));
            AgentSpecs.Add(new GymAgentSpec(st, "S7A_RadioA", o + new Vector3(-1f, 0f, 4f), Vector3.forward, room7A_RadioA));
            AgentSpecs.Add(new GymAgentSpec(st, "S7A_RadioB", o + new Vector3(8f, 0f, 4f), Vector3.forward, room7A_RadioB));
            ConversationSpecs.Add(new GymConversationSpec(
                st, "S7A_RadioA", "S7A_RadioB", ConversationMedium.Radio,
                "Radio check post B.", "Hey, do you copy? Answer me!"));

            // Sub-zone 7B: Scheduled HQ Check-In Sentry (Ticking Clock)
            Signage.Add(new GymSignageSpec(st, o + new Vector3(17f, 3.6f, 2f), "7B: SCHEDULED HQ CHECK-IN POST ALPHA (TICKING CLOCK)"));
            AgentSpecs.Add(new GymAgentSpec(
                st, "S7B_HQCheckInSentry", o + new Vector3(17f, 0f, 2f), Vector3.back, room7B_CheckIn,
                enrollHQCheckIn: true, radioCallsignPlaceholder: "Check-in post alpha"));
        }

        private void BuildStation8_SituationalAwarenessMinimap()
        {
            const GymStationId st = GymStationId.Station8_SituationalAwarenessMinimap;
            Vector3 o = new Vector3(95f, 0f, -110f);
            StationSpawnPoints[st] = o + new Vector3(0f, 4.2f, -10f);

            AddBlock(st, "S8_Floor", o + new Vector3(0f, -0.5f, 0f), new Vector3(34f, 1f, 34f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(st, o + new Vector3(0f, 6.2f, -12f), "STATION 8: TOPOGRAPHY MINIMAP & MANUAL TAGGING (GDO SEC 5)"));
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.ResetStation, o + new Vector3(-6f, 4.0f, -10f), 1.6f, "RESET STATION 8"));

            // Elevated Recon Catwalk
            AddBlock(st, "S8_ReconCatwalk", o + new Vector3(0f, 3.8f, -10f), new Vector3(16f, 0.4f, 4f), GreyboxVisualCategory.Platform, true);

            // Manual "Spawn Reinforcements" button right on the catwalk
            AddBlock(st, "S8_SpawnReinforcementsBtn", o + new Vector3(6f, 4.1f, -10f), new Vector3(1.4f, 0.6f, 1.4f), GreyboxVisualCategory.TriggerZone, false, true);
            TriggerSpecs.Add(new GymTriggerSpec(st, GymTriggerActionType.SpawnStation8Reinforcements, o + new Vector3(6f, 4.0f, -10f), 1.6f, "SPAWN REINFORCEMENTS (UNTAGGED)"));
            Signage.Add(new GymSignageSpec(st, o + new Vector3(6f, 5.4f, -10f), "BUTTON: SPAWN REINFORCEMENTS"));

            // Static yard obstacles visible on topography-only minimap
            AddBlock(st, "S8_YardBlockA", o + new Vector3(-6f, 1.1f, 2f), new Vector3(4f, 2.2f, 3f), GreyboxVisualCategory.CoverHigh, true);
            AddBlock(st, "S8_YardBlockB", o + new Vector3(6f, 1.1f, 4f), new Vector3(4f, 2.2f, 3f), GreyboxVisualCategory.CoverHigh, true);

            var s8Room = new RoomId(801);
            AcousticRooms.Add(new AcousticRoomDescriptor(s8Room, AcousticEnvironmentType.OpenSpace, o));

            // Multi-guard patrol yard (untagged by default!) + 2 reserve reinforcement guards
            AgentSpecs.Add(new GymAgentSpec(
                st, "S8_PatrolYardA", o + new Vector3(-8f, 0f, -2f), Vector3.right, s8Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(8f, 0f, -2f), patrolSpeed: 1.6f));
            AgentSpecs.Add(new GymAgentSpec(
                st, "S8_PatrolYardB", o + new Vector3(0f, 0f, 8f), Vector3.back, s8Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(0f, 0f, 0f), patrolSpeed: 1.4f));

            AgentSpecs.Add(new GymAgentSpec(
                st, "S8_Reinforcement1", o + new Vector3(-4f, 0f, 12f), Vector3.back, s8Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(-4f, 0f, 4f), patrolSpeed: 1.8f,
                isReinforcementReserve: true));
            AgentSpecs.Add(new GymAgentSpec(
                st, "S8_Reinforcement2", o + new Vector3(4f, 0f, 12f), Vector3.back, s8Room,
                hasPatrolLoop: true, patrolWaypointB: o + new Vector3(4f, 0f, 4f), patrolSpeed: 1.8f,
                isReinforcementReserve: true));
        }

        /// <summary>
        /// Builds wide, solid, flush (y = 0.00m top surface) connecting bridges and walkways linking
        /// the Central Hub, Tactical Traversal Gauntlet, and Stations 1 through 8 with zero terrain gaps,
        /// while leaving all intentional parkour gap jumps inside Station 2 and the Gauntlet untouched.
        /// </summary>
        private void BuildInterStationConnectingWalkways()
        {
            const GymStationId hub = GymStationId.CentralHubAndCoreLoop;

            // 1. Central Hub <-> Station 1 (wide flush bridge directly east of spawn)
            AddBlock(hub, "Bridge_Hub_To_S1", new Vector3(31.5f, -0.5f, 0f), new Vector3(5.0f, 1f, 16.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(31.5f, 2.6f, 0f), "<- CENTRAL HUB | STATION 1: LOCOMOTION & ACOUSTICS ->"));

            // 2. Central Hub / Tactical Traversal Gauntlet <-> Station 2 (direct north walkway)
            AddBlock(hub, "Bridge_Gauntlet_To_S2", new Vector3(49.5f, -0.5f, 24.0f), new Vector3(41.0f, 1f, 8.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(49.5f, 2.6f, 24.0f), "<- TRAVERSAL GAUNTLET | STATION 2: PARKOUR ->"));

            // 3. Station 1 <-> Station 2
            AddBlock(hub, "Bridge_S1_To_S2", new Vector3(63.0f, -0.5f, -6.0f), new Vector3(14.0f, 1f, 10.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(63.0f, 2.6f, -6.0f), "<- STATION 1 | STATION 2: VERTICAL TRAVERSAL ->"));

            // 4. Station 2 <-> Station 3
            AddBlock(hub, "Bridge_S2_To_S3", new Vector3(125.0f, -0.5f, -6.0f), new Vector3(10.0f, 1f, 10.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(125.0f, 2.6f, -6.0f), "<- STATION 2 | STATION 3: COVER & PEEKING ->"));

            // 5. Station 1 <-> Station 4
            AddBlock(hub, "Bridge_S1_To_S4", new Vector3(45.0f, -0.5f, -28.0f), new Vector3(10.0f, 1f, 24.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(45.0f, 2.6f, -28.0f), "STATION 1 <-> STATION 4: INJURY & FIRST AID"));

            // 6. Station 2 <-> Station 5
            AddBlock(hub, "Bridge_S2_To_S5", new Vector3(95.0f, -0.5f, -28.5f), new Vector3(10.0f, 1f, 19.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(95.0f, 2.6f, -28.5f), "STATION 2 <-> STATION 5: ACOUSTIC OCCLUSION"));

            // 7. Station 3 <-> Station 6
            AddBlock(hub, "Bridge_S3_To_S6", new Vector3(145.0f, -0.5f, -28.0f), new Vector3(10.0f, 1f, 28.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(145.0f, 2.6f, -28.0f), "STATION 3 <-> STATION 6: NEUTRALIZATION"));

            // 8. Station 4 <-> Station 5
            AddBlock(hub, "Bridge_S4_To_S5", new Vector3(68.0f, -0.5f, -55.0f), new Vector3(14.0f, 1f, 10.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(68.0f, 2.6f, -55.0f), "<- STATION 4 | STATION 5 ->"));

            // 9. Station 5 <-> Station 6
            AddBlock(hub, "Bridge_S5_To_S6", new Vector3(123.5f, -0.5f, -55.0f), new Vector3(17.0f, 1f, 10.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(123.5f, 2.6f, -55.0f), "<- STATION 5 | STATION 6 ->"));

            // 10. Station 4 <-> Station 7
            AddBlock(hub, "Bridge_S4_To_S7", new Vector3(45.0f, -0.5f, -82.0f), new Vector3(10.0f, 1f, 24.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(45.0f, 2.6f, -82.0f), "STATION 4 <-> STATION 7: AI NETWORK"));

            // 11. Station 5 <-> Station 8
            AddBlock(hub, "Bridge_S5_To_S8", new Vector3(95.0f, -0.5f, -83.0f), new Vector3(10.0f, 1f, 22.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(95.0f, 2.6f, -83.0f), "STATION 5 <-> STATION 8: MINIMAP & TAGGING"));

            // 12. Station 7 <-> Station 8
            AddBlock(hub, "Bridge_S7_To_S8", new Vector3(72.5f, -0.5f, -110.0f), new Vector3(13.0f, 1f, 10.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(72.5f, 2.6f, -110.0f), "<- STATION 7 | STATION 8 ->"));

            // 13. Direct West Spine Return Walkway: Central Hub <-> Station 4 <-> Station 7 (-> Station 8)
            AddBlock(hub, "Bridge_WestSpine_Main", new Vector3(6.0f, -0.5f, -59.0f), new Vector3(8.0f, 1f, 104.0f), GreyboxVisualCategory.Floor, false);
            AddBlock(hub, "Bridge_WestSpine_To_S4", new Vector3(19.0f, -0.5f, -55.0f), new Vector3(20.0f, 1f, 8.0f), GreyboxVisualCategory.Floor, false);
            AddBlock(hub, "Bridge_WestSpine_To_S7", new Vector3(16.5f, -0.5f, -106.0f), new Vector3(15.0f, 1f, 8.0f), GreyboxVisualCategory.Floor, false);
            Signage.Add(new GymSignageSpec(hub, new Vector3(6.0f, 2.6f, -10.0f), "SOUTH WALKWAY -> STATIONS 4, 7 & 8"));
        }

        private void AddBlock(
            GymStationId station,
            string name,
            Vector3 center,
            Vector3 size,
            GreyboxVisualCategory category,
            bool includeOnMinimapTopography,
            bool isTriggerColliderOnly = false)
        {
            GeometryBlocks.Add(new GreyboxBlockSpec(
                station,
                name,
                center,
                size,
                category,
                includeOnMinimapTopography,
                isTriggerColliderOnly));
        }
    }
}
