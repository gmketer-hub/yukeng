using System.Collections.Generic;
using System.IO;
using SimLife.World.Generation;
using SimLife.World.Rendering;
using SimLife.World.Smooth;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SimLife.World.Streaming
{
    /// <summary>
    /// Streaming do terreno suave (Surface Nets). Cada chunk e independente: funcao pura + deltas de edicao.
    /// Edicoes entram pela API de pincel (Dig/Place/Smooth/Flatten/Paint) e so os chunks afetados remalham.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class SmoothWorldStream : MonoBehaviour
    {
        public WorldConfig config;
        public Transform target;
        [Tooltip("Carrega/salva edicoes do terreno em persistentDataPath por seed.")]
        public bool persistEdits = true;

        public int LoadedChunks => CountReady();
        public int PendingChunks => _queue.Count;
        public TerrainEdits Edits => _edits;

        private enum Stage : byte
        {
            Queued,
            Meshing,
            Ready
        }

        private sealed class Slot
        {
            public ChunkCoord Coord;
            public Stage Stage;
            public JobHandle Handle;
            public SmoothMeshBuffers Buffers;
            public NativeArray<TerrainDelta> Deltas;
            public NativeArray<int> Counters;
            public GameObject Root;
            public MeshFilter OpaqueFilter;
            public MeshRenderer OpaqueRenderer;
            public MeshFilter WaterFilter;
            public MeshRenderer WaterRenderer;
            public MeshCollider GroundCollider;
            public Mesh OpaqueMesh;
            public Mesh WaterMesh;
            public bool InQueue;
            public bool UnloadRequested;
            public bool DirtyAfterMesh;
            public int Priority;
        }

        private readonly Dictionary<ChunkCoord, Slot> _slots = new Dictionary<ChunkCoord, Slot>();
        private readonly List<Slot> _queue = new List<Slot>();
        private readonly List<ChunkCoord> _discardBuffer = new List<ChunkCoord>();

        private Texture2D _atlas;
        private Texture2D _albedo;
        private float _tileInset = 1f / 256f;
        private Material _opaqueMaterial;
        private Material _waterMaterial;
        private bool _visualsBound;
        private Texture _boundAlbedo;
        private Texture _boundNormal;
        private Texture _boundMask;
        private Texture _boundOcclusion;
        private Color _boundWaterColor;
        private float _boundSmoothness;
        private float _boundMetallic;
        private float _boundNormalScale;
        private float _boundOcclusionStrength;
        private TerrainProfile _profile;
        private TerrainEdits _edits;
        private float3 _caveA;
        private float3 _caveB;
        private string _editsPath;
        private ChunkCoord _lastCenter = new ChunkCoord(int.MinValue, int.MinValue);
        private bool _ready;

        private void Awake()
        {
            if (!Application.isPlaying)
            {
                return;
            }

            if (config == null)
            {
                enabled = false;
                Debug.LogError("[SimLife] SmoothWorldStream sem WorldConfig, desativado.");
                return;
            }

            if (GraphicsSettings.currentRenderPipeline == null)
            {
                Debug.LogWarning("[SimLife] Projeto ainda em Built-in RP. Faca a conversao para URP antes de avaliar o visual.");
            }

            _atlas = BlockAtlas.Build();
            _albedo = BlockAtlas.AlbedoFor(config, _atlas);
            _tileInset = BlockAtlas.TileInset(_albedo);
            _opaqueMaterial = BlockAtlas.CreateOpaqueMaterial(config, _albedo);
            _waterMaterial = BlockAtlas.CreateWaterMaterial(config, _albedo);
            VisualsChanged();

            _profile = BuildProfile();
            SmoothTerrainField.CaveOffsets(_profile.Seed, out _caveA, out _caveB);
            _edits = new TerrainEdits(_profile);
            _editsPath = Path.Combine(Application.persistentDataPath, "SimLife", "terrain_" + config.seed + ".edits");

            if (persistEdits && _edits.Load(_editsPath))
            {
                Debug.Log("[SimLife] Edicoes do terreno suave carregadas: " + _edits.EditedChunkCount + " chunks, " + _edits.EditedNodeCount + " nos.");
            }

            _ready = true;
        }

        private void Update()
        {
            if (!_ready)
            {
                return;
            }

            SyncVisuals();

            Vector3 anchor = ResolveAnchor();
            ChunkCoord center = ChunkCoord.FromWorld(Mathf.FloorToInt(anchor.x), Mathf.FloorToInt(anchor.z));
            if (center != _lastCenter)
            {
                _lastCenter = center;
                SyncRing(center);
            }

            Pump();
        }

        private void OnDisable()
        {
            if (_ready && persistEdits && _edits != null)
            {
                SaveEdits();
            }
            DisposeAll();
        }

        private void OnDestroy()
        {
            DisposeAll();
        }

        private void OnApplicationQuit()
        {
            if (_ready && persistEdits && _edits != null)
            {
                SaveEdits();
            }
        }

        public void SaveEdits()
        {
            if (_edits != null && !string.IsNullOrEmpty(_editsPath))
            {
                _edits.Save(_editsPath);
            }
        }

        public bool LoadEdits()
        {
            if (_edits == null || string.IsNullOrEmpty(_editsPath))
            {
                return false;
            }

            if (!_edits.Load(_editsPath))
            {
                return false;
            }

            RemeshAll();
            return true;
        }

        public void ClearEdits()
        {
            if (_edits == null)
            {
                return;
            }

            _edits.Clear();
            RemeshAll();
        }

        /// <summary>Aplica uma operacao SDF e remalha os chunks afetados.</summary>
        public bool ApplyOp(in TerrainOp op)
        {
            if (!_ready)
            {
                return false;
            }

            List<ChunkCoord> dirty = _edits.ApplyOp(in op);
            if (dirty.Count == 0)
            {
                return false;
            }

            for (int i = 0; i < dirty.Count; i++)
            {
                if (_slots.TryGetValue(dirty[i], out Slot slot) && !slot.UnloadRequested)
                {
                    MarkDirty(slot);
                }
            }

            return true;
        }

        public bool Dig(Vector3 worldPosition, float radius)
        {
            return ApplyOp(TerrainOpMath.SubtractSphere(ToFloat3(worldPosition), radius));
        }

        public bool Place(Vector3 worldPosition, float radius)
        {
            return ApplyOp(TerrainOpMath.AddSphere(ToFloat3(worldPosition), radius));
        }

        public bool Smooth(Vector3 worldPosition, float radius, float strength = 0.65f)
        {
            TerrainOp op = TerrainOpMath.Make(OpType.Smooth, Shape.Sphere, ToFloat3(worldPosition), float3.zero, new float3(radius, 0f, 0f), strength, 0f, 0);
            return ApplyOp(in op);
        }

        public bool Flatten(Vector3 worldPosition, Vector3 planeNormal, float radius, float strength = 0.65f, float falloff = 1.5f)
        {
            TerrainOp op = TerrainOpMath.FlattenSphere(ToFloat3(worldPosition), radius, ToFloat3(planeNormal), strength, falloff);
            return ApplyOp(in op);
        }

        public bool Paint(Vector3 worldPosition, float radius, SmoothMaterial material)
        {
            return ApplyOp(TerrainOpMath.PaintSphere(ToFloat3(worldPosition), radius, (byte)material));
        }

        public float SurfaceHeight(int worldX, int worldZ)
        {
            return _edits != null ? _edits.Height(worldX, worldZ) : 0f;
        }

        private static float3 ToFloat3(Vector3 value)
        {
            return new float3(value.x, value.y, value.z);
        }

        private void SyncVisuals()
        {
            if (!VisualsChanged())
            {
                return;
            }

            _albedo = BlockAtlas.AlbedoFor(config, _atlas);
            _tileInset = BlockAtlas.TileInset(_albedo);
            BlockAtlas.ConfigureOpaque(_opaqueMaterial, config, _albedo);
            BlockAtlas.ConfigureWater(_waterMaterial, config, _albedo);
        }

        private bool VisualsChanged()
        {
            bool same = _visualsBound &&
                _boundAlbedo == config.baseMap &&
                _boundNormal == config.normalMap &&
                _boundMask == config.maskMap &&
                _boundOcclusion == config.occlusionMap &&
                _boundWaterColor == config.waterColor &&
                _boundSmoothness == config.smoothness &&
                _boundMetallic == config.metallic &&
                _boundNormalScale == config.normalScale &&
                _boundOcclusionStrength == config.occlusionStrength;

            if (same)
            {
                return false;
            }

            _visualsBound = true;
            _boundAlbedo = config.baseMap;
            _boundNormal = config.normalMap;
            _boundMask = config.maskMap;
            _boundOcclusion = config.occlusionMap;
            _boundWaterColor = config.waterColor;
            _boundSmoothness = config.smoothness;
            _boundMetallic = config.metallic;
            _boundNormalScale = config.normalScale;
            _boundOcclusionStrength = config.occlusionStrength;
            return true;
        }

        private Vector3 ResolveAnchor()
        {
            if (target != null)
            {
                return target.position;
            }

            Camera main = Camera.main;
            return main != null ? main.transform.position : transform.position;
        }

        private TerrainProfile BuildProfile()
        {
            return new TerrainProfile
            {
                Seed = (uint)math.abs(config.seed),
                SeaLevel = config.seaLevel,
                BaseHeight = config.baseHeight,
                HillAmplitude = config.hillAmplitude,
                MountainAmplitude = config.mountainAmplitude,
                MountainCoverage = config.mountainCoverage,
                LakeChance = config.lakeChance,
                LakeDepth = 9.0,
                ForestDensity = config.forestDensity,
                CoalChance = config.coalChance,
                IronChance = config.ironChance,
                TreeMaxTrunk = config.treeMaxTrunk
            };
        }

        private void SyncRing(ChunkCoord center)
        {
            int reach = config.loadRadiusChunks + 1;

            for (int dz = -reach; dz <= reach; dz++)
            {
                for (int dx = -reach; dx <= reach; dx++)
                {
                    ChunkCoord coord = new ChunkCoord(center.X + dx, center.Z + dz);
                    if (_slots.ContainsKey(coord))
                    {
                        continue;
                    }

                    var slot = new Slot
                    {
                        Coord = coord,
                        Stage = Stage.Queued,
                        Priority = dx * dx + dz * dz
                    };
                    _slots[coord] = slot;
                    Enqueue(slot);
                }
            }

            _queue.Sort((a, b) => b.Priority.CompareTo(a.Priority));

            int unload = math.max(reach + 1, config.unloadRadiusChunks);
            int unloadSquared = unload * unload;
            _discardBuffer.Clear();

            foreach (KeyValuePair<ChunkCoord, Slot> pair in _slots)
            {
                int dx = pair.Key.X - center.X;
                int dz = pair.Key.Z - center.Z;
                if (dx * dx + dz * dz > unloadSquared)
                {
                    pair.Value.UnloadRequested = true;
                    _discardBuffer.Add(pair.Key);
                }
            }

            for (int i = 0; i < _discardBuffer.Count; i++)
            {
                if (_slots.TryGetValue(_discardBuffer[i], out Slot slot) && TryDiscard(slot))
                {
                    _slots.Remove(_discardBuffer[i]);
                }
            }
        }

        private void Pump()
        {
            double started = Time.realtimeSinceStartupAsDouble;
            double budget = config.generationBudgetMs * 0.001;
            int starts = 0;
            int uploads = 0;

            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                Slot slot = _queue[i];

                switch (slot.Stage)
                {
                    case Stage.Queued:
                    {
                        if (slot.UnloadRequested)
                        {
                            DestroySlot(slot);
                            Dequeue(slot);
                            _slots.Remove(slot.Coord);
                            continue;
                        }

                        if (starts >= config.maxGenStartsPerFrame || Time.realtimeSinceStartupAsDouble - started > budget)
                        {
                            continue;
                        }

                        StartMeshing(slot);
                        starts++;
                        break;
                    }
                    case Stage.Meshing:
                    {
                        if (!slot.Handle.IsCompleted)
                        {
                            continue;
                        }

                        if (uploads >= config.maxMeshUploadsPerFrame || Time.realtimeSinceStartupAsDouble - started > budget)
                        {
                            continue;
                        }

                        slot.Handle.Complete();
                        ReleaseJobData(slot);

                        bool unload = slot.UnloadRequested;
                        bool dirty = slot.DirtyAfterMesh;
                        slot.UnloadRequested = false;

                        if (unload)
                        {
                            DisposeBuffers(slot);
                            DestroySlot(slot);
                            Dequeue(slot);
                            _slots.Remove(slot.Coord);
                            continue;
                        }

                        if (dirty)
                        {
                            slot.DirtyAfterMesh = false;
                            DisposeBuffers(slot);
                            slot.Stage = Stage.Queued;
                            slot.Priority = int.MinValue;
                            _queue.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                            continue;
                        }

                        Upload(slot);
                        DisposeBuffers(slot);
                        slot.Stage = Stage.Ready;
                        Dequeue(slot);
                        uploads++;
                        break;
                    }
                    case Stage.Ready:
                    {
                        Dequeue(slot);
                        break;
                    }
                }
            }
        }

        private void StartMeshing(Slot slot)
        {
            var buffers = new SmoothMeshBuffers();
            buffers.Allocate(Allocator.Persistent);

            NativeArray<TerrainDelta> deltas = _edits.GetDeltas(slot.Coord, Allocator.Persistent, out bool hasMaterial);
            var counters = new NativeArray<int>(4, Allocator.Persistent);

            var job = new ChunkSmoothMeshJob
            {
                Profile = _profile,
                CaveOffsetA = _caveA,
                CaveOffsetB = _caveB,
                OriginX = slot.Coord.X * SmoothGrid.ChunkMetersX,
                OriginZ = slot.Coord.Z * SmoothGrid.ChunkMetersZ,
                SeaLevel = _profile.SeaLevel,
                TileInset = _tileInset,
                Deltas = deltas,
                DeltaCount = deltas.Length,
                UseLatticeMaterial = (byte)(hasMaterial ? 1 : 0),
                Buffers = buffers,
                Counters = counters
            };

            slot.Buffers = buffers;
            slot.Deltas = deltas;
            slot.Counters = counters;
            slot.Handle = job.Schedule();
            slot.Stage = Stage.Meshing;
        }

        private void ReleaseJobData(Slot slot)
        {
            if (slot.Deltas.IsCreated)
            {
                slot.Deltas.Dispose();
            }
            slot.Deltas = default;

            if (slot.Counters.IsCreated)
            {
                slot.Counters.Dispose();
            }
            slot.Counters = default;
        }

        private void DisposeBuffers(Slot slot)
        {
            if (slot.Buffers.Positions.IsCreated)
            {
                slot.Buffers.Dispose();
            }
            slot.Buffers = default;
        }

        private void MarkDirty(Slot slot)
        {
            switch (slot.Stage)
            {
                case Stage.Meshing:
                    slot.DirtyAfterMesh = true;
                    break;
                case Stage.Ready:
                    slot.Stage = Stage.Queued;
                    slot.Priority = int.MinValue;
                    Enqueue(slot);
                    _queue.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                    break;
                case Stage.Queued:
                    slot.Priority = int.MinValue;
                    _queue.Sort((a, b) => b.Priority.CompareTo(a.Priority));
                    break;
            }
        }

        private void RemeshAll()
        {
            foreach (KeyValuePair<ChunkCoord, Slot> pair in _slots)
            {
                if (!pair.Value.UnloadRequested)
                {
                    MarkDirty(pair.Value);
                }
            }
        }

        private int CountReady()
        {
            int count = 0;
            foreach (KeyValuePair<ChunkCoord, Slot> pair in _slots)
            {
                if (pair.Value.Stage == Stage.Ready)
                {
                    count++;
                }
            }
            return count;
        }

        private void Upload(Slot slot)
        {
            slot.OpaqueMesh = BuildOpaqueMesh(slot.OpaqueMesh, slot.Buffers, "smooth_" + slot.Coord);
            slot.WaterMesh = BuildWaterMesh(slot.WaterMesh, slot.Buffers, "smooth_water_" + slot.Coord);

            EnsureViews(slot);

            slot.OpaqueFilter.sharedMesh = slot.OpaqueMesh;
            slot.WaterFilter.sharedMesh = slot.WaterMesh;

            if (config.addCollider)
            {
                slot.GroundCollider.sharedMesh = slot.OpaqueMesh;
                slot.GroundCollider.enabled = slot.OpaqueMesh.vertexCount > 0;
            }
        }

        private static Mesh CreateMesh(Mesh previous, string name, int vertexCount)
        {
            if (previous != null)
            {
                DestroyImmediate(previous);
            }

            return new Mesh
            {
                name = name,
                indexFormat = vertexCount > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
        }

        private static Mesh BuildOpaqueMesh(Mesh previous, SmoothMeshBuffers buffers, string name)
        {
            int count = buffers.Positions.Length;
            Mesh mesh = CreateMesh(previous, name, count + 4);

            if (count == 0)
            {
                return mesh;
            }

            var vertices = new List<Vector3>(count);
            var normals = new List<Vector3>(count);
            var uv0 = new List<Vector2>(count);
            var uv1 = new List<Vector2>(count);

            for (int i = 0; i < count; i++)
            {
                float3 p = buffers.Positions[i];
                float3 n = buffers.Normals[i];
                float2 u = buffers.Uvs0[i];
                float2 m = buffers.Uvs1[i];
                vertices.Add(new Vector3(p.x, p.y, p.z));
                normals.Add(new Vector3(n.x, n.y, n.z));
                uv0.Add(new Vector2(u.x, u.y));
                uv1.Add(new Vector2(m.x, m.y));
            }

            var triangles = new List<int>(buffers.Triangles.Length);
            for (int i = 0; i < buffers.Triangles.Length; i++)
            {
                triangles.Add(buffers.Triangles[i]);
            }

            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh BuildWaterMesh(Mesh previous, SmoothMeshBuffers buffers, string name)
        {
            int count = buffers.WaterPositions.Length;
            Mesh mesh = CreateMesh(previous, name, count + 4);

            if (count == 0)
            {
                return mesh;
            }

            var vertices = new List<Vector3>(count);
            var normals = new List<Vector3>(count);
            var uv0 = new List<Vector2>(count);

            for (int i = 0; i < count; i++)
            {
                float3 p = buffers.WaterPositions[i];
                float3 n = buffers.WaterNormals[i];
                float2 u = buffers.WaterUvs[i];
                vertices.Add(new Vector3(p.x, p.y, p.z));
                normals.Add(new Vector3(n.x, n.y, n.z));
                uv0.Add(new Vector2(u.x, u.y));
            }

            var triangles = new List<int>(buffers.WaterTriangles.Length);
            for (int i = 0; i < buffers.WaterTriangles.Length; i++)
            {
                triangles.Add(buffers.WaterTriangles[i]);
            }

            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv0);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private void EnsureViews(Slot slot)
        {
            if (slot.Root != null)
            {
                return;
            }

            slot.Root = new GameObject("Smooth " + slot.Coord)
            {
                transform = { parent = transform, localPosition = new Vector3(slot.Coord.X * SmoothGrid.ChunkMetersX, 0f, slot.Coord.Z * SmoothGrid.ChunkMetersZ) }
            };

            slot.OpaqueFilter = slot.Root.AddComponent<MeshFilter>();
            slot.OpaqueRenderer = slot.Root.AddComponent<MeshRenderer>();
            slot.OpaqueRenderer.sharedMaterial = _opaqueMaterial;
            slot.OpaqueRenderer.shadowCastingMode = ShadowCastingMode.On;
            slot.OpaqueRenderer.receiveShadows = true;

            GameObject water = new GameObject("Water") { transform = { parent = slot.Root.transform } };
            slot.WaterFilter = water.AddComponent<MeshFilter>();
            slot.WaterRenderer = water.AddComponent<MeshRenderer>();
            slot.WaterRenderer.sharedMaterial = _waterMaterial;
            slot.WaterRenderer.shadowCastingMode = ShadowCastingMode.Off;
            slot.WaterRenderer.receiveShadows = false;

            if (config.addCollider)
            {
                slot.GroundCollider = slot.Root.AddComponent<MeshCollider>();
            }
        }

        private void Enqueue(Slot slot)
        {
            if (slot.InQueue)
            {
                return;
            }

            slot.InQueue = true;
            _queue.Add(slot);
        }

        private void Dequeue(Slot slot)
        {
            if (!slot.InQueue)
            {
                return;
            }

            int index = _queue.IndexOf(slot);
            if (index >= 0)
            {
                int last = _queue.Count - 1;
                _queue[index] = _queue[last];
                _queue.RemoveAt(last);
            }

            slot.InQueue = false;
        }

        private bool TryDiscard(Slot slot)
        {
            if (slot.Stage == Stage.Meshing)
            {
                return false;
            }

            DestroySlot(slot);
            Dequeue(slot);
            return true;
        }

        private void DestroySlot(Slot slot)
        {
            if (slot.Root != null)
            {
                DestroyImmediate(slot.Root);
                slot.Root = null;
            }

            if (slot.OpaqueMesh != null)
            {
                DestroyImmediate(slot.OpaqueMesh);
                slot.OpaqueMesh = null;
            }

            if (slot.WaterMesh != null)
            {
                DestroyImmediate(slot.WaterMesh);
                slot.WaterMesh = null;
            }

            ReleaseJobData(slot);
            DisposeBuffers(slot);
        }

        private void DisposeAll()
        {
            if (!_ready && _slots.Count == 0)
            {
                return;
            }

            foreach (KeyValuePair<ChunkCoord, Slot> pair in _slots)
            {
                Slot slot = pair.Value;
                if (slot.Stage == Stage.Meshing)
                {
                    slot.Handle.Complete();
                }
                DestroySlot(slot);
            }

            _slots.Clear();
            _queue.Clear();

            if (_opaqueMaterial != null)
            {
                DestroyImmediate(_opaqueMaterial);
                _opaqueMaterial = null;
            }

            if (_waterMaterial != null)
            {
                DestroyImmediate(_waterMaterial);
                _waterMaterial = null;
            }

            if (_atlas != null)
            {
                DestroyImmediate(_atlas);
                _atlas = null;
            }

            _ready = false;
        }
    }
}
