using System;
using System.Collections.Generic;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Optimization.Scheduling
{
    /// <summary>
    /// Any AI agent or sensory evaluator participating in time-sliced, distance-LOD updates.
    /// </summary>
    public interface ITimeSlicedUpdatable
    {
        SimEntityId AgentId { get; }
        Vector3 WorldPosition { get; }
        AIAlertTier CurrentAlertTier { get; }
        bool IsActiveForScheduling { get; }
        void OnTimeSlicedTick(float accumulatedDeltaTime, UpdateLodTier assignedTier);
    }

    /// <summary>
    /// Externalized LOD thresholds, tick intervals, and per-frame execution caps fed from <c>GameBalanceConfig</c>.
    /// </summary>
    public readonly struct LodScheduleSettings
    {
        public readonly float HighTierMaxDistance;
        public readonly float MediumTierMaxDistance;
        public readonly float LowTierMaxDistance;
        public readonly float HighTierIntervalSeconds;
        public readonly float MediumTierIntervalSeconds;
        public readonly float LowTierIntervalSeconds;
        public readonly float DormantTierIntervalSeconds;
        public readonly int MaxAgentsUpdatedPerFrame;

        public LodScheduleSettings(
            float highTierMaxDistance,
            float mediumTierMaxDistance,
            float lowTierMaxDistance,
            float highTierIntervalSeconds,
            float mediumTierIntervalSeconds,
            float lowTierIntervalSeconds,
            float dormantTierIntervalSeconds,
            int maxAgentsUpdatedPerFrame)
        {
            HighTierMaxDistance = highTierMaxDistance;
            MediumTierMaxDistance = mediumTierMaxDistance;
            LowTierMaxDistance = lowTierMaxDistance;
            HighTierIntervalSeconds = highTierIntervalSeconds;
            MediumTierIntervalSeconds = mediumTierIntervalSeconds;
            LowTierIntervalSeconds = lowTierIntervalSeconds;
            DormantTierIntervalSeconds = dormantTierIntervalSeconds;
            MaxAgentsUpdatedPerFrame = maxAgentsUpdatedPerFrame;
        }
    }

    public interface ITimeSlicedUpdateScheduler
    {
        int RegisteredCount { get; }
        int HighTierCount { get; }
        int MediumTierCount { get; }
        int LowTierCount { get; }
        int DormantTierCount { get; }
        void ApplySettings(in LodScheduleSettings settings);
        bool Register(ITimeSlicedUpdatable agent);
        bool Unregister(SimEntityId agentId);
        void Tick(float deltaTime, Vector3[] activePlayerPositions, int activePlayerCount);
        void Clear();
    }

    /// <summary>
    /// Time-sliced, distance-LOD and alert-priority scheduler that staggers AI sensory, FOV,
    /// and blackboard evaluation ticks across frames with zero per-frame allocations.
    /// </summary>
    public sealed class DistanceLodScheduler : ITimeSlicedUpdateScheduler
    {
        private struct ScheduledEntry
        {
            public ITimeSlicedUpdatable Agent;
            public float AccumulatedDelta;
            public UpdateLodTier LastAssignedTier;
        }

        private readonly List<ScheduledEntry> _entries;
        private readonly Dictionary<SimEntityId, int> _indexById;
        private LodScheduleSettings _settings;
        private float _highDistSqr;
        private float _mediumDistSqr;
        private float _lowDistSqr;
        private int _roundRobinCursor;

        public int RegisteredCount => _entries.Count;
        public int HighTierCount { get; private set; }
        public int MediumTierCount { get; private set; }
        public int LowTierCount { get; private set; }
        public int DormantTierCount { get; private set; }

        public DistanceLodScheduler(in LodScheduleSettings initialSettings, int initialCapacity = 64)
        {
            _entries = new List<ScheduledEntry>(Math.Max(8, initialCapacity));
            _indexById = new Dictionary<SimEntityId, int>(Math.Max(8, initialCapacity));
            ApplySettings(in initialSettings);
        }

        public void ApplySettings(in LodScheduleSettings settings)
        {
            _settings = settings;
            _highDistSqr = settings.HighTierMaxDistance * settings.HighTierMaxDistance;
            _mediumDistSqr = settings.MediumTierMaxDistance * settings.MediumTierMaxDistance;
            _lowDistSqr = settings.LowTierMaxDistance * settings.LowTierMaxDistance;
        }

        public bool Register(ITimeSlicedUpdatable agent)
        {
            if (agent == null || !agent.AgentId.IsValid || _indexById.ContainsKey(agent.AgentId))
            {
                return false;
            }

            int index = _entries.Count;
            _entries.Add(new ScheduledEntry
            {
                Agent = agent,
                AccumulatedDelta = 0f,
                LastAssignedTier = UpdateLodTier.High
            });
            _indexById[agent.AgentId] = index;
            return true;
        }

        public bool Unregister(SimEntityId agentId)
        {
            if (!_indexById.TryGetValue(agentId, out int index))
            {
                return false;
            }

            int lastIndex = _entries.Count - 1;
            if (index != lastIndex)
            {
                ScheduledEntry moved = _entries[lastIndex];
                _entries[index] = moved;
                _indexById[moved.Agent.AgentId] = index;
            }

            _entries.RemoveAt(lastIndex);
            _indexById.Remove(agentId);

            if (_entries.Count == 0)
            {
                _roundRobinCursor = 0;
            }
            else if (_roundRobinCursor >= _entries.Count)
            {
                _roundRobinCursor = 0;
            }

            return true;
        }

        public void Tick(float deltaTime, Vector3[] activePlayerPositions, int activePlayerCount)
        {
            int count = _entries.Count;
            if (count == 0 || deltaTime <= 0f)
            {
                return;
            }

            // Accumulate elapsed time for every registered agent so skipped frames preserve accurate delta.
            HighTierCount = 0;
            MediumTierCount = 0;
            LowTierCount = 0;
            DormantTierCount = 0;
            for (int i = 0; i < count; i++)
            {
                ScheduledEntry entry = _entries[i];
                entry.AccumulatedDelta += deltaTime;
                _entries[i] = entry;
                IncrementTierCounter(entry.LastAssignedTier);
            }

            int maxBudget = _settings.MaxAgentsUpdatedPerFrame > 0
                ? _settings.MaxAgentsUpdatedPerFrame
                : count;

            int executedCount = 0;
            int inspected = 0;

            while (inspected < count && executedCount < maxBudget)
            {
                if (_roundRobinCursor >= count)
                {
                    _roundRobinCursor = 0;
                }

                int index = _roundRobinCursor;
                _roundRobinCursor++;
                inspected++;

                ScheduledEntry entry = _entries[index];
                ITimeSlicedUpdatable agent = entry.Agent;
                if (agent == null || !agent.IsActiveForScheduling)
                {
                    continue;
                }

                UpdateLodTier tier = EvaluateLodTier(agent, activePlayerPositions, activePlayerCount);
                float requiredInterval = GetIntervalForTier(tier);

                if (entry.AccumulatedDelta >= requiredInterval)
                {
                    float elapsed = entry.AccumulatedDelta;
                    entry.AccumulatedDelta = 0f;
                    entry.LastAssignedTier = tier;
                    _entries[index] = entry;

                    agent.OnTimeSlicedTick(elapsed, tier);
                    executedCount++;

                    // Guard against agent unregistering itself inside callback.
                    count = _entries.Count;
                    if (count == 0)
                    {
                        _roundRobinCursor = 0;
                        break;
                    }
                }
                else
                {
                    entry.LastAssignedTier = tier;
                    _entries[index] = entry;
                }
            }
        }

        public void Clear()
        {
            _entries.Clear();
            _indexById.Clear();
            _roundRobinCursor = 0;
            HighTierCount = 0;
            MediumTierCount = 0;
            LowTierCount = 0;
            DormantTierCount = 0;
        }

        private void IncrementTierCounter(UpdateLodTier tier)
        {
            switch (tier)
            {
                case UpdateLodTier.High: HighTierCount++; break;
                case UpdateLodTier.Medium: MediumTierCount++; break;
                case UpdateLodTier.Low: LowTierCount++; break;
                case UpdateLodTier.Dormant: DormantTierCount++; break;
            }
        }

        private UpdateLodTier EvaluateLodTier(
            ITimeSlicedUpdatable agent,
            Vector3[] activePlayerPositions,
            int activePlayerCount)
        {
            // Alerted or Combat AI always receive High-tier responsiveness regardless of distance.
            AIAlertTier alertTier = agent.CurrentAlertTier;
            if (alertTier == AIAlertTier.Alerted || alertTier == AIAlertTier.Combat)
            {
                return UpdateLodTier.High;
            }

            float minDistSqr = float.MaxValue;
            Vector3 agentPos = agent.WorldPosition;
            if (activePlayerPositions != null && activePlayerCount > 0)
            {
                int safeCount = Math.Min(activePlayerCount, activePlayerPositions.Length);
                for (int i = 0; i < safeCount; i++)
                {
                    float distSqr = (agentPos - activePlayerPositions[i]).sqrMagnitude;
                    if (distSqr < minDistSqr)
                    {
                        minDistSqr = distSqr;
                    }
                }
            }

            UpdateLodTier distanceTier;
            if (minDistSqr <= _highDistSqr)
            {
                distanceTier = UpdateLodTier.High;
            }
            else if (minDistSqr <= _mediumDistSqr)
            {
                distanceTier = UpdateLodTier.Medium;
            }
            else if (minDistSqr <= _lowDistSqr)
            {
                distanceTier = UpdateLodTier.Low;
            }
            else
            {
                distanceTier = UpdateLodTier.Dormant;
            }

            // Suspicious agents never drop below Medium update cadence.
            if (alertTier == AIAlertTier.Suspicious && distanceTier > UpdateLodTier.Medium)
            {
                return UpdateLodTier.Medium;
            }

            return distanceTier;
        }

        private float GetIntervalForTier(UpdateLodTier tier)
        {
            switch (tier)
            {
                case UpdateLodTier.High: return _settings.HighTierIntervalSeconds;
                case UpdateLodTier.Medium: return _settings.MediumTierIntervalSeconds;
                case UpdateLodTier.Low: return _settings.LowTierIntervalSeconds;
                case UpdateLodTier.Dormant: return _settings.DormantTierIntervalSeconds;
                default: return _settings.HighTierIntervalSeconds;
            }
        }
    }
}
