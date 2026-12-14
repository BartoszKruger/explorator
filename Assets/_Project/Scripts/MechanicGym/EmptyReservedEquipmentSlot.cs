using Explorator.Core.Equipment;
using Explorator.Core.Identifiers;

namespace Explorator.MechanicGym
{
    /// <summary>
    /// Inactive placeholder slot backing the Central Hub's Section 7 pedestal:
    /// "SECTION 7: RESERVED FOR FUTURE GDO ITERATION".
    /// Strictly implements <see cref="IEquipmentSlot"/> with ZERO concrete gadgets.
    /// </summary>
    public sealed class EmptyReservedEquipmentSlot : IEquipmentSlot
    {
        public const string PedestalLabel = "SECTION 7: RESERVED FOR FUTURE GDO ITERATION";

        public GadgetSlotDescriptor Descriptor { get; }
        public ITacticalGadget EquippedGadget => null;
        public bool IsEmpty => true;

        public EmptyReservedEquipmentSlot(int slotIndex = 0)
        {
            Descriptor = new GadgetSlotDescriptor(new GadgetSlotId(slotIndex), maxCapacity: 0);
        }

        public bool TryEquip(ITacticalGadget gadget) => false;
        public ITacticalGadget Unequip() => null;
    }
}
