using System;
using Unity.Mathematics;

namespace SimLife.World
{
    public readonly struct ChunkCoord : IEquatable<ChunkCoord>
    {
        public readonly int X;
        public readonly int Z;

        public ChunkCoord(int x, int z)
        {
            X = x;
            Z = z;
        }

        public static ChunkCoord FromWorld(int worldX, int worldZ)
        {
            return new ChunkCoord(
                FloorDiv(worldX, VoxelChunk.SizeX),
                FloorDiv(worldZ, VoxelChunk.SizeZ));
        }

        private static int FloorDiv(int value, int size)
        {
            return value >= 0 ? value / size : (value - size + 1) / size;
        }

        public int3 Origin => new int3(X * VoxelChunk.SizeX, 0, Z * VoxelChunk.SizeZ);

        public bool Equals(ChunkCoord other) => X == other.X && Z == other.Z;

        public override bool Equals(object obj) => obj is ChunkCoord other && Equals(other);

        public override int GetHashCode() => X * 73856093 ^ Z * 19349663;

        public static bool operator ==(ChunkCoord left, ChunkCoord right) => left.X == right.X && left.Z == right.Z;

        public static bool operator !=(ChunkCoord left, ChunkCoord right) => left.X != right.X || left.Z != right.Z;

        public override string ToString() => "chunk(" + X + "," + Z + ")";
    }
}
