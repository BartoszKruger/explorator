using System;
using System.Collections.Generic;

namespace Explorator.Core.Optimization.Pooling
{
    /// <summary>
    /// Lifecycle callbacks invoked by <see cref="ObjectPool{T}"/> on rent and return.
    /// </summary>
    public interface IPoolable
    {
        void OnSpawned();
        void OnDespawned();
    }

    /// <summary>
    /// Pre-allocated object pool contract for zero-GC hot paths.
    /// </summary>
    public interface IObjectPool<T> where T : class
    {
        int ActiveCount { get; }
        int AvailableCount { get; }
        int TotalAllocatedCount { get; }
        int MaxCapacity { get; }

        void Prewarm(int count);
        T Rent();
        void Return(T instance);
        void Clear();
    }

    /// <summary>
    /// Zero-allocation stack-backed object pool with pre-warming and optional hard capacity cap.
    /// </summary>
    public sealed class ObjectPool<T> : IObjectPool<T> where T : class
    {
        private readonly Stack<T> _available;
        private readonly Func<T> _factory;
        private readonly Action<T> _onRent;
        private readonly Action<T> _onReturn;

        public int ActiveCount { get; private set; }
        public int AvailableCount => _available.Count;
        public int TotalAllocatedCount { get; private set; }
        public int MaxCapacity { get; }

        public ObjectPool(
            Func<T> factory,
            int initialCapacity,
            int maxCapacity,
            Action<T> onRent = null,
            Action<T> onReturn = null)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            int clampedInitial = Math.Max(0, initialCapacity);
            MaxCapacity = maxCapacity > 0 ? Math.Max(clampedInitial, maxCapacity) : int.MaxValue;
            _available = new Stack<T>(clampedInitial);
            _onRent = onRent;
            _onReturn = onReturn;

            if (clampedInitial > 0)
            {
                Prewarm(clampedInitial);
            }
        }

        public void Prewarm(int count)
        {
            int target = Math.Min(count, MaxCapacity - TotalAllocatedCount);
            for (int i = 0; i < target; i++)
            {
                T instance = _factory();
                TotalAllocatedCount++;
                if (instance is IPoolable poolable)
                {
                    poolable.OnDespawned();
                }
                _available.Push(instance);
            }
        }

        public T Rent()
        {
            T instance;
            if (_available.Count > 0)
            {
                instance = _available.Pop();
            }
            else
            {
                instance = _factory();
                TotalAllocatedCount++;
            }

            ActiveCount++;
            if (instance is IPoolable poolable)
            {
                poolable.OnSpawned();
            }
            _onRent?.Invoke(instance);
            return instance;
        }

        public void Return(T instance)
        {
            if (instance == null)
            {
                return;
            }

            if (ActiveCount > 0)
            {
                ActiveCount--;
            }

            _onReturn?.Invoke(instance);
            if (instance is IPoolable poolable)
            {
                poolable.OnDespawned();
            }

            if (_available.Count < MaxCapacity)
            {
                _available.Push(instance);
            }
        }

        public void Clear()
        {
            _available.Clear();
            ActiveCount = 0;
            TotalAllocatedCount = 0;
        }
    }
}
