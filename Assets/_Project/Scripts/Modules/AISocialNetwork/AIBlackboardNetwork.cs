using System;
using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Events;
using Explorator.Core.Identifiers;
using Explorator.Core.Optimization.Blackboard;

namespace Explorator.Modules.AISocialNetwork
{
    /// <summary>
    /// Pre-hashed Blackboard keys shared across AI Social Network agents and Global HQ Blackboard
    /// (zero runtime string hashing or string comparisons).
    /// </summary>
    public static class AIBlackboardKeys
    {
        public static readonly BlackboardKey LastInterestPosition = new BlackboardKey("AI.LastInterestPosition");
        public static readonly BlackboardKey LastHeardPosition = new BlackboardKey("AI.LastHeardPosition");
        public static readonly BlackboardKey LastVisualContactEntity = new BlackboardKey("AI.LastVisualContactEntity");
        public static readonly BlackboardKey SuspicionLevel = new BlackboardKey("AI.SuspicionLevel");
        public static readonly BlackboardKey ConversationPartnerId = new BlackboardKey("AI.ConversationPartnerId");
        public static readonly BlackboardKey HQAlertTier = new BlackboardKey("HQ.AlertState");
        public static readonly BlackboardKey HQQuickReactionForceDispatched = new BlackboardKey("HQ.QrfDispatched");
        public static readonly BlackboardKey HQAlertOriginPosition = new BlackboardKey("HQ.AlertOriginPosition");
        public static readonly BlackboardKey HQMissedCheckInCount = new BlackboardKey("HQ.MissedCheckInCount");
    }

    /// <summary>
    /// Event-driven knowledge sharing network connecting local AI Blackboards and HQ global posture.
    /// </summary>
    public sealed class AIBlackboardNetwork : IAIBlackboardNetwork
    {
        private readonly Func<IReadOnlyCollection<IAIAgent>> _agentsProvider;

        public IBlackboard GlobalHQBlackboard { get; }

        public AIBlackboardNetwork(IEventBus eventBus, Func<IReadOnlyCollection<IAIAgent>> agentsProvider)
        {
            _agentsProvider = agentsProvider ?? throw new ArgumentNullException(nameof(agentsProvider));
            GlobalHQBlackboard = new EventDrivenBlackboard(SimEntityId.Invalid, eventBus);
        }

        public void ShareKnowledge(in SharedKnowledgePacket packet)
        {
            GlobalHQBlackboard.SetVector3(AIBlackboardKeys.HQAlertOriginPosition, packet.InterestPosition, packet.SimulationTime);

            IReadOnlyCollection<IAIAgent> agents = _agentsProvider();
            if (agents == null)
            {
                return;
            }

            foreach (IAIAgent agent in agents)
            {
                if (agent == null || agent.AgentId == packet.SenderAgentId || agent.VitalState != AgentVitalState.Active)
                {
                    continue;
                }

                // Radio broadcasts reach all connected agents; vocal/local alerts reach nearby active allies
                if (packet.BroadcastViaRadio)
                {
                    agent.ReceiveSharedKnowledge(in packet);
                }
                else
                {
                    float distSqr = (agent.WorldPosition - packet.InterestPosition).sqrMagnitude;
                    if (distSqr <= 225f) // 15m vocal/visual callout vicinity
                    {
                        agent.ReceiveSharedKnowledge(in packet);
                    }
                }
            }
        }
    }
}
