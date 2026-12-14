using SimLife.World.Generation;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;

namespace SimLife.World.Smooth
{
    /// <summary>
    /// Mesher Surface Nets (sem tabelas) com uma camada de halo para fechar emendas entre chunks.
    /// Cada chunk e independente: densidade = funcao pura (altura 2D + cavernas 3D) + deltas do chunk.
    /// Saida: 4 vertices por quad (UV no atlas por quad + material em uv1.x) para reaproveitar o material atual.
    /// Quads vizinhos de uma face em xadrez "pinçada" recebem vertices W extras e viram poligonos.
    /// </summary>
    [BurstCompile]
    public struct ChunkSmoothMeshJob : IJob
    {
        public const float TileMeters = 2f;

        public TerrainProfile Profile;
        public float3 CaveOffsetA;
        public float3 CaveOffsetB;
        public int OriginX;
        public int OriginZ;
        public int SeaLevel;
        public float TileInset;

        [ReadOnly] public NativeArray<TerrainDelta> Deltas;
        public int DeltaCount;
        public byte UseLatticeMaterial;

        public SmoothMeshBuffers Buffers;

        /// <summary>[0]=vertices de celula [1]=quads [2]=quads sem celula [3]=quads de agua</summary>
        public NativeArray<int> Counters;

        private struct PinchFace
        {
            public int CellA;
            public int CellB;
            public int Key0;
            public int Key1;
            public int Key2;
            public int Key3;
            public int W0;
            public int W1;
            public int W2;
            public int W3;
        }

        private struct TempBuffers
        {
            public NativeArray<float> Lattice;
            public NativeArray<byte> LatticeMat;
            public NativeArray<float> Columns;
            public NativeArray<byte> Biomes;
            public NativeArray<int> CellVertex;
            public NativeArray<int> CellSplitBase;
            public NativeList<int> SplitEdgeVerts;
            public NativeArray<float3> VertPos;
            public NativeArray<float3> VertNorm;
            public NativeArray<byte> VertMat;
            public NativeList<PinchFace> PinchFaces;
            public int MaxCj;

            public void Dispose()
            {
                if (Lattice.IsCreated) Lattice.Dispose();
                if (LatticeMat.IsCreated) LatticeMat.Dispose();
                if (Columns.IsCreated) Columns.Dispose();
                if (Biomes.IsCreated) Biomes.Dispose();
                if (CellVertex.IsCreated) CellVertex.Dispose();
                if (CellSplitBase.IsCreated) CellSplitBase.Dispose();
                if (SplitEdgeVerts.IsCreated) SplitEdgeVerts.Dispose();
                if (VertPos.IsCreated) VertPos.Dispose();
                if (VertNorm.IsCreated) VertNorm.Dispose();
                if (VertMat.IsCreated) VertMat.Dispose();
                if (PinchFaces.IsCreated) PinchFaces.Dispose();
            }
        }

        private uint OreSeed => 0x1F0D ^ Profile.Seed;
        private int OriginNX => OriginX * SmoothGrid.CellsPerMeter;
        private int OriginNZ => OriginZ * SmoothGrid.CellsPerMeter;

        public void Execute()
        {
            Buffers.Clear();
            Counters[0] = 0;
            Counters[1] = 0;
            Counters[2] = 0;
            Counters[3] = 0;

            var tmp = new TempBuffers();
            FillLattice(ref tmp);
            BuildCellVertices(ref tmp);
            BuildPinchFaces(ref tmp);
            EmitQuads(ref tmp);
            ClampFoldNormals();
            EmitWater(ref tmp);
            tmp.Dispose();
        }

        private void FillLattice(ref TempBuffers tmp)
        {
            const int LX = SmoothGrid.LatticeX;
            const int LY = SmoothGrid.LatticeY;
            const int LZ = SmoothGrid.LatticeZ;
            const float Spacing = SmoothGrid.Spacing;

            tmp.Columns = new NativeArray<float>(LX * LZ, Allocator.Temp);
            tmp.Biomes = new NativeArray<byte>(LX * LZ, Allocator.Temp);

            int originNX = OriginNX;
            int originNZ = OriginNZ;
            var shape = new TerrainShape { Profile = Profile };
            for (int lk = 0; lk < LZ; lk++)
            {
                float wz = (originNZ + lk - 1) * Spacing;
                for (int li = 0; li < LX; li++)
                {
                    float wx = (originNX + li - 1) * Spacing;
                    float height = shape.SurfaceHeightF(wx, wz);
                    tmp.Columns[lk * LX + li] = height;
                    tmp.Biomes[lk * LX + li] = (byte)shape.BiomeAt((int)math.round(wx), (int)math.round(wz), (int)math.round(height));
                }
            }

            tmp.Lattice = new NativeArray<float>(SmoothGrid.LatticeVolume, Allocator.Temp);
            if (UseLatticeMaterial != 0)
            {
                tmp.LatticeMat = new NativeArray<byte>(SmoothGrid.LatticeVolume, Allocator.Temp);
            }

            int delta = 0;
            int index = 0;
            for (int lj = 0; lj < LY; lj++)
            {
                float wy = (lj - 1) * Spacing;
                for (int lk = 0; lk < LZ; lk++)
                {
                    float wz = (originNZ + lk - 1) * Spacing;
                    for (int li = 0; li < LX; li++, index++)
                    {
                        float wx = (originNX + li - 1) * Spacing;
                        float height = tmp.Columns[lk * LX + li];
                        float raw = height - SmoothTerrainField.SurfaceOffset - wy;
                        float density;

                        // Cavernas so existem entre a margem da superficie e a profundidade maxima:
                        // acima e ar puro, abaixo e solido puro (economiza ruido 3D).
                        if (wy > 1f && raw > SmoothTerrainField.CaveTopMargin && raw < SmoothTerrainField.CaveMaxDepth)
                        {
                            density = SmoothTerrainField.DensityFromHeight(height, wx, wy, wz, CaveOffsetA, CaveOffsetB);
                        }
                        else
                        {
                            density = raw;
                        }

                        if (delta < DeltaCount && Deltas[delta].Index == index)
                        {
                            density = Deltas[delta].Density;
                            if (tmp.LatticeMat.IsCreated)
                            {
                                tmp.LatticeMat[index] = Deltas[delta].Material;
                            }
                            delta++;
                        }

                        tmp.Lattice[index] = density;
                    }
                }
            }
        }

