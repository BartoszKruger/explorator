using System;

namespace Explorator.Core.Identifiers
{
    /// <summary>
    /// Authoritative identifier for any tracked gameplay entity (players, AI agents, evidence markers, world nodes).
    /// Zero-allocation value type suitable for deterministic replication and dictionary/grid keys.
    /// </summary>
    [Serializable]
    public readonly struct SimEntityId : IEquatable<SimEntityId>, IComparable<SimEntityId>
    {
        public static readonly SimEntityId Invalid = new SimEntityId(0);

        public readonly ulong Value;

        public bool IsValid => Value != 0;

        public SimEntityId(ulong value)
        {
            Value = value;
        }

        public bool Equals(SimEntityId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is SimEntityId other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(SimEntityId other) => Value.CompareTo(other.Value);
        public override string ToString() => IsValid ? $"Entity({Value})" : "Entity(Invalid)";

        public static bool operator ==(SimEntityId left, SimEntityId right) => left.Value == right.Value;
        public static bool operator !=(SimEntityId left, SimEntityId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Fixed slot index for up to 2 synchronized players (GDO v1.0: Single-Player + Max 2-Player Co-op).
    /// </summary>
    public enum PlayerSlotId : byte
    {
        Player1 = 0,
        Player2 = 1,
        Invalid = 255
    }

    /// <summary>
    /// Identifier for an acoustic room/zone node in the room-portal graph.
    /// </summary>
    [Serializable]
    public readonly struct RoomId : IEquatable<RoomId>
    {
        public static readonly RoomId Invalid = new RoomId(0);

        public readonly int Value;
        public bool IsValid => Value != 0;

        public RoomId(int value)
        {
            Value = value;
        }

        public bool Equals(RoomId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is RoomId other && Equals(other);
        public override int GetHashCode() => Value;
        public override string ToString() => IsValid ? $"Room({Value})" : "Room(Invalid)";

        public static bool operator ==(RoomId left, RoomId right) => left.Value == right.Value;
        public static bool operator !=(RoomId left, RoomId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Identifier for an acoustic portal (doorway, vent, corridor opening, window) connecting two rooms.
    /// </summary>
    [Serializable]
    public readonly struct PortalId : IEquatable<PortalId>
    {
        public static readonly PortalId Invalid = new PortalId(0);

        public readonly int Value;
        public bool IsValid => Value != 0;

        public PortalId(int value)
        {
            Value = value;
        }

        public bool Equals(PortalId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is PortalId other && Equals(other);
        public override int GetHashCode() => Value;
        public override string ToString() => IsValid ? $"Portal({Value})" : "Portal(Invalid)";

        public static bool operator ==(PortalId left, PortalId right) => left.Value == right.Value;
        public static bool operator !=(PortalId left, PortalId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Identifier for a manual threat tag created by a player during reconnaissance.
    /// </summary>
    [Serializable]
    public readonly struct TagId : IEquatable<TagId>
    {
        public static readonly TagId Invalid = new TagId(0);

        public readonly uint Value;
        public bool IsValid => Value != 0;

        public TagId(uint value)
        {
            Value = value;
        }

        public bool Equals(TagId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is TagId other && Equals(other);
        public override int GetHashCode() => (int)Value;
        public override string ToString() => IsValid ? $"Tag({Value})" : "Tag(Invalid)";

        public static bool operator ==(TagId left, TagId right) => left.Value == right.Value;
        public static bool operator !=(TagId left, TagId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Identifier for an active AI-to-AI conversational session tracked by Conversational Continuity.
    /// </summary>
    [Serializable]
    public readonly struct ConversationId : IEquatable<ConversationId>
    {
        public static readonly ConversationId Invalid = new ConversationId(0);

        public readonly uint Value;
        public bool IsValid => Value != 0;

        public ConversationId(uint value)
        {
            Value = value;
        }

        public bool Equals(ConversationId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is ConversationId other && Equals(other);
        public override int GetHashCode() => (int)Value;
        public override string ToString() => IsValid ? $"Conversation({Value})" : "Conversation(Invalid)";

        public static bool operator ==(ConversationId left, ConversationId right) => left.Value == right.Value;
        public static bool operator !=(ConversationId left, ConversationId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Identifier for a spatial cover node in the level geometry.
    /// </summary>
    [Serializable]
    public readonly struct CoverNodeId : IEquatable<CoverNodeId>
    {
        public static readonly CoverNodeId Invalid = new CoverNodeId(0);

        public readonly int Value;
        public bool IsValid => Value != 0;

        public CoverNodeId(int value)
        {
            Value = value;
        }

        public bool Equals(CoverNodeId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is CoverNodeId other && Equals(other);
        public override int GetHashCode() => Value;
        public override string ToString() => IsValid ? $"CoverNode({Value})" : "CoverNode(Invalid)";

        public static bool operator ==(CoverNodeId left, CoverNodeId right) => left.Value == right.Value;
        public static bool operator !=(CoverNodeId left, CoverNodeId right) => left.Value != right.Value;
    }

    /// <summary>
    /// Opaque slot identifier reserved for Section 7 (Gadgets & Tactical Equipment).
    /// </summary>
    [Serializable]
    public readonly struct GadgetSlotId : IEquatable<GadgetSlotId>
    {
        public static readonly GadgetSlotId Invalid = new GadgetSlotId(-1);

        public readonly int Value;
        public bool IsValid => Value >= 0;

        public GadgetSlotId(int value)
        {
            Value = value;
        }

        public bool Equals(GadgetSlotId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is GadgetSlotId other && Equals(other);
        public override int GetHashCode() => Value;
        public override string ToString() => IsValid ? $"GadgetSlot({Value})" : "GadgetSlot(Invalid)";

        public static bool operator ==(GadgetSlotId left, GadgetSlotId right) => left.Value == right.Value;
        public static bool operator !=(GadgetSlotId left, GadgetSlotId right) => left.Value != right.Value;
    }
}
