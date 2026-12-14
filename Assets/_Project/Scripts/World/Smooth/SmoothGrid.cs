using Unity.Mathematics;

namespace SimLife.World.Smooth
{
    /// <summary>
    /// Convencao de densidade: d &gt; 0 = solido, d &lt; 0 = ar. A superficie e o iso-nivel d = 0.
    /// Coordenadas de no (nx, ny, nz) sao inteiras no lattice: mundo = no * Spacing.
    /// </summary>
    public static class SmoothGrid
    {
        public const float Spacing = 0.5f;
        public const int CellsPerMeter = 2;

        public const int ChunkMetersX = VoxelChunk.SizeX;
        public const int ChunkMetersY = VoxelChunk.SizeY;
        public const int ChunkMetersZ = VoxelChunk.SizeZ;

        public const int CellsX = ChunkMetersX * CellsPerMeter;
        public const int CellsY = ChunkMetersY * CellsPerMeter;
        public const int CellsZ = ChunkMetersZ * CellsPerMeter;

        // Lattice de nos inclui uma camada extra de cada lado (-1 .. Cells) para as celulas de borda.
        public const int LatticeX = CellsX + 2;
        public const int LatticeY = CellsY + 2;
        public const int LatticeZ = CellsZ + 2;
        public const int LatticeVolume = LatticeX * LatticeY * LatticeZ;

        // Celulas computadas: -1 .. Size-1 em cada eixo (a camada -1 e o halo dos vizinhos).
        public const int CellCountX = CellsX + 1;
        public const int CellCountY = CellsY + 1;
        public const int CellCountZ = CellsZ + 1;
        public const int CellVolume = CellCountX * CellCountY * CellCountZ;

        public static int LatticeIndex(int li, int lj, int lk)
        {
            return (lj * LatticeZ + lk) * LatticeX + li;
        }

        public static int CellIndex(int ci, int cj, int ck)
        {
            return (cj * CellCountZ + ck) * CellCountX + ci;
        }

        /// <summary>Chunk dono canonico de um no global do lattice.</summary>
        public static ChunkCoord ChunkOfNode(int nodeX, int nodeZ)
        {
            return new ChunkCoord(FloorDiv(nodeX, CellsX), FloorDiv(nodeZ, CellsZ));
        }

        private static int FloorDiv(int value, int size)
        {
            return value >= 0 ? value / size : (value - size + 1) / size;
        }

        /// <summary>
        /// Indice do no no lattice de um chunk a partir da coordenada global de no (inteira).
        /// Retorna -1 se o no nao pertence ao lattice desse chunk.
        /// </summary>
        public static int WorldNodeToLattice(ChunkCoord coord, int nodeX, int nodeY, int nodeZ)
        {
            int li = nodeX - coord.X * CellsX + 1;
            int lj = nodeY + 1;
            int lk = nodeZ - coord.Z * CellsZ + 1;

            if ((uint)li >= LatticeX || (uint)lj >= LatticeY || (uint)lk >= LatticeZ)
            {
                return -1;
            }

            return LatticeIndex(li, lj, lk);
        }

        public static void LatticeToWorld(ChunkCoord coord, int index, out int nodeX, out int nodeY, out int nodeZ)
        {
            int li = index % LatticeX;
            int rest = index / LatticeX;
            int lk = rest % LatticeZ;
            int lj = rest / LatticeZ;

            nodeX = coord.X * CellsX + li - 1;
            nodeY = lj - 1;
            nodeZ = coord.Z * CellsZ + lk - 1;
        }
    }
}
