using System;
using System.Collections.Generic;
using System.IO;
using SimLife.World.Generation;
using Unity.Collections;
using Unity.Mathematics;

namespace SimLife.World.Smooth
{
    public struct TerrainDelta
    {
        /// <summary>Indice no lattice do chunk (SmoothGrid.LatticeIndex).</summary>
        public int Index;

        /// <summary>Densidade absoluta do no (substitui a base).</summary>
        public float Density;

        /// <summary>Override de material suave (0 = usa o material base).</summary>
        public byte Material;
    }

    /// <summary>
    /// Camada de Edicoes: unico estado persistido do terreno. Guarda apenas os nos alterados
    /// (densidade + material) por chunk; a base continua sendo a funcao pura da seed.
    /// Nos de borda sao espelhados nos chunks vizinhos que compartilham o mesmo no do lattice.
    /// </summary>
    public sealed class TerrainEdits
    {
        private sealed class ChunkEdits
        {
            public readonly Dictionary<int, TerrainDelta> Nodes = new Dictionary<int, TerrainDelta>();
        }

        private const int Magic = 0x45544C53; // SLTE
        private const int Version = 2; // 2: lattice de 0.5 m
        private const float PruneEpsilon = 0.0005f;

        private readonly Dictionary<ChunkCoord, ChunkEdits> _chunks = new Dictionary<ChunkCoord, ChunkEdits>();
        private readonly TerrainShape _shape;
        private readonly float3 _caveA;
        private readonly float3 _caveB;
        private readonly List<ChunkCoord> _dirty = new List<ChunkCoord>();
        private readonly HashSet<ChunkCoord> _dirtySet = new HashSet<ChunkCoord>();
        private readonly Dictionary<long, float> _heightCache = new Dictionary<long, float>();
        private readonly List<ChunkCoord> _candidates = new List<ChunkCoord>(4);

        public TerrainEdits(TerrainProfile profile)
        {
            _shape = new TerrainShape { Profile = profile };
            SmoothTerrainField.CaveOffsets(profile.Seed, out _caveA, out _caveB);
        }

