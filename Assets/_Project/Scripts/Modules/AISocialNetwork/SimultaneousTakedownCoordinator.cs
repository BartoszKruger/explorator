using System;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;

namespace Explorator.Modules.AISocialNetwork
{
    /// <summary>
    /// Authoritative 2-Player Co-op Simultaneous Takedown &amp; Synchronous Radio Elimination coordinator (GDO Section 6).
    /// Synchronizes two players neutralizing paired targets within <c>CoopTakedownSyncWindowSeconds</c>
    /// so conversing guards can be eliminated cleanly without triggering an interrupted-dialogue alarm.
    /// </summary>
    public sealed class SimultaneousTakedownCoordinator : ISimultaneousTakedownCoordinator
    {
        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly Func<SimEntityId, IAIAgent> _agentLookup;

        private SimultaneousTakedownRequest _activeRequest;
        private double _preparedAtTime;
        private CoopTakedownReplicationState _lastReplicatedState;

        public SimEntityId AuthorityEntityId => SimEntityId.Invalid;
        public TakedownSyncState CurrentSyncState { get; private set; } = TakedownSyncState.None;

        public SimultaneousTakedownCoordinator(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            Func<SimEntityId, IAIAgent> agentLookup)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _agentLookup = agentLookup ?? throw new ArgumentNullException(nameof(agentLookup));
        }

        public bool TryPrepareTakedown(in SimultaneousTakedownRequest request, double simulationTime)
        {
            if (_authority != null && (!_authority.HasStateAuthority || _authority.SessionMode != GameSessionMode.TwoPlayerCoop))
            {
                return false;
            }

            if (!request.Player1TargetId.IsValid
                || !request.Player2TargetId.IsValid
                || request.Player1TargetId == request.Player2TargetId
                || request.Method == NeutralizationMethod.None)
            {
                return false;
            }

            IAIAgent targetA = _agentLookup(request.Player1TargetId);
            IAIAgent targetB = _agentLookup(request.Player2TargetId);
            if (targetA == null || targetB == null
                || targetA.VitalState != AgentVitalState.Active
                || targetB.VitalState != AgentVitalState.Active)
            {
                return false;
            }

            _activeRequest = request;
            _preparedAtTime = simulationTime;
            CurrentSyncState = TakedownSyncState.Ready;
            PublishAndReplicate(simulationTime);
            return true;
        }

        public bool TryConfirmPartnerReady(PlayerSlotId partnerSlot, double simulationTime)
        {
            if (CurrentSyncState != TakedownSyncState.Ready || partnerSlot == _activeRequest.InitiatorSlot)
            {
                return false;
            }

            float syncWindow = _configProvider.Current.AISocialNetwork.CoopTakedownSyncWindowSeconds;
            if ((simulationTime - _preparedAtTime) > syncWindow)
            {
                AbortTakedown(partnerSlot);
                return false;
            }

            CurrentSyncState = TakedownSyncState.Committed;
            PublishAndReplicate(simulationTime);

            // Execute synchronized neutralization on both targets at identical simulationTime
            IAIAgent targetA = _agentLookup(_activeRequest.Player1TargetId);
            IAIAgent targetB = _agentLookup(_activeRequest.Player2TargetId);

            SimEntityId p1Entity = _authority != null && _authority.TryGetPlayer(PlayerSlotId.Player1, out PlayerRegistration reg1)
                ? reg1.EntityId
                : SimEntityId.Invalid;
            SimEntityId p2Entity = _authority != null && _authority.TryGetPlayer(PlayerSlotId.Player2, out PlayerRegistration reg2)
                ? reg2.EntityId
                : SimEntityId.Invalid;

            targetA?.ApplyNeutralization(p1Entity, _activeRequest.Method, simulationTime, toolAcousticMultiplier: 0f);
            targetB?.ApplyNeutralization(p2Entity, _activeRequest.Method, simulationTime, toolAcousticMultiplier: 0f);

            CurrentSyncState = TakedownSyncState.Completed;
            PublishAndReplicate(simulationTime);
            return true;
        }

        public void AbortTakedown(PlayerSlotId requesterSlot)
        {
            if (CurrentSyncState == TakedownSyncState.None || CurrentSyncState == TakedownSyncState.Completed)
            {
                return;
            }

            double simTime = _authority != null ? _authority.AuthoritativeTime : 0.0;
            CurrentSyncState = TakedownSyncState.Aborted;
            PublishAndReplicate(simTime);
            CurrentSyncState = TakedownSyncState.None;
        }

        public CoopTakedownReplicationState CaptureAuthoritativeState(uint tick)
        {
            _lastReplicatedState.SequenceTick = tick;
            return _lastReplicatedState;
        }

        public void ApplyAuthoritativeState(in CoopTakedownReplicationState state)
        {
            _lastReplicatedState = state;
            CurrentSyncState = state.SyncState;
        }

        private void PublishAndReplicate(double simulationTime)
        {
            _eventBus?.Publish(new CoopTakedownStateChangedEvent(
                _activeRequest.InitiatorSlot,
                _activeRequest.Player1TargetId,
                _activeRequest.Player2TargetId,
                _activeRequest.Method,
                CurrentSyncState,
                simulationTime));

            _lastReplicatedState = new CoopTakedownReplicationState
            {
                SequenceTick = _authority != null ? _authority.CurrentSimulationTick : 0u,
                InitiatorSlot = _activeRequest.InitiatorSlot,
                Player1TargetId = _activeRequest.Player1TargetId,
                Player2TargetId = _activeRequest.Player2TargetId,
                Method = _activeRequest.Method,
                SyncState = CurrentSyncState,
                CommitServerTime = simulationTime
            };

            if (_authority != null && _authority.HasStateAuthority)
            {
                _authority.Replicator?.ReplicateCoopTakedown(in _lastReplicatedState);
            }
        }
    }
}
