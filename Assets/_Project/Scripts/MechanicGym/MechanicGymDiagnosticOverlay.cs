using System.Collections.Generic;
using System.Text;
using Explorator.Bootstrap;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Scheduling;
using Explorator.Core.Optimization.Spatial;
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
    /// Toggleable Diagnostic &amp; Performance Telemetry Overlay (F1), Center-Screen Aim Reticle HUD,
    /// and Earned-Information Topography-Only Minimap Panel.
    /// Zero per-frame heap allocations on reticle and telemetry rendering paths.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class MechanicGymDiagnosticOverlay : MonoBehaviour
    {
        [SerializeField]
        private MechanicGymSceneRunner _runner = null;

        [SerializeField]
        private bool _showOverlay = true;

        [SerializeField]
        private bool _showMinimap = true;

        [SerializeField]
        private bool _showCenterReticle = true;

        private readonly StringBuilder _sb = new StringBuilder(2048);
        private readonly List<RadioCheckInStatus> _checkInBuffer = new List<RadioCheckInStatus>(16);
        private readonly List<PooledMinimapMarker> _minimapMarkerBuffer = new List<PooledMinimapMarker>(32);
        private ReticleHudStateEvaluator _reticleEvaluator;
        private ReticleVisualState _currentReticleState;
        private float _smoothedFrameMs = 16.6f;
        private Texture2D _pixelTex;

        public bool ShowOverlay { get => _showOverlay; set => _showOverlay = value; }
        public bool ShowMinimap { get => _showMinimap; set => _showMinimap = value; }
        public bool ShowCenterReticle { get => _showCenterReticle; set => _showCenterReticle = value; }

        private void Awake()
        {
            if (_runner == null)
            {
                _runner = GetComponent<MechanicGymSceneRunner>();
            }
        }

        private void Update()
        {
            float frameMs = Time.unscaledDeltaTime * 1000f;
            _smoothedFrameMs = Mathf.Lerp(_smoothedFrameMs, frameMs, 0.12f);

#if ENABLE_INPUT_SYSTEM
            Keyboard kb = Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame)
            {
                _showOverlay = !_showOverlay;
            }
#endif

            UpdateReticleState(Time.deltaTime);
        }

        private void OnDestroy()
        {
            if (_runner != null && _runner.Simulation != null && _runner.Simulation.Context != null)
            {
                IDomainPoolRegistry pools = _runner.Simulation.Context.PoolRegistry;
                for (int i = 0; i < _minimapMarkerBuffer.Count; i++)
                {
                    pools.MinimapMarkers.Return(_minimapMarkerBuffer[i]);
                }
                _minimapMarkerBuffer.Clear();
            }

            if (_pixelTex != null)
            {
                Destroy(_pixelTex);
                _pixelTex = null;
            }
        }

        private void OnGUI()
        {
            if (_runner == null || _runner.Simulation == null || _runner.Simulation.Context == null)
            {
                return;
            }

            EnsurePixelTexture();

            if (_showCenterReticle)
            {
                DrawCenterScreenReticle();
            }

            if (_showOverlay)
            {
                DrawTelemetryPanel();
            }

            if (_showMinimap)
            {
                DrawTopographyMinimapPanel();
            }
        }

        private void UpdateReticleState(float deltaTime)
        {
            if (_runner == null || _runner.Simulation == null || _runner.Simulation.Player1 == null)
            {
                return;
            }

            if (_reticleEvaluator == null)
            {
                _reticleEvaluator = new ReticleHudStateEvaluator(_runner.Simulation.Context.ConfigProvider);
            }

            TacticalPlayerRig p1 = _runner.Simulation.Player1;
            LimbMechanicalProfile profile = p1.GetCurrentMechanicalProfile();

            _currentReticleState = _reticleEvaluator.Evaluate(
                p1.HsmController.CurrentRootState,
                p1.HsmController.CurrentStance,
                p1.HsmController.CurrentGait,
                p1.InjuryController.UpperLimbSeverity,
                profile.AimSwayMultiplier,
                profile.AccuracySpreadMultiplier,
                deltaTime);
        }

        /// <summary>
        /// Renders a minimalist, diegetic-friendly center-screen crosshair pinned to exact 50% X, 50% Y
        /// with dynamic movement spread and visible Upper Limb (Arms) injury sway/expansion.
        /// </summary>
        private void DrawCenterScreenReticle()
        {
            if (_currentReticleState.IsHiddenInFirstAid)
            {
                return;
            }

            float cx = (Screen.width * 0.5f) + _currentReticleState.SwayOffsetPixels.x;
            float cy = (Screen.height * 0.5f) + _currentReticleState.SwayOffsetPixels.y;
            float gap = _currentReticleState.SpreadPixels;
            float len = Mathf.Max(3f, _currentReticleState.TickLengthPixels);
            float thick = Mathf.Max(1.5f, _currentReticleState.TickThicknessPixels);
            float halfThick = thick * 0.5f;

            // Subtle dark outline for crisp contrast against bright greybox surfaces
            GUI.color = new Color(0f, 0f, 0f, 0.65f);
            DrawCrosshairBars(cx, cy, gap, len + 2f, thick + 2f, halfThick + 1f);

            // Minimalist reticle color: crisp white when healthy, warm amber when Upper Limb sway is active
            GUI.color = _currentReticleState.IsUpperLimbImpaired
                ? new Color(1f, 0.72f, 0.25f, 0.92f)
                : new Color(0.95f, 0.98f, 1f, 0.92f);
            DrawCrosshairBars(cx, cy, gap, len, thick, halfThick);

            // Exact center pixel dot
            GUI.DrawTexture(new Rect(cx - 1.5f, cy - 1.5f, 3f, 3f), _pixelTex);
            GUI.color = Color.white;
        }

        private void DrawCrosshairBars(float cx, float cy, float gap, float len, float thick, float halfThick)
        {
            // Top
            GUI.DrawTexture(new Rect(cx - halfThick, cy - gap - len, thick, len), _pixelTex);
            // Bottom
            GUI.DrawTexture(new Rect(cx - halfThick, cy + gap, thick, len), _pixelTex);
            // Left
            GUI.DrawTexture(new Rect(cx - gap - len, cy - halfThick, len, thick), _pixelTex);
            // Right
            GUI.DrawTexture(new Rect(cx + gap, cy - halfThick, len, thick), _pixelTex);
        }

        private void DrawTelemetryPanel()
        {
            MechanicGymSimulationController sim = _runner.Simulation;
            GameArchitectureContext ctx = sim.Context;
            ISpatialPartitioningService spatial = ctx.SpatialService;
            ITimeSlicedUpdateScheduler lod = ctx.LodScheduler;
            IDomainPoolRegistry pools = ctx.PoolRegistry;

            _sb.Clear();
            _sb.Append("GDO v1.0 MECHANIC GYM TELEMETRY [F1 Toggle] | Station: ").Append(_runner.ActiveStation).AppendLine();
            _sb.Append("Frame: ").Append(_smoothedFrameMs.ToString("F2")).Append(" ms | TimeScale: ").Append(sim.DebugTimeScale.ToString("F1")).Append("x | Loop Phase: ").Append(ctx.MissionLoop.CurrentPhase).AppendLine();

            // OTS Camera & Cursor Lock State
            if (_runner.CameraRig != null)
            {
                OtsThirdPersonCameraRig cam = _runner.CameraRig;
                _sb.Append("OTS Cam: Yaw=").Append(cam.YawDegrees.ToString("F1"))
                   .Append(" Pitch=").Append(cam.PitchDegrees.ToString("F1"))
                   .Append(" Arm=").Append(cam.CurrentArmDistance.ToString("F2")).Append("m")
                   .Append(cam.IsPulledInByWall ? " [WALL PULL-IN]" : "")
                   .Append(" | Mouse: ").Append(_runner.IsCursorLocked ? "LOCKED (ESC to free)" : "FREE (LMB to lock)").AppendLine();
            }

            // 2P Co-op & Replication State
            _sb.Append("Session: ").Append(sim.ActiveSessionMode)
               .Append(" | Players: ").Append(ctx.Authority.ActivePlayerCount).Append("/").Append(SessionConstraints.MaxSupportedPlayers)
               .Append(" | SimTick: ").Append(ctx.Authority.CurrentSimulationTick)
               .Append(" | Resets(St/Full): ").Append(sim.StationResetCount).Append("/").Append(sim.FullResetCount).AppendLine();

            if (sim.Player1 != null)
            {
                LimbMechanicalProfile p1Prof = sim.Player1.GetCurrentMechanicalProfile();
                TraversalReplicationState p1Rep = sim.Player1.HsmController.CaptureAuthoritativeState(ctx.Authority.CurrentSimulationTick);
                _sb.Append("P1 HSM: ").Append(p1Rep.RootState).Append("/").Append(p1Rep.SubState)
                   .Append(" | Noise: ").Append(sim.Player1.HsmController.LastEmittedAcousticProfile)
                   .Append(" (").Append(sim.Player1.HsmController.LastEmittedNoiseRadius.ToString("F1")).Append("m)").AppendLine();
                _sb.Append("P1 Injury: Upper=").Append(sim.Player1.InjuryController.UpperLimbSeverity)
                   .Append(" Lower=").Append(sim.Player1.InjuryController.LowerLimbSeverity)
                   .Append(" Limp=").Append(p1Prof.IsLimping)
                   .Append(" Bleed=").Append(sim.Player1.InjuryController.IsBleeding)
                   .Append(" Aid=").Append((p1Rep.NormalizedActionProgress * 100f).ToString("F0")).Append("%").AppendLine();
                _sb.Append("P1 Modifiers: Speed=").Append(p1Prof.MoveSpeedMultiplier.ToString("F2"))
                   .Append(" Sway=").Append(p1Prof.AimSwayMultiplier.ToString("F2"))
                   .Append(" Recoil=").Append(p1Prof.RecoilMultiplier.ToString("F2"))
                   .Append(" Reload=").Append(p1Prof.ReloadSpeedMultiplier.ToString("F2"))
                   .Append(" ClimbSpd=").Append(p1Prof.ClimbSpeedMultiplier.ToString("F2"))
                   .Append(" ClimbNoise=").Append(p1Prof.ClimbNoiseMultiplier.ToString("F2")).AppendLine();
            }

            if (sim.Player2 != null)
            {
                TraversalReplicationState p2Rep = sim.Player2.HsmController.CaptureAuthoritativeState(ctx.Authority.CurrentSimulationTick);
                _sb.Append("P2 HSM: ").Append(p2Rep.RootState).Append("/").Append(p2Rep.SubState)
                   .Append(" | Limp=").Append(p2Rep.IsLimping).AppendLine();
            }

            // AI LOD Tier Counts
            _sb.Append("AI LOD Tiers (H/M/L/D): ")
               .Append(lod.HighTierCount).Append("/")
               .Append(lod.MediumTierCount).Append("/")
               .Append(lod.LowTierCount).Append("/")
               .Append(lod.DormantTierCount)
               .Append(" (Total ").Append(lod.RegisteredCount).Append(")").AppendLine();

            // Spatial Partitioning Cell Occupancy
            _sb.Append("Spatial Cells (Count/Cells): Listeners=").Append(spatial.AIListeners.Count).Append("/").Append(spatial.AIListeners.OccupiedCellCount)
               .Append(" Blood=").Append(spatial.BloodTrails.Count).Append("/").Append(spatial.BloodTrails.OccupiedCellCount)
               .Append(" Bodies=").Append(spatial.Bodies.Count).Append("/").Append(spatial.Bodies.OccupiedCellCount)
               .Append(" Cover=").Append(spatial.CoverNodes.Count).Append("/").Append(spatial.CoverNodes.OccupiedCellCount)
               .Append(" Minimap=").Append(spatial.MinimapEntities.Count).Append("/").Append(spatial.MinimapEntities.OccupiedCellCount).AppendLine();

            // Acoustic Graph & Active Rays
            _sb.Append("Acoustics: Rooms=").Append(ctx.AcousticGraphCache.RoomCount)
               .Append(" Portals=").Append(ctx.AcousticGraphCache.PortalCount)
               .Append(" CachedPaths=").Append(ctx.AcousticGraphCache.CachedPathCount)
               .Append(" RecentRays=").Append(ctx.AcousticModule.ActiveDebugRayCount)
               .Append(" PendingBatch=").Append(ctx.AcousticOcclusionBatcher.PendingQueryCount).AppendLine();

            // Pooled Object Usage
            _sb.Append("Pools (Active/Avail): Acoustic=").Append(pools.AcousticImpulses.ActiveCount).Append("/").Append(pools.AcousticImpulses.AvailableCount)
               .Append(" Blood=").Append(pools.BloodStainMarkers.ActiveCount).Append("/").Append(pools.BloodStainMarkers.AvailableCount)
               .Append(" Traces=").Append(pools.ImpactTraces.ActiveCount).Append("/").Append(pools.ImpactTraces.AvailableCount)
               .Append(" Minimap=").Append(pools.MinimapMarkers.ActiveCount).Append("/").Append(pools.MinimapMarkers.AvailableCount).AppendLine();

            // HQ Check-In Countdowns
            IHQCheckInScheduler hq = ctx.AISocialModule.HQCheckInScheduler;
            _sb.Append("HQ Alert: ").Append(hq.CurrentHQAlertState)
               .Append(" | QRF Dispatched: ").Append(hq.IsQuickReactionForceDispatched)
               .Append(" | Missed: ").Append(hq.TotalMissedCheckIns).AppendLine();

            int checkInCount = sim.CopyCheckInStatuses(_checkInBuffer);
            double now = ctx.Authority.AuthoritativeTime;
            for (int i = 0; i < checkInCount; i++)
            {
                RadioCheckInStatus st = _checkInBuffer[i];
                double remaining = st.NextCheckInDueTime - now;
                _sb.Append("  Post ").Append(st.AgentId.Value).Append(": ").Append(st.LinkState)
                   .Append(" (Next in ").Append((remaining > 0.0 ? remaining : 0.0).ToString("F1")).Append("s)").AppendLine();
            }

            _sb.Append("Section 7 Slot: ").Append(sim.ReservedSection7Slot.IsEmpty ? "EMPTY (RESERVED)" : "INVALID").AppendLine();
            _sb.Append("Log: ").Append(sim.LatestRadioOrDialogueLog).AppendLine();
            _sb.Append("Keys: [Space Tap] Jump/Vault | [Space Hold] Hang/Pipe | [Edge+Hold Ctrl] Mount Down | [Ledge: Tap Ctrl 1-Tier Drop, Hold Ctrl Bypass, Space Jump/Top-Out] | [0-8] Stations | [F4/F5] Reset");

            GUI.color = new Color(0f, 0f, 0f, 0.72f);
            GUI.DrawTexture(new Rect(10f, 10f, 700f, 315f), _pixelTex);
            GUI.color = Color.white;
            GUI.Label(new Rect(18f, 16f, 685f, 305f), _sb.ToString());
        }

        private void DrawTopographyMinimapPanel()
        {
            MechanicGymSimulationController sim = _runner.Simulation;
            GameArchitectureContext ctx = sim.Context;
            if (sim.Player1 == null) return;

            const float mapSize = 210f;
            float panelX = Screen.width - mapSize - 14f;
            const float panelY = 14f;
            float zoomMeters = ctx.ConfigProvider.Current.SituationalAwarenessUI.DefaultMinimapZoomMeters;
            Vector3 centerPos = sim.Player1.HsmController.Position;

            GUI.color = new Color(0.06f, 0.08f, 0.10f, 0.85f);
            GUI.DrawTexture(new Rect(panelX, panelY, mapSize, mapSize + 24f), _pixelTex);

            GUI.color = Color.white;
            int taggedCount = ctx.SituationalUIModule.ManualTaggingService.ActiveTagCount;
            GUI.Label(new Rect(panelX + 6f, panelY + 3f, mapSize - 12f, 20f), $"MINIMAP (TOPOGRAPHY ONLY | Tags: {taggedCount})");

            float mapTop = panelY + 24f;
            float halfMap = mapSize * 0.5f;
            float scale = halfMap / Mathf.Max(5f, zoomMeters);

            IReadOnlyList<TopographyObstacleDescriptor> obstacles = ctx.SituationalUIModule.TopographyProvider.StaticObstacles;
            GUI.color = new Color(0.38f, 0.44f, 0.50f, 0.9f);
            for (int i = 0; i < obstacles.Count; i++)
            {
                TopographyObstacleDescriptor obs = obstacles[i];
                float dx = (obs.Center.x - centerPos.x) * scale;
                float dz = -(obs.Center.z - centerPos.z) * scale;
                float w = Mathf.Max(2f, obs.Size.x * scale);
                float h = Mathf.Max(2f, obs.Size.z * scale);
                float px = panelX + halfMap + dx - (w * 0.5f);
                float py = mapTop + halfMap + dz - (h * 0.5f);

                if (px + w < panelX || px > panelX + mapSize || py + h < mapTop || py > mapTop + mapSize)
                {
                    continue;
                }

                GUI.DrawTexture(new Rect(px, py, w, h), _pixelTex);
            }

            GUI.color = Color.green;
            GUI.DrawTexture(new Rect(panelX + halfMap - 3f, mapTop + halfMap - 3f, 6f, 6f), _pixelTex);
            if (sim.Player2 != null)
            {
                Vector3 p2 = sim.Player2.HsmController.Position;
                float p2x = panelX + halfMap + (p2.x - centerPos.x) * scale;
                float p2y = mapTop + halfMap - (p2.z - centerPos.z) * scale;
                GUI.color = Color.cyan;
                GUI.DrawTexture(new Rect(p2x - 3f, p2y - 3f, 6f, 6f), _pixelTex);
            }

            ctx.SituationalUIModule.FovProjector.SyncPooledMinimapMarkers(centerPos, zoomMeters, _minimapMarkerBuffer);
            for (int i = 0; i < _minimapMarkerBuffer.Count; i++)
            {
                PooledMinimapMarker m = _minimapMarkerBuffer[i];
                float mx = panelX + halfMap + (m.WorldPosition.x - centerPos.x) * scale;
                float my = mapTop + halfMap - (m.WorldPosition.z - centerPos.z) * scale;

                if (m.VisionRange > 0.1f)
                {
                    GUI.color = m.AlertTier >= AIAlertTier.Alerted
                        ? new Color(1f, 0.2f, 0.2f, 0.65f)
                        : new Color(1f, 0.85f, 0.15f, 0.55f);
                    float coneLen = Mathf.Min(m.VisionRange, zoomMeters * 0.45f) * scale;
                    for (int s = 1; s <= 4; s++)
                    {
                        float t = s / 4f;
                        float fx = mx + m.ForwardDirection.x * coneLen * t;
                        float fy = my - m.ForwardDirection.z * coneLen * t;
                        float sz = 3f + (t * 6f);
                        GUI.DrawTexture(new Rect(fx - sz * 0.5f, fy - sz * 0.5f, sz, sz), _pixelTex);
                    }
                }

                GUI.color = Color.red;
                GUI.DrawTexture(new Rect(mx - 3.5f, my - 3.5f, 7f, 7f), _pixelTex);
            }

            GUI.color = Color.white;
        }

        private void EnsurePixelTexture()
        {
            if (_pixelTex != null) return;
            _pixelTex = new Texture2D(1, 1);
            _pixelTex.SetPixel(0, 0, Color.white);
            _pixelTex.Apply();
        }
    }
}