        public int EditedChunkCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<ChunkCoord, ChunkEdits> pair in _chunks)
                {
                    if (pair.Value.Nodes.Count > 0)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public int EditedNodeCount
        {
            get
            {
                int count = 0;
                foreach (KeyValuePair<ChunkCoord, ChunkEdits> pair in _chunks)
                {
                    count += pair.Value.Nodes.Count;
                }
                return count;
            }
        }

        /// <summary>Altura base continua (metros) da coluna na coordenada de mundo inteira.</summary>
        public float Height(int worldX, int worldZ)
        {
            return HeightNode(worldX * SmoothGrid.CellsPerMeter, worldZ * SmoothGrid.CellsPerMeter);
        }

        private float HeightNode(int nodeX, int nodeZ)
        {
            long key = ((long)nodeX << 32) | (uint)nodeZ;
            if (!_heightCache.TryGetValue(key, out float height))
            {
                height = _shape.SurfaceHeightF(nodeX * SmoothGrid.Spacing, nodeZ * SmoothGrid.Spacing);
                _heightCache[key] = height;
            }
            return height;
        }

        public float BaseDensityNode(int nodeX, int nodeY, int nodeZ)
        {
            float height = HeightNode(nodeX, nodeZ);
            return SmoothTerrainField.DensityFromHeight(
                height, nodeX * SmoothGrid.Spacing, nodeY * SmoothGrid.Spacing, nodeZ * SmoothGrid.Spacing, _caveA, _caveB);
        }

        /// <summary>Densidade atual (base + edicoes) de um no do lattice (coordenada global de no).</summary>
        public float CurrentDensity(int nodeX, int nodeY, int nodeZ)
        {
            ChunkCoord coord = SmoothGrid.ChunkOfNode(nodeX, nodeZ);
            int index = SmoothGrid.WorldNodeToLattice(coord, nodeX, nodeY, nodeZ);
            if (index >= 0 && _chunks.TryGetValue(coord, out ChunkEdits edits) &&
                edits.Nodes.TryGetValue(index, out TerrainDelta delta))
            {
                return delta.Density;
            }

            return BaseDensityNode(nodeX, nodeY, nodeZ);
        }

        public bool HasEdits(ChunkCoord coord)
        {
            return _chunks.TryGetValue(coord, out ChunkEdits edits) && edits.Nodes.Count > 0;
        }

        /// <summary>
        /// Aplica uma operacao e devolve os chunks cuja malha precisa ser refeita.
        /// </summary>
        public List<ChunkCoord> ApplyOp(in TerrainOp op)
        {
            _dirty.Clear();
            _dirtySet.Clear();
            _heightCache.Clear();

            TerrainOpMath.ComputeBounds(in op, out float3 min, out float3 max);

            const float Spacing = SmoothGrid.Spacing;
            int minNX = (int)Math.Floor(min.x / Spacing);
            int maxNX = (int)Math.Ceiling(max.x / Spacing);
            int minNZ = (int)Math.Floor(min.z / Spacing);
            int maxNZ = (int)Math.Ceiling(max.z / Spacing);
            int minNY = Math.Max((int)Math.Floor(min.y / Spacing), -1);
            int maxNY = Math.Min((int)Math.Ceiling(max.y / Spacing), SmoothGrid.CellsY);

            if (minNX > maxNX || minNZ > maxNZ || minNY > maxNY)
            {
                return _dirty;
            }

            bool isPaint = op.Type == OpType.Paint;
            bool isSmooth = op.Type == OpType.Smooth;

            for (int ny = minNY; ny <= maxNY; ny++)
            {
                for (int nz = minNZ; nz <= maxNZ; nz++)
                {
                    for (int nx = minNX; nx <= maxNX; nx++)
                    {
                        var p = new float3(nx * Spacing, ny * Spacing, nz * Spacing);
                        float sdf = TerrainOpMath.Sdf(in op, p);

                        byte curMaterial = 0;
                        float curDensity;
                        ReadCanonical(nx, ny, nz, out curDensity, out curMaterial);

                        float newDensity = curDensity;
                        byte newMaterial = curMaterial;

                        if (isPaint)
                        {
                            if (sdf > 0f || op.Material == 0)
                            {
                                continue;
                            }
                            newMaterial = op.Material;
                        }
                        else
                        {
                            if (isSmooth)
                            {
                                // Fora da forma nem precisa gastar amostras de vizinhos.
                                if (TerrainOpMath.Weight(in op, p) <= 0f)
                                {
                                    continue;
                                }
                            }

                            float blur = 0f;
                            if (isSmooth)
                            {
                                blur = (
                                    CurrentDensity(nx - 1, ny, nz) + CurrentDensity(nx + 1, ny, nz) +
                                    CurrentDensity(nx, ny - 1, nz) + CurrentDensity(nx, ny + 1, nz) +
                                    CurrentDensity(nx, ny, nz - 1) + CurrentDensity(nx, ny, nz + 1)) * (1f / 6f);
                            }

                            newDensity = TerrainOpMath.Apply(in op, p, curDensity, blur);
                        }

                        if (newDensity == curDensity && newMaterial == curMaterial)
                        {
                            continue;
                        }

                        float baseDensity = BaseDensityNode(nx, ny, nz);
                        bool prune = math.abs(newDensity - baseDensity) < PruneEpsilon && newMaterial == 0;
                        Commit(nx, ny, nz, newDensity, newMaterial, prune);
                    }
                }
            }

            return _dirty;
        }

        private void ReadCanonical(int nodeX, int nodeY, int nodeZ, out float density, out byte material)
        {
            ChunkCoord coord = SmoothGrid.ChunkOfNode(nodeX, nodeZ);
            int index = SmoothGrid.WorldNodeToLattice(coord, nodeX, nodeY, nodeZ);

            if (index >= 0 && _chunks.TryGetValue(coord, out ChunkEdits edits) &&
                edits.Nodes.TryGetValue(index, out TerrainDelta delta))
            {
                density = delta.Density;
                material = delta.Material;
                return;
            }

            density = BaseDensityNode(nodeX, nodeY, nodeZ);
            material = 0;
        }

        private void CollectCandidates(int nodeX, int nodeZ)
        {
            _candidates.Clear();

            ChunkCoord owner = SmoothGrid.ChunkOfNode(nodeX, nodeZ);
            int rx = nodeX - owner.X * SmoothGrid.CellsX;
            int rz = nodeZ - owner.Z * SmoothGrid.CellsZ;

            int xExtra = int.MinValue;
            int zExtra = int.MinValue;
            if (rx == 0) xExtra = owner.X - 1;
            else if (rx == SmoothGrid.CellsX - 1) xExtra = owner.X + 1;

            if (rz == 0) zExtra = owner.Z - 1;
            else if (rz == SmoothGrid.CellsZ - 1) zExtra = owner.Z + 1;

            _candidates.Add(owner);
            if (xExtra != int.MinValue)
            {
                _candidates.Add(new ChunkCoord(xExtra, owner.Z));
            }
            if (zExtra != int.MinValue)
            {
                _candidates.Add(new ChunkCoord(owner.X, zExtra));
            }
            if (xExtra != int.MinValue && zExtra != int.MinValue)
            {
                _candidates.Add(new ChunkCoord(xExtra, zExtra));
            }
        }

        private void Commit(int nodeX, int nodeY, int nodeZ, float density, byte material, bool prune)
        {
            CollectCandidates(nodeX, nodeZ);

            for (int i = 0; i < _candidates.Count; i++)
            {
                ChunkCoord coord = _candidates[i];
                int index = SmoothGrid.WorldNodeToLattice(coord, nodeX, nodeY, nodeZ);
                if (index < 0)
                {
                    continue;
                }

                _chunks.TryGetValue(coord, out ChunkEdits edits);

                if (prune)
                {
                    if (edits != null && edits.Nodes.Remove(index))
                    {
                        MarkDirty(coord);
                    }
                    continue;
                }

                var delta = new TerrainDelta { Index = index, Density = density, Material = material };

                if (edits != null && edits.Nodes.TryGetValue(index, out TerrainDelta old) &&
                    old.Density == density && old.Material == material)
                {
                    continue;
                }

                if (edits == null)
                {
                    edits = new ChunkEdits();
                    _chunks[coord] = edits;
                }

                edits.Nodes[index] = delta;
                MarkDirty(coord);
            }
        }

        private void MarkDirty(ChunkCoord coord)
        {
            if (_dirtySet.Add(coord))
            {
                _dirty.Add(coord);
            }
        }

        /// <summary>Snapshot ordenado por indice para a job de malha.</summary>
        public NativeArray<TerrainDelta> GetDeltas(ChunkCoord coord, Allocator allocator, out bool hasMaterial)
        {
            hasMaterial = false;

            if (!_chunks.TryGetValue(coord, out ChunkEdits edits) || edits.Nodes.Count == 0)
            {
                return new NativeArray<TerrainDelta>(0, allocator);
            }

            var list = new List<TerrainDelta>(edits.Nodes.Values);
            list.Sort((a, b) => a.Index.CompareTo(b.Index));

            var result = new NativeArray<TerrainDelta>(list.Count, allocator, NativeArrayOptions.UninitializedMemory);
            for (int i = 0; i < list.Count; i++)
            {
                result[i] = list[i];
                if (list[i].Material != 0)
                {
                    hasMaterial = true;
                }
            }

            return result;
        }

        public void Clear()
        {
            _chunks.Clear();
            _heightCache.Clear();
        }

        public bool Save(string path)
        {
            try
            {
                string directory = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                int chunkCount = 0;
                foreach (KeyValuePair<ChunkCoord, ChunkEdits> pair in _chunks)
                {
                    if (pair.Value.Nodes.Count > 0)
                    {
                        chunkCount++;
                    }
                }

                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(Magic);
                    writer.Write(Version);
                    writer.Write(chunkCount);

                    foreach (KeyValuePair<ChunkCoord, ChunkEdits> pair in _chunks)
                    {
                        ChunkEdits edits = pair.Value;
                        if (edits.Nodes.Count == 0)
                        {
                            continue;
                        }

                        writer.Write(pair.Key.X);
                        writer.Write(pair.Key.Z);

                        var list = new List<TerrainDelta>(edits.Nodes.Values);
                        list.Sort((a, b) => a.Index.CompareTo(b.Index));

                        writer.Write(list.Count);
                        for (int i = 0; i < list.Count; i++)
                        {
                            TerrainDelta delta = list[i];
                            writer.Write(delta.Index);
                            writer.Write(delta.Density);
                            writer.Write(delta.Material);
                        }
                    }
                }

                return true;
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogWarning("[SimLife] Falha ao salvar edicoes do terreno: " + exception.Message);
                return false;
            }
        }

