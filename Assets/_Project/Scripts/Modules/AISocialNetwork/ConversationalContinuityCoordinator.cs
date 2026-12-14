using System;
using System.Collections.Generic;
using Explorator.Config;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Modules.AISocialNetwork
{
    /// <summary>
    /// Event-driven Conversational Continuity coordinator (GDO Sections 4.3 &amp; 6):
    /// - Monitors face-to-face and remote radio conversations between AI pairs with zero string comparisons.
    /// - Detects abrupt mid-sentence cutoff when one participant is neutralized, waits only for the
    ///   configured 2-player synchronous elimination window, then triggers survivor hail, heightened alert,
    ///   and investigation of the partner's last known position.
    /// - If both conversing guards are neutralized within <c>CoopTakedownSyncWindowSeconds</c> (2P Co-op
    ///   Synchronous Radio Elimination), the conversation terminates silently with ZERO alert escalation.
    /// </summary>
    public sealed class ConversationalContinuityCoordinator : IConversationCoordinator
    {
        private struct ActiveConversation
        {
            public ConversationId ConversationId;
            public SimEntityId SpeakerAId;
            public SimEntityId SpeakerBId;
            public SimEntityId ActiveSpeakerId;
            public ConversationMedium Medium;
            public ConversationState State;
            public float ElapsedLineSeconds;

            // Pending cutoff grace tracking for 2P synchronous elimination vs. interrupted dialogue escalation
            public bool HasPendingCutoff;
            public SimEntityId CutOffAgentId;
            public SimEntityId SurvivingAgentId;
            public Vector3 CutOffLastKnownPosition;
            public double CutoffDetectedAtTime;
        }

        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly Func<SimEntityId, IAIAgent> _agentLookup;
        private readonly IAIBlackboardNetwork _blackboardNetwork;

        private readonly List<ActiveConversation> _conversations = new List<ActiveConversation>(16);
        private readonly Dictionary<SimEntityId, int> _conversationIndexByAgent = new Dictionary<SimEntityId, int>(32);
        private uint _nextConversationId = 1;
        private ConversationReplicationState _lastReplicatedState;

        public SimEntityId AuthorityEntityId => SimEntityId.Invalid;

        public ConversationalContinuityCoordinator(
            IGameBalanceConfigProvider configProvider,
            IEventBus eventBus,
            INetworkAuthority authority,
            Func<SimEntityId, IAIAgent> agentLookup,
            IAIBlackboardNetwork blackboardNetwork)
        {
            _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
            _eventBus = eventBus;
            _authority = authority;
            _agentLookup = agentLookup ?? throw new ArgumentNullException(nameof(agentLookup));
            _blackboardNetwork = blackboardNetwork;
        }

        public bool TryStartConversation(SimEntityId speakerAId, SimEntityId speakerBId, out ConversationId conversationId)
        {
            return TryStartConversation(speakerAId, speakerBId, ConversationMedium.FaceToFace, out conversationId);
        }

        public bool TryStartConversation(
            SimEntityId speakerAId,
            SimEntityId speakerBId,
            ConversationMedium medium,
            out ConversationId conversationId)
        {
            conversationId = ConversationId.Invalid;
            if (!speakerAId.IsValid || !speakerBId.IsValid || speakerAId == speakerBId)
            {
                return false;
            }

            if (_conversationIndexByAgent.ContainsKey(speakerAId) || _conversationIndexByAgent.ContainsKey(speakerBId))
            {
                return false;
            }

            IAIAgent agentA = _agentLookup(speakerAId);
            IAIAgent agentB = _agentLookup(speakerBId);
            if (agentA == null || agentB == null
                || agentA.VitalState != AgentVitalState.Active
                || agentB.VitalState != AgentVitalState.Active)
            {
                return false;
            }

            if (medium == ConversationMedium.FaceToFace)
            {
                float maxDist = _configProvider.Current.AISocialNetwork.ConversationMaxPartnerDistanceMeters;
                if ((agentA.WorldPosition - agentB.WorldPosition).sqrMagnitude > maxDist * maxDist)
                {
                    return false;
                }
            }

            conversationId = new ConversationId(_nextConversationId++);
            var session = new ActiveConversation
            {
                ConversationId = conversationId,
                SpeakerAId = speakerAId,
                SpeakerBId = speakerBId,
                ActiveSpeakerId = speakerAId,
                Medium = medium,
                State = ConversationState.Active,
                ElapsedLineSeconds = 0f,
                HasPendingCutoff = false
            };

            int idx = _conversations.Count;
            _conversations.Add(session);
            _conversationIndexByAgent[speakerAId] = idx;
            _conversationIndexByAgent[speakerBId] = idx;

            double simTime = _authority != null ? _authority.AuthoritativeTime : 0.0;
            agentA.LocalBlackboard?.SetEntityId(AIBlackboardKeys.ConversationPartnerId, speakerBId, simTime);
            agentB.LocalBlackboard?.SetEntityId(AIBlackboardKeys.ConversationPartnerId, speakerAId, simTime);

            PublishAndReplicate(in session, ConversationState.None, SimEntityId.Invalid, simTime);
            return true;
        }

        public void NotifyAgentSilentOrNeutralized(SimEntityId agentId, double simulationTime)
        {
            if (!agentId.IsValid || !_conversationIndexByAgent.TryGetValue(agentId, out int idx))
            {
                return;
            }

            ActiveConversation conv = _conversations[idx];
            if (conv.State != ConversationState.Active)
            {
                return;
            }

            // Check if the OTHER participant was already cut off within the 2P synchronous elimination window!
            if (conv.HasPendingCutoff && conv.SurvivingAgentId == agentId)
            {
                float syncWindow = _configProvider.Current.AISocialNetwork.CoopTakedownSyncWindowSeconds;
                if ((simulationTime - conv.CutoffDetectedAtTime) <= syncWindow)
                {
                    // GDO Section 6: Synchronous 2-Player Radio/Dialogue Elimination — clean silent termination, ZERO alert!
                    ConversationState prev = conv.State;
                    conv.State = ConversationState.CompletedNormally;
                    conv.HasPendingCutoff = false;
                    RemoveConversationAt(idx);
                    PublishAndReplicate(in conv, prev, SimEntityId.Invalid, simulationTime);
                    return;
                }
            }

            // First participant went silent mid-conversation: start tight sync window before survivor detects cutoff
            SimEntityId partnerId = conv.SpeakerAId == agentId ? conv.SpeakerBId : conv.SpeakerAId;
            IAIAgent cutOffAgent = _agentLookup(agentId);

            conv.HasPendingCutoff = true;
            conv.CutOffAgentId = agentId;
            conv.SurvivingAgentId = partnerId;
            conv.CutOffLastKnownPosition = cutOffAgent != null ? cutOffAgent.WorldPosition : Vector3.zero;
            conv.CutoffDetectedAtTime = simulationTime;
            _conversations[idx] = conv;
        }

        public void TickConversations(float deltaTime, double simulationTime)
        {
            if (_conversations.Count == 0)
            {
                return;
            }

            AISocialNetworkConfig cfg = _configProvider.Current.AISocialNetwork;
            float syncWindow = Mathf.Max(0.05f, cfg.CoopTakedownSyncWindowSeconds);
            float turnSwapDuration = Mathf.Max(1.0f, cfg.ConversationSilenceToleranceSeconds);

            for (int i = _conversations.Count - 1; i >= 0; i--)
            {
                ActiveConversation conv = _conversations[i];
                if (conv.State != ConversationState.Active)
                {
                    continue;
                }

                if (conv.HasPendingCutoff)
                {
                    IAIAgent survivor = _agentLookup(conv.SurvivingAgentId);
                    if (survivor == null || survivor.VitalState != AgentVitalState.Active)
                    {
                        // Both participants neutralized within synchronous window -> clean termination
                        ConversationState prevClean = conv.State;
                        conv.State = ConversationState.CompletedNormally;
                        RemoveConversationAt(i);
                        PublishAndReplicate(in conv, prevClean, SimEntityId.Invalid, simulationTime);
                        continue;
                    }

                    // Grace window elapsed and survivor is still active -> Interrupted Dialogue Escalation (GDO 4.3)!
                    if ((simulationTime - conv.CutoffDetectedAtTime) > syncWindow)
                    {
                        ConversationState prev = conv.State;
                        conv.State = ConversationState.InterruptedAbruptly;
                        RemoveConversationAt(i);

                        // Escalation Protocol: Survivor attempts voice/radio hail, jumps to Alerted, investigates partner's last position
                        survivor.EscalateAlert(AIAlertTier.Alerted, conv.CutOffLastKnownPosition, simulationTime);

                        if (conv.Medium == ConversationMedium.Radio)
                        {
                            // Radio dialogue interruption escalates across the sector network
                            _blackboardNetwork?.ShareKnowledge(new SharedKnowledgePacket(
                                survivor.AgentId,
                                AIAlertTier.Alerted,
                                conv.CutOffLastKnownPosition,
                                conv.CutOffAgentId,
                                broadcastViaRadio: true,
                                simulationTime));
                        }

                        PublishAndReplicate(in conv, prev, conv.CutOffAgentId, simulationTime);
                    }
                    continue;
                }

                // Normal active dialogue turn cycling (pure numeric timer, zero strings)
                conv.ElapsedLineSeconds += deltaTime;
                if (conv.ElapsedLineSeconds >= turnSwapDuration)
                {
                    conv.ElapsedLineSeconds = 0f;
                    conv.ActiveSpeakerId = conv.ActiveSpeakerId == conv.SpeakerAId ? conv.SpeakerBId : conv.SpeakerAId;
                }
                _conversations[i] = conv;
            }
        }

        public bool TryGetActiveConversation(SimEntityId participantId, out ConversationSessionDescriptor descriptor)
        {
            if (_conversationIndexByAgent.TryGetValue(participantId, out int idx))
            {
                ActiveConversation conv = _conversations[idx];
                descriptor = new ConversationSessionDescriptor(
                    conv.ConversationId,
                    conv.SpeakerAId,
                    conv.SpeakerBId,
                    conv.State,
                    conv.Medium);
                return true;
            }

            descriptor = default;
            return false;
        }

        public void ResetAllConversations()
        {
            _conversations.Clear();
            _conversationIndexByAgent.Clear();
        }

        public ConversationReplicationState CaptureAuthoritativeState(uint tick)
        {
            _lastReplicatedState.SequenceTick = tick;
            return _lastReplicatedState;
        }

        public void ApplyAuthoritativeState(in ConversationReplicationState state)
        {
            _lastReplicatedState = state;
        }

        private void RemoveConversationAt(int idx)
        {
            ActiveConversation removed = _conversations[idx];
            _conversationIndexByAgent.Remove(removed.SpeakerAId);
            _conversationIndexByAgent.Remove(removed.SpeakerBId);

            int last = _conversations.Count - 1;
            if (idx != last)
            {
                ActiveConversation moved = _conversations[last];
                _conversations[idx] = moved;
                _conversationIndexByAgent[moved.SpeakerAId] = idx;
                _conversationIndexByAgent[moved.SpeakerBId] = idx;
            }
            _conversations.RemoveAt(last);
        }

        private void PublishAndReplicate(
            in ActiveConversation conv,
            ConversationState previousState,
            SimEntityId missingAgentId,
            double simulationTime)
        {
            _eventBus?.Publish(new ConversationStateChangedEvent(
                conv.ConversationId,
                conv.SpeakerAId,
                conv.SpeakerBId,
                missingAgentId,
                previousState,
                conv.State,
                simulationTime));

            _lastReplicatedState = new ConversationReplicationState
            {
                ConversationId = conv.ConversationId,
                SequenceTick = _authority != null ? _authority.CurrentSimulationTick : 0u,
                SpeakerAId = conv.SpeakerAId,
                SpeakerBId = conv.SpeakerBId,
                ActiveSpeakerId = conv.ActiveSpeakerId,
                State = conv.State,
                ElapsedLineSeconds = conv.ElapsedLineSeconds
            };

            if (_authority != null && _authority.HasStateAuthority)
            {
                _authority.Replicator?.ReplicateConversation(in _lastReplicatedState);
            }
        }
    }
}
