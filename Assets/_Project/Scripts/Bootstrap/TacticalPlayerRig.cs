using System;
using Explorator.Core.Authority;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using Explorator.Modules.AcousticPropagation;
using Explorator.Modules.LocationalInjury;
using Explorator.Modules.LocomotionAndTraversal;
using UnityEngine;

namespace Explorator.Bootstrap
{
    /// <summary>
    /// Coordinated tactical player rig wiring the decoupled HSM Locomotion, Tactical Parkour, Cover System,
    /// Locational Injury, Combat First Aid, and Acoustic Propagation subsystems for a single player slot (1P or 2P Co-op).
    /// </summary>
    public sealed class TacticalPlayerRig : IDisposable
    {
        private readonly GameArchitectureContext _context;
        private bool _disposed;

        public PlayerSlotId PlayerSlot { get; }
        public SimEntityId EntityId { get; }
        public RoomId CurrentRoomId { get; set; } = RoomId.Invalid;
        public AcousticEnvironmentType CurrentEnvironmentType { get; set; } = AcousticEnvironmentType.OpenSpace;

        public LocationalInjuryController InjuryController { get; }
        public CoverSystemController CoverController { get; }
        public TacticalParkourTraversalController TraversalController { get; }
        public TacticalCharacterHsmController HsmController { get; }

        public TacticalPlayerRig(
            GameArchitectureContext context,
            PlayerSlotId playerSlot,
            bool isLocalPlayer,
            Vector3 initialPosition,
            ITraversalProbeBackend probeBackend = null)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            PlayerSlot = playerSlot;
            EntityId = _context.Authority.AllocateAuthoritativeEntityId();
            if (!EntityId.IsValid)
            {
                throw new InvalidOperationException("Failed to allocate authoritative SimEntityId for player rig.");
            }

            if (!_context.Authority.TryRegisterPlayer(playerSlot, EntityId, isLocalPlayer))
            {
                throw new InvalidOperationException($"Failed to register player slot {playerSlot} in current session mode.");
            }

            InjuryController = new LocationalInjuryController(
                EntityId,
                _context.ConfigProvider,
                _context.EventBus,
                _context.Authority);

            CoverController = new CoverSystemController(
                _context.ConfigProvider,
                _context.SpatialService,
                probeBackend);

            TraversalController = new TacticalParkourTraversalController(
                EntityId,
                _context.ConfigProvider,
                _context.LocomotionModule.EnvironmentRegistry,
                HandleNoiseEmission,
                probeBackend);

            HsmController = new TacticalCharacterHsmController(
                EntityId,
                initialPosition,
                _context.ConfigProvider,
                _context.Authority,
                _context.LocomotionModule.EnvironmentRegistry,
                CoverController,
                TraversalController,
                probeBackend,
                HandleNoiseEmission,
                HandleFallTrauma);

            _context.InjuryModule.RegisterReceiver(InjuryController);
            _context.LocomotionModule.RegisterActor(EntityId, HsmController, TraversalController, CoverController);
        }

        public LimbMechanicalProfile GetCurrentMechanicalProfile()
        {
            return InjuryController.EvaluateMechanicalProfile();
        }

