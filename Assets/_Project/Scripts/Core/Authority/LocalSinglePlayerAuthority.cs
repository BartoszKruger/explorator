using System;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Authority
{
    /// <summary>
    /// Zero-overhead local pass-through replicator for Single-Player and offline testing.
    /// Can be swapped cleanly with a networked transport adapter (e.g., Unity NGO) for 2-Player Co-op.
    /// </summary>
    public sealed class LocalLoopbackReplicator : IStateReplicator
    {
        public event Action<TraversalReplicationState> OnTraversalReplicated;
        public event Action<AcousticEventReplicationData> OnAcousticEventReplicated;
        public event Action<LocationalInjuryReplicationState> OnLocationalInjuryReplicated;
        public event Action<FirstAidReplicationState> OnFirstAidReplicated;
        public event Action<ManualTagReplicationState> OnManualTagReplicated;
        public event Action<DirectSightBitmaskReplicationState> OnDirectSightBitmaskReplicated;
        public event Action<AIAlertReplicationState> OnAIAlertReplicated;
        public event Action<ConversationReplicationState> OnConversationReplicated;
        public event Action<CoopTakedownReplicationState> OnCoopTakedownReplicated;

        public void ReplicateTraversal(in TraversalReplicationState state) => OnTraversalReplicated?.Invoke(state);
        public void ReplicateAcousticEvent(in AcousticEventReplicationData acousticEvent) => OnAcousticEventReplicated?.Invoke(acousticEvent);
        public void ReplicateLocationalInjury(in LocationalInjuryReplicationState state) => OnLocationalInjuryReplicated?.Invoke(state);
        public void ReplicateFirstAid(in FirstAidReplicationState state) => OnFirstAidReplicated?.Invoke(state);
        public void ReplicateManualTag(in ManualTagReplicationState state) => OnManualTagReplicated?.Invoke(state);
        public void ReplicateDirectSightBitmask(in DirectSightBitmaskReplicationState state) => OnDirectSightBitmaskReplicated?.Invoke(state);
        public void ReplicateAIAlert(in AIAlertReplicationState state) => OnAIAlertReplicated?.Invoke(state);
        public void ReplicateConversation(in ConversationReplicationState state) => OnConversationReplicated?.Invoke(state);
        public void ReplicateCoopTakedown(in CoopTakedownReplicationState state) => OnCoopTakedownReplicated?.Invoke(state);
    }

    /// <summary>
    /// Default unified authority controller supporting Local Single-Player and Host-Authoritative Co-op simulation
    /// for up to <see cref="SessionConstraints.MaxSupportedPlayers"/> (2) players.
    /// </summary>
    public sealed class UnifiedNetworkAuthority : INetworkAuthority
    {
        private readonly PlayerRegistration[] _players = new PlayerRegistration[SessionConstraints.MaxSupportedPlayers];
        private readonly bool[] _occupiedSlots = new bool[SessionConstraints.MaxSupportedPlayers];
        private ulong _nextEntitySequence = 1;

        public GameSessionMode SessionMode { get; }
        public AuthorityRole Role { get; }
        public bool HasStateAuthority => Role != AuthorityRole.RemoteClient;
        public uint CurrentSimulationTick { get; private set; }
        public double AuthoritativeTime { get; private set; }
        public int ActivePlayerCount { get; private set; }
        public IStateReplicator Replicator { get; }

        public UnifiedNetworkAuthority(
            GameSessionMode sessionMode = GameSessionMode.SinglePlayer,
            AuthorityRole role = AuthorityRole.LocalSinglePlayer,
            IStateReplicator replicator = null)
        {
            SessionMode = sessionMode;
            Role = role;
            Replicator = replicator ?? new LocalLoopbackReplicator();
        }

        public bool TryRegisterPlayer(PlayerSlotId slotId, SimEntityId entityId, bool isLocal)
        {
            if (!entityId.IsValid)
            {
                return false;
            }

            int index = (int)slotId;
            int maxAllowed = SessionMode == GameSessionMode.SinglePlayer ? 1 : SessionConstraints.MaxSupportedPlayers;
            if (index < 0 || index >= maxAllowed || _occupiedSlots[index])
            {
                return false;
            }

            _players[index] = new PlayerRegistration(slotId, entityId, isLocal, true);
            _occupiedSlots[index] = true;
            ActivePlayerCount++;
            return true;
        }

        public bool UnregisterPlayer(PlayerSlotId slotId)
        {
            int index = (int)slotId;
            if (index < 0 || index >= SessionConstraints.MaxSupportedPlayers || !_occupiedSlots[index])
            {
                return false;
            }

            _players[index] = default;
            _occupiedSlots[index] = false;
            ActivePlayerCount--;
            return true;
        }

        public bool TryGetPlayer(PlayerSlotId slotId, out PlayerRegistration registration)
        {
            int index = (int)slotId;
            if (index >= 0 && index < SessionConstraints.MaxSupportedPlayers && _occupiedSlots[index])
            {
                registration = _players[index];
                return true;
            }

            registration = default;
            return false;
        }

        public int CopyActivePlayerPositions(Vector3[] destinationBuffer, Func<SimEntityId, Vector3> positionLookup)
        {
            if (destinationBuffer == null || positionLookup == null)
            {
                return 0;
            }

            int written = 0;
            for (int i = 0; i < SessionConstraints.MaxSupportedPlayers && written < destinationBuffer.Length; i++)
            {
                if (_occupiedSlots[i] && _players[i].IsConnected)
                {
                    destinationBuffer[written++] = positionLookup(_players[i].EntityId);
                }
            }

            return written;
        }

        public bool HasEntityAuthority(SimEntityId entityId)
        {
            if (!entityId.IsValid)
            {
                return false;
            }

            if (HasStateAuthority)
            {
                return true;
            }

            for (int i = 0; i < SessionConstraints.MaxSupportedPlayers; i++)
            {
                if (_occupiedSlots[i] && _players[i].IsLocal && _players[i].EntityId == entityId)
                {
                    return true;
                }
            }

            return false;
        }

        public SimEntityId AllocateAuthoritativeEntityId()
        {
            if (!HasStateAuthority)
            {
                return SimEntityId.Invalid;
            }

            return new SimEntityId(_nextEntitySequence++);
        }

        public void AdvanceSimulationTick(double deltaTime)
        {
            if (deltaTime < 0.0)
            {
                return;
            }

            CurrentSimulationTick++;
            AuthoritativeTime += deltaTime;
        }
    }
}