        public bool Load(string path)
        {
            if (!File.Exists(path))
            {
                return false;
            }

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read))
                using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version)
                    {
                        return false;
                    }

                    int chunkCount = reader.ReadInt32();
                    if (chunkCount < 0 || chunkCount > 1000000)
                    {
                        return false;
                    }

                    _chunks.Clear();

                    for (int c = 0; c < chunkCount; c++)
                    {
                        int x = reader.ReadInt32();
                        int z = reader.ReadInt32();
                        int count = reader.ReadInt32();

                        if (count <= 0 || count > SmoothGrid.LatticeVolume)
                        {
                            return false;
                        }

                        var edits = new ChunkEdits();
                        for (int i = 0; i < count; i++)
                        {
                            var delta = new TerrainDelta
                            {
                                Index = reader.ReadInt32(),
                                Density = reader.ReadSingle(),
                                Material = reader.ReadByte()
                            };

                            if ((uint)delta.Index >= SmoothGrid.LatticeVolume)
                            {
                                return false;
                            }

                            edits.Nodes[delta.Index] = delta;
                        }

                        _chunks[new ChunkCoord(x, z)] = edits;
                    }
                }

                _heightCache.Clear();
                return true;
            }
            catch (Exception exception)
            {
                UnityEngine.Debug.LogWarning("[SimLife] Falha ao carregar edicoes do terreno: " + exception.Message);
                return false;
            }
        }
    }
}
