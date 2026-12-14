using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Optimization.Spatial;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using UnityEngine;

namespace Explorator.Bootstrap
{
    /// <summary>
    /// Runtime &amp; Scene-View debug visualizer with independent toggles for verifying GDO v1.0 systems:
    /// (1) Movement &amp; traversal noise rings,
    /// (2) Cover normals &amp; adjacent transition links,
    /// (3) Pipe &amp; ledge splines / grab anchors,
    /// (4) Active limb injury flags, limping status, First Aid progress, and HSM state.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TacticalCharacterDebugVisualizer : MonoBehaviour
    {
        private struct ActiveNoiseRing
        {
            public Vector3 Origin;
            public float Radius;
            public AcousticImpulseCategory Category;
            public float RemainingSeconds;
            public float TotalSeconds;
        }

        [Header("Target References")]
        [SerializeField]
        private GameArchitectureBootstrap _bootstrap = null;

        [SerializeField]
        private TacticalPlayerCharacterBehaviour _playerBehaviour = null;

        [Header("Debug Visualization Toggles")]
        [SerializeField]
        private bool _showMovementNoiseRings = true;

        [SerializeField]
        private bool _showCoverNormals = true;

        [SerializeField]
        private bool _showPipeAndLedgeSplines = true;

        [SerializeField]
        private bool _showLimbInjuryFlags = true;

        [SerializeField]
        private float _noiseRingLifetimeSeconds = 1.25f;

        [SerializeField]
        private float _coverDebugQueryRadius = 18f;

        private readonly List<ActiveNoiseRing> _noiseRings = new List<ActiveNoiseRing>(32);
        private readonly List<CoverNodeSpatialRecord> _coverDebugScratch = new List<CoverNodeSpatialRecord>(32);
        private bool _subscribed;

        public bool ShowMovementNoiseRings { get => _showMovementNoiseRings; set => _showMovementNoiseRings = value; }
        public bool ShowCoverNormals { get => _showCoverNormals; set => _showCoverNormals = value; }
        public bool ShowPipeAndLedgeSplines { get => _showPipeAndLedgeSplines; set => _showPipeAndLedgeSplines = value; }
        public bool ShowLimbInjuryFlags { get => _showLimbInjuryFlags; set => _showLimbInjuryFlags = value; }

        private void OnEnable()
        {
            TrySubscribe();
        }

        private void Start()
        {
            TrySubscribe();
        }

        private void Update()
        {
            if (!_subscribed)
            {
                TrySubscribe();
            }

            float dt = Time.deltaTime;
            for (int i = _noiseRings.Count - 1; i >= 0; i--)
            {
                ActiveNoiseRing ring = _noiseRings[i];
                ring.RemainingSeconds -= dt;
                if (ring.RemainingSeconds <= 0f)
                {
                    _noiseRings.RemoveAt(i);
                }
                else
                {
                    _noiseRings[i] = ring;
                }
            }
        }

        private void OnDisable()
        {
            if (_subscribed && _bootstrap != null && _bootstrap.Context != null)
            {
                _bootstrap.Context.EventBus.Unsubscribe<AcousticImpulseEvent>(HandleAcousticImpulse);
            }
            _subscribed = false;
        }

        private void OnDrawGizmos()
        {
            if (_bootstrap == null || _bootstrap.Context == null)
            {
                return;
            }

            GameArchitectureContext ctx = _bootstrap.Context;
            TacticalPlayerRig rig = _playerBehaviour != null ? _playerBehaviour.Rig : null;
            Vector3 anchorCenter = rig != null ? rig.HsmController.Position : transform.position;

            if (_showMovementNoiseRings)
            {
                DrawNoiseRings(rig);
            }

            if (_showCoverNormals)
            {
                DrawCoverNormals(ctx, anchorCenter);
            }

            if (_showPipeAndLedgeSplines)
            {
                DrawPipeAndLedgeSplines(ctx);
            }

            if (_showLimbInjuryFlags && rig != null)
            {
                DrawLimbInjuryIndicators(rig);
            }
        }

        private void TrySubscribe()
        {
            if (_subscribed || _bootstrap == null || _bootstrap.Context == null)
            {
                return;
            }

            _bootstrap.Context.EventBus.Subscribe<AcousticImpulseEvent>(HandleAcousticImpulse);
            _subscribed = true;
        }

        private void HandleAcousticImpulse(in AcousticImpulseEvent evt)
        {
            if (!_showMovementNoiseRings || evt.EffectiveRadius <= 0.01f)
            {
                return;
            }

            _noiseRings.Add(new ActiveNoiseRing
            {
                Origin = evt.WorldPosition,
                Radius = evt.EffectiveRadius,
                Category = evt.Category,
                RemainingSeconds = _noiseRingLifetimeSeconds,
                TotalSeconds = Mathf.Max(0.1f, _noiseRingLifetimeSeconds)
            });
        }

        private void DrawNoiseRings(TacticalPlayerRig rig)
        {
            // Live continuous movement noise envelope
            if (rig != null && rig.HsmController.LastEmittedNoiseRadius > 0.01f)
            {
                Gizmos.color = GetColorForAcousticProfile(rig.HsmController.LastEmittedAcousticProfile);
                DrawWireCircleXZ(rig.HsmController.Position + Vector3.up * 0.05f, rig.HsmController.LastEmittedNoiseRadius, 36);
            }

            // Decaying discrete acoustic impulses
            for (int i = 0; i < _noiseRings.Count; i++)
            {
                ActiveNoiseRing ring = _noiseRings[i];
                float alpha = Mathf.Clamp01(ring.RemainingSeconds / ring.TotalSeconds);
                Color c = ring.Category == AcousticImpulseCategory.Traversal
                    ? new Color(1f, 0.55f, 0.1f, alpha)
                    : new Color(1f, 0.25f, 0.25f, alpha);
                Gizmos.color = c;
                DrawWireCircleXZ(ring.Origin + Vector3.up * 0.08f, ring.Radius, 32);
            }
        }

        private void DrawCoverNormals(GameArchitectureContext ctx, Vector3 center)
        {
            int count = ctx.SpatialService.CoverNodes.QueryRadius(center, _coverDebugQueryRadius, _coverDebugScratch);
            for (int i = 0; i < count; i++)
            {
                CoverNodeSpatialRecord node = _coverDebugScratch[i];
                Gizmos.color = node.CoverHeightType == CoverAttachmentState.HighCover
                    ? Color.cyan
                    : Color.blue;
                Gizmos.DrawWireCube(node.Position + Vector3.up * 0.5f, new Vector3(0.4f, node.CoverHeightType == CoverAttachmentState.HighCover ? 1.8f : 1.0f, 0.4f));

                Gizmos.color = Color.yellow;
                Gizmos.DrawRay(node.Position + Vector3.up * 0.6f, node.CoverNormal * 0.9f);
            }
        }

        private void DrawPipeAndLedgeSplines(GameArchitectureContext ctx)
        {
            IReadOnlyList<TraversalAnchorSpatialRecord> anchors = ctx.LocomotionModule.EnvironmentRegistry.AllAnchors;
            for (int i = 0; i < anchors.Count; i++)
            {
                TraversalAnchorDescriptor d = anchors[i].Descriptor;
                if (d.RequiresCoopBoost)
                {
                    Gizmos.color = Color.magenta;
                }
                else if (d.SupportedMode == TraversalMode.PipeClimb || d.SupportedMode == TraversalMode.HorizontalPipeHang)
                {
                    Gizmos.color = new Color(0.1f, 0.9f, 0.85f, 1f);
                }
                else
                {
                    Gizmos.color = Color.green;
                }

                Gizmos.DrawLine(d.SegmentStart, d.SegmentEnd);
                Gizmos.DrawWireSphere(d.SegmentStart, 0.12f);
                Gizmos.DrawWireSphere(d.SegmentEnd, 0.12f);
                Gizmos.DrawRay(d.WorldPosition, d.SurfaceNormal * 0.5f);
            }
        }

        private static void DrawLimbInjuryIndicators(TacticalPlayerRig rig)
        {
            Vector3 pos = rig.HsmController.Position;
            LimbMechanicalProfile profile = rig.GetCurrentMechanicalProfile();

            // Upper limb marker (chest/arms height)
            Gizmos.color = GetColorForLimbSeverity(rig.InjuryController.UpperLimbSeverity);
            Gizmos.DrawWireSphere(pos + Vector3.up * 1.4f, 0.22f);

            // Lower limb marker (legs height)
            Gizmos.color = GetColorForLimbSeverity(rig.InjuryController.LowerLimbSeverity);
            Gizmos.DrawWireSphere(pos + Vector3.up * 0.5f, 0.22f);

            // First Aid active progress indicator above head
            if (profile.IsDefenselessInFirstAid)
            {
                Gizmos.color = Color.white;
                DrawWireCircleXZ(pos + Vector3.up * 2.1f, 0.35f + (rig.HsmController.NormalizedActionProgress * 0.45f), 20);
            }
        }

        private static Color GetColorForAcousticProfile(MovementAcousticProfile profile)
        {
            switch (profile)
            {
                case MovementAcousticProfile.SprintVeryHigh: return Color.red;
                case MovementAcousticProfile.StandardWalkMedium: return new Color(1f, 0.65f, 0f, 1f);
                case MovementAcousticProfile.StealthMinimal: return Color.green;
                case MovementAcousticProfile.TraversalDynamic: return Color.yellow;
                default: return Color.gray;
            }
        }

        private static Color GetColorForLimbSeverity(LimbInjurySeverity severity)
        {
            switch (severity)
            {
                case LimbInjurySeverity.Impaired: return new Color(1f, 0.55f, 0f, 1f);
                case LimbInjurySeverity.Incapacitated: return Color.red;
                default: return Color.green;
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
