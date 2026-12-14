using System.Collections.Generic;
using System.IO;
using SimLife.Player;
using SimLife.UI;
using SimLife.World;
using SimLife.World.Generation;
using SimLife.World.Smooth;
using SimLife.World.Streaming;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace SimLife.EditorTools
{
    internal static class SmoothTerrainTools
    {
        private const string ScenesFolder = "Assets/_Project/Scenes";
        private const string ScenePath = ScenesFolder + "/Dev_SmoothWorld.unity";
        private const string ConfigPath = "Assets/_Project/Settings/WorldConfig.asset";

        [MenuItem("SimLife/Tools - Criar cena de terreno suave", false, 21)]
        private static void BuildSmoothScene()
        {
            if (GraphicsSettings.currentRenderPipeline == null &&
                EditorUtility.DisplayDialog("SimLife",
                    "O projeto ainda esta em Built-in RP, entao o terreno vai renderizar sem Iluminacao/URP corretos.\n\nCriar e ativar o asset URP agora?",
                    "Criar e ativar", "Continuar mesmo assim"))
            {
                SimLifeProjectSetup.CreateUrpAssets();
            }

            var active = EditorSceneManager.GetActiveScene();
            if (active.isDirty && !EditorUtility.DisplayDialog("SimLife", "A cena atual tem alteracoes nao salvas. Descartar e criar a cena de terreno suave?", "Continuar", "Cancelar"))
            {
                return;
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            WorldConfig config = LoadOrCreateConfig();

            GameObject lightObject = new GameObject("Directional Light");
            lightObject.transform.rotation = Quaternion.Euler(48f, 34f, 0f);
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            light.intensity = 1.15f;

            GameObject anchor = new GameObject("WorldAnchor");
            anchor.transform.position = new Vector3(0f, 90f, 0f);

            GameObject world = new GameObject("World (Smooth)");
            var stream = world.AddComponent<SmoothWorldStream>();
            stream.config = config;

            // Jogador em primeira pessoa + pincel de terreno + HUD.
            var playerObject = new GameObject("Player") { layer = 2 };
            playerObject.transform.position = new Vector3(0f, 92f, -24f);
            var character = playerObject.AddComponent<CharacterController>();
            character.height = 1.8f;
            character.radius = 0.35f;
            character.center = new Vector3(0f, 0.9f, 0f);
            character.stepOffset = 0.35f;
            character.slopeLimit = 52f;
            character.skinWidth = 0.05f;

            var playerController = playerObject.AddComponent<FirstPersonController>();
            playerController.world = stream;

            var cameraObject = new GameObject("Player Camera") { tag = "MainCamera" };
            cameraObject.transform.SetParent(playerObject.transform, false);
            cameraObject.transform.localPosition = new Vector3(0f, 1.65f, 0f);
            var camera = cameraObject.AddComponent<Camera>();
            camera.fieldOfView = 72f;
            camera.nearClipPlane = 0.08f;
            camera.farClipPlane = 700f;
            cameraObject.AddComponent<AudioListener>();
            playerController.cameraTransform = cameraObject.transform;

            stream.target = playerObject.transform;

            var brush = playerObject.AddComponent<TerrainBrushController>();
            brush.world = stream;
            brush.viewCamera = camera;

            var hudObject = new GameObject("HUD");
            var hud = hudObject.AddComponent<TerrainHud>();
            hud.brush = brush;
            hud.player = playerController;
            hud.world = stream;

            SimLifeVisualPackage.Apply();

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
            Debug.Log("[SimLife] Cena suave criada em " + ScenePath + ". Aperte Play: WASD/mouse, 1-5 escolhe pincel, roda muda o raio, R troca a tinta, botao esquerdo esculpe.");
        }

        [MenuItem("SimLife/Tools - Autoteste malha suave", false, 22)]
        private static void RunSelfTest()
        {
            WorldConfig config = LoadOrCreateConfig();
            TerrainProfile profile = BuildProfile(config);
            var edits = new TerrainEdits(profile);

            // Edicoes de proposito cruzando a fronteira x = 32 e a fronteira z = 0/32.
            float h1 = edits.Height(30, 4);
            edits.ApplyOp(TerrainOpMath.SubtractSphere(new float3(30f, h1 + 1f, 4f), 6f));
            float h2 = edits.Height(-10, 12);
            edits.ApplyOp(TerrainOpMath.AddSphere(new float3(-10f, h2 + 2f, 12f), 4f));
            float h3 = edits.Height(8, -10);
            edits.ApplyOp(TerrainOpMath.PaintSphere(new float3(8f, h3 + 0.5f, -10f), 5f, (byte)SmoothMaterial.Sand));
            float h4 = edits.Height(-8, -8);
            edits.ApplyOp(TerrainOpMath.Make(OpType.Smooth, Shape.Sphere, new float3(-8f, h4, -8f), float3.zero, new float3(5f, 0f, 0f), 0.7f, 0f, 0));
            float h5 = edits.Height(12, -20);
            edits.ApplyOp(TerrainOpMath.FlattenSphere(new float3(12f, h5, -20f), 5f, new float3(0f, 1f, 0f), 0.8f, 1.5f));

            var chunks = new Dictionary<ChunkCoord, ChunkData>();
            var timer = new System.Diagnostics.Stopwatch();
            double totalMs = 0.0;
            int missingQuads = 0;
            int inverted = 0;
            int degenerate = 0;
            int totalVerts = 0;
            int totalTris = 0;

            var positions = new List<Vector3>();
            var triangles = new List<int>();
            var vertexIndex = new Dictionary<(int, int, int), int>();

            for (int cz = -1; cz <= 1; cz++)
            {
                for (int cx = -1; cx <= 1; cx++)
                {
                    var coord = new ChunkCoord(cx, cz);
                    ChunkData data = RunChunk(profile, edits, coord, out ChunkStats stats);
                    totalMs += stats.Milliseconds;
                    missingQuads += stats.MissingQuads;
                    totalVerts += stats.Quads;
                    totalTris += stats.Triangles;

                    for (int i = 0; i < data.Triangles.Count; i += 3)
                    {
                        Vector3 a = data.Positions[data.Triangles[i]];
                        Vector3 b = data.Positions[data.Triangles[i + 1]];
                        Vector3 c = data.Positions[data.Triangles[i + 2]];
                        Vector3 na = data.Normals[data.Triangles[i]];
                        Vector3 nb = data.Normals[data.Triangles[i + 1]];
                        Vector3 nc = data.Normals[data.Triangles[i + 2]];

                        Vector3 geometric = Vector3.Cross(b - a, c - a);
                        if (geometric.sqrMagnitude < 1e-10f)
                        {
                            degenerate++;
                        }
                        else if (Vector3.Dot(geometric, na + nb + nc) < 0f)
                        {
                            inverted++;
                        }

                        int ia = Weld(a, vertexIndex, positions);
                        int ib = Weld(b, vertexIndex, positions);
                        int ic = Weld(c, vertexIndex, positions);
                        data.GlobalTriangles.Add(ia);
                        data.GlobalTriangles.Add(ib);
                        data.GlobalTriangles.Add(ic);
                    }

                    chunks[coord] = data;
                }
            }

            var edgeMap = new Dictionary<(int, int), (int Count, int Balance)>();
            foreach (KeyValuePair<ChunkCoord, ChunkData> pair in chunks)
            {
                List<int> tris = pair.Value.GlobalTriangles;
                for (int i = 0; i < tris.Count; i += 3)
                {
                    AddEdge(edgeMap, tris[i], tris[i + 1]);
                    AddEdge(edgeMap, tris[i + 1], tris[i + 2]);
                    AddEdge(edgeMap, tris[i + 2], tris[i]);
                }
            }

            int openEdges = 0;
            int rimEdges = 0;
            int interiorHoles = 0;
            int nonManifold = 0;
            int windingErrors = 0;

            foreach (KeyValuePair<(int, int), (int Count, int Balance)> pair in edgeMap)
            {
                var stats = pair.Value;
                if (stats.Count == 1)
                {
                    openEdges++;
                    Vector3 pa = positions[pair.Key.Item1];
                    Vector3 pb = positions[pair.Key.Item2];
                    if (IsOnRim(pa) || IsOnRim(pb))
                    {
                        rimEdges++;
                    }
                    else
                    {
                        interiorHoles++;
                    }
                }
                else if (stats.Count > 2)
                {
                    nonManifold++;
                }
                else if (stats.Count == 2 && stats.Balance != 0)
                {
                    windingErrors++;
                }
            }

            // Triangulos com normal de vertice oposta a face so aparecem em dobras fortes/superficies
            // tangentes (raro); o resto da topologia precisa ser exato.
            bool invertedOk = inverted * 500 <= totalTris;
            bool ok = missingQuads == 0 && interiorHoles == 0 && nonManifold == 0 && windingErrors == 0 &&
                degenerate == 0 && invertedOk;

            var builder = new System.Text.StringBuilder();
            builder.AppendLine("[SimLife] Autoteste terreno suave: " + (ok ? "OK" : "FALHOU"));
            builder.AppendLine("  Chunks (3x3) ....... " + chunks.Count + " (" + totalMs.ToString("0.0") + " ms total, " + (totalMs / chunks.Count).ToString("0.0") + " ms/chunk)");
            builder.AppendLine("  Quads / triangulos . " + totalVerts + " / " + totalTris);
            builder.AppendLine("  Quads sem celula ... " + missingQuads);
            builder.AppendLine("  Arestas abertas .... " + openEdges + " (borda externa " + rimEdges + ", buracos internos " + interiorHoles + ")");
            builder.AppendLine("  Nao-manifold ....... " + nonManifold);
            builder.AppendLine("  Winding invertido .. " + windingErrors + " (topologia) | normais em dobra: " + inverted + " | degenerados: " + degenerate);
            builder.AppendLine("  Edicoes ............ " + edits.EditedChunkCount + " chunks, " + edits.EditedNodeCount + " nos delta");
            Debug.Log(builder.ToString());
            EditorUtility.DisplayDialog("SimLife - Autoteste terreno suave", builder.ToString(), "OK");
        }

        private sealed class ChunkData
        {
            public List<Vector3> Positions = new List<Vector3>();
            public List<Vector3> Normals = new List<Vector3>();
            public List<int> Triangles = new List<int>();
            public List<int> GlobalTriangles = new List<int>();
        }

        private struct ChunkStats
        {
            public double Milliseconds;
            public int Quads;
            public int Triangles;
            public int MissingQuads;
        }

        private static ChunkData RunChunk(TerrainProfile profile, TerrainEdits edits, ChunkCoord coord, out ChunkStats stats)
        {
            SmoothMeshBuffers buffers = new SmoothMeshBuffers();
            buffers.Allocate(Allocator.Persistent, 8192);
            NativeArray<TerrainDelta> deltas = edits.GetDeltas(coord, Allocator.Persistent, out bool hasMaterial);
            var counters = new NativeArray<int>(4, Allocator.Persistent);
            SmoothTerrainField.CaveOffsets(profile.Seed, out float3 caveA, out float3 caveB);

            var job = new ChunkSmoothMeshJob
            {
                Profile = profile,
                CaveOffsetA = caveA,
                CaveOffsetB = caveB,
                OriginX = coord.X * SmoothGrid.ChunkMetersX,
                OriginZ = coord.Z * SmoothGrid.ChunkMetersZ,
                SeaLevel = profile.SeaLevel,
                TileInset = 1f / 256f,
                Deltas = deltas,
                DeltaCount = deltas.Length,
                UseLatticeMaterial = (byte)(hasMaterial ? 1 : 0),
                Buffers = buffers,
                Counters = counters
            };

            var timer = new System.Diagnostics.Stopwatch();
            timer.Start();
            job.Schedule().Complete();
            timer.Stop();

            var data = new ChunkData();
            Vector3 origin = new Vector3(coord.X * SmoothGrid.ChunkMetersX, 0f, coord.Z * SmoothGrid.ChunkMetersZ);

            for (int i = 0; i < buffers.Positions.Length; i++)
            {
                float3 p = buffers.Positions[i];
                float3 n = buffers.Normals[i];
                data.Positions.Add(new Vector3(p.x, p.y, p.z) + origin);
                data.Normals.Add(new Vector3(n.x, n.y, n.z));
            }

            for (int i = 0; i < buffers.Triangles.Length; i++)
            {
                data.Triangles.Add(buffers.Triangles[i]);
            }

            stats = new ChunkStats
            {
                Milliseconds = timer.Elapsed.TotalMilliseconds,
                Quads = counters[1],
                Triangles = buffers.Triangles.Length / 3,
                MissingQuads = counters[2]
            };

            deltas.Dispose();
            counters.Dispose();
            buffers.Dispose();
            return data;
        }

        private static int Weld(Vector3 position, Dictionary<(int, int, int), int> index, List<Vector3> positions)
        {
            var key = (
                Mathf.RoundToInt(position.x * 200f),
                Mathf.RoundToInt(position.y * 200f),
                Mathf.RoundToInt(position.z * 200f));

            if (!index.TryGetValue(key, out int id))
            {
                id = positions.Count;
                index[key] = id;
                positions.Add(position);
            }

            return id;
        }

        private static void AddEdge(Dictionary<(int, int), (int Count, int Balance)> map, int a, int b)
        {
            int lo = a < b ? a : b;
            int hi = a < b ? b : a;
            map.TryGetValue((lo, hi), out (int Count, int Balance) stats);
            stats.Count++;
            stats.Balance += a < b ? 1 : -1;
            map[(lo, hi)] = stats;
        }

        private static bool IsOnRim(Vector3 p)
        {
            const float rim = 31f;
            return p.x < -rim || p.x > 63f || p.z < -rim || p.z > 63f || p.y > SmoothGrid.ChunkMetersY - 1f;
        }

        private static WorldConfig LoadOrCreateConfig()
        {
            var config = AssetDatabase.LoadAssetAtPath<WorldConfig>(ConfigPath);
            if (config != null)
            {
                return config;
            }

            string directory = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            config = ScriptableObject.CreateInstance<WorldConfig>();
            AssetDatabase.CreateAsset(config, ConfigPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return config;
        }

        private static TerrainProfile BuildProfile(WorldConfig config)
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
    }
}
