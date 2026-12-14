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
    /// Event-driven Scheduled HQ Check-In scheduler (GDO Section 4.4):
    /// Designated special units and key-post sentries operate on fixed periodic check-in intervals.
    /// Neutralizing a scheduled-check-in guard clears the immediate path but leaves an active ticking clock;
    /// when the scheduled check-in timestamp arrives and the post fails to answer HQ's hail,
    /// HQ automatically triggers a sector alarm and Quick Reaction Force escalation.
    /// </summary>
    public sealed class HQCheckInScheduler : IHQCheckInScheduler
    {
        private struct ScheduledPost
        {
            public SimEntityId AgentId;
            public RadioLinkState LinkState;
            public double NextCheckInDueTime;
            public double GraceDeadlineTime;
            public int ConsecutiveMissedCount;
            public Vector3 LastKnownPosition;
            public bool IsAgentNeutralized;
            public bool HasTriggeredContactLost;
        }

        private readonly IGameBalanceConfigProvider _configProvider;
        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly Func<SimEntityId, IAIAgent> _agentLookup;
        private readonly IAIBlackboardNetwork _blackboardNetwork;

        private readonly List<ScheduledPost> _posts = new List<ScheduledPost>(32);
        private readonly Dictionary<SimEntityId, int> _indexByAgent = new Dictionary<SimEntityId, int>(32);

        public HQAlertState CurrentHQAlertState { get; private set; } = HQAlertState.Normal;
        public int TotalMissedCheckIns { get; private set; }
        public bool IsQuickReactionForceDispatched { get; private set; }

        public HQCheckInScheduler(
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

        public bool RegisterRadioLinkedAgent(SimEntityId agentId, double initialNextCheckInTime)
        {
            if (!agentId.IsValid || _indexByAgent.ContainsKey(agentId))
            {
                return false;
            }

            IAIAgent agent = _agentLookup(agentId);
            Vector3 pos = agent != null ? agent.WorldPosition : Vector3.zero;
            agent?.SetRadioLinkState(RadioLinkState.Connected);

            int idx = _posts.Count;
            _posts.Add(new ScheduledPost
            {
                AgentId = agentId,
                LinkState = RadioLinkState.Connected,
                NextCheckInDueTime = initialNextCheckInTime,
                GraceDeadlineTime = 0.0,
                ConsecutiveMissedCount = 0,
                LastKnownPosition = pos,
                IsAgentNeutralized = false,
                HasTriggeredContactLost = false
            });
            _indexByAgent[agentId] = idx;
            return true;
        }

        public bool UnregisterAgent(SimEntityId agentId)
        {
            if (!_indexByAgent.TryGetValue(agentId, out int idx))
            {
                return false;
            }

            int last = _posts.Count - 1;
            if (idx != last)
            {
                ScheduledPost moved = _posts[last];
                _posts[idx] = moved;
                _indexByAgent[moved.AgentId] = idx;
            }
            _posts.RemoveAt(last);
            _indexByAgent.Remove(agentId);
            return true;
        }

        public void NotifyAgentNeutralized(SimEntityId agentId, double simulationTime)
        {
            if (!_indexByAgent.TryGetValue(agentId, out int idx))
            {
                return;
            }

            // Ticking-Clock Mechanic: keep the scheduled post active so HQ detects missed check-in when due!
            ScheduledPost post = _posts[idx];
            IAIAgent agent = _agentLookup(agentId);
            if (agent != null)
            {
                post.LastKnownPosition = agent.WorldPosition;
            }
            post.IsAgentNeutralized = true;
            _posts[idx] = post;
        }

        public bool ConfirmAgentCheckIn(SimEntityId agentId, double simulationTime)
        {
            if (!_indexByAgent.TryGetValue(agentId, out int idx))
            {
                return false;
            }

            IAIAgent agent = _agentLookup(agentId);
            if (agent == null || agent.VitalState != AgentVitalState.Active)
            {
                return false;
            }

            ScheduledPost post = _posts[idx];
            RadioLinkState previous = post.LinkState;

            post.LinkState = RadioLinkState.Connected;
            post.IsAgentNeutralized = false;
            post.HasTriggeredContactLost = false;
            post.ConsecutiveMissedCount = 0;
            post.LastKnownPosition = agent.WorldPosition;
            post.NextCheckInDueTime = simulationTime + _configProvider.Current.AISocialNetwork.CheckInIntervalSeconds;
            _posts[idx] = post;

            agent.SetRadioLinkState(RadioLinkState.Connected);

            if (previous != RadioLinkState.Connected)
            {
                _eventBus?.Publish(new HQCheckInStatusChangedEvent(
                    agentId,
                    previous,
                    RadioLinkState.Connected,
                    post.LastKnownPosition,
                    simulationTime));
            }

            return true;
        }

        public void TickCheckInTimers(double simulationTime)
        {
            if (_posts.Count == 0)
            {
                return;
            }

            if (_authority != null && !_authority.HasStateAuthority)
            {
                return;
            }

            AISocialNetworkConfig cfg = _configProvider.Current.AISocialNetwork;
            float interval = Mathf.Max(1f, cfg.CheckInIntervalSeconds);
            float graceWindow = Mathf.Max(0f, cfg.CheckInGraceWindowSeconds);

            for (int i = 0; i < _posts.Count; i++)
            {
                ScheduledPost post = _posts[i];
                if (post.HasTriggeredContactLost)
                {
                    continue;
                }

                IAIAgent agent = _agentLookup(post.AgentId);
                bool agentActive = agent != null && agent.VitalState == AgentVitalState.Active && !post.IsAgentNeutralized;

                if (agentActive)
                {
                    post.LastKnownPosition = agent.WorldPosition;
                }

                if (post.LinkState == RadioLinkState.Connected && simulationTime >= post.NextCheckInDueTime)
                {
                    if (agentActive)
                    {
                        // Active guard answers HQ's scheduled check-in cleanly
                        post.NextCheckInDueTime = simulationTime + interval;
                        _posts[i] = post;
                    }
                    else
                    {
                        // Neutralized post fails to answer initial HQ hail -> enters CheckInOverdue grace countdown
                        RadioLinkState prev = post.LinkState;
                        post.LinkState = RadioLinkState.CheckInOverdue;
                        post.GraceDeadlineTime = simulationTime + graceWindow;
                        _posts[i] = post;

                        agent?.SetRadioLinkState(RadioLinkState.CheckInOverdue);
                        _eventBus?.Publish(new HQCheckInStatusChangedEvent(
                            post.AgentId,
                            prev,
                            RadioLinkState.CheckInOverdue,
                            post.LastKnownPosition,
                            simulationTime));
                    }
                }
                else if (post.LinkState == RadioLinkState.CheckInOverdue && simulationTime >= post.GraceDeadlineTime)
                {
                    if (agentActive)
                    {
                        // Agent woke up before grace expired and reported in
                        ConfirmAgentCheckIn(post.AgentId, simulationTime);
                        continue;
                    }

                    // Missed check-in confirmed! Trigger ContactLost & HQ sector alarm / QRF escalation
                    RadioLinkState prev = post.LinkState;
                    post.LinkState = RadioLinkState.ContactLost;
                    post.ConsecutiveMissedCount++;
                    post.HasTriggeredContactLost = true;
                    _posts[i] = post;

                    TotalMissedCheckIns++;
                    agent?.SetRadioLinkState(RadioLinkState.ContactLost);

                    _eventBus?.Publish(new HQCheckInStatusChangedEvent(
                        post.AgentId,
                        prev,
                        RadioLinkState.ContactLost,
                        post.LastKnownPosition,
                        simulationTime));

                    EscalateHQAlert(post.AgentId, post.LastKnownPosition, simulationTime, cfg);
                }
            }
        }

        public bool TryGetStatus(SimEntityId agentId, out RadioCheckInStatus status)
        {
            if (_indexByAgent.TryGetValue(agentId, out int idx))
            {
                ScheduledPost post = _posts[idx];
                status = new RadioCheckInStatus(
                    post.AgentId,
                    post.LinkState,
                    post.NextCheckInDueTime,
                    post.ConsecutiveMissedCount);
                return true;
            }

            status = default;
            return false;
        }

        public int CopyAllStatuses(List<RadioCheckInStatus> destination, bool clearDestination = true)
        {
            if (destination == null)
            {
                return 0;
            }

            if (clearDestination)
            {
                destination.Clear();
            }

            for (int i = 0; i < _posts.Count; i++)
            {
                ScheduledPost post = _posts[i];
                destination.Add(new RadioCheckInStatus(
                    post.AgentId,
                    post.LinkState,
                    post.NextCheckInDueTime,
                    post.ConsecutiveMissedCount));
            }

            return _posts.Count;
        }

        public void ResetAgentCheckIn(SimEntityId agentId, double nextCheckInDueTime)
        {
            if (!_indexByAgent.TryGetValue(agentId, out int idx))
            {
                return;
            }

            ScheduledPost post = _posts[idx];
            IAIAgent agent = _agentLookup(agentId);
            post.LinkState = RadioLinkState.Connected;
            post.NextCheckInDueTime = nextCheckInDueTime;
            post.GraceDeadlineTime = 0.0;
            post.ConsecutiveMissedCount = 0;
            post.IsAgentNeutralized = false;
            post.HasTriggeredContactLost = false;
            if (agent != null)
            {
                post.LastKnownPosition = agent.WorldPosition;
                agent.SetRadioLinkState(RadioLinkState.Connected);
            }
            _posts[idx] = post;
        }

        public void ResetGlobalHQAlertState(double simulationTime)
        {
            HQAlertState prev = CurrentHQAlertState;
            CurrentHQAlertState = HQAlertState.Normal;
            TotalMissedCheckIns = 0;
            IsQuickReactionForceDispatched = false;

            _blackboardNetwork?.GlobalHQBlackboard.SetInt(AIBlackboardKeys.HQAlertTier, (int)HQAlertState.Normal, simulationTime);
            _blackboardNetwork?.GlobalHQBlackboard.SetInt(AIBlackboardKeys.HQMissedCheckInCount, 0, simulationTime);
            _blackboardNetwork?.GlobalHQBlackboard.SetBool(AIBlackboardKeys.HQQuickReactionForceDispatched, false, simulationTime);

            if (prev != HQAlertState.Normal)
            {
                _eventBus?.Publish(new HQAlertStateChangedEvent(prev, HQAlertState.Normal, SimEntityId.Invalid, simulationTime));
            }
        }

        private void EscalateHQAlert(
            SimEntityId lostAgentId,
            Vector3 lastKnownPosition,
            double simulationTime,
            AISocialNetworkConfig cfg)
        {
            HQAlertState previous = CurrentHQAlertState;
            HQAlertState next;

            if (TotalMissedCheckIns >= cfg.MissedCheckInsForFullLockdown)
            {
                next = HQAlertState.FullLockdown;
                IsQuickReactionForceDispatched = true;
            }
            else if (TotalMissedCheckIns >= cfg.MissedCheckInsForLocalizedSearch)
            {
                next = HQAlertState.LocalizedSearch;
                IsQuickReactionForceDispatched = true;
            }
            else
            {
                next = HQAlertState.CheckInMissed;
            }

            CurrentHQAlertState = next;

            _blackboardNetwork?.GlobalHQBlackboard.SetInt(AIBlackboardKeys.HQAlertTier, (int)next, simulationTime);
            _blackboardNetwork?.GlobalHQBlackboard.SetInt(AIBlackboardKeys.HQMissedCheckInCount, TotalMissedCheckIns, simulationTime);
            _blackboardNetwork?.GlobalHQBlackboard.SetBool(AIBlackboardKeys.HQQuickReactionForceDispatched, IsQuickReactionForceDispatched, simulationTime);

            // Broadcast sector alarm across radio-linked AI units
            _blackboardNetwork?.ShareKnowledge(new SharedKnowledgePacket(
                SimEntityId.Invalid,
                AIAlertTier.Alerted,
                lastKnownPosition,
                lostAgentId,
                broadcastViaRadio: true,
                simulationTime));

            if (next != previous)
            {
                _eventBus?.Publish(new HQAlertStateChangedEvent(previous, next, lostAgentId, simulationTime));
            }
        }
    }
}
