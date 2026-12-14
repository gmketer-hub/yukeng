using System.Collections.Generic;
using SimLife.World.Generation;
using SimLife.World.Meshing;
using SimLife.World.Rendering;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace SimLife.World.Streaming
{
    [DefaultExecutionOrder(-100)]
    public class WorldStream : MonoBehaviour
    {
        public WorldConfig config;
        public Transform target;

        public int LoadedChunks => _slots.Count;
        public int PendingChunks => _queue.Count;

        private enum Stage : byte
        {
            Queued,
            Generating,
            Generated,
            Meshing,
            Ready
        }

        private sealed class Slot
        {
            public ChunkCoord Coord;
            public VoxelChunk Voxels;
            public Stage Stage;
            public JobHandle Handle;
            public MeshBuffers OpaqueBuffers;
            public MeshBuffers WaterBuffers;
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
            public int Priority;
        }

        private readonly Dictionary<ChunkCoord, Slot> _slots = new Dictionary<ChunkCoord, Slot>();
        private readonly List<Slot> _queue = new List<Slot>();
        private readonly List<ChunkCoord> _discardBuffer = new List<ChunkCoord>();

        private NativeArray<byte> _flags;
        private NativeArray<int3> _visuals;
        private Texture2D _atlas;
        private Material _opaqueMaterial;
        private Material _waterMaterial;
        private Texture2D _albedo;
        private float _tileInset = 1f / 256f;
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
        private ChunkCoord _lastCenter = new ChunkCoord(int.MinValue, int.MinValue);
        private bool _ready;

        private void Awake()
        {
            // AddComponent no editor dispara Awake em modo de edicao: alocar aqui vazaria NativeArray/texture no proximo domain reload.
            if (!Application.isPlaying)
            {
                return;
            }

            if (config == null)
            {
                enabled = false;
                Debug.LogError("[SimLife] WorldStream sem WorldConfig, desativado.");
                return;
            }

            if (GraphicsSettings.currentRenderPipeline == null)
            {
                Debug.LogWarning("[SimLife] Projeto ainda em Built-in RP. Faca a conversao para URP antes de avaliar o visual.");
            }

            _flags = BlockTable.CreateFlagsNative(Allocator.Persistent);
            _visuals = BlockTable.CreateVisualsNative(Allocator.Persistent);
            _atlas = BlockAtlas.Build();
            _albedo = BlockAtlas.AlbedoFor(config, _atlas);
            _tileInset = BlockAtlas.TileInset(_albedo);
            _opaqueMaterial = BlockAtlas.CreateOpaqueMaterial(config, _albedo);
            _waterMaterial = BlockAtlas.CreateWaterMaterial(config, _albedo);
            // So para ancorar o cache: SyncVisuals nao deve redisparar no primeiro frame.
            VisualsChanged();
            _profile = BuildProfile();
            _ready = true;
        }

        private void Update()
        {
            if (!_ready)
            {
                return;
            }

            _profile = BuildProfile();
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
            DisposeAll();
        }

        private void OnDestroy()
        {
            DisposeAll();
        }

        /// <summary>
        /// Troca de atlas no Inspector vale na hora: os UVs ja gravados nas malhas continuam valendo.
        /// </summary>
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

        private Vector3 ResolveAnchor()        {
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

            _queue.Sort((a, b) => a.Priority.CompareTo(b.Priority));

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
            int generations = 0;
            int meshes = 0;

            for (int i = _queue.Count - 1; i >= 0; i--)
            {
                Slot slot = _queue[i];

                switch (slot.Stage)
                {
                    case Stage.Generating:
                    {
                        if (!slot.Handle.IsCompleted)
                        {
                            continue;
                        }

                        slot.Handle.Complete();
                        slot.Stage = Stage.Generated;
                        WakeNeighbors(slot.Coord);
                        break;
                    }
                    case Stage.Meshing:
                    {
                        if (!slot.Handle.IsCompleted)
                        {
                            continue;
                        }

                        slot.Handle.Complete();

                        if (slot.UnloadRequested)
                        {
                            slot.OpaqueBuffers.Dispose();
                            slot.WaterBuffers.Dispose();
                            DestroySlot(slot);
                            Dequeue(slot);
                            _slots.Remove(slot.Coord);
                            continue;
                        }

                        Upload(slot);
                        slot.OpaqueBuffers.Dispose();
                        slot.WaterBuffers.Dispose();
                        slot.Stage = Stage.Ready;
                        Dequeue(slot);
                        break;
                    }
                    case Stage.Queued:
                    {
                        if (slot.UnloadRequested)
                        {
                            DestroySlot(slot);
                            Dequeue(slot);
                            _slots.Remove(slot.Coord);
                            continue;
                        }

                        if (generations >= config.maxGenStartsPerFrame || Time.realtimeSinceStartupAsDouble - started > budget)
                        {
                            continue;
                        }

                        StartGeneration(slot);
                        generations++;
                        break;
                    }
                    case Stage.Generated:
                    {
                        if (slot.UnloadRequested)
                        {
                            if (NeighbourMeshing(slot.Coord))
                            {
                                continue;
                            }

                            DestroySlot(slot);
                            Dequeue(slot);
                            _slots.Remove(slot.Coord);
                            continue;
                        }

                        if (meshes >= config.maxMeshUploadsPerFrame || Time.realtimeSinceStartupAsDouble - started > budget)
                        {
                            continue;
                        }

                        if (!NeighborsGenerated(slot.Coord))
                        {
                            continue;
                        }

                        StartMeshing(slot);
                        meshes++;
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

        private void StartGeneration(Slot slot)
        {
            slot.Voxels = new VoxelChunk(slot.Coord, Allocator.Persistent);
            int2 origin = new int2(slot.Coord.X * VoxelChunk.SizeX, slot.Coord.Z * VoxelChunk.SizeZ);

            var job = new ChunkGenerateJob
            {
                Profile = _profile,
                Origin = origin,
                Blocks = slot.Voxels.Blocks
            };

            slot.Handle = job.Schedule();
            slot.Stage = Stage.Generating;
        }

        private bool NeighborsGenerated(ChunkCoord coord)
        {
            return IsGenerated(new ChunkCoord(coord.X - 1, coord.Z)) &&
                   IsGenerated(new ChunkCoord(coord.X + 1, coord.Z)) &&
                   IsGenerated(new ChunkCoord(coord.X, coord.Z - 1)) &&
                   IsGenerated(new ChunkCoord(coord.X, coord.Z + 1));
        }

        private bool NeighbourMeshing(ChunkCoord coord)
        {
            for (int dir = 0; dir < 4; dir++)
            {
                ChunkCoord neighbour = dir switch
                {
                    0 => new ChunkCoord(coord.X - 1, coord.Z),
                    1 => new ChunkCoord(coord.X + 1, coord.Z),
                    2 => new ChunkCoord(coord.X, coord.Z - 1),
                    _ => new ChunkCoord(coord.X, coord.Z + 1)
                };

                if (_slots.TryGetValue(neighbour, out Slot slot) && slot.Stage == Stage.Meshing)
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsGenerated(ChunkCoord coord)
        {
            return _slots.TryGetValue(coord, out Slot slot) &&
                   slot.Stage != Stage.Queued &&
                   slot.Stage != Stage.Generating &&
                   slot.Voxels != null;
        }

        private void WakeNeighbors(ChunkCoord coord)
        {
            for (int dir = 0; dir < 4; dir++)
            {
                ChunkCoord neighbour = dir switch
                {
                    0 => new ChunkCoord(coord.X - 1, coord.Z),
                    1 => new ChunkCoord(coord.X + 1, coord.Z),
                    2 => new ChunkCoord(coord.X, coord.Z - 1),
                    _ => new ChunkCoord(coord.X, coord.Z + 1)
                };

                if (!_slots.TryGetValue(neighbour, out Slot slot) || slot.UnloadRequested)
                {
                    continue;
                }

                if (slot.Stage == Stage.Ready)
                {
                    slot.Stage = Stage.Generated;
                    Enqueue(slot);
                }
            }
        }

        private void StartMeshing(Slot slot)
        {
            Slot xm = _slots[new ChunkCoord(slot.Coord.X - 1, slot.Coord.Z)];
            Slot xp = _slots[new ChunkCoord(slot.Coord.X + 1, slot.Coord.Z)];
            Slot zm = _slots[new ChunkCoord(slot.Coord.X, slot.Coord.Z - 1)];
            Slot zp = _slots[new ChunkCoord(slot.Coord.X, slot.Coord.Z + 1)];

            var opaque = new MeshBuffers();
            opaque.Allocate(Allocator.Persistent);
            var water = new MeshBuffers();
            water.Allocate(Allocator.Persistent);

            var job = new ChunkMeshJob
            {
                TileInset = _tileInset,
                Blocks = slot.Voxels.Blocks,
                NeighborXm = xm.Voxels.Blocks,
                NeighborXp = xp.Voxels.Blocks,
                NeighborZm = zm.Voxels.Blocks,
                NeighborZp = zp.Voxels.Blocks,
                HasXm = 1,
                HasXp = 1,
                HasZm = 1,
                HasZp = 1,
                Visuals = _visuals,
                Flags = _flags,
                Opaque = opaque,
                Water = water
            };

            slot.OpaqueBuffers = opaque;
            slot.WaterBuffers = water;
            slot.Handle = job.Schedule();
            slot.Stage = Stage.Meshing;
        }

        private void Upload(Slot slot)
        {
            slot.OpaqueMesh = BuildMesh(slot.OpaqueMesh, slot.OpaqueBuffers, "block_" + slot.Coord);
            slot.WaterMesh = BuildMesh(slot.WaterMesh, slot.WaterBuffers, "water_" + slot.Coord);

            EnsureViews(slot);

            slot.OpaqueFilter.sharedMesh = slot.OpaqueMesh;
            slot.WaterFilter.sharedMesh = slot.WaterMesh;

            if (config.addCollider)
            {
                slot.GroundCollider.sharedMesh = slot.OpaqueMesh;
                slot.GroundCollider.enabled = slot.OpaqueMesh.vertexCount > 0;
            }
        }

        private Mesh BuildMesh(Mesh previous, MeshBuffers buffers, string name)
        {
            if (previous != null)
            {
                DestroyImmediate(previous);
            }

            var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
            int count = buffers.Positions.Length;

            if (count == 0)
            {
                return mesh;
            }

            var vertices = new List<Vector3>(count);
            var normals = new List<Vector3>(count);
            var uvs = new List<Vector2>(count);

            for (int i = 0; i < count; i++)
            {
                float3 position = buffers.Positions[i];
                float3 normal = buffers.Normals[i];
                float2 uv = buffers.Uvs[i];
                vertices.Add(new Vector3(position.x, position.y, position.z));
                normals.Add(new Vector3(normal.x, normal.y, normal.z));
                uvs.Add(new Vector2(uv.x, uv.y));
            }

            var triangles = new List<int>(buffers.Triangles.Length);
            for (int i = 0; i < buffers.Triangles.Length; i++)
            {
                triangles.Add(buffers.Triangles[i]);
            }

            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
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

            slot.Root = new GameObject("Chunk " + slot.Coord)
            {
                transform = { parent = transform, localPosition = new Vector3(slot.Coord.X * VoxelChunk.SizeX, 0f, slot.Coord.Z * VoxelChunk.SizeZ) }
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
            if (slot.Stage == Stage.Generating || slot.Stage == Stage.Meshing)
            {
                return false;
            }

            if (slot.Stage == Stage.Generated && NeighbourMeshing(slot.Coord))
            {
                return false;
            }

            DestroySlot(slot);
            Dequeue(slot);
            return true;
        }

        private void DestroySlot(Slot slot)
        {
            slot.Voxels?.Dispose();
            slot.Voxels = null;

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
        }

        private void DisposeAll()
        {
            if (!_ready)
            {
                return;
            }

            _ready = false;

            foreach (Slot slot in _queue)
            {
                if (slot.Stage == Stage.Generating || slot.Stage == Stage.Meshing)
                {
                    slot.Handle.Complete();
                }
            }

            foreach (KeyValuePair<ChunkCoord, Slot> pair in _slots)
            {
                if (pair.Value.Stage == Stage.Meshing)
                {
                    pair.Value.OpaqueBuffers.Dispose();
                    pair.Value.WaterBuffers.Dispose();
                }

                DestroySlot(pair.Value);
            }

            _slots.Clear();
            _queue.Clear();

            if (_flags.IsCreated) _flags.Dispose();
            if (_visuals.IsCreated) _visuals.Dispose();
            if (_atlas != null) DestroyImmediate(_atlas);
            if (_opaqueMaterial != null) DestroyImmediate(_opaqueMaterial);
            if (_waterMaterial != null) DestroyImmediate(_waterMaterial);
        }
    }
}
