using System;
using UnityEngine;

namespace Explorator.Config
{
    /// <summary>
    /// Unity ScriptableObject container for <see cref="GameBalanceConfig"/> enabling live Inspector tuning
    /// and hot-reload notification in Editor play mode.
    /// </summary>
    [CreateAssetMenu(
        fileName = "GameBalanceConfig",
        menuName = "Explorator/Config/Game Balance Config",
        order = 0)]
    public sealed class GameBalanceConfigSO : ScriptableObject
    {
        [SerializeField]
        private GameBalanceConfig _config = new GameBalanceConfig();

        public event Action<GameBalanceConfig> OnInspectorValidated;

        public GameBalanceConfig Config => _config;

        public void OverwriteFrom(GameBalanceConfig loadedConfig)
        {
            if (loadedConfig != null)
            {
                _config = loadedConfig;
            }
        }

        private void OnValidate()
        {
            OnInspectorValidated?.Invoke(_config);
        }
    }
}