        private int ComputeMaxCj(ref TempBuffers tmp)
        {
            const int LX = SmoothGrid.LatticeX;
            const int LZ = SmoothGrid.LatticeZ;

            float maxHeight = 0f;
            for (int i = 0; i < tmp.Columns.Length; i++)
            {
                if (tmp.Columns[i] > maxHeight)
                {
                    maxHeight = tmp.Columns[i];
                }
            }

            // Deltas de aterro podem subir acima do relevo base; o limite de celulas acompanha.
            for (int d = 0; d < DeltaCount; d++)
            {
                if (Deltas[d].Density > 0f)
                {
                    int lj = Deltas[d].Index / (LX * LZ);
                    float nodeY = (lj - 1) * SmoothGrid.Spacing;
                    if (nodeY > maxHeight)
                    {
                        maxHeight = nodeY;
                    }
                }
            }

            tmp.MaxCj = math.min(SmoothGrid.CellCountY - 1, (int)(maxHeight * SmoothGrid.CellsPerMeter) + 2);
            return tmp.MaxCj;
        }

        private void BuildCellVertices(ref TempBuffers tmp)
        {
            const int CCX = SmoothGrid.CellCountX;
            const int CCZ = SmoothGrid.CellCountZ;
            const int LX = SmoothGrid.LatticeX;
            const int LZ = SmoothGrid.LatticeZ;
            const int SX = 1;
            const int SZ = LX;
            const int SY = LX * LZ;

            int maxCj = ComputeMaxCj(ref tmp);

            tmp.CellVertex = new NativeArray<int>(SmoothGrid.CellVolume, Allocator.Temp);
            tmp.CellSplitBase = new NativeArray<int>(SmoothGrid.CellVolume, Allocator.Temp);
            for (int i = 0; i < tmp.CellVertex.Length; i++)
            {
                tmp.CellVertex[i] = -1;
                tmp.CellSplitBase[i] = -1;
            }
            tmp.SplitEdgeVerts = new NativeList<int>(64, Allocator.Temp);

            tmp.VertPos = new NativeArray<float3>(SmoothGrid.CellVolume, Allocator.Temp);
            tmp.VertNorm = new NativeArray<float3>(SmoothGrid.CellVolume, Allocator.Temp);
            tmp.VertMat = new NativeArray<byte>(SmoothGrid.CellVolume, Allocator.Temp);

            var dens = new NativeArray<float>(8, Allocator.Temp);
            var parent = new NativeArray<int>(12, Allocator.Temp);
            var edgeToCross = new NativeArray<int>(12, Allocator.Temp);
            var crossEdge = new NativeArray<int>(12, Allocator.Temp);
            var crossPos = new NativeArray<float3>(12, Allocator.Temp);
            var compOfCross = new NativeArray<int>(12, Allocator.Temp);
            var compOfRoot = new NativeArray<int>(12, Allocator.Temp);
            var compSum = new NativeArray<float3>(12, Allocator.Temp);
            var compCount = new NativeArray<int>(12, Allocator.Temp);
            var compVertex = new NativeArray<int>(12, Allocator.Temp);

            int vertexCount = 0;

            for (int cj = 0; cj <= maxCj; cj++)
            {
                float cellY = cj - 1;
                for (int ck = 0; ck < CCZ; ck++)
                {
                    float cellZ = ck - 1;
                    for (int ci = 0; ci < CCX; ci++)
                    {
                        int i000 = (cj * LZ + ck) * LX + ci;
                        float ld0 = tmp.Lattice[i000];
                        float ld1 = tmp.Lattice[i000 + SX];
                        float ld2 = tmp.Lattice[i000 + SZ];
                        float ld3 = tmp.Lattice[i000 + SX + SZ];
                        float ld4 = tmp.Lattice[i000 + SY];
                        float ld5 = tmp.Lattice[i000 + SX + SY];
                        float ld6 = tmp.Lattice[i000 + SZ + SY];
                        float ld7 = tmp.Lattice[i000 + SX + SZ + SY];

                        // Canto k = x + 2*y + 4*z: k0=000, k1=100, k2=010, k3=110, k4=001, k5=101, k6=011, k7=111.
                        dens[0] = ld0; dens[1] = ld1; dens[2] = ld4; dens[3] = ld5;
                        dens[4] = ld2; dens[5] = ld3; dens[6] = ld6; dens[7] = ld7;

                        int mask = 0;
                        for (int k = 0; k < 8; k++)
                        {
                            if (dens[k] > 0f) mask |= 1 << k;
                        }

                        if (mask == 0 || mask == 255)
                        {
                            continue;
                        }

                        // Cruzamentos da superficie nas 12 arestas. Cada celula pode ter mais de um
                        // vertice quando o padrao xadrez separa a superficie em componentes conexas.
                        int count = 0;
                        for (int e = 0; e < 3; e++)
                        {
                            for (int slot = 0; slot < 4; slot++)
                            {
                                int ca = CornerFromSlot(e, slot);
                                int cb = ca | (1 << e);
                                float da = dens[ca];
                                float db = dens[cb];
                                int ec = e * 4 + slot;
                                if ((da > 0f) == (db > 0f))
                                {
                                    edgeToCross[ec] = -1;
                                    continue;
                                }

                                float t = math.abs(da - db) > 1e-12f ? da / (da - db) : 0.5f;
                                var pa = new float3(ca & 1, (ca >> 1) & 1, (ca >> 2) & 1);
                                float tx = e == 0 ? t : 0f;
                                float ty = e == 1 ? t : 0f;
                                float tz = e == 2 ? t : 0f;
                                edgeToCross[ec] = count;
                                crossEdge[count] = ec;
                                crossPos[count] = pa + new float3(tx, ty, tz);
                                parent[count] = count;
                                count++;
                            }
                        }

                        // Conecta cruzamentos dentro de cada uma das 6 faces do cubo.
                        for (int a = 0; a < 3; a++)
                        {
                            int bitA = 1 << a;
                            int bitB = 1 << ((a + 1) % 3);
                            int bitC = 1 << ((a + 2) % 3);
                            for (int side = 0; side < 2; side++)
                            {
                                int baseCorner = side == 0 ? 0 : bitA;
                                int k0 = baseCorner;
                                int k1 = baseCorner | bitB;
                                int k2 = baseCorner | bitB | bitC;
                                int k3 = baseCorner | bitC;
                                int f0 = edgeToCross[EdgeIndexOf(k0, k1)];
                                int f1 = edgeToCross[EdgeIndexOf(k1, k2)];
                                int f2 = edgeToCross[EdgeIndexOf(k2, k3)];
                                int f3 = edgeToCross[EdgeIndexOf(k3, k0)];
                                int faceCrossings = (f0 >= 0 ? 1 : 0) + (f1 >= 0 ? 1 : 0) + (f2 >= 0 ? 1 : 0) + (f3 >= 0 ? 1 : 0);

                                if (faceCrossings == 2)
                                {
                                    int first = f0 >= 0 ? f0 : (f1 >= 0 ? f1 : (f2 >= 0 ? f2 : f3));
                                    int second = f3 >= 0 && f3 != first ? f3 : (f2 >= 0 && f2 != first ? f2 : (f1 >= 0 && f1 != first ? f1 : f0));
                                    UnionRoots(parent, first, second);
                                }
                                else if (faceCrossings == 4)
                                {
                                    // Face em xadrez: o sinal do centro decide; o contorno envolve os cantos
                                    // de sinal oposto ao centro (os outros dois ficam ligados pelo miolo).
                                    bool centerSolid = dens[k0] + dens[k1] + dens[k2] + dens[k3] > 0f;
                                    if ((dens[k0] > 0f) != centerSolid) UnionRoots(parent, f3, f0);
                                    if ((dens[k1] > 0f) != centerSolid) UnionRoots(parent, f0, f1);
                                    if ((dens[k2] > 0f) != centerSolid) UnionRoots(parent, f1, f2);
                                    if ((dens[k3] > 0f) != centerSolid) UnionRoots(parent, f2, f3);
                                }
                            }
                        }

                        for (int k = 0; k < 12; k++)
                        {
                            compOfRoot[k] = -1;
                        }

                        int comps = 0;
                        for (int k = 0; k < count; k++)
                        {
                            int r = FindRoot(parent, k);
                            int comp = compOfRoot[r];
                            if (comp < 0)
                            {
                                comp = comps++;
                                compOfRoot[r] = comp;
                                compSum[comp] = float3.zero;
                                compCount[comp] = 0;
                            }
                            compOfCross[k] = comp;
                            compSum[comp] += crossPos[k];
                            compCount[comp] += 1;
                        }

                        // Gradiente medio da celula aponta para o solido; a normal externa e o oposto.
                        float gx = (ld1 - ld0) + (ld3 - ld2) + (ld5 - ld4) + (ld7 - ld6);
                        float gy = (ld4 - ld0) + (ld5 - ld1) + (ld6 - ld2) + (ld7 - ld3);
                        float gz = (ld2 - ld0) + (ld3 - ld1) + (ld6 - ld4) + (ld7 - ld5);
                        var normal = new float3(-gx, -gy, -gz);
                        float lengthSq = math.dot(normal, normal);
                        normal = lengthSq > 1e-12f ? normal * math.rsqrt(lengthSq) : new float3(0f, 1f, 0f);

                        int firstVertex = vertexCount;
                        for (int comp = 0; comp < comps; comp++)
                        {
                            // Margem interna evita vertice colado no canto da celula (superficie tangente a um no
                            // do lattice gera quads coincidentes/nao-manifold). O miolo da celula nao muda.
                            float3 offset = math.clamp(compSum[comp] * (1f / compCount[comp]), 0.05f, 0.95f);
                            float3 localCell = new float3(ci - 1f, cellY, cellZ) + offset;

                            byte material = PickMaterial(ci, cj, ck, localCell, i000, SX, SZ, SY, ref tmp);

                            compVertex[comp] = vertexCount;
                            tmp.VertPos[vertexCount] = localCell * SmoothGrid.Spacing;
                            tmp.VertNorm[vertexCount] = normal;
                            tmp.VertMat[vertexCount] = material;
                            vertexCount++;
                        }

                        int cellIndex = (cj * CCZ + ck) * CCX + ci;
                        if (comps == 1)
                        {
                            tmp.CellVertex[cellIndex] = firstVertex;
                        }
                        else
                        {
                            int splitBase = tmp.SplitEdgeVerts.Length;
                            for (int k = 0; k < 12; k++)
                            {
                                tmp.SplitEdgeVerts.Add(-1);
                            }
                            for (int k = 0; k < count; k++)
                            {
                                tmp.SplitEdgeVerts[splitBase + crossEdge[k]] = compVertex[compOfCross[k]];
                            }
                            tmp.CellSplitBase[cellIndex] = splitBase;
                        }
                    }
                }
            }

            Counters[0] = vertexCount;
        }

