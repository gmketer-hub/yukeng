using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace SimLife.World.Generation
{
    public static class TerrainNoise
    {
        public static uint Hash2(int x, int z, uint seed)
        {
            uint h = (uint)x * 374761393u ^ (uint)z * 668265263u ^ seed * 1274126177u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }

        public static uint Hash3(int x, int y, int z, uint seed)
        {
            uint h = (uint)x * 374761393u ^ (uint)y * 1103515245u ^ (uint)z * 668265263u ^ seed * 1274126177u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }

        public static double Hash01(uint hash)
        {
            return hash * (1.0 / 4294967295.0);
        }

        public static double Fbm(double2 point, uint seed, int octaves, double lacunarity, double gain)
        {
            double2 offset = new double2(seed * 0.0173, seed * 0.0319);
            double sum = 0.0;
            double amplitude = 1.0;
            double frequency = 1.0;
            double normalizer = 0.0;

            for (int i = 0; i < octaves; i++)
            {
                float2 sample = (float2) (point + offset) * (float) frequency;
                sum += amplitude * noise.snoise(sample);
                normalizer += amplitude;
                amplitude *= gain;
                frequency *= lacunarity;
            }

            return normalizer > 0.0 ? sum / normalizer : 0.0;
        }
    }

    [BurstCompile]
    public struct ChunkGenerateJob : IJob
    {
        private uint OreSeed => 0x1F0D ^ Profile.Seed;
        private uint TreeSeed => 0x0FAA ^ Profile.Seed;

        public TerrainProfile Profile;
        public int2 Origin;
        public NativeArray<byte> Blocks;

        public void Execute()
        {
            for (int i = 0; i < Blocks.Length; i++)
            {
                Blocks[i] = 0;
            }

            for (int z = 0; z < VoxelChunk.SizeZ; z++)
            {
                for (int x = 0; x < VoxelChunk.SizeX; x++)
                {
                    GenerateColumn(Origin.x + x, Origin.y + z);
                }
            }

            DecorateTrees();
        }

        private void GenerateColumn(int worldX, int worldZ)
        {
            int surface = SurfaceHeight(worldX, worldZ);
            BiomeType biome = BiomeAt(worldX, worldZ, surface);

            for (int y = 0; y <= surface; y++)
            {
                byte id = SubsurfaceMaterial(worldX, y, worldZ, surface, biome);
                Set(y, worldX, worldZ, id);
            }

            for (int y = surface + 1; y <= Profile.SeaLevel; y++)
            {
                Set(y, worldX, worldZ, BlockIds.Water);
            }
        }

        private byte SubsurfaceMaterial(int worldX, int y, int worldZ, int surface, BiomeType biome)
        {
            if (y == 0)
            {
                return BlockIds.Bedrock;
            }

            int depthFromTop = surface - y;

            if (depthFromTop == 0)
            {
                return SurfaceMaterial(biome, y);
            }

            if (depthFromTop <= 3)
            {
                return biome == BiomeType.Desert || biome == BiomeType.Beach ? BlockIds.Sand : BlockIds.Dirt;
            }

            if (y < 6)
            {
                return BlockIds.Stone;
            }

            double roll = TerrainNoise.Hash01(TerrainNoise.Hash3(worldX, y, worldZ, OreSeed));
            if (y < 24 && roll < Profile.IronChance)
            {
                return BlockIds.IronOre;
            }

            if (roll < Profile.CoalChance)
            {
                return BlockIds.CoalOre;
            }

            return BlockIds.Stone;
        }

        private byte SurfaceMaterial(BiomeType biome, int y)
        {
            switch (biome)
            {
                case BiomeType.Beach:
                case BiomeType.Desert:
                    return BlockIds.Sand;
                case BiomeType.Mountain:
                    return y > 78 ? BlockIds.Snow : BlockIds.Stone;
                case BiomeType.Snowfield:
                    return BlockIds.Snow;
                case BiomeType.Ocean:
                    return BlockIds.Clay;
                default:
                    return BlockIds.Grass;
            }
        }

        public int SurfaceHeight(int worldX, int worldZ)
        {
            var shape = new TerrainShape { Profile = Profile };
            return shape.SurfaceHeight(worldX, worldZ);
        }

        public BiomeType BiomeAt(int worldX, int worldZ, int surface)
        {
            var shape = new TerrainShape { Profile = Profile };
            return shape.BiomeAt(worldX, worldZ, surface);
        }

        private void DecorateTrees()
        {
            int margin = 3;

            for (int z = -margin; z < VoxelChunk.SizeZ + margin; z++)
            {
                for (int x = -margin; x < VoxelChunk.SizeX + margin; x++)
                {
                    int worldX = Origin.x + x;
                    int worldZ = Origin.y + z;
                    int surface = SurfaceHeight(worldX, worldZ);
                    BiomeType biome = BiomeAt(worldX, worldZ, surface);

                    if (biome != BiomeType.Forest && biome != BiomeType.Plains)
                    {
                        continue;
                    }

                    if (!IsTreeSpot(worldX, worldZ, biome == BiomeType.Forest ? Profile.ForestDensity : Profile.ForestDensity * 0.25))
                    {
                        continue;
                    }

                    PlantTree(worldX, surface, worldZ);
                }
            }
        }

        private bool IsTreeSpot(int worldX, int worldZ, double density)
        {
            uint own = TerrainNoise.Hash2(worldX, worldZ, TreeSeed);
            if (TerrainNoise.Hash01(own) >= density * 0.22)
            {
                return false;
            }

            for (int dz = -2; dz <= 2; dz++)
            {
                for (int dx = -2; dx <= 2; dx++)
                {
                    if (dx == 0 && dz == 0)
                    {
                        continue;
                    }

                    if (TerrainNoise.Hash2(worldX + dx, worldZ + dz, TreeSeed) > own)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private void PlantTree(int worldX, int surface, int worldZ)
        {
            int span = math.max(1, Profile.TreeMaxTrunk - 3);
            int trunkHeight = 4 + (int)(TerrainNoise.Hash01(TerrainNoise.Hash2(worldX, worldZ + 7, TreeSeed)) * span);
            int top = surface + trunkHeight;

            if (top + 2 >= VoxelChunk.SizeY)
            {
                return;
            }

            for (int y = surface + 1; y <= top; y++)
            {
                Set(y, worldX, worldZ, BlockIds.OakLog);
            }

            for (int layer = top - 2; layer <= top + 1; layer++)
            {
                int radius = layer <= top - 1 ? 2 : 1;

                for (int dz = -radius; dz <= radius; dz++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        if (radius == 2 && math.abs(dx) == 2 && math.abs(dz) == 2)
                        {
                            continue;
                        }

                        if (dx == 0 && dz == 0 && layer <= top)
                        {
                            continue;
                        }

                        SetIfAir(layer, worldX + dx, worldZ + dz, BlockIds.OakLeaves);
                    }
                }
            }

            SetIfAir(top + 1, worldX, worldZ, BlockIds.OakLeaves);
        }

        private void Set(int y, int worldX, int worldZ, byte id)
        {
            int x = worldX - Origin.x;
            int z = worldZ - Origin.y;

            if ((uint)x < VoxelChunk.SizeX && (uint)y < VoxelChunk.SizeY && (uint)z < VoxelChunk.SizeZ)
            {
                Blocks[VoxelChunk.Index(x, y, z)] = id;
            }
        }

        private void SetIfAir(int y, int worldX, int worldZ, byte id)
        {
            int x = worldX - Origin.x;
            int z = worldZ - Origin.y;

            if ((uint)x < VoxelChunk.SizeX && (uint)y < VoxelChunk.SizeY && (uint)z < VoxelChunk.SizeZ)
            {
                int index = VoxelChunk.Index(x, y, z);
                if (Blocks[index] == BlockIds.Air)
                {
                    Blocks[index] = id;
                }
            }
        }
    }
}
