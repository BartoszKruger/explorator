using System.Collections.Generic;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Topography-only minimap layer provider (GDO Section 1 Pillar III &amp; Section 5).
    /// Exposes static level layout and obstacle footprints ONLY—zero free enemy radar data.
    /// </summary>
    public sealed class MinimapTopographyProvider : IMinimapTopographyProvider
    {
        private readonly List<TopographyObstacleDescriptor> _obstacles = new List<TopographyObstacleDescriptor>(64);

        public MinimapDisplayMode DisplayMode => MinimapDisplayMode.TopographyOnly;
        public TopographyLayerDescriptor CurrentTopography { get; private set; }
        public IReadOnlyList<TopographyObstacleDescriptor> StaticObstacles => _obstacles;

        public MinimapTopographyProvider(TopographyLayerDescriptor? initialTopography = null)
        {
            CurrentTopography = initialTopography ?? new TopographyLayerDescriptor(
                new Bounds { center = Vector3.zero, extents = new Vector3(100f, 20f, 100f) },
                elevationFloorIndex: 0,
                metersPerMapUnit: 1f);
        }

        public void SetTopography(in TopographyLayerDescriptor topography)
        {
            CurrentTopography = topography;
        }

        public void RegisterStaticObstacle(in TopographyObstacleDescriptor obstacle)
        {
            _obstacles.Add(obstacle);
        }

        public Vector2 WorldToMinimapNormalized(Vector3 worldPosition)
        {
            Bounds b = CurrentTopography.WorldBounds;
            Vector3 min = b.min;
            Vector3 max = b.max;
            float width = Mathf.Max(0.001f, max.x - min.x);
            float depth = Mathf.Max(0.001f, max.z - min.z);

            float nx = Mathf.Clamp01((worldPosition.x - min.x) / width);
            float nz = Mathf.Clamp01((worldPosition.z - min.z) / depth);
            return new Vector2(nx, nz);
        }
    }
}
