using System;
using Unity.Collections;
using Unity.Mathematics;

namespace SimLife.World
{
    [Flags]
    public enum BlockFlags : byte
    {
        None = 0,
        Solid = 1,
        Opaque = 2,
        Liquid = 4
    }

    public static class BlockIds
    {
        public const byte Air = 0;
        public const byte Grass = 1;
        public const byte Dirt = 2;
        public const byte Stone = 3;
        public const byte Cobblestone = 4;
        public const byte Sand = 5;
        public const byte Gravel = 6;
        public const byte OakLog = 7;
        public const byte OakLeaves = 8;
        public const byte CoalOre = 9;
        public const byte IronOre = 10;
        public const byte Water = 11;
        public const byte Snow = 12;
        public const byte Clay = 13;
        public const byte Bedrock = 14;
        public const byte Count = 15;
    }

    public static class BlockTiles
    {
        public const int GrassTop = 0;
        public const int GrassSide = 1;
        public const int Dirt = 2;
        public const int Stone = 3;
        public const int Cobblestone = 4;
        public const int Sand = 5;
        public const int Gravel = 6;
        public const int LogSide = 7;
        public const int LogTop = 8;
        public const int Leaves = 9;
        public const int CoalOre = 10;
        public const int IronOre = 11;
        public const int Water = 12;
        public const int Snow = 13;
        public const int Clay = 14;
        public const int Bedrock = 15;
        public const int TilesPerRow = 16;
    }

    public static class BlockTable
    {
        public static readonly string[] Names = new string[BlockIds.Count];
        public static readonly byte[] Flags = new byte[BlockIds.Count];
        public static readonly int3[] Visuals = new int3[BlockIds.Count];

        static BlockTable()
        {
            Define(BlockIds.Air, "Ar", BlockFlags.None, -1, -1, -1);
            Define(BlockIds.Grass, "Grama", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.GrassTop, BlockTiles.GrassSide, BlockTiles.Dirt);
            Define(BlockIds.Dirt, "Terra", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Dirt, BlockTiles.Dirt, BlockTiles.Dirt);
            Define(BlockIds.Stone, "Pedra", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Stone, BlockTiles.Stone, BlockTiles.Stone);
            Define(BlockIds.Cobblestone, "Pedregulho", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Cobblestone, BlockTiles.Cobblestone, BlockTiles.Cobblestone);
            Define(BlockIds.Sand, "Areia", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Sand, BlockTiles.Sand, BlockTiles.Sand);
            Define(BlockIds.Gravel, "Cascalho", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Gravel, BlockTiles.Gravel, BlockTiles.Gravel);
            Define(BlockIds.OakLog, "Tronco de carvalho", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.LogTop, BlockTiles.LogSide, BlockTiles.LogTop);
            Define(BlockIds.OakLeaves, "Folhagem", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Leaves, BlockTiles.Leaves, BlockTiles.Leaves);
            Define(BlockIds.CoalOre, "Minerio de carvao", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.CoalOre, BlockTiles.CoalOre, BlockTiles.CoalOre);
            Define(BlockIds.IronOre, "Minerio de ferro", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.IronOre, BlockTiles.IronOre, BlockTiles.IronOre);
            Define(BlockIds.Water, "Agua", BlockFlags.Liquid, BlockTiles.Water, BlockTiles.Water, BlockTiles.Water);
            Define(BlockIds.Snow, "Neve", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Snow, BlockTiles.Snow, BlockTiles.Snow);
            Define(BlockIds.Clay, "Argila", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Clay, BlockTiles.Clay, BlockTiles.Clay);
            Define(BlockIds.Bedrock, "Rocha matriz", BlockFlags.Solid | BlockFlags.Opaque, BlockTiles.Bedrock, BlockTiles.Bedrock, BlockTiles.Bedrock);
        }

        static void Define(byte id, string name, BlockFlags flags, int top, int side, int bottom)
        {
            Names[id] = name;
            Flags[id] = (byte)flags;
            Visuals[id] = new int3(top, side, bottom);
        }

        public static bool IsSolid(byte id) => (Flags[id] & (byte)BlockFlags.Solid) != 0;

        public static bool IsOpaque(byte id) => (Flags[id] & (byte)BlockFlags.Opaque) != 0;

        public static bool IsLiquid(byte id) => (Flags[id] & (byte)BlockFlags.Liquid) != 0;

        public static NativeArray<byte> CreateFlagsNative(Allocator allocator) => new NativeArray<byte>(Flags, allocator);

        public static NativeArray<int3> CreateVisualsNative(Allocator allocator) => new NativeArray<int3>(Visuals, allocator);
    }

    public readonly struct BlockId : IEquatable<BlockId>
    {
        public readonly byte Value;

        public BlockId(byte value)
        {
            Value = value;
        }

        public bool IsEmpty => Value == BlockIds.Air;

        public bool IsSolid => BlockTable.IsSolid(Value);

        public bool IsOpaque => BlockTable.IsOpaque(Value);

        public bool IsLiquid => BlockTable.IsLiquid(Value);

        public string DisplayName => BlockTable.Names[Value];

        public bool Equals(BlockId other) => Value == other.Value;

        public override bool Equals(object obj) => obj is BlockId other && Equals(other);

        public override int GetHashCode() => Value;

        public override string ToString() => DisplayName;

        public static implicit operator byte(BlockId id) => id.Value;

        public static implicit operator BlockId(byte value) => new BlockId(value);
    }
}
