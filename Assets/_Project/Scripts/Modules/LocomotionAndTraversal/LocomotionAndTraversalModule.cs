using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;

namespace Explorator.Modules.LocomotionAndTraversal
{
    /// <summary>
    /// Concrete facade for the GDO v1.0 Locomotion, Tactical Parkour, Cover, and 2-Player Co-op Boost subsystem.
    /// </summary>
    public sealed class LocomotionAndTraversalModule : ILocomotionAndTraversalModule
    {
        private struct ActorBundle
        {
            public ILocomotionController Locomotion;
            public ITraversalController Traversal;
            public ICoverController Cover;
        }

        private readonly INetworkAuthority _authority;
        private readonly Dictionary<SimEntityId, ActorBundle> _actors = new Dictionary<SimEntityId, ActorBundle>(4);

        public ICoopBoostCoordinator CoopBoostCoordinator { get; }
        public TraversalEnvironmentRegistry EnvironmentRegistry { get; }

        public LocomotionAndTraversalModule(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            TraversalEnvironmentRegistry environmentRegistry = null)
        {
            if (configProvider == null)
            {
                throw new ArgumentNullException(nameof(configProvider));
            }

            _authority = authority;
            EnvironmentRegistry = environmentRegistry ?? new TraversalEnvironmentRegistry(
                configProvider.Current.PerformanceBudgets.CoverNodeCellSize);
            CoopBoostCoordinator = new CoopBoostCoordinator(configProvider, eventBus, authority);
        }

        public bool RegisterActor(SimEntityId entityId, ILocomotionController locomotion, ITraversalController traversal, ICoverController cover)
        {
            if (!entityId.IsValid || locomotion == null || _actors.ContainsKey(entityId))
            {
                return false;
            }

            _actors[entityId] = new ActorBundle
            {
                Locomotion = locomotion,
                Traversal = traversal,
                Cover = cover
            };
            return true;
        }

        public bool UnregisterActor(SimEntityId entityId)
        {
            return _actors.Remove(entityId);
        }

        public bool TryGetTraversalState(SimEntityId entityId, out TraversalReplicationState state)
        {
            if (_actors.TryGetValue(entityId, out ActorBundle bundle))
            {
                uint tick = _authority != null ? _authority.CurrentSimulationTick : 0u;
                state = bundle.Locomotion.CaptureAuthoritativeState(tick);
                return true;
            }

            state = default;
            return false;
        }
    }
}
