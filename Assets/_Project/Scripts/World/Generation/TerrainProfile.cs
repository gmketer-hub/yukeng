namespace SimLife.World.Generation
{
    public enum BiomeType : byte
    {
        Ocean = 0,
        Beach = 1,
        Desert = 2,
        Plains = 3,
        Forest = 4,
        Mountain = 5,
        Snowfield = 6
    }

    public struct TerrainProfile
    {
        public uint Seed;
        public int SeaLevel;
        public double BaseHeight;
        public double HillAmplitude;
        public double MountainAmplitude;
        public double MountainCoverage;
        public double LakeChance;
        public double LakeDepth;
        public double ForestDensity;
        public double CoalChance;
        public double IronChance;
        public int TreeMaxTrunk;
    }
}
