using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace SimLife.World.Meshing
{
    public struct MeshBuffers
    {
        public NativeList<float3> Positions;
        public NativeList<float3> Normals;
        public NativeList<float2> Uvs;
        public NativeList<int> Triangles;

        public void Allocate(Allocator allocator)
        {
            Positions = new NativeList<float3>(4096, allocator);
            Normals = new NativeList<float3>(4096, allocator);
            Uvs = new NativeList<float2>(4096, allocator);
            Triangles = new NativeList<int>(4096, allocator);
        }

        public void Dispose()
        {
            if (Positions.IsCreated) Positions.Dispose();
            if (Normals.IsCreated) Normals.Dispose();
            if (Uvs.IsCreated) Uvs.Dispose();
            if (Triangles.IsCreated) Triangles.Dispose();
        }

        public void Clear()
        {
            Positions.Clear();
            Normals.Clear();
            Uvs.Clear();
            Triangles.Clear();
        }
    }

    [BurstCompile]
    public struct ChunkMeshJob : IJob
    {
        private const float TileScale = 1f / BlockTiles.TilesPerRow;

        // 1 texel do atlas. Atlas grande nao pode usar o recuo fixo de 1/256: comeria a borda do tile.
        public float TileInset;

        [ReadOnly] public NativeArray<byte> Blocks;
        [ReadOnly] public NativeArray<byte> NeighborXm;
        [ReadOnly] public NativeArray<byte> NeighborXp;
        [ReadOnly] public NativeArray<byte> NeighborZm;
        [ReadOnly] public NativeArray<byte> NeighborZp;
        public byte HasXm;
        public byte HasXp;
        public byte HasZm;
        public byte HasZp;
        [ReadOnly] public NativeArray<int3> Visuals;
        [ReadOnly] public NativeArray<byte> Flags;

        public MeshBuffers Opaque;
        public MeshBuffers Water;

        public void Execute()
        {
            Opaque.Clear();
            Water.Clear();

            for (int y = 0; y < VoxelChunk.SizeY; y++)
            {
                for (int z = 0; z < VoxelChunk.SizeZ; z++)
                {
                    for (int x = 0; x < VoxelChunk.SizeX; x++)
                    {
                        byte id = Blocks[VoxelChunk.Index(x, y, z)];
                        if (id == BlockIds.Air)
                        {
                            continue;
                        }

                        bool liquid = (Flags[id] & (byte)BlockFlags.Liquid) != 0;
                        int3 tiles = Visuals[id];

                        for (int dir = 0; dir < 6; dir++)
                        {
                            int3 step = Offset(dir);
                            byte neighbour = Sample(x + step.x, y + step.y, z + step.z);

                            if (liquid)
                            {
                                if (neighbour == BlockIds.Air)
                                {
                                    AddFace(ref Water, x, y, z, dir, tiles.x);
                                }
                            }
                            else if (!IsOpaque(neighbour))
                            {
                                AddFace(ref Opaque, x, y, z, dir, TileFor(dir, tiles));
                            }
                        }
                    }
                }
            }
        }

        private bool IsOpaque(byte id)
        {
            return (Flags[id] & (byte)BlockFlags.Opaque) != 0;
        }

        private static int TileFor(int dir, int3 tiles)
        {
            if (dir == FaceTop) return tiles.x;
            if (dir == FaceBottom) return tiles.z;
            return tiles.y;
        }

        private const int FaceTop = 0;
        private const int FaceBottom = 1;
        private const int FaceNorth = 2;
        private const int FaceSouth = 3;
        private const int FaceWest = 4;
        private const int FaceEast = 5;

        private static int3 Offset(int dir)
        {
            switch (dir)
            {
                case FaceTop: return new int3(0, 1, 0);
                case FaceBottom: return new int3(0, -1, 0);
                case FaceNorth: return new int3(0, 0, -1);
                case FaceSouth: return new int3(0, 0, 1);
                case FaceWest: return new int3(-1, 0, 0);
                default: return new int3(1, 0, 0);
            }
        }

        private static float3 Normal(int dir)
        {
            return Offset(dir);
        }

        private static float3 Corner(int x, int y, int z, int dir, int c)
        {
            switch (dir)
            {
                case FaceTop:
                {
                    switch (c)
                    {
                        case 0: return new float3(x, y + 1f, z + 1f);
                        case 1: return new float3(x + 1f, y + 1f, z + 1f);
                        case 2: return new float3(x + 1f, y + 1f, z);
                        default: return new float3(x, y + 1f, z);
                    }
                }
                case FaceBottom:
                {
                    switch (c)
                    {
                        case 0: return new float3(x, y, z);
                        case 1: return new float3(x + 1f, y, z);
                        case 2: return new float3(x + 1f, y, z + 1f);
                        default: return new float3(x, y, z + 1f);
                    }
                }
                case FaceNorth:
                {
                    switch (c)
                    {
                        case 0: return new float3(x + 1f, y, z);
                        case 1: return new float3(x, y, z);
                        case 2: return new float3(x, y + 1f, z);
                        default: return new float3(x + 1f, y + 1f, z);
                    }
                }
                case FaceSouth:
                {
                    switch (c)
                    {
                        case 0: return new float3(x, y, z + 1f);
                        case 1: return new float3(x + 1f, y, z + 1f);
                        case 2: return new float3(x + 1f, y + 1f, z + 1f);
                        default: return new float3(x, y + 1f, z + 1f);
                    }
                }
                case FaceWest:
                {
                    switch (c)
                    {
                        case 0: return new float3(x, y, z);
                        case 1: return new float3(x, y, z + 1f);
                        case 2: return new float3(x, y + 1f, z + 1f);
                        default: return new float3(x, y + 1f, z);
                    }
                }
                default:
                {
                    switch (c)
                    {
                        case 0: return new float3(x + 1f, y, z + 1f);
                        case 1: return new float3(x + 1f, y, z);
                        case 2: return new float3(x + 1f, y + 1f, z);
                        default: return new float3(x + 1f, y + 1f, z + 1f);
                    }
                }
            }
        }

        private void AddFace(ref MeshBuffers buffers, int x, int y, int z, int dir, int tile)
        {
            float3 normal = Normal(dir);
            int first = buffers.Positions.Length;

            float u0 = tile % BlockTiles.TilesPerRow * TileScale + TileInset;
            float v0 = tile / BlockTiles.TilesPerRow * TileScale + TileInset;
            float u1 = u0 + TileScale - 2f * TileInset;
            float v1 = v0 + TileScale - 2f * TileInset;

            for (int c = 0; c < 4; c++)
            {
                buffers.Positions.Add(Corner(x, y, z, dir, c));
                buffers.Normals.Add(normal);
                buffers.Uvs.Add(UvCorner(u0, v0, u1, v1, c));
            }

            buffers.Triangles.Add(first);
            buffers.Triangles.Add(first + 1);
            buffers.Triangles.Add(first + 2);
            buffers.Triangles.Add(first);
            buffers.Triangles.Add(first + 2);
            buffers.Triangles.Add(first + 3);
        }

        private static float2 UvCorner(float u0, float v0, float u1, float v1, int c)
        {
            switch (c)
            {
                case 0: return new float2(u0, v0);
                case 1: return new float2(u1, v0);
                case 2: return new float2(u1, v1);
                default: return new float2(u0, v1);
            }
        }

        private byte Sample(int x, int y, int z)
        {
            if (y < 0)
            {
                return BlockIds.Bedrock;
            }

            if (y >= VoxelChunk.SizeY)
            {
                return BlockIds.Air;
            }

            bool insideX = (uint)x < VoxelChunk.SizeX;
            bool insideZ = (uint)z < VoxelChunk.SizeZ;

            if (insideX && insideZ)
            {
                return Blocks[VoxelChunk.Index(x, y, z)];
            }

            if (x < 0 && HasXm != 0)
            {
                return NeighborXm[VoxelChunk.Index(VoxelChunk.SizeX - 1, y, z)];
            }

            if (x >= VoxelChunk.SizeX && HasXp != 0)
            {
                return NeighborXp[VoxelChunk.Index(0, y, z)];
            }

            if (z < 0 && HasZm != 0)
            {
                return NeighborZm[VoxelChunk.Index(x, y, VoxelChunk.SizeZ - 1)];
            }

            if (z >= VoxelChunk.SizeZ && HasZp != 0)
            {
                return NeighborZp[VoxelChunk.Index(x, y, 0)];
            }

            return BlockIds.Air;
        }
    }
}
