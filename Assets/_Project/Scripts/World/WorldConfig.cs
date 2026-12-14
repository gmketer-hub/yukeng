using UnityEngine;

namespace SimLife.World
{
    [CreateAssetMenu(fileName = "WorldConfig", menuName = "SimLife/World Config", order = 0)]
    public class WorldConfig : ScriptableObject
    {
        [Header("Identidade")]
        public int seed = 20261213;

        [Header("Streaming (1 chunk = 32x32m)")]
        [Range(1, 16)] public int loadRadiusChunks = 5;
        [Range(1, 24)] public int unloadRadiusChunks = 7;
        [Range(0.5f, 16f)] public float generationBudgetMs = 6f;
        [Range(1, 16)] public int maxGenStartsPerFrame = 4;
        [Range(1, 8)] public int maxMeshUploadsPerFrame = 2;

        [Header("Relevo")]
        [Range(1, 90)] public int seaLevel = 40;
        [Range(0f, 80f)] public float baseHeight = 34f;
        [Range(0f, 60f)] public float hillAmplitude = 18f;
        [Range(0f, 90f)] public float mountainAmplitude = 46f;
        [Range(0f, 1f)] public float mountainCoverage = 0.22f;
        [Range(0f, 1f)] public float lakeChance = 0.18f;

        [Header("Vegetacao")]
        [Range(0f, 1f)] public float forestDensity = 0.5f;
        [Range(1, 8)] public int treeMaxTrunk = 5;

        [Header("Subsolo")]
        [Range(0f, 1f)] public float coalChance = 0.03f;
        [Range(0f, 1f)] public float ironChance = 0.015f;

        [Header("Render")]
        public string opaqueShaderName = "Universal Render Pipeline/Lit";
        public bool addCollider = true;
        public Color waterColor = new Color(0.15f, 0.38f, 0.58f, 0.72f);

        [Header("Atlas (16x16 tiles, mesma ordem de BlockTiles)")]
        [Tooltip("Albedo. Vazio = atlas procedural 256px (placeholder). Tile: 128 ou 256px, seamless.")]
        public Texture2D baseMap;

        [Tooltip("Normais do mesmo layout do albedo. Importar como Texture Type: Normal Map.")]
        public Texture2D normalMap;

        [Tooltip("R = metallic, A = smoothness. Importar com sRGB desligado.")]
        public Texture2D maskMap;

        [Tooltip("Oclusao de canal verde (G). Opcional, o SSAO ja cobre a maior parte.")]
        public Texture2D occlusionMap;

        [Header("PBR")]
        [Range(0f, 2f)] public float normalScale = 1f;
        [Range(0f, 1f)] public float occlusionStrength = 1f;
        [Range(0f, 1f)] public float smoothness = 0.15f;
        [Range(0f, 1f)] public float metallic = 0f;
    }
}
