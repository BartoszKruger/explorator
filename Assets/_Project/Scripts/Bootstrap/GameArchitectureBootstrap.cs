using Explorator.Config;
using Explorator.Core.Enums;
using UnityEngine;

namespace Explorator.Bootstrap
{
    /// <summary>
    /// Scene-level Unity MonoBehaviour composition root instantiating <see cref="GameArchitectureContext"/>
    /// for Single-Player or 2-Player Co-op sessions.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GameArchitectureBootstrap : MonoBehaviour
    {
        [Header("Session Configuration (GDO v1.0)")]
        [SerializeField]
        private GameSessionMode _sessionMode = GameSessionMode.SinglePlayer;

        [SerializeField]
        private AuthorityRole _authorityRole = AuthorityRole.LocalSinglePlayer;

        [Header("Externalized Configuration")]
        [SerializeField]
        private GameBalanceConfigSO _fallbackConfigAsset = null;

        public GameArchitectureContext Context { get; private set; }

        private void Awake()
        {
            Context = new GameArchitectureContext(
                _sessionMode,
                _authorityRole,
                balanceConfigJsonPath: null,
                fallbackConfigAsset: _fallbackConfigAsset);
        }

        private void Update()
        {
            Context?.TickFrame(Time.deltaTime);
        }

        private void OnDestroy()
        {
            Context?.Dispose();
            Context = null;
        }
    }
}
