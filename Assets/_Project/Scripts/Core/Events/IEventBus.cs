using System;

namespace Explorator.Core.Events
{
    /// <summary>
    /// Marker interface for all strongly typed, value-type domain events dispatched through <see cref="IEventBus"/>.
    /// Struct constraint enforces zero-allocation event dispatch on hot paths.
    /// </summary>
    public interface IGameEvent
    {
    }

    /// <summary>
    /// Zero-copy delegate signature for struct event subscribers.
    /// </summary>
    public delegate void GameEventHandler<TEvent>(in TEvent gameEvent) where TEvent : struct, IGameEvent;

    /// <summary>
    /// Typed, event-driven pub/sub bus replacing per-frame polling across gameplay and AI subsystems.
    /// </summary>
    public interface IEventBus
    {
        void Subscribe<TEvent>(GameEventHandler<TEvent> handler) where TEvent : struct, IGameEvent;
        void Unsubscribe<TEvent>(GameEventHandler<TEvent> handler) where TEvent : struct, IGameEvent;
        void Publish<TEvent>(in TEvent gameEvent) where TEvent : struct, IGameEvent;
        void ClearAll();
    }
}
