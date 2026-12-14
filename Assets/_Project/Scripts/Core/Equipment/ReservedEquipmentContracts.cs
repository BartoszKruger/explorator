using System;
using Explorator.Core.Enums;
using Explorator.Core.Identifiers;
using UnityEngine;

namespace Explorator.Core.Equipment
{
    /// <summary>
    /// RESERVED SECTION 7 (GDO v1.0): Gadgets & Tactical Equipment.
    /// This file intentionally defines ONLY clean extension interfaces and data contracts
    /// with ZERO concrete gadget implementations until a future GDO revision specifies them.
    /// </summary>

    [Serializable]
    public readonly struct GadgetSlotDescriptor
    {
        public readonly GadgetSlotId SlotId;
        public readonly int MaxCapacity;

        public GadgetSlotDescriptor(GadgetSlotId slotId, int maxCapacity)
        {
            SlotId = slotId;
            MaxCapacity = maxCapacity;
        }
    }

    public readonly struct GadgetUseContext
    {
        public readonly SimEntityId UserEntityId;
        public readonly Vector3 OriginPosition;
        public readonly Vector3 AimDirection;
        public readonly MechanicalCapabilityFlags UserCapabilities;
        public readonly double SimulationTime;

        public GadgetUseContext(
            SimEntityId userEntityId,
            Vector3 originPosition,
            Vector3 aimDirection,
            MechanicalCapabilityFlags userCapabilities,
            double simulationTime)
        {
            UserEntityId = userEntityId;
            OriginPosition = originPosition;
            AimDirection = aimDirection;
            UserCapabilities = userCapabilities;
            SimulationTime = simulationTime;
        }
    }

    public readonly struct GadgetUseResult
    {
        public readonly bool Succeeded;
        public readonly bool ConsumedCharge;

        public GadgetUseResult(bool succeeded, bool consumedCharge)
        {
            Succeeded = succeeded;
            ConsumedCharge = consumedCharge;
        }
    }

    /// <summary>
    /// Extension contract for future tactical gadgets defined in Section 7 of a subsequent GDO revision.
    /// </summary>
    public interface ITacticalGadget
    {
        string GadgetDefinitionKey { get; }
        MechanicalCapabilityFlags RequiredCapabilities { get; }
        int RemainingUses { get; }
        bool CanActivate(in GadgetUseContext context);
        GadgetUseResult Activate(in GadgetUseContext context);
        void CancelActivation(SimEntityId userEntityId);
    }

    /// <summary>
    /// Extension contract for a single equipment slot carrying an optional <see cref="ITacticalGadget"/>.
    /// </summary>
    public interface IEquipmentSlot
    {
        GadgetSlotDescriptor Descriptor { get; }
        ITacticalGadget EquippedGadget { get; }
        bool IsEmpty { get; }
        bool TryEquip(ITacticalGadget gadget);
        ITacticalGadget Unequip();
    }

    /// <summary>
    /// Extension contract for entities (players) capable of holding and activating future tactical equipment.
    /// </summary>
    public interface IGadgetUser
    {
        SimEntityId UserEntityId { get; }
        int SlotCount { get; }
        bool TryGetSlot(GadgetSlotId slotId, out IEquipmentSlot slot);
        bool TryActivateSlot(GadgetSlotId slotId, in GadgetUseContext context, out GadgetUseResult result);
    }
}
