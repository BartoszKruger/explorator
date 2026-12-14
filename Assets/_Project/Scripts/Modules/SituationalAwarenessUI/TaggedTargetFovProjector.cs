using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Spatial;
using UnityEngine;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Projects dynamic FOV cones and pooled minimap markers STRICTLY for manually tagged targets
    /// (GDO Section 1 Pillar III &amp; Section 5).
    /// Untagged enemies and newly arrived reinforcements are completely omitted from output.
    /// </summary>
    public sealed class TaggedTargetFovProjector : ITaggedTargetFovProjector
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly ISpatialPartitioningService _spatialService;
        private readonly IDomainPoolRegistry _poolRegistry;
        private readonly IManualTaggingService _taggingService;
        private readonly Func<SimEntityId, TaggedTargetTelemetry> _telemetryLookup;

        private readonly List<MinimapEntitySpatialRecord> _spatialQueryScratch = new List<MinimapEntitySpatialRecord>(32);

        public TaggedTargetFovProjector(
            IGameBalanceConfigProvider configProvider,
            ISpatialPartitioningService spatialService,
            IDomainPoolRegistry poolRegistry,
            IManualTaggingService taggingService,
            Func<SimEntityId, TaggedTargetTelemetry> telemetryLookup)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _spatialService = spatialService ?? throw new ArgumentNullException(nameof(spatialService));
            _poolRegistry = poolRegistry ?? throw new ArgumentNullException(nameof(poolRegistry));
            _taggingService = taggingService ?? throw new ArgumentNullException(nameof(taggingService));
            _telemetryLookup = telemetryLookup ?? throw new ArgumentNullException(nameof(telemetryLookup));
        }

        public int CollectTaggedFovCones(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<TaggedFovConeProjection> destination,
            bool clearDestination = true)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            if (clearDestination)
            {
                destination.Clear();
            }

            if (_taggingService.ActiveTagCount == 0)
            {
                return 0;
            }

            SituationalAwarenessUIConfig uiCfg = _configProvider.Current.SituationalAwarenessUI;
            float zoom = minimapZoomMeters > 0f ? minimapZoomMeters : uiCfg.DefaultMinimapZoomMeters;
            int found = _spatialService.MinimapEntities.QueryRadius(viewerWorldPosition, zoom, _spatialQueryScratch);

            int added = 0;
            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];

                // GDO Section 5: Untagged enemies and new reinforcements MUST NEVER appear on the minimap.
                if (!rec.IsManuallyTagged || !_taggingService.TryGetTag(rec.EntityId, out ManualTagRecord tag))
                {
                    continue;
                }

                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists || !telemetry.IsActiveThreat)
                {
                    continue;
                }

                destination.Add(new TaggedFovConeProjection(
                    tag.TagId,
                    rec.EntityId,
                    telemetry.WorldPosition,
                    telemetry.ForwardDirection,
                    telemetry.VisionRangeMeters,
                    telemetry.VisionHalfAngleDegrees,
                    telemetry.AlertTier));
                added++;
            }

            return added;
        }

        public int SyncPooledMinimapMarkers(
            Vector3 viewerWorldPosition,
            float minimapZoomMeters,
            List<PooledMinimapMarker> activeMarkers)
        {
            if (activeMarkers == null)
            {
                throw new ArgumentNullException(nameof(activeMarkers));
            }

            // Return previous frame's markers cleanly to the pre-allocated pool (zero GC spikes)
            for (int i = 0; i < activeMarkers.Count; i++)
            {
                _poolRegistry.MinimapMarkers.Return(activeMarkers[i]);
            }
            activeMarkers.Clear();

            if (_taggingService.ActiveTagCount == 0)
            {
                return 0;
            }

            SituationalAwarenessUIConfig uiCfg = _configProvider.Current.SituationalAwarenessUI;
            float zoom = minimapZoomMeters > 0f ? minimapZoomMeters : uiCfg.DefaultMinimapZoomMeters;
            int found = _spatialService.MinimapEntities.QueryRadius(viewerWorldPosition, zoom, _spatialQueryScratch);

            for (int i = 0; i < found; i++)
            {
                MinimapEntitySpatialRecord rec = _spatialQueryScratch[i];
                if (!rec.IsManuallyTagged || !_taggingService.TryGetTag(rec.EntityId, out ManualTagRecord tag))
                {
                    continue;
                }

                TaggedTargetTelemetry telemetry = _telemetryLookup(rec.EntityId);
                if (!telemetry.Exists)
                {
                    continue;
                }

                PooledMinimapMarker marker = _poolRegistry.MinimapMarkers.Rent();
                marker.TagId = tag.TagId;
                marker.TargetEntityId = rec.EntityId;
                marker.TaggedBySlot = tag.TaggedBySlot;
                marker.WorldPosition = telemetry.WorldPosition;
                marker.ForwardDirection = telemetry.ForwardDirection;
                marker.VisionRange = telemetry.IsActiveThreat ? telemetry.VisionRangeMeters : 0f;
                marker.VisionHalfAngleDegrees = telemetry.IsActiveThreat ? telemetry.VisionHalfAngleDegrees : 0f;
                marker.AlertTier = telemetry.AlertTier;
                marker.IsVisibleOnMinimap = true;

                activeMarkers.Add(marker);
            }

            return activeMarkers.Count;
        }
    }
}
