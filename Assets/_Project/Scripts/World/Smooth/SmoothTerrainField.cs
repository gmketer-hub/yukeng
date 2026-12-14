using SimLife.World.Generation;
using Unity.Mathematics;

namespace SimLife.World.Smooth
{
    public enum SmoothMaterial : byte
    {
        None = 0,
        Grass = 1,
        Dirt = 2,
        Stone = 3,
        Sand = 4,
        Snow = 5,
        Clay = 6,
        Bedrock = 7,
        CoalOre = 8,
        IronOre = 9,
        Gravel = 10
    }

    /// <summary>
    /// Camada Base do terreno suave: relevo 2D + cavernas 3D + material por bioma/profundidade.
    /// Funcao pura: nunca e salva, sempre recalculada.
    /// </summary>
    public static class SmoothTerrainField
    {
        public const float CaveFrequency = 0.038f;
        public const float CaveSecondaryFrequency = 0.091f;
        public const float CaveTopMargin = 3f;
        public const float CaveMaxDepth = 42f;
        public const float CaveEdgeScale = 3.2f;
        public const float BedrockHeight = 1.5f;

        /// <summary>
        /// Meio metro abaixo da altura inteira da coluna. Sem isso a superficie cairia exatamente
        /// sobre nos do lattice (densidade zero), gerando triangulos degenerados e quads dobrados.
        /// </summary>
        public const float SurfaceOffset = 0.5f;

        public static void CaveOffsets(uint seed, out float3 offsetA, out float3 offsetB)
        {
            float s = (seed & 0xFFFF) * 0.0137f + 17.3f;
            offsetA = new float3(s, s * 1.71f + 3.1f, s * 2.33f + 7.7f);
            offsetB = new float3(s * 3.11f + 1.3f, s * 0.73f + 11.9f, s * 1.37f + 5.3f);
        }

        /// <summary>
        /// Densidade base (positiva = solido) de um no do lattice a partir da altura da coluna.
        /// </summary>
        public static float DensityFromHeight(float height, float worldX, float worldY, float worldZ, float3 caveOffsetA, float3 caveOffsetB)
        {
            float density = height - SurfaceOffset - worldY;

            if (density > CaveTopMargin && worldY > 1f && density < CaveMaxDepth)
            {
                var p = new float3(worldX, worldY, worldZ);
                float n = noise.snoise((p + caveOffsetA) * CaveFrequency) * 0.74f
                        + noise.snoise((p + caveOffsetB) * CaveSecondaryFrequency) * 0.26f;
                // Mais fundo = tuneis mais largos.
                float threshold = math.lerp(0.60f, 0.32f, math.saturate((density - CaveTopMargin) / 34f));
                float caveSolid = (threshold - n) * CaveEdgeScale;
                density = math.min(density, caveSolid);
            }

            return density;
        }

        public static SmoothMaterial BaseMaterial(BiomeType biome, float height, float y)
        {
            if (y < BedrockHeight)
            {
                return SmoothMaterial.Bedrock;
            }

            float depth = height - y;
            if (depth > 3.2f)
            {
                return SmoothMaterial.Stone;
            }

            switch (biome)
            {
                case BiomeType.Beach:
                case BiomeType.Desert:
                    return SmoothMaterial.Sand;
                case BiomeType.Ocean:
                    return depth > 1.2f ? SmoothMaterial.Clay : SmoothMaterial.Sand;
                case BiomeType.Mountain:
                    if (y > 78f)
                    {
                        return SmoothMaterial.Snow;
                    }
                    return depth > 1.2f ? SmoothMaterial.Stone : SmoothMaterial.Gravel;
                case BiomeType.Snowfield:
                    return SmoothMaterial.Snow;
                default:
                    return depth > 1.1f ? SmoothMaterial.Dirt : SmoothMaterial.Grass;
            }
        }

        public static int TileFor(SmoothMaterial material)
        {
            switch (material)
            {
                case SmoothMaterial.Grass: return BlockTiles.GrassTop;
                case SmoothMaterial.Dirt: return BlockTiles.Dirt;
                case SmoothMaterial.Stone: return BlockTiles.Stone;
                case SmoothMaterial.Sand: return BlockTiles.Sand;
                case SmoothMaterial.Snow: return BlockTiles.Snow;
                case SmoothMaterial.Clay: return BlockTiles.Clay;
                case SmoothMaterial.Bedrock: return BlockTiles.Bedrock;
                case SmoothMaterial.CoalOre: return BlockTiles.CoalOre;
                case SmoothMaterial.IronOre: return BlockTiles.IronOre;
                case SmoothMaterial.Gravel: return BlockTiles.Gravel;
                default: return BlockTiles.Stone;
            }
        }
    }
}
