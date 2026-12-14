using System;
using Unity.Collections;

namespace SimLife.World
{
    public sealed class VoxelChunk : IDisposable
    {
        public const int SizeX = 32;
        public const int SizeY = 96;
        public const int SizeZ = 32;
        public const int Volume = SizeX * SizeY * SizeZ;

        public readonly ChunkCoord Coord;

        public NativeArray<byte> Blocks;

        public VoxelChunk(ChunkCoord coord, Allocator allocator)
        {
            Coord = coord;
            Blocks = new NativeArray<byte>(Volume, allocator, NativeArrayOptions.UninitializedMemory);
        }

        public static int Index(int x, int y, int z)
        {
            return (y * SizeZ + z) * SizeX + x;
        }

        public bool Contains(int x, int y, int z)
        {
            return (uint)x < SizeX && (uint)y < SizeY && (uint)z < SizeZ;
        }

        public byte Get(int x, int y, int z)
        {
            return Contains(x, y, z) ? Blocks[Index(x, y, z)] : BlockIds.Air;
        }

        public void Set(int x, int y, int z, byte id)
        {
            if (Contains(x, y, z))
            {
                Blocks[Index(x, y, z)] = id;
            }
        }

        public void Dispose()
        {
            if (Blocks.IsCreated)
            {
                Blocks.Dispose();
            }
        }
    }
}