        /// <summary>
        /// Evaluates current limb capabilities + First Aid state, processes First Aid initiation/cancellation,
        /// and advances the deterministic character HSM by <paramref name="deltaTime"/>.
        /// </summary>
        public void TickPlayer(in LocomotionInputSnapshot input, float deltaTime)
        {
            if (_disposed)
            {
                return;
            }

            IFirstAidCoordinator firstAid = _context.InjuryModule.FirstAidCoordinator;
            bool isFirstAidActive = firstAid.IsFirstAidActive(EntityId);

            // Handle First Aid start/cancel requests
            if (input.FirstAidTogglePressed)
            {
                if (isFirstAidActive)
                {
                    firstAid.CancelFirstAid(EntityId);
                    isFirstAidActive = false;
                }
                else if (InjuryController.HasAnyInjury)
                {
                    LimbRegion priorityRegion = InjuryController.LowerLimbSeverity != LimbInjurySeverity.Intact
                        ? LimbRegion.LowerLimb
                        : LimbRegion.UpperLimb;

                    var request = new FirstAidRequest(
                        EntityId,
                        EntityId,
                        priorityRegion,
                        FirstAidMode.SelfAdministered,
                        HsmController.IsInSafeCover,
                        HsmController.Position,
                        HsmController.Position);

                    if (firstAid.TryBeginFirstAid(in request))
                    {
                        isFirstAidActive = true;
                        EmitFirstAidNoise();
                    }
                }
            }
            else if (isFirstAidActive)
            {
                // Any movement/jump/cover-detach input interrupts First Aid immediately (GDO Section 3)
                if (input.MoveAxis.sqrMagnitude > 0.04f || input.JumpPressed || input.CoverTogglePressed)
                {
                    firstAid.CancelFirstAid(EntityId);
                    isFirstAidActive = false;
                }
                else
                {
                    firstAid.ValidatePatientContinuity(EntityId, HsmController.Position, HsmController.IsInSafeCover);
                    isFirstAidActive = firstAid.IsFirstAidActive(EntityId);
                }
            }

            CharacterCapabilityContext capContext = BuildCapabilityContext();
            HsmController.TickCharacterHsm(in input, in capContext, deltaTime);
        }

        /// <summary>
        /// Initiates or assists a partner's First Aid behind cover (GDO Section 6).
        /// </summary>
        public bool TryAssistPartnerFirstAid(TacticalPlayerRig injuredPartner)
        {
            if (injuredPartner == null || injuredPartner.EntityId == EntityId)
            {
                return false;
            }

            IFirstAidCoordinator firstAid = _context.InjuryModule.FirstAidCoordinator;
            if (firstAid.IsFirstAidActive(injuredPartner.EntityId))
            {
                return firstAid.TryAttachCoopAssistant(
                    injuredPartner.EntityId,
                    EntityId,
                    injuredPartner.HsmController.Position,
                    HsmController.Position);
            }

            if (!injuredPartner.InjuryController.HasAnyInjury)
            {
                return false;
            }

            LimbRegion targetRegion = injuredPartner.InjuryController.LowerLimbSeverity != LimbInjurySeverity.Intact
                ? LimbRegion.LowerLimb
                : LimbRegion.UpperLimb;

            var req = new FirstAidRequest(
                injuredPartner.EntityId,
                EntityId,
                targetRegion,
                FirstAidMode.CoopPartnerAssisted,
                injuredPartner.HsmController.IsInSafeCover,
                injuredPartner.HsmController.Position,
                HsmController.Position);

            bool started = firstAid.TryBeginFirstAid(in req);
            if (started)
            {
                injuredPartner.EmitFirstAidNoise();
            }
            return started;
        }

        /// <summary>
        /// Initiates a 2-player cooperative vertical boost at a designated high ledge or pipe (GDO Section 6).
        /// </summary>
        public bool TryBoostPartnerToAnchor(TacticalPlayerRig climberPartner, in TraversalAnchorDescriptor highAnchor)
        {
            if (climberPartner == null || climberPartner.EntityId == EntityId)
            {
                return false;
            }

            LimbMechanicalProfile boosterProfile = GetCurrentMechanicalProfile();
            LimbMechanicalProfile climberProfile = climberPartner.GetCurrentMechanicalProfile();

            var req = new CoopBoostRequest(
                EntityId,
                climberPartner.EntityId,
                highAnchor,
                HsmController.Position,
                climberPartner.HsmController.Position);

            if (!_context.LocomotionModule.CoopBoostCoordinator.TryBeginCoopBoost(
                in req,
                boosterProfile.AllowedCapabilities,
                climberProfile.AllowedCapabilities))
            {
                return false;
            }

            HsmController.SetCoopBoostState(true, isBooster: true, climberPartner.EntityId, 0f);
            climberPartner.HsmController.SetCoopBoostState(true, isBooster: false, EntityId, 0f);
            return true;
        }

