using System;
using System.Collections.Generic;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Optimization.Spatial
{
    /// <summary>
    /// Contract for any entity or marker indexed in a <see cref="SpatialHashGrid{T}"/>.
    /// </summary>
    public interface ISpatialEntry
    {
        SimEntityId SpatialId { get; }
        Vector3 SpatialPosition { get; }
    }

    /// <summary>
    /// Spatial partitioning index supporting fast O(1) insert/update/remove and localized radius/bounds queries
    /// with zero per-query heap allocations.
    /// </summary>
    public interface ISpatialIndex<T> where T : class, ISpatialEntry
    {
        int Count { get; }
        int OccupiedCellCount { get; }
        float CellSize { get; }

        bool Insert(T item);
        bool UpdatePosition(SimEntityId id, Vector3 newPosition);
        bool UpdatePosition(T item);
        bool Remove(SimEntityId id);
        bool TryGet(SimEntityId id, out T item);
        int QueryRadius(Vector3 center, float radius, List<T> results, bool clearResults = true);
        int QueryBounds(Bounds bounds, List<T> results, bool clearResults = true);
        void Clear();
    }

    /// <summary>
    /// 3D spatial hash grid using bit-packed 64-bit integer cell keys, swap-back O(1) bucket removal,
    /// and internal bucket pooling to eliminate runtime GC spikes when agents move between cells.
    /// </summary>
    public sealed class SpatialHashGrid<T> : ISpatialIndex<T> where T : class, ISpatialEntry
    {
        private struct EntryRecord
        {
            public T Item;
            public Vector3 Position;
            public long CellKey;
        }

        private const long CoordBias = 1L << 20;
        private const long CoordMask = (1L << 21) - 1L;

        private readonly float _inverseCellSize;
        private readonly Dictionary<long, List<T>> _cells;
        private readonly Dictionary<SimEntityId, EntryRecord> _entries;
        private readonly Stack<List<T>> _bucketPool;
        private readonly int _defaultBucketCapacity;

        public int Count => _entries.Count;
        public int OccupiedCellCount => _cells.Count;
        public float CellSize { get; }

        public SpatialHashGrid(float cellSize, int initialEntryCapacity = 64, int defaultBucketCapacity = 8)
        {
            if (cellSize <= 0.001f)
            {
                throw new ArgumentOutOfRangeException(nameof(cellSize), "Cell size must be greater than zero.");
            }

            CellSize = cellSize;
            _inverseCellSize = 1f / cellSize;
            _defaultBucketCapacity = Math.Max(2, defaultBucketCapacity);
            int safeCapacity = Math.Max(8, initialEntryCapacity);

            _cells = new Dictionary<long, List<T>>(safeCapacity);
            _entries = new Dictionary<SimEntityId, EntryRecord>(safeCapacity);
            _bucketPool = new Stack<List<T>>(safeCapacity / 2);
        }

        public bool Insert(T item)
        {
            if (item == null || !item.SpatialId.IsValid)
            {
                return false;
            }

            SimEntityId id = item.SpatialId;
            if (_entries.ContainsKey(id))
            {
                return UpdatePosition(id, item.SpatialPosition);
            }

            Vector3 pos = item.SpatialPosition;
            long cellKey = ComputeCellKey(pos);

            List<T> bucket = GetOrCreateBucket(cellKey);
            bucket.Add(item);

            _entries[id] = new EntryRecord
            {
                Item = item,
                Position = pos,
                CellKey = cellKey
            };

            return true;
        }

        public bool UpdatePosition(T item)
        {
            if (item == null || !item.SpatialId.IsValid)
            {
                return false;
            }

            return UpdatePosition(item.SpatialId, item.SpatialPosition);
        }

        public bool UpdatePosition(SimEntityId id, Vector3 newPosition)
        {
            if (!_entries.TryGetValue(id, out EntryRecord record))
            {
                return false;
            }

            long newCellKey = ComputeCellKey(newPosition);
            if (newCellKey != record.CellKey)
            {
                RemoveFromBucket(record.CellKey, record.Item);
                List<T> newBucket = GetOrCreateBucket(newCellKey);
                newBucket.Add(record.Item);
                record.CellKey = newCellKey;
            }

            record.Position = newPosition;
            _entries[id] = record;
            return true;
        }

        public bool Remove(SimEntityId id)
        {
            if (!_entries.TryGetValue(id, out EntryRecord record))
            {
                return false;
            }

            RemoveFromBucket(record.CellKey, record.Item);
            _entries.Remove(id);
            return true;
        }

        public bool TryGet(SimEntityId id, out T item)
        {
            if (_entries.TryGetValue(id, out EntryRecord record))
            {
                item = record.Item;
                return true;
            }

            item = null;
            return false;
        }

        public int QueryRadius(Vector3 center, float radius, List<T> results, bool clearResults = true)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            if (clearResults)
            {
                results.Clear();
            }

            if (radius < 0f || _entries.Count == 0)
            {
                return 0;
            }

            float radiusSqr = radius * radius;
            int minX = Mathf.FloorToInt((center.x - radius) * _inverseCellSize);
            int maxX = Mathf.FloorToInt((center.x + radius) * _inverseCellSize);
            int minY = Mathf.FloorToInt((center.y - radius) * _inverseCellSize);
            int maxY = Mathf.FloorToInt((center.y + radius) * _inverseCellSize);
            int minZ = Mathf.FloorToInt((center.z - radius) * _inverseCellSize);
            int maxZ = Mathf.FloorToInt((center.z + radius) * _inverseCellSize);

            int added = 0;
            for (int cx = minX; cx <= maxX; cx++)
            {
                for (int cy = minY; cy <= maxY; cy++)
                {
                    for (int cz = minZ; cz <= maxZ; cz++)
                    {
                        long key = PackCellKey(cx, cy, cz);
                        if (!_cells.TryGetValue(key, out List<T> bucket))
                        {
                            continue;
                        }

                        int bucketCount = bucket.Count;
                        for (int i = 0; i < bucketCount; i++)
                        {
                            T candidate = bucket[i];
                            Vector3 delta = candidate.SpatialPosition - center;
                            if (delta.sqrMagnitude <= radiusSqr)
                            {
                                results.Add(candidate);
                                added++;
                            }
                        }
                    }
                }
            }

            return added;
        }

        public int QueryBounds(Bounds bounds, List<T> results, bool clearResults = true)
        {
            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            if (clearResults)
            {
                results.Clear();
            }

            if (_entries.Count == 0)
            {
                return 0;
            }

            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            int minX = Mathf.FloorToInt(min.x * _inverseCellSize);
            int maxX = Mathf.FloorToInt(max.x * _inverseCellSize);
            int minY = Mathf.FloorToInt(min.y * _inverseCellSize);
            int maxY = Mathf.FloorToInt(max.y * _inverseCellSize);
            int minZ = Mathf.FloorToInt(min.z * _inverseCellSize);
            int maxZ = Mathf.FloorToInt(max.z * _inverseCellSize);

            int added = 0;
            for (int cx = minX; cx <= maxX; cx++)
            {
                for (int cy = minY; cy <= maxY; cy++)
                {
                    for (int cz = minZ; cz <= maxZ; cz++)
                    {
                        long key = PackCellKey(cx, cy, cz);
                        if (!_cells.TryGetValue(key, out List<T> bucket))
                        {
                            continue;
                        }

                        int bucketCount = bucket.Count;
                        for (int i = 0; i < bucketCount; i++)
                        {
                            T candidate = bucket[i];
                            if (bounds.Contains(candidate.SpatialPosition))
                            {
                                results.Add(candidate);
                                added++;
                            }
                        }
                    }
                }
            }

            return added;
        }

        public void Clear()
        {
            foreach (KeyValuePair<long, List<T>> kvp in _cells)
            {
                kvp.Value.Clear();
                _bucketPool.Push(kvp.Value);
            }

            _cells.Clear();
            _entries.Clear();
        }

        private long ComputeCellKey(Vector3 position)
        {
            int cx = Mathf.FloorToInt(position.x * _inverseCellSize);
            int cy = Mathf.FloorToInt(position.y * _inverseCellSize);
            int cz = Mathf.FloorToInt(position.z * _inverseCellSize);
            return PackCellKey(cx, cy, cz);
        }

        private static long PackCellKey(int cx, int cy, int cz)
        {
            long ux = ((long)cx + CoordBias) & CoordMask;
            long uy = ((long)cy + CoordBias) & CoordMask;
            long uz = ((long)cz + CoordBias) & CoordMask;
            return (ux << 42) | (uy << 21) | uz;
        }

        private List<T> GetOrCreateBucket(long cellKey)
        {
            if (_cells.TryGetValue(cellKey, out List<T> bucket))
            {
                return bucket;
            }

            bucket = _bucketPool.Count > 0
                ? _bucketPool.Pop()
                : new List<T>(_defaultBucketCapacity);

            _cells[cellKey] = bucket;
            return bucket;
        }

        private void RemoveFromBucket(long cellKey, T item)
        {
            if (!_cells.TryGetValue(cellKey, out List<T> bucket))
            {
                return;
            }

            int lastIndex = bucket.Count - 1;
            for (int i = 0; i <= lastIndex; i++)
            {
                if (ReferenceEquals(bucket[i], item))
                {
                    bucket[i] = bucket[lastIndex];
                    bucket.RemoveAt(lastIndex);
                    break;
                }
            }

            if (bucket.Count == 0)
            {
                _cells.Remove(cellKey);
                _bucketPool.Push(bucket);
            }
        }
    }
}
