using System;
using System.Collections.Generic;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Optimization.Blackboard
{
    /// <summary>
    /// Pre-hashed blackboard key avoiding runtime string hashing and allocations.
    /// </summary>
    public readonly struct BlackboardKey : IEquatable<BlackboardKey>
    {
        public readonly int Hash;
        public readonly string Name;

        public BlackboardKey(string name)
        {
            Name = name ?? string.Empty;
            Hash = ComputeFnv1aHash(Name);
        }

        public bool Equals(BlackboardKey other) => Hash == other.Hash;
        public override bool Equals(object obj) => obj is BlackboardKey other && Equals(other);
        public override int GetHashCode() => Hash;
        public override string ToString() => Name;

        public static bool operator ==(BlackboardKey left, BlackboardKey right) => left.Hash == right.Hash;
        public static bool operator !=(BlackboardKey left, BlackboardKey right) => left.Hash != right.Hash;

        private static int ComputeFnv1aHash(string text)
        {
            unchecked
            {
                uint hash = 2166136261u;
                for (int i = 0; i < text.Length; i++)
                {
                    hash ^= text[i];
                    hash *= 16777619u;
                }
                return (int)hash;
            }
        }
    }

    /// <summary>
    /// Boxing-free, event-driven blackboard contract for AI agents and shared squad/HQ knowledge.
    /// </summary>
    public interface IBlackboard
    {
        SimEntityId OwnerEntityId { get; }

        void SetInt(BlackboardKey key, int value, double simulationTime);
        bool TryGetInt(BlackboardKey key, out int value);

        void SetFloat(BlackboardKey key, float value, double simulationTime);
        bool TryGetFloat(BlackboardKey key, out float value);

        void SetBool(BlackboardKey key, bool value, double simulationTime);
        bool TryGetBool(BlackboardKey key, out bool value);

        void SetVector3(BlackboardKey key, Vector3 value, double simulationTime);
        bool TryGetVector3(BlackboardKey key, out Vector3 value);

        void SetEntityId(BlackboardKey key, SimEntityId value, double simulationTime);
        bool TryGetEntityId(BlackboardKey key, out SimEntityId value);

        void SetDouble(BlackboardKey key, double value, double simulationTime);
        bool TryGetDouble(BlackboardKey key, out double value);

        bool Remove(BlackboardKey key, double simulationTime);
        void Clear();
    }

    /// <summary>
    /// Event-driven blackboard storing primitive and struct values in separate typed maps
    /// (zero boxing) and notifying observers via <see cref="IEventBus"/> only when facts actually mutate.
    /// </summary>
    public sealed class EventDrivenBlackboard : IBlackboard
    {
        private readonly IEventBus _eventBus;
        private readonly Dictionary<int, int> _ints = new Dictionary<int, int>(8);
        private readonly Dictionary<int, float> _floats = new Dictionary<int, float>(8);
        private readonly Dictionary<int, bool> _bools = new Dictionary<int, bool>(8);
        private readonly Dictionary<int, Vector3> _vectors = new Dictionary<int, Vector3>(8);
        private readonly Dictionary<int, SimEntityId> _entities = new Dictionary<int, SimEntityId>(8);
        private readonly Dictionary<int, double> _doubles = new Dictionary<int, double>(8);

        public SimEntityId OwnerEntityId { get; }

        public EventDrivenBlackboard(SimEntityId ownerEntityId, IEventBus eventBus)
        {
            OwnerEntityId = ownerEntityId;
            _eventBus = eventBus;
        }

        public void SetInt(BlackboardKey key, int value, double simulationTime)
        {
            if (_ints.TryGetValue(key.Hash, out int existing) && existing == value)
            {
                return;
            }

            _ints[key.Hash] = value;
            NotifyChanged(key.Hash, simulationTime);
        }

        public bool TryGetInt(BlackboardKey key, out int value) => _ints.TryGetValue(key.Hash, out value);

        public void SetFloat(BlackboardKey key, float value, double simulationTime)
        {
            if (_floats.TryGetValue(key.Hash, out float existing) && Mathf.Approximately(existing, value))
            {
                return;
            }

            _floats[key.Hash] = value;
            NotifyChanged(key.Hash, simulationTime);
        }

        public bool TryGetFloat(BlackboardKey key, out float value) => _floats.TryGetValue(key.Hash, out value);

        public void SetBool(BlackboardKey key, bool value, double simulationTime)
        {
            if (_bools.TryGetValue(key.Hash, out bool existing) && existing == value)
            {
                return;
            }

            _bools[key.Hash] = value;
            NotifyChanged(key.Hash, simulationTime);
        }

        public bool TryGetBool(BlackboardKey key, out bool value) => _bools.TryGetValue(key.Hash, out value);

        public void SetVector3(BlackboardKey key, Vector3 value, double simulationTime)
        {
            if (_vectors.TryGetValue(key.Hash, out Vector3 existing) && existing == value)
            {
                return;
            }

            _vectors[key.Hash] = value;
            NotifyChanged(key.Hash, simulationTime);
        }

        public bool TryGetVector3(BlackboardKey key, out Vector3 value) => _vectors.TryGetValue(key.Hash, out value);

        public void SetEntityId(BlackboardKey key, SimEntityId value, double simulationTime)
        {
            if (_entities.TryGetValue(key.Hash, out SimEntityId existing) && existing == value)
            {
                return;
            }

            _entities[key.Hash] = value;
            NotifyChanged(key.Hash, simulationTime);
        }

        public bool TryGetEntityId(BlackboardKey key, out SimEntityId value) => _entities.TryGetValue(key.Hash, out value);

        public void SetDouble(BlackboardKey key, double value, double simulationTime)
        {
            if (_doubles.TryGetValue(key.Hash, out double existing) && Math.Abs(existing - value) < 1e-6)
            {
                return;
            }

            _doubles[key.Hash] = value;
            NotifyChanged(key.Hash, simulationTime);
        }

        public bool TryGetDouble(BlackboardKey key, out double value) => _doubles.TryGetValue(key.Hash, out value);

        public bool Remove(BlackboardKey key, double simulationTime)
        {
            bool removed = _ints.Remove(key.Hash)
                | _floats.Remove(key.Hash)
                | _bools.Remove(key.Hash)
                | _vectors.Remove(key.Hash)
                | _entities.Remove(key.Hash)
                | _doubles.Remove(key.Hash);

            if (removed)
            {
                NotifyChanged(key.Hash, simulationTime);
            }

            return removed;
        }

        public void Clear()
        {
            _ints.Clear();
            _floats.Clear();
            _bools.Clear();
            _vectors.Clear();
            _entities.Clear();
            _doubles.Clear();
        }

        private void NotifyChanged(int keyHash, double simulationTime)
        {
            _eventBus?.Publish(new BlackboardFactChangedEvent(OwnerEntityId, keyHash, simulationTime));
        }
    }
}