        // Faces em xadrez entre duas celulas cujos 4 cruzamentos viram um unico vertice em cada
        // celula geram 4 arestas duplicadas (vX,vY) na malha dual. Para cada arco do contorno
        // (em volta de um dos cantos opostos), insere um vertice W na face e as quads dessa aresta
        // passam a usar vX-W-vY. Os vertices das celulas nao mudam, entao as emendas entre chunks
        // continuam identicas.
        private void BuildPinchFaces(ref TempBuffers tmp)
        {
            const int CCX = SmoothGrid.CellCountX;
            const int CCZ = SmoothGrid.CellCountZ;
            const int LX = SmoothGrid.LatticeX;
            const int LZ = SmoothGrid.LatticeZ;
            const int SX = 1;
            const int SZ = LX;
            const int SY = LX * LZ;
            const float Spacing = SmoothGrid.Spacing;

            tmp.PinchFaces = new NativeList<PinchFace>(16, Allocator.Temp);

            int vertexCount = Counters[0];
            int maxCj = tmp.MaxCj;
            var dens = new NativeArray<float>(8, Allocator.Temp);

            for (int cj = 0; cj <= maxCj; cj++)
            {
                for (int ck = 0; ck < CCZ; ck++)
                {
                    for (int ci = 0; ci < CCX; ci++)
                    {
                        int i000 = (cj * LZ + ck) * LX + ci;
                        dens[0] = tmp.Lattice[i000];
                        dens[1] = tmp.Lattice[i000 + SX];
                        dens[2] = tmp.Lattice[i000 + SY];
                        dens[3] = tmp.Lattice[i000 + SX + SY];
                        dens[4] = tmp.Lattice[i000 + SZ];
                        dens[5] = tmp.Lattice[i000 + SX + SZ];
                        dens[6] = tmp.Lattice[i000 + SZ + SY];
                        dens[7] = tmp.Lattice[i000 + SX + SZ + SY];

                        int mask = 0;
                        for (int k = 0; k < 8; k++)
                        {
                            if (dens[k] > 0f) mask |= 1 << k;
                        }

                        if (mask == 0 || mask == 255)
                        {
                            continue;
                        }

                        int cellIndexA = (cj * CCZ + ck) * CCX + ci;

                        for (int a = 0; a < 3; a++)
                        {
                            int nci = ci + (a == 0 ? 1 : 0);
                            int ncj = cj + (a == 1 ? 1 : 0);
                            int nck = ck + (a == 2 ? 1 : 0);
                            if (nci >= CCX || nck >= CCZ || ncj > maxCj)
                            {
                                continue;
                            }

                            int bitA = 1 << a;
                            int bitB = 1 << ((a + 1) % 3);
                            int bitC = 1 << ((a + 2) % 3);
                            int k0 = bitA;
                            int k1 = bitA | bitB;
                            int k2 = bitA | bitB | bitC;
                            int k3 = bitA | bitC;

                            if ((dens[k0] > 0f) == (dens[k1] > 0f) ||
                                (dens[k1] > 0f) == (dens[k2] > 0f) ||
                                (dens[k2] > 0f) == (dens[k3] > 0f) ||
                                (dens[k3] > 0f) == (dens[k0] > 0f))
                            {
                                continue;
                            }

                            int cellIndexB = (ncj * CCZ + nck) * CCX + nci;

                            int vx = -1, vy = -1;
                            bool pinch = true;
                            int key0 = 0, key1 = 0, key2 = 0, key3 = 0;
                            float3 cross0 = float3.zero, cross1 = float3.zero, cross2 = float3.zero, cross3 = float3.zero;

                            for (int j = 0; j < 4; j++)
                            {
                                int ca = j == 0 ? k0 : (j == 1 ? k1 : (j == 2 ? k2 : k3));
                                int cb = j == 0 ? k1 : (j == 1 ? k2 : (j == 2 ? k3 : k0));
                                int diff = ca ^ cb;
                                int e = diff == 1 ? 0 : (diff == 2 ? 1 : 2);
                                int lowX = ca & ~diff;
                                int lowY = lowX ^ bitA;

                                int va = CellEdgeVertex(ci, cj, ck, lowX, e, ref tmp);
                                int vb = CellEdgeVertex(nci, ncj, nck, lowY, e, ref tmp);
                                if (va < 0 || vb < 0 || (vx >= 0 && va != vx) || (vy >= 0 && vb != vy))
                                {
                                    pinch = false;
                                    break;
                                }
                                if (vx < 0)
                                {
                                    vx = va;
                                    vy = vb;
                                }

                                int dx = lowX & 1;
                                int dy = (lowX >> 1) & 1;
                                int dz = (lowX >> 2) & 1;
                                int key = EncodeKey(e, ci + dx - 1, cj + dy - 1, ck + dz - 1);
                                if (j == 0) key0 = key; else if (j == 1) key1 = key; else if (j == 2) key2 = key; else key3 = key;

                                float da = dens[lowX];
                                float db = dens[lowX | diff];
                                float denom = da - db;
                                float t = math.abs(denom) > 1e-12f ? da / denom : 0.5f;
                                var pos = new float3(dx, dy, dz);
                                if (e == 0) pos.x += t; else if (e == 1) pos.y += t; else pos.z += t;
                                if (j == 0) cross0 = pos; else if (j == 1) cross1 = pos; else if (j == 2) cross2 = pos; else cross3 = pos;
                            }

                            if (!pinch)
                            {
                                continue;
                            }

                            bool centerSolid = dens[k0] + dens[k1] + dens[k2] + dens[k3] > 0f;
                            float3 normalSum = tmp.VertNorm[vx] + tmp.VertNorm[vy];
                            float normalLenSq = math.dot(normalSum, normalSum);
                            float3 wNorm = normalLenSq > 1e-12f ? normalSum * math.rsqrt(normalLenSq) : new float3(0f, 1f, 0f);
                            var origin = new float3(ci - 1, cj - 1, ck - 1);

                            int w0 = -1, w1 = -1, w2 = -1, w3 = -1;
                            for (int c = 0; c < 4; c++)
                            {
                                int kc = c == 0 ? k0 : (c == 1 ? k1 : (c == 2 ? k2 : k3));
                                if ((dens[kc] > 0f) == centerSolid)
                                {
                                    continue;
                                }

                                int jPrev = (c + 3) & 3;
                                int jCur = c;
                                float3 pPrev = jPrev == 0 ? cross0 : (jPrev == 1 ? cross1 : (jPrev == 2 ? cross2 : cross3));
                                float3 pCur = jCur == 0 ? cross0 : (jCur == 1 ? cross1 : (jCur == 2 ? cross2 : cross3));
                                float3 wCell = 0.5f * (pPrev + pCur);

                                int w = vertexCount++;
                                tmp.VertPos[w] = (origin + wCell) * Spacing;
                                tmp.VertNorm[w] = wNorm;
                                tmp.VertMat[w] = tmp.VertMat[vx];

                                if (jPrev == 0) w0 = w; else if (jPrev == 1) w1 = w; else if (jPrev == 2) w2 = w; else w3 = w;
                                if (jCur == 0) w0 = w; else if (jCur == 1) w1 = w; else if (jCur == 2) w2 = w; else w3 = w;
                            }

                            tmp.PinchFaces.Add(new PinchFace
                            {
                                CellA = cellIndexA,
                                CellB = cellIndexB,
                                Key0 = key0,
                                Key1 = key1,
                                Key2 = key2,
                                Key3 = key3,
                                W0 = w0,
                                W1 = w1,
                                W2 = w2,
                                W3 = w3
                            });
                        }
                    }
                }
            }

            dens.Dispose();
            Counters[0] = vertexCount;
        }

