using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;

namespace Explorator.Core.MissionLoop
{
    /// <summary>
    /// Contract for the GDO v1.0 4-phase Core Gameplay Loop state machine:
    /// (1) Reconnaissance & Manual Threat Tagging ->
    /// (2) Silent Infiltration (Cover & Vertical Traversal) ->
    /// (3) Tactical Neutralization (Lethal / Non-Lethal) or Bypassing ->
    /// (4) Extraction or Rapid Repositioning before HQ detects lost contact.
    /// </summary>
    public interface IMissionLoopStateMachine
    {
        MissionLoopPhase CurrentPhase { get; }
        double PhaseEnteredAtTime { get; }
        bool CanTransitionTo(MissionLoopPhase targetPhase);
        bool TryTransitionTo(MissionLoopPhase targetPhase);
        void ResetToReconnaissance();
    }

    /// <summary>
    /// Authoritative, event-driven state machine for the 4-phase tactical stealth loop.
    /// Supports cyclic repositioning (Phase 4 -> Phase 1/2) as well as forward progression
    /// and emergency extraction escalation (any phase -> Phase 4).
    /// </summary>
    public sealed class MissionLoopStateMachine : IMissionLoopStateMachine
    {
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;

        public MissionLoopPhase CurrentPhase { get; private set; }
        public double PhaseEnteredAtTime { get; private set; }

        public MissionLoopStateMachine(IEventBus eventBus, INetworkAuthority authority)
        {
            _eventBus = eventBus;
            _authority = authority;
            CurrentPhase = MissionLoopPhase.ReconnaissanceAndTagging;
            PhaseEnteredAtTime = _authority != null ? _authority.AuthoritativeTime : 0.0;
        }

        public bool CanTransitionTo(MissionLoopPhase targetPhase)
        {
            if (targetPhase == CurrentPhase)
            {
                return false;
            }

            switch (CurrentPhase)
            {
                case MissionLoopPhase.ReconnaissanceAndTagging:
                    return targetPhase == MissionLoopPhase.SilentInfiltration
                        || targetPhase == MissionLoopPhase.ExtractionOrRepositioning;

                case MissionLoopPhase.SilentInfiltration:
                    return targetPhase == MissionLoopPhase.ReconnaissanceAndTagging
                        || targetPhase == MissionLoopPhase.TacticalNeutralizationOrBypass
                        || targetPhase == MissionLoopPhase.ExtractionOrRepositioning;

                case MissionLoopPhase.TacticalNeutralizationOrBypass:
                    return targetPhase == MissionLoopPhase.SilentInfiltration
                        || targetPhase == MissionLoopPhase.ExtractionOrRepositioning;

                case MissionLoopPhase.ExtractionOrRepositioning:
                    return targetPhase == MissionLoopPhase.ReconnaissanceAndTagging
                        || targetPhase == MissionLoopPhase.SilentInfiltration;

                default:
                    return false;
            }
        }

        public bool TryTransitionTo(MissionLoopPhase targetPhase)
        {
            if (_authority != null && !_authority.HasStateAuthority)
            {
                return false;
            }

            if (!CanTransitionTo(targetPhase))
            {
                return false;
            }

            MissionLoopPhase previous = CurrentPhase;
            CurrentPhase = targetPhase;
            PhaseEnteredAtTime = _authority != null ? _authority.AuthoritativeTime : 0.0;

            _eventBus?.Publish(new MissionPhaseChangedEvent(previous, CurrentPhase, PhaseEnteredAtTime));
            return true;
        }

        public void ResetToReconnaissance()
        {
            if (_authority != null && !_authority.HasStateAuthority)
            {
                return;
            }

            MissionLoopPhase previous = CurrentPhase;
            CurrentPhase = MissionLoopPhase.ReconnaissanceAndTagging;
            PhaseEnteredAtTime = _authority != null ? _authority.AuthoritativeTime : 0.0;

            if (previous != CurrentPhase)
            {
                _eventBus?.Publish(new MissionPhaseChangedEvent(previous, CurrentPhase, PhaseEnteredAtTime));
            }
        }
    }
}
