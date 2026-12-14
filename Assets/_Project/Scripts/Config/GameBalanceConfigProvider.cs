using System;
using System.IO;
using Explorator.Core.Authority;
using Explorator.Core.Events;
using UnityEngine;

namespace Explorator.Config
{
    /// <summary>
    /// Read-only runtime access point for externalized, hot-reloadable GDO v1.0 balance data.
    /// All gameplay modules read tunable parameters exclusively through this provider.
    /// </summary>
    public interface IGameBalanceConfigProvider
    {
        GameBalanceConfig Current { get; }
        int Revision { get; }
        string ActiveJsonPath { get; }

        bool TryReloadFromJson();
        bool TryReloadFromJsonString(string jsonContent);
        void PollForHotReload(float deltaTime);
    }

    /// <summary>
    /// Hot-reloadable configuration provider that loads <see cref="GameBalanceConfig"/> from an external
    /// JSON file (e.g. <c>StreamingAssets/Config/game_balance_config.json</c>) with optional
    /// <see cref="GameBalanceConfigSO"/> Inspector fallback and automatic file-timestamp hot reload.
    /// </summary>
    public sealed class GameBalanceConfigProvider : IGameBalanceConfigProvider, IDisposable
    {
        public const string DefaultRelativeJsonPath = "Config/game_balance_config.json";

        private readonly IEventBus _eventBus;
        private readonly INetworkAuthority _authority;
        private readonly GameBalanceConfigSO _fallbackAsset;

        private DateTime _lastWriteTimeUtc;
        private float _pollAccumulator;
        private bool _disposed;

        public GameBalanceConfig Current { get; private set; }
        public int Revision { get; private set; }
        public string ActiveJsonPath { get; }

        public GameBalanceConfigProvider(
            IEventBus eventBus,
            INetworkAuthority authority,
            string jsonAbsolutePath = null,
            GameBalanceConfigSO fallbackAsset = null)
        {
            _eventBus = eventBus;
            _authority = authority;
            _fallbackAsset = fallbackAsset;
            ActiveJsonPath = string.IsNullOrEmpty(jsonAbsolutePath)
                ? Path.Combine(Application.streamingAssetsPath, DefaultRelativeJsonPath)
                : jsonAbsolutePath;

            if (_fallbackAsset != null)
            {
                _fallbackAsset.OnInspectorValidated += HandleInspectorValidated;
            }

            if (!TryReloadFromJson())
            {
                Current = _fallbackAsset != null && _fallbackAsset.Config != null
                    ? _fallbackAsset.Config
                    : new GameBalanceConfig();
                Revision = 1;
            }
        }

        public bool TryReloadFromJson()
        {
            if (string.IsNullOrEmpty(ActiveJsonPath) || !File.Exists(ActiveJsonPath))
            {
                return false;
            }

            try
            {
                DateTime writeTimeUtc = File.GetLastWriteTimeUtc(ActiveJsonPath);
                string json = File.ReadAllText(ActiveJsonPath);
                if (!TryReloadFromJsonString(json))
                {
                    return false;
                }

                _lastWriteTimeUtc = writeTimeUtc;
                return true;
            }
            catch (IOException)
            {
                return false;
            }
        }

        public bool TryReloadFromJsonString(string jsonContent)
        {
            if (string.IsNullOrWhiteSpace(jsonContent))
            {
                return false;
            }

            try
            {
                GameBalanceConfig parsed = JsonUtility.FromJson<GameBalanceConfig>(jsonContent);
                if (parsed == null)
                {
                    return false;
                }

                ApplyLoadedConfig(parsed);
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        public void PollForHotReload(float deltaTime)
        {
            if (string.IsNullOrEmpty(ActiveJsonPath) || Current == null)
            {
                return;
            }

            float pollInterval = Current.PerformanceBudgets.ConfigFilePollIntervalSeconds;
            if (pollInterval <= 0f)
            {
                return;
            }

            _pollAccumulator += deltaTime;
            if (_pollAccumulator < pollInterval)
            {
                return;
            }

            _pollAccumulator = 0f;
            if (!File.Exists(ActiveJsonPath))
            {
                return;
            }

            DateTime currentWriteTimeUtc = File.GetLastWriteTimeUtc(ActiveJsonPath);
            if (currentWriteTimeUtc > _lastWriteTimeUtc)
            {
                TryReloadFromJson();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_fallbackAsset != null)
            {
                _fallbackAsset.OnInspectorValidated -= HandleInspectorValidated;
            }
        }

        private void HandleInspectorValidated(GameBalanceConfig updatedConfig)
        {
            if (updatedConfig != null)
            {
                ApplyLoadedConfig(updatedConfig);
            }
        }

        private void ApplyLoadedConfig(GameBalanceConfig nextConfig)
        {
            Current = nextConfig;
            Revision++;

            double simTime = _authority != null ? _authority.AuthoritativeTime : 0.0;
            _eventBus?.Publish(new BalanceConfigReloadedEvent(Revision, simTime));
        }
    }
}