        private static int EncodeKey(int axis, int lx, int ly, int lz)
        {
            return ((axis * 256 + (lx + 1)) * 256 + (ly + 1)) * 256 + (lz + 1);
        }

        private static int FindPinchW(ref TempBuffers tmp, int key, int cellA, int cellB)
        {
            int count = tmp.PinchFaces.Length;
            for (int i = 0; i < count; i++)
            {
                PinchFace f = tmp.PinchFaces[i];
                int w;
                if (f.Key0 == key) w = f.W0;
                else if (f.Key1 == key) w = f.W1;
                else if (f.Key2 == key) w = f.W2;
                else if (f.Key3 == key) w = f.W3;
                else continue;

                if (w < 0) continue;
                if ((f.CellA == cellA && f.CellB == cellB) || (f.CellA == cellB && f.CellB == cellA))
                {
                    return w;
                }
            }
            return -1;
        }

        // Canto inferior (bit do eixo zerado) da aresta de indice e*4+slot, com canto = x + 2*y + 4*z.
        private static int CornerFromSlot(int e, int slot)
        {
            if (e == 0) return ((slot & 1) << 1) | ((slot & 2) << 1);
            if (e == 1) return (slot & 1) | ((slot & 2) << 1);
            return slot & 3;
        }

        // Indice da aresta do cubo entre dois cantos vizinhos (diferem em exatamente um bit).
        private static int EdgeIndexOf(int ca, int cb)
        {
            int diff = ca ^ cb;
            int e = diff == 1 ? 0 : (diff == 2 ? 1 : 2);
            int low = ca & ~(1 << e);
            int slot;
            if (e == 0) slot = ((low >> 1) & 1) | (((low >> 2) & 1) << 1);
            else if (e == 1) slot = (low & 1) | (((low >> 2) & 1) << 1);
            else slot = low & 3;
            return e * 4 + slot;
        }

