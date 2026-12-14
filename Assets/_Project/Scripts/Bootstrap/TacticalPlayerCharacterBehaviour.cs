using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Modules.LocomotionAndTraversal;
using UnityEngine;

namespace Explorator.Bootstrap
{
    /// <summary>
    /// Unity MonoBehaviour bridge binding a scene player GameObject to <see cref="TacticalPlayerRig"/>
    /// with physics shape-cast probes and transform synchronization.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class TacticalPlayerCharacterBehaviour : MonoBehaviour
    {
        [Header("Player Identity (GDO v1.0: Max 2 Players)")]
        [SerializeField]
        private GameArchitectureBootstrap _bootstrap = null;

        [SerializeField]
        private PlayerSlotId _playerSlot = PlayerSlotId.Player1;

        [SerializeField]
        private bool _isLocalPlayer = true;

        [SerializeField]
        private LayerMask _traversalAndCoverMask = Physics.DefaultRaycastLayers;

        public TacticalPlayerRig Rig { get; private set; }

        private LocomotionInputSnapshot _pendingInput;

        private void Start()
        {
            if (_bootstrap == null || _bootstrap.Context == null)
            {
                return;
            }

            var physicsBackend = new UnityPhysicsTraversalProbeBackend(_traversalAndCoverMask.value);
            Rig = new TacticalPlayerRig(
                _bootstrap.Context,
                _playerSlot,
                _isLocalPlayer,
                transform.position,
                physicsBackend);
        }

        /// <summary>
        /// Feeds frame input from Unity Input System or AI/replay harness without coupling to a specific input asset.
        /// </summary>
        public void SetFrameInput(in LocomotionInputSnapshot input)
        {
            _pendingInput = input;
        }

        private void Update()
        {
            if (Rig == null)
            {
                return;
            }

            Rig.TickPlayer(in _pendingInput, Time.deltaTime);
            transform.SetPositionAndRotation(Rig.HsmController.Position, Rig.HsmController.Rotation);
            _pendingInput = default;
        }

        private void OnDestroy()
        {
            Rig?.Dispose();
            Rig = null;
        }
    }
}