        /// <summary>
        /// Advances active 2-player co-op boosts and elevates the climber onto the high anchor on completion.
        /// </summary>
        public static void TickCoopBoostPair(
            GameArchitectureContext context,
            TacticalPlayerRig booster,
            TacticalPlayerRig climber,
            float deltaTime)
        {
            if (context == null || booster == null || climber == null)
            {
                return;
            }

            ICoopBoostCoordinator coord = context.LocomotionModule.CoopBoostCoordinator;
            if (!coord.IsBoostActiveFor(booster.EntityId))
            {
                return;
            }

            coord.TickBoosts(deltaTime, (elevatedEntityId, targetAnchor) =>
            {
                booster.HsmController.SetCoopBoostState(false, isBooster: true, SimEntityId.Invalid, 0f);
                if (elevatedEntityId == climber.EntityId)
                {
                    CharacterCapabilityContext climberCap = climber.BuildCapabilityContext();
                    climber.HsmController.AttachToElevatedAnchorAfterCoopBoost(in targetAnchor, in climberCap);
                }
            });

            if (coord.IsBoostActiveFor(booster.EntityId))
            {
                float progress = coord.GetNormalizedProgress(booster.EntityId);
                booster.HsmController.SetCoopBoostState(true, isBooster: true, climber.EntityId, progress);
                climber.HsmController.SetCoopBoostState(true, isBooster: false, booster.EntityId, progress);
            }
        }

        public CharacterCapabilityContext BuildCapabilityContext()
        {
            LimbMechanicalProfile profile = InjuryController.EvaluateMechanicalProfile();
            FirstAidMode mode = FirstAidMode.None;
            float progress = 0f;

            if (_context.InjuryModule.FirstAidCoordinator.TryGetActiveSession(EntityId, out FirstAidReplicationState session))
            {
                mode = session.Mode;
                progress = session.NormalizedProgress;
            }

            return new CharacterCapabilityContext(
                profile.AllowedCapabilities,
                profile.MoveSpeedMultiplier,
                profile.ClimbSpeedMultiplier,
                profile.ClimbNoiseMultiplier,
                profile.IsLimping,
                profile.IsDefenselessInFirstAid,
                mode,
                progress,
                profile.ProneSpeedMultiplier,
                profile.ProneNoiseMultiplier);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _context.LocomotionModule.UnregisterActor(EntityId);
            _context.InjuryModule.UnregisterReceiver(EntityId);
            _context.Authority.UnregisterPlayer(PlayerSlot);
        }

        private void HandleNoiseEmission(CharacterNoiseEmission emission)
        {
            HsmController?.RecordExternalAcousticEmission(emission.Profile, emission.BaseNoiseRadius);
            _context.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                emission.SourceEntityId,
                CurrentRoomId,
                emission.WorldPosition,
                emission.Category,
                CurrentEnvironmentType,
                emission.SurfaceType,
                emission.BaseNoiseRadius,
                emission.Intensity));
        }

        private void HandleFallTrauma(float fallHeightMeters, Vector3 impactPoint)
        {
            // GDO Section 3: High falls inflict discrete Lower Limb injury (legs)
            _context.InjuryModule.ApplyTrauma(EntityId, new LimbTraumaImpact(
                SimEntityId.Invalid,
                LimbRegion.LowerLimb,
                LimbInjurySeverity.Impaired,
                causesBleeding: false,
                impactPoint,
                InjuryDamageSource.Fall));
        }

        private void EmitFirstAidNoise()
        {
            float noiseRadius = _context.ConfigProvider.Current.LocationalInjury.FirstAidNoiseRadius;
            if (noiseRadius > 0.01f)
            {
                _context.AcousticModule.EmitAcousticImpulse(new AcousticEmissionRequest(
                    EntityId,
                    CurrentRoomId,
                    HsmController.Position,
                    AcousticImpulseCategory.WorldInteraction,
                    CurrentEnvironmentType,
                    SurfaceAcousticType.Soft,
                    noiseRadius,
                    0.75f));
            }
        }
    }
}