        private static int FindRoot(NativeArray<int> parent, int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        private static void UnionRoots(NativeArray<int> parent, int a, int b)
        {
            int ra = FindRoot(parent, a);
            int rb = FindRoot(parent, b);
            if (ra != rb)
            {
                parent[rb] = ra;
            }
        }

        private byte PickMaterial(int ci, int cj, int ck, float3 localCell, int i000, int sx, int sz, int sy, ref TempBuffers tmp)
        {
            const int LX = SmoothGrid.LatticeX;
            const int LZ = SmoothGrid.LatticeZ;

            if (tmp.LatticeMat.IsCreated)
            {
                // Override de tinta do canto mais "solido" da celula.
                int bestOffset = 0;
                float bestDensity = -1e30f;
                float d0 = tmp.Lattice[i000];
                if (d0 > bestDensity) { bestDensity = d0; bestOffset = 0; }
                float d1 = tmp.Lattice[i000 + sx];
                if (d1 > bestDensity) { bestDensity = d1; bestOffset = sx; }
                float d2 = tmp.Lattice[i000 + sz];
                if (d2 > bestDensity) { bestDensity = d2; bestOffset = sz; }
                float d3 = tmp.Lattice[i000 + sx + sz];
                if (d3 > bestDensity) { bestDensity = d3; bestOffset = sx + sz; }
                float d4 = tmp.Lattice[i000 + sy];
                if (d4 > bestDensity) { bestDensity = d4; bestOffset = sy; }
                float d5 = tmp.Lattice[i000 + sx + sy];
                if (d5 > bestDensity) { bestDensity = d5; bestOffset = sx + sy; }
                float d6 = tmp.Lattice[i000 + sz + sy];
                if (d6 > bestDensity) { bestDensity = d6; bestOffset = sz + sy; }
                float d7 = tmp.Lattice[i000 + sx + sz + sy];
                if (d7 > bestDensity) { bestOffset = sx + sz + sy; }

                byte painted = tmp.LatticeMat[i000 + bestOffset];
                if (painted != 0)
                {
                    return painted;
                }
            }

            int li = (int)math.round(localCell.x) + 1;
            int lk = (int)math.round(localCell.z) + 1;
            li = math.clamp(li, 0, LX - 1);
            lk = math.clamp(lk, 0, LZ - 1);
            int column = lk * LX + li;
            float height = tmp.Columns[column];
            var biome = (BiomeType)tmp.Biomes[column];
            float localY = localCell.y * SmoothGrid.Spacing;

            SmoothMaterial material = SmoothTerrainField.BaseMaterial(biome, height, localY);

            if (material == SmoothMaterial.Stone && height - localY > 5f)
            {
                float roll = (float)TerrainNoise.Hash01(TerrainNoise.Hash3(OriginNX + ci - 1, cj - 1, OriginNZ + ck - 1, OreSeed));
                float iron = (float)(Profile.IronChance * 2.0);
                float coal = iron + (float)(Profile.CoalChance * 2.0);
                if (cj - 1 < 24 * SmoothGrid.CellsPerMeter && roll < iron)
                {
                    material = SmoothMaterial.IronOre;
                }
                else if (roll < coal)
                {
                    material = SmoothMaterial.CoalOre;
                }
            }

            return (byte)material;
        }

        private static void AddCrossing(float da, float db, float3 ca, float3 cb, ref float3 sum, ref int count)
        {
            if ((da > 0f) == (db > 0f))
            {
                return;
            }

            float denominator = da - db;
            float t = math.abs(denominator) > 1e-12f ? da / denominator : 0.5f;
            sum += ca + (cb - ca) * t;
            count++;
        }

        private int CellEdgeVertex(int ci, int cj, int ck, int corner, int axis, ref TempBuffers tmp)
        {
            if ((uint)ci >= SmoothGrid.CellCountX || (uint)cj >= SmoothGrid.CellCountY || (uint)ck >= SmoothGrid.CellCountZ)
            {
                return -1;
            }

            int cell = (cj * SmoothGrid.CellCountZ + ck) * SmoothGrid.CellCountX + ci;
            int split = tmp.CellSplitBase[cell];
            if (split < 0)
            {
                return tmp.CellVertex[cell];
            }

            return tmp.SplitEdgeVerts[split + EdgeIndexOf(corner, corner | (1 << axis))];
        }

        private void EmitQuads(ref TempBuffers tmp)
        {
            const int LX = SmoothGrid.LatticeX;
            const int LZ = SmoothGrid.LatticeZ;
            const int SX = 1;
            const int SZ = LX;
            const int SY = LX * LZ;

            int missing = 0;
            int emitted = 0;
            bool hasPinch = tmp.PinchFaces.IsCreated && tmp.PinchFaces.Length > 0;

            for (int y = 0; y < SmoothGrid.CellsY; y++)
            {
                for (int z = 0; z < SmoothGrid.CellsZ; z++)
                {
                    for (int x = 0; x < SmoothGrid.CellsX; x++)
                    {
                        int node = ((y + 1) * LZ + (z + 1)) * LX + (x + 1);

                        // Aresta X: celulas (x, y-1, z-1), (x, y, z-1), (x, y, z), (x, y-1, z)
                        float d0 = tmp.Lattice[node];
                        float d1 = tmp.Lattice[node + SX];
                        if ((d0 > 0f) != (d1 > 0f))
                        {
                            int a = CellEdgeVertex(x + 1, y, z, 6, 0, ref tmp);
                            int b = CellEdgeVertex(x + 1, y + 1, z, 4, 0, ref tmp);
                            int c = CellEdgeVertex(x + 1, y + 1, z + 1, 0, 0, ref tmp);
                            int d = CellEdgeVertex(x + 1, y, z + 1, 2, 0, ref tmp);
                            if (a < 0 || b < 0 || c < 0 || d < 0)
                            {
                                missing++;
                            }
                            else
                            {
                                int wab = -1, wbc = -1, wcd = -1, wda = -1;
                                if (hasPinch)
                                {
                                    int key = EncodeKey(0, x, y, z);
                                    int ia = SmoothGrid.CellIndex(x + 1, y, z);
                                    int ib = SmoothGrid.CellIndex(x + 1, y + 1, z);
                                    int ic = SmoothGrid.CellIndex(x + 1, y + 1, z + 1);
                                    int id = SmoothGrid.CellIndex(x + 1, y, z + 1);
                                    wab = FindPinchW(ref tmp, key, ia, ib);
                                    wbc = FindPinchW(ref tmp, key, ib, ic);
                                    wcd = FindPinchW(ref tmp, key, ic, id);
                                    wda = FindPinchW(ref tmp, key, id, ia);
                                }
                                if (d0 > 0f)
                                {
                                    EmitQuad(0, a, b, c, d, wab, wbc, wcd, wda, ref tmp);
                                }
                                else
                                {
                                    EmitQuad(0, a, d, c, b, wda, wcd, wbc, wab, ref tmp);
                                }
                                emitted++;
                            }
                        }

                        // Aresta Y: celulas (x-1, y, z-1), (x, y, z-1), (x, y, z), (x-1, y, z)
                        d0 = tmp.Lattice[node];
                        d1 = tmp.Lattice[node + SY];
                        if ((d0 > 0f) != (d1 > 0f))
                        {
                            int a = CellEdgeVertex(x, y + 1, z, 5, 1, ref tmp);
                            int b = CellEdgeVertex(x + 1, y + 1, z, 4, 1, ref tmp);
                            int c = CellEdgeVertex(x + 1, y + 1, z + 1, 0, 1, ref tmp);
                            int d = CellEdgeVertex(x, y + 1, z + 1, 1, 1, ref tmp);
                            if (a < 0 || b < 0 || c < 0 || d < 0)
                            {
                                missing++;
                            }
                            else
                            {
                                int wab = -1, wbc = -1, wcd = -1, wda = -1;
                                if (hasPinch)
                                {
                                    int key = EncodeKey(1, x, y, z);
                                    int ia = SmoothGrid.CellIndex(x, y + 1, z);
                                    int ib = SmoothGrid.CellIndex(x + 1, y + 1, z);
                                    int ic = SmoothGrid.CellIndex(x + 1, y + 1, z + 1);
                                    int id = SmoothGrid.CellIndex(x, y + 1, z + 1);
                                    wab = FindPinchW(ref tmp, key, ia, ib);
                                    wbc = FindPinchW(ref tmp, key, ib, ic);
                                    wcd = FindPinchW(ref tmp, key, ic, id);
                                    wda = FindPinchW(ref tmp, key, id, ia);
                                }
                                if (d0 > 0f)
                                {
                                    EmitQuad(1, a, d, c, b, wda, wcd, wbc, wab, ref tmp);
                                }
                                else
                                {
                                    EmitQuad(1, a, b, c, d, wab, wbc, wcd, wda, ref tmp);
                                }
                                emitted++;
                            }
                        }

                        // Aresta Z: celulas (x-1, y-1, z), (x, y-1, z), (x, y, z), (x-1, y, z)
                        d0 = tmp.Lattice[node];
                        d1 = tmp.Lattice[node + SZ];
                        if ((d0 > 0f) != (d1 > 0f))
                        {
                            int a = CellEdgeVertex(x, y, z + 1, 3, 2, ref tmp);
                            int b = CellEdgeVertex(x + 1, y, z + 1, 2, 2, ref tmp);
                            int c = CellEdgeVertex(x + 1, y + 1, z + 1, 0, 2, ref tmp);
                            int d = CellEdgeVertex(x, y + 1, z + 1, 1, 2, ref tmp);
                            if (a < 0 || b < 0 || c < 0 || d < 0)
                            {
                                missing++;
                            }
                            else
                            {
                                int wab = -1, wbc = -1, wcd = -1, wda = -1;
                                if (hasPinch)
                                {
                                    int key = EncodeKey(2, x, y, z);
                                    int ia = SmoothGrid.CellIndex(x, y, z + 1);
                                    int ib = SmoothGrid.CellIndex(x + 1, y, z + 1);
                                    int ic = SmoothGrid.CellIndex(x + 1, y + 1, z + 1);
                                    int id = SmoothGrid.CellIndex(x, y + 1, z + 1);
                                    wab = FindPinchW(ref tmp, key, ia, ib);
                                    wbc = FindPinchW(ref tmp, key, ib, ic);
                                    wcd = FindPinchW(ref tmp, key, ic, id);
                                    wda = FindPinchW(ref tmp, key, id, ia);
                                }
                                if (d0 > 0f)
                                {
                                    EmitQuad(2, a, b, c, d, wab, wbc, wcd, wda, ref tmp);
                                }
                                else
                                {
                                    EmitQuad(2, a, d, c, b, wda, wcd, wbc, wab, ref tmp);
                                }
                                emitted++;
                            }
                        }
                    }
                }
            }

            Counters[2] = missing;
            Counters[1] = emitted;
        }

        private static float2 ProjectUV(int axis, float3 p, int originX, int originZ)
        {
            if (axis == 0)
            {
                return new float2(originZ + p.z, p.y);
            }
            if (axis == 1)
            {
                return new float2(originX + p.x, originZ + p.z);
            }
            return new float2(originX + p.x, p.y);
        }

        private void EmitQuad(int axis, int va, int vb, int vc, int vd, int wAB, int wBC, int wCD, int wDA, ref TempBuffers tmp)
        {
            byte material = tmp.VertMat[va];
            int tile = SmoothTerrainField.TileFor((SmoothMaterial)material);
            const float TileScale = 1f / BlockTiles.TilesPerRow;

            float u0 = tile % BlockTiles.TilesPerRow * TileScale + TileInset;
            float v0 = tile / BlockTiles.TilesPerRow * TileScale + TileInset;
            float u1 = u0 + TileScale - 2f * TileInset;
            float v1 = v0 + TileScale - 2f * TileInset;

            if (wAB < 0 && wBC < 0 && wCD < 0 && wDA < 0)
            {
                float3 pa = tmp.VertPos[va];
                float3 pb = tmp.VertPos[vb];
                float3 pc = tmp.VertPos[vc];
                float3 pd = tmp.VertPos[vd];

                float2 ua = ProjectUV(axis, pa, OriginX, OriginZ);
                float2 ub = ProjectUV(axis, pb, OriginX, OriginZ);
                float2 uc = ProjectUV(axis, pc, OriginX, OriginZ);
                float2 ud = ProjectUV(axis, pd, OriginX, OriginZ);

                float minU = math.min(math.min(ua.x, ub.x), math.min(uc.x, ud.x));
                float minV = math.min(math.min(ua.y, ub.y), math.min(uc.y, ud.y));

                int first = Buffers.Positions.Length;
                AddQuadVertex(pa, tmp.VertNorm[va], u0, v0, u1, v1, ua.x, ua.y, minU, minV, material);
                AddQuadVertex(pb, tmp.VertNorm[vb], u0, v0, u1, v1, ub.x, ub.y, minU, minV, material);
                AddQuadVertex(pc, tmp.VertNorm[vc], u0, v0, u1, v1, uc.x, uc.y, minU, minV, material);
                AddQuadVertex(pd, tmp.VertNorm[vd], u0, v0, u1, v1, ud.x, ud.y, minU, minV, material);

                // Quad dobrado (superficie ambigua): escolhe a diagonal cujos dois triangulos
                // acompanham as normais dos vertices. Mantem a ordem ciclica A,B,C,D.
                float3 qn = tmp.VertNorm[va] + tmp.VertNorm[vb] + tmp.VertNorm[vc] + tmp.VertNorm[vd];
                int scoreAC =
                    (math.dot(math.cross(pb - pa, pc - pa), qn) > 0f ? 1 : 0) +
                    (math.dot(math.cross(pc - pa, pd - pa), qn) > 0f ? 1 : 0);
                int scoreBD =
                    (math.dot(math.cross(pc - pb, pd - pb), qn) > 0f ? 1 : 0) +
                    (math.dot(math.cross(pd - pb, pa - pb), qn) > 0f ? 1 : 0);

                if (scoreBD > scoreAC)
                {
                    // Diagonal BD: (A,B,D) + (B,C,D).
                    Buffers.Triangles.Add(first);
                    Buffers.Triangles.Add(first + 1);
                    Buffers.Triangles.Add(first + 3);
                    Buffers.Triangles.Add(first + 1);
                    Buffers.Triangles.Add(first + 2);
                    Buffers.Triangles.Add(first + 3);
                }
                else
                {
                    // Diagonal AC: (A,B,C) + (A,C,D).
                    Buffers.Triangles.Add(first);
                    Buffers.Triangles.Add(first + 1);
                    Buffers.Triangles.Add(first + 2);
                    Buffers.Triangles.Add(first);
                    Buffers.Triangles.Add(first + 2);
                    Buffers.Triangles.Add(first + 3);
                }
                return;
            }

            // Poligono [va, wAB, vb, wBC, vc, wCD, vd, wDA] (sem os W ausentes),
            // triangulado em leque a partir do primeiro W para manter o winding ciclico.
            float minPU = float.MaxValue;
            float minPV = float.MaxValue;
            int count = 0;
            int wOffset = -1;
            for (int k = 0; k < 8; k++)
            {
                int id;
                int slot = k >> 1;
                if ((k & 1) == 0)
                {
                    id = slot == 0 ? va : (slot == 1 ? vb : (slot == 2 ? vc : vd));
                }
                else
                {
                    id = slot == 0 ? wAB : (slot == 1 ? wBC : (slot == 2 ? wCD : wDA));
                }
                if (id < 0) continue;

                float2 uv = ProjectUV(axis, tmp.VertPos[id], OriginX, OriginZ);
                minPU = math.min(minPU, uv.x);
                minPV = math.min(minPV, uv.y);
                if ((k & 1) == 1 && wOffset < 0)
                {
                    wOffset = count;
                }
                count++;
            }

            int polyFirst = Buffers.Positions.Length;
            for (int k = 0; k < 8; k++)
            {
                int id;
                int slot = k >> 1;
                if ((k & 1) == 0)
                {
                    id = slot == 0 ? va : (slot == 1 ? vb : (slot == 2 ? vc : vd));
                }
                else
                {
                    id = slot == 0 ? wAB : (slot == 1 ? wBC : (slot == 2 ? wCD : wDA));
                }
                if (id < 0) continue;

                float3 p = tmp.VertPos[id];
                float2 puv = ProjectUV(axis, p, OriginX, OriginZ);
                AddQuadVertex(p, tmp.VertNorm[id], u0, v0, u1, v1, puv.x, puv.y, minPU, minPV, material);
            }

            for (int k = 1; k <= count - 2; k++)
            {
                Buffers.Triangles.Add(polyFirst + wOffset);
                Buffers.Triangles.Add(polyFirst + (wOffset + k) % count);
                Buffers.Triangles.Add(polyFirst + (wOffset + k + 1) % count);
            }
        }

        // O gradiente da celula pode apontar contra a face em dobras duras (parede de escavacao
        // contra degrau do relevo). Puxa a normal para o hemisferio das faces incidentes.
        private void ClampFoldNormals()
        {
            const float Margin = 0.05f;
            int triangles = Buffers.Triangles.Length;

            for (int pass = 0; pass < 16; pass++)
            {
                bool changed = false;
                for (int t = 0; t < triangles; t += 3)
                {
                    int ia = Buffers.Triangles[t];
                    int ib = Buffers.Triangles[t + 1];
                    int ic = Buffers.Triangles[t + 2];

                    float3 pa = Buffers.Positions[ia];
                    float3 pb = Buffers.Positions[ib];
                    float3 pc = Buffers.Positions[ic];
                    float3 g = math.cross(pb - pa, pc - pa);
                    float gLenSq = math.dot(g, g);
                    if (gLenSq < 1e-12f)
                    {
                        continue;
                    }
                    float3 gn = g * math.rsqrt(gLenSq);

                    for (int corner = 0; corner < 3; corner++)
                    {
                        int vi = corner == 0 ? ia : (corner == 1 ? ib : ic);
                        float3 n = Buffers.Normals[vi];
                        float d = math.dot(n, gn);
                        if (d >= Margin)
                        {
                            continue;
                        }
                        n += gn * (Margin - d);
                        float lenSq = math.dot(n, n);
                        Buffers.Normals[vi] = lenSq > 1e-12f ? n * math.rsqrt(lenSq) : gn;
                        changed = true;
                    }
                }
                if (!changed)
                {
                    break;
                }
            }
        }

        private void AddQuadVertex(float3 position, float3 normal, float u0, float v0, float u1, float v1,
            float worldU, float worldV, float minU, float minV, byte material)
        {
            float lu = math.saturate((worldU - minU) / TileMeters);
            float lv = math.saturate((worldV - minV) / TileMeters);

            Buffers.Positions.Add(position);
            Buffers.Normals.Add(normal);
            Buffers.Uvs0.Add(new float2(math.lerp(u0, u1, lu), math.lerp(v0, v1, lv)));
            Buffers.Uvs1.Add(new float2(material, 0f));
        }

        private void EmitWater(ref TempBuffers tmp)
        {
            const int LX = SmoothGrid.LatticeX;

            bool underwater = false;
            for (int z = 0; z < SmoothGrid.CellsZ && !underwater; z++)
            {
                int lk = z + 1;
                for (int x = 0; x < SmoothGrid.CellsX; x++)
                {
                    int li = x + 1;
                    if (tmp.Columns[lk * LX + li] < SeaLevel)
                    {
                        underwater = true;
                        break;
                    }
                }
            }

            if (!underwater)
            {
                return;
            }

            float y = SeaLevel + 0.98f;
            int tile = BlockTiles.Water;
            const float TileScale = 1f / BlockTiles.TilesPerRow;
            float u0 = tile % BlockTiles.TilesPerRow * TileScale + TileInset;
            float v0 = tile / BlockTiles.TilesPerRow * TileScale + TileInset;
            float u1 = u0 + TileScale - 2f * TileInset;
            float v1 = v0 + TileScale - 2f * TileInset;

            float x0 = 0f;
            float x1 = SmoothGrid.ChunkMetersX;
            float z0 = 0f;
            float z1 = SmoothGrid.ChunkMetersZ;
            var up = new float3(0f, 1f, 0f);

            Buffers.WaterPositions.Add(new float3(x0, y, z1));
            Buffers.WaterPositions.Add(new float3(x1, y, z1));
            Buffers.WaterPositions.Add(new float3(x1, y, z0));
            Buffers.WaterPositions.Add(new float3(x0, y, z0));
            Buffers.WaterNormals.Add(up);
            Buffers.WaterNormals.Add(up);
            Buffers.WaterNormals.Add(up);
            Buffers.WaterNormals.Add(up);
            Buffers.WaterUvs.Add(new float2(u0, v1));
            Buffers.WaterUvs.Add(new float2(u1, v1));
            Buffers.WaterUvs.Add(new float2(u1, v0));
            Buffers.WaterUvs.Add(new float2(u0, v0));
            Buffers.WaterTriangles.Add(0);
            Buffers.WaterTriangles.Add(1);
            Buffers.WaterTriangles.Add(2);
            Buffers.WaterTriangles.Add(0);
            Buffers.WaterTriangles.Add(2);
            Buffers.WaterTriangles.Add(3);
            Counters[3] = 1;
        }
    }
}
