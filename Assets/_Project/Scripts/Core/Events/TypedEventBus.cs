using System;
using System.Collections.Generic;
using System.Threading;

namespace Explorator.Core.Events
{
    /// <summary>
    /// High-performance typed event bus with O(1) type-indexed channel lookup, zero boxing,
    /// zero allocations during <see cref="Publish{TEvent}"/>, and re-entrancy-safe subscription mutation.
    /// </summary>
    public sealed class TypedEventBus : IEventBus
    {
        private interface IEventChannel
        {
            void Clear();
        }

        private static class EventTypeRegistry
        {
            private static int _nextTypeId = -1;

            public static int AllocateId()
            {
                return Interlocked.Increment(ref _nextTypeId);
            }
        }

        private static class EventTypeId<TEvent> where TEvent : struct, IGameEvent
        {
            public static readonly int Id = EventTypeRegistry.AllocateId();
        }

        private sealed class EventChannel<TEvent> : IEventChannel where TEvent : struct, IGameEvent
        {
            private readonly List<GameEventHandler<TEvent>> _listeners;
            private readonly List<GameEventHandler<TEvent>> _pendingAdditions;
            private readonly List<GameEventHandler<TEvent>> _pendingRemovals;
            private int _dispatchDepth;

            public EventChannel(int initialCapacity)
            {
                _listeners = new List<GameEventHandler<TEvent>>(initialCapacity);
                _pendingAdditions = new List<GameEventHandler<TEvent>>(4);
                _pendingRemovals = new List<GameEventHandler<TEvent>>(4);
            }

            public void Subscribe(GameEventHandler<TEvent> handler)
            {
                if (handler == null)
                {
                    return;
                }

                if (_dispatchDepth > 0)
                {
                    _pendingRemovals.Remove(handler);
                    if (!_listeners.Contains(handler) && !_pendingAdditions.Contains(handler))
                    {
                        _pendingAdditions.Add(handler);
                    }
                    return;
                }

                if (!_listeners.Contains(handler))
                {
                    _listeners.Add(handler);
                }
            }

            public void Unsubscribe(GameEventHandler<TEvent> handler)
            {
                if (handler == null)
                {
                    return;
                }

                if (_dispatchDepth > 0)
                {
                    _pendingAdditions.Remove(handler);
                    if (!_pendingRemovals.Contains(handler))
                    {
                        _pendingRemovals.Add(handler);
                    }
                    return;
                }

                _listeners.Remove(handler);
            }

            public void Publish(in TEvent gameEvent)
            {
                int count = _listeners.Count;
                if (count == 0)
                {
                    return;
                }

                _dispatchDepth++;
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        GameEventHandler<TEvent> listener = _listeners[i];
                        if (_pendingRemovals.Count > 0 && _pendingRemovals.Contains(listener))
                        {
                            continue;
                        }

                        listener(in gameEvent);
                    }
                }
                finally
                {
                    _dispatchDepth--;
                    if (_dispatchDepth == 0)
                    {
                        FlushPending();
                    }
                }
            }

            public void Clear()
            {
                _listeners.Clear();
                _pendingAdditions.Clear();
                _pendingRemovals.Clear();
                _dispatchDepth = 0;
            }

            private void FlushPending()
            {
                if (_pendingRemovals.Count > 0)
                {
                    for (int i = 0; i < _pendingRemovals.Count; i++)
                    {
                        _listeners.Remove(_pendingRemovals[i]);
                    }
                    _pendingRemovals.Clear();
                }

                if (_pendingAdditions.Count > 0)
                {
                    for (int i = 0; i < _pendingAdditions.Count; i++)
                    {
                        GameEventHandler<TEvent> candidate = _pendingAdditions[i];
                        if (!_listeners.Contains(candidate))
                        {
                            _listeners.Add(candidate);
                        }
                    }
                    _pendingAdditions.Clear();
                }
            }
        }

        private IEventChannel[] _channels;
        private readonly int _defaultListenerCapacity;

        public TypedEventBus(int initialChannelCapacity = 32, int defaultListenerCapacity = 8)
        {
            _channels = new IEventChannel[Math.Max(8, initialChannelCapacity)];
            _defaultListenerCapacity = Math.Max(2, defaultListenerCapacity);
        }

        public void Subscribe<TEvent>(GameEventHandler<TEvent> handler) where TEvent : struct, IGameEvent
        {
            EventChannel<TEvent> channel = GetOrCreateChannel<TEvent>();
            channel.Subscribe(handler);
        }

        public void Unsubscribe<TEvent>(GameEventHandler<TEvent> handler) where TEvent : struct, IGameEvent
        {
            int id = EventTypeId<TEvent>.Id;
            if (id < _channels.Length && _channels[id] is EventChannel<TEvent> channel)
            {
                channel.Unsubscribe(handler);
            }
        }

        public void Publish<TEvent>(in TEvent gameEvent) where TEvent : struct, IGameEvent
        {
            int id = EventTypeId<TEvent>.Id;
            if (id < _channels.Length && _channels[id] is EventChannel<TEvent> channel)
            {
                channel.Publish(in gameEvent);
            }
        }

        public void ClearAll()
        {
            for (int i = 0; i < _channels.Length; i++)
            {
                _channels[i]?.Clear();
            }
        }

        private EventChannel<TEvent> GetOrCreateChannel<TEvent>() where TEvent : struct, IGameEvent
        {
            int id = EventTypeId<TEvent>.Id;
            if (id >= _channels.Length)
            {
                int newSize = _channels.Length * 2;
                while (newSize <= id)
                {
                    newSize *= 2;
                }
                Array.Resize(ref _channels, newSize);
            }

            if (!(_channels[id] is EventChannel<TEvent> channel))
            {
                channel = new EventChannel<TEvent>(_defaultListenerCapacity);
                _channels[id] = channel;
            }

            return channel;
        }
    }
}
