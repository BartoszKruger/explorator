using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.AcousticPropagation
{
    /// <summary>
    /// Room/portal acoustic topology cache providing O(1) cached path transmittance lookups
    /// between rooms and automatic invalidation when portals change transmittance (e.g., doors opening/closing).
    /// </summary>
    public sealed class AcousticGraphCache : IAcousticGraphCache, IDisposable
    {
        private readonly struct RoomPairKey : IEquatable<RoomPairKey>
        {
            public readonly int RoomA;
            public readonly int RoomB;

            public RoomPairKey(RoomId a, RoomId b)
            {
                if (a.Value <= b.Value)
                {
                    RoomA = a.Value;
                    RoomB = b.Value;
                }
                else
                {
                    RoomA = b.Value;
                    RoomB = a.Value;
                }
            }

            public bool Equals(RoomPairKey other) => RoomA == other.RoomA && RoomB == other.RoomB;
            public override bool Equals(object obj) => obj is RoomPairKey other && Equals(other);
            public override int GetHashCode() => unchecked((RoomA * 397) ^ RoomB);
        }

        private struct TraversalNode
        {
            public RoomId Room;
            public float CumulativeTransmittance;
            public float CumulativeDistance;
            public int Hops;
            public Vector3 LastPortalPosition;
            public bool HasPortalPos;
        }

        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;

        private readonly Dictionary<RoomId, AcousticRoomDescriptor> _rooms = new Dictionary<RoomId, AcousticRoomDescriptor>(32);
        private readonly Dictionary<PortalId, AcousticPortalDescriptor> _portals = new Dictionary<PortalId, AcousticPortalDescriptor>(64);
        private readonly Dictionary<RoomId, List<PortalId>> _adjacency = new Dictionary<RoomId, List<PortalId>>(32);
        private readonly Dictionary<RoomPairKey, CachedAcousticPath> _pathCache = new Dictionary<RoomPairKey, CachedAcousticPath>(128);

        // Pre-allocated BFS scratch containers to avoid per-query allocations on cache miss.
        private readonly Queue<TraversalNode> _bfsQueue = new Queue<TraversalNode>(32);
        private readonly Dictionary<RoomId, float> _bestTransmittance = new Dictionary<RoomId, float>(32);
        private bool _disposed;

        public int RoomCount => _rooms.Count;
        public int PortalCount => _portals.Count;
        public int CachedPathCount => _pathCache.Count;

        public AcousticGraphCache(IGameBalanceConfigProvider configProvider, IEventBus eventBus)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _eventBus?.Subscribe<AcousticPortalStateChangedEvent>(HandlePortalStateChanged);
            _eventBus?.Subscribe<BalanceConfigReloadedEvent>(HandleConfigReloaded);
        }

        public void RegisterRoom(in AcousticRoomDescriptor room)
        {
            if (!room.RoomId.IsValid)
            {
                return;
            }

            _rooms[room.RoomId] = room;
            if (!_adjacency.ContainsKey(room.RoomId))
            {
                _adjacency[room.RoomId] = new List<PortalId>(4);
            }

            InvalidateCache();
        }

        public void RegisterPortal(in AcousticPortalDescriptor portal)
        {
            if (!portal.PortalId.IsValid || !portal.RoomA.IsValid || !portal.RoomB.IsValid)
            {
                return;
            }

            _portals[portal.PortalId] = portal;
            AddAdjacency(portal.RoomA, portal.PortalId);
            AddAdjacency(portal.RoomB, portal.PortalId);
            InvalidateCache();
        }

        public void UpdatePortalTransmittance(PortalId portalId, float newTransmittance)
        {
            if (!_portals.TryGetValue(portalId, out AcousticPortalDescriptor portal))
            {
                return;
            }

            float clamped = Mathf.Clamp01(newTransmittance);
            if (Mathf.Approximately(portal.Transmittance, clamped))
            {
                return;
            }

            portal.Transmittance = clamped;
            _portals[portalId] = portal;
            InvalidateCache();

            _eventBus?.Publish(new AcousticPortalStateChangedEvent(portalId, portal.RoomA, portal.RoomB, clamped));
        }

        public CachedAcousticPath GetOrComputePath(RoomId fromRoom, RoomId toRoom)
        {
            if (!fromRoom.IsValid || !toRoom.IsValid)
            {
                return new CachedAcousticPath(true, 1f, 0f, 0);
            }

            if (fromRoom == toRoom)
            {
                return new CachedAcousticPath(true, 1f, 0f, 0);
            }

            RoomPairKey key = new RoomPairKey(fromRoom, toRoom);
            if (_pathCache.TryGetValue(key, out CachedAcousticPath cached))
            {
                return cached;
            }

            CachedAcousticPath computed = ComputeBestPath(fromRoom, toRoom);
            _pathCache[key] = computed;
            return computed;
        }

        public void InvalidateCache()
        {
            _pathCache.Clear();
        }

        public void ClearAll()
        {
            _rooms.Clear();
            _portals.Clear();
            _adjacency.Clear();
            _pathCache.Clear();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _eventBus?.Unsubscribe<AcousticPortalStateChangedEvent>(HandlePortalStateChanged);
            _eventBus?.Unsubscribe<BalanceConfigReloadedEvent>(HandleConfigReloaded);
        }

        private CachedAcousticPath ComputeBestPath(RoomId startRoom, RoomId targetRoom)
        {
            _bfsQueue.Clear();
            _bestTransmittance.Clear();

            int maxHops = Math.Max(1, _configProvider.Current.AcousticPropagation.MaxPortalGraphHops);
            float minThreshold = Mathf.Max(0.001f, _configProvider.Current.AcousticPropagation.MinimumAudibleIntensityThreshold);

            _bfsQueue.Enqueue(new TraversalNode
            {
                Room = startRoom,
                CumulativeTransmittance = 1f,
                CumulativeDistance = 0f,
                Hops = 0,
                LastPortalPosition = Vector3.zero,
                HasPortalPos = false
            });
            _bestTransmittance[startRoom] = 1f;

            bool found = false;
            float bestTargetTransmittance = 0f;
            float bestTargetDistance = float.MaxValue;
            int bestTargetHops = maxHops;

            while (_bfsQueue.Count > 0)
            {
                TraversalNode current = _bfsQueue.Dequeue();
                if (current.Hops >= maxHops)
                {
                    continue;
                }

                if (!_adjacency.TryGetValue(current.Room, out List<PortalId> connectedPortals))
                {
                    continue;
                }

                int portalCount = connectedPortals.Count;
                for (int i = 0; i < portalCount; i++)
                {
                    if (!_portals.TryGetValue(connectedPortals[i], out AcousticPortalDescriptor portal))
                    {
                        continue;
                    }

                    if (portal.Transmittance <= 0.0001f)
                    {
                        continue;
                    }

                    RoomId nextRoom = portal.RoomA == current.Room ? portal.RoomB : portal.RoomA;
                    float nextTransmittance = current.CumulativeTransmittance * portal.Transmittance;
                    if (nextTransmittance < minThreshold)
                    {
                        continue;
                    }

                    float stepDistance = current.HasPortalPos
                        ? Vector3.Distance(current.LastPortalPosition, portal.WorldPosition)
                        : 0f;
                    float nextDistance = current.CumulativeDistance + stepDistance;
                    int nextHops = current.Hops + 1;

                    if (nextRoom == targetRoom)
                    {
                        if (!found
                            || nextTransmittance > bestTargetTransmittance
                            || (Mathf.Approximately(nextTransmittance, bestTargetTransmittance) && nextDistance < bestTargetDistance))
                        {
                            found = true;
                            bestTargetTransmittance = nextTransmittance;
                            bestTargetDistance = nextDistance;
                            bestTargetHops = nextHops;
                        }
                        continue;
                    }

                    if (_bestTransmittance.TryGetValue(nextRoom, out float priorBest) && priorBest >= nextTransmittance)
                    {
                        continue;
                    }

                    _bestTransmittance[nextRoom] = nextTransmittance;
                    _bfsQueue.Enqueue(new TraversalNode
                    {
                        Room = nextRoom,
                        CumulativeTransmittance = nextTransmittance,
                        CumulativeDistance = nextDistance,
                        Hops = nextHops,
                        LastPortalPosition = portal.WorldPosition,
                        HasPortalPos = true
                    });
                }
            }

            return found
                ? new CachedAcousticPath(true, bestTargetTransmittance, bestTargetDistance, bestTargetHops)
                : new CachedAcousticPath(false, 0f, float.MaxValue, 0);
        }

        private void AddAdjacency(RoomId roomId, PortalId portalId)
        {
            if (!_adjacency.TryGetValue(roomId, out List<PortalId> list))
            {
                list = new List<PortalId>(4);
                _adjacency[roomId] = list;
            }

            if (!list.Contains(portalId))
            {
                list.Add(portalId);
            }
        }

        private void HandlePortalStateChanged(in AcousticPortalStateChangedEvent evt)
        {
            if (_portals.TryGetValue(evt.PortalId, out AcousticPortalDescriptor portal))
            {
                portal.Transmittance = Mathf.Clamp01(evt.Transmittance);
                _portals[evt.PortalId] = portal;
            }

            InvalidateCache();
        }

        private void HandleConfigReloaded(in BalanceConfigReloadedEvent evt)
        {
            InvalidateCache();
        }
    }
}
