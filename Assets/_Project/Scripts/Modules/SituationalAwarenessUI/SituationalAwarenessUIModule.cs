using System;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Pooling;
using Explorator.Core.Optimization.Spatial;

namespace Explorator.Modules.SituationalAwarenessUI
{
    /// <summary>
    /// Concrete facade for the GDO v1.0 Situational Awareness UI subsystem:
    /// Topography-only minimap by default, Manual Threat Tagging (synchronized across 2P Co-op),
    /// and Pooled Dynamic FOV Cone projection exclusively for tagged targets.
    /// </summary>
    public sealed class SituationalAwarenessUIModule : ISituationalAwarenessUIModule
    {
        public IMinimapTopographyProvider TopographyProvider { get; }
        public IManualTaggingService ManualTaggingService { get; }
        public ITaggedTargetFovProjector FovProjector { get; }

        public SituationalAwarenessUIModule(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            ISpatialPartitioningService spatialService,
            IDomainPoolRegistry poolRegistry,
            Func<SimEntityId, TaggedTargetTelemetry> telemetryLookup,
            ITagLineOfSightValidator tagLosValidator = null,
            TopographyLayerDescriptor? initialTopography = null)
        {
            TopographyProvider = new MinimapTopographyProvider(initialTopography);
            ManualTaggingService = new ManualTaggingService(
                configProvider,
                eventBus,
                authority,
                spatialService,
                tagLosValidator);
            FovProjector = new TaggedTargetFovProjector(
                configProvider,
                spatialService,
                poolRegistry,
                ManualTaggingService,
                telemetryLookup,
                tagLosValidator,
                authority);
        }
    }
}
