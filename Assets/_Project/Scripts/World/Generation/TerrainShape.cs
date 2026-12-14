using Unity.Mathematics;

namespace SimLife.World.Generation
{
    /// <summary>
    /// Relevo analitico puro: mesma formula para o caminho de cubos e para o terreno suave.
    /// </summary>
    public struct TerrainShape
    {
        public TerrainProfile Profile;

        private uint ContinentSeed => 0x51A7 ^ Profile.Seed;
        private uint HillSeed => 0x2C91 ^ Profile.Seed;
        private uint RidgeSeed => 0x7F3D ^ Profile.Seed;
        private uint MountainMaskSeed => 0x41B5 ^ Profile.Seed;
        private uint LakeSeed => 0x6E29 ^ Profile.Seed;
        private uint TempSeed => 0x3D77 ^ Profile.Seed;
        private uint HumiditySeed => 0x9B41 ^ Profile.Seed;

        public int SurfaceHeight(int worldX, int worldZ)
        {
            float height = SurfaceHeightF(worldX, worldZ);
            return math.clamp((int)math.round(height), 1, VoxelChunk.SizeY - 18);
        }

        /// <summary>Altura continua (sem arredondar/limitar a inteiro) usada pelo terreno suave.</summary>
        public float SurfaceHeightF(float worldX, float worldZ)
        {
            double2 point = new double2(worldX, worldZ);

            double continent = TerrainNoise.Fbm(point * 0.0012, ContinentSeed, 4, 2.0, 0.5);
            double hills = TerrainNoise.Fbm(point * 0.0063, HillSeed, 4, 2.0, 0.5);
            double ridge = 1.0 - math.abs(TerrainNoise.Fbm(point * 0.0027, RidgeSeed, 3, 2.0, 0.5));
            double mask = math.clamp(TerrainNoise.Fbm(point * 0.0009, MountainMaskSeed, 2, 2.0, 0.5) * 2.0 - Profile.MountainCoverage * 2.0, 0.0, 1.0);

            double height = Profile.BaseHeight
                + continent * 12.0
                + hills * Profile.HillAmplitude
                + ridge * mask * Profile.MountainAmplitude;

            double lake = TerrainNoise.Fbm(point * 0.0041, LakeSeed, 2, 2.0, 0.5);
            if (lake > 1.0 - Profile.LakeChance)
            {
                height -= Profile.LakeDepth;
            }

            return (float)math.clamp(height, 1.0, (double)(VoxelChunk.SizeY - 18));
        }

        public BiomeType BiomeAt(int worldX, int worldZ, int surface)
        {
            double2 point = new double2(worldX, worldZ);
            double temp = TerrainNoise.Fbm(point * 0.0016, TempSeed, 3, 2.0, 0.5);
            double humidity = TerrainNoise.Fbm(point * 0.0029, HumiditySeed, 3, 2.0, 0.5);

            if (surface < Profile.SeaLevel - 1)
            {
                return BiomeType.Ocean;
            }

            if (surface <= Profile.SeaLevel + 1)
            {
                return BiomeType.Beach;
            }

            if (temp < -0.42)
            {
                return BiomeType.Snowfield;
            }

            if (surface > 66)
            {
                return BiomeType.Mountain;
            }

            if (temp > 0.36 && humidity < 0.02)
            {
                return BiomeType.Desert;
            }

            return humidity > 0.24 ? BiomeType.Forest : BiomeType.Plains;
        }
    }
}
