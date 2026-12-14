using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SimLife.EditorTools
{
    internal static class SimLifeProjectSetup
    {
        internal const string SettingsFolder = "Assets/_Project/Settings";
        internal const string PipelineFolder = SettingsFolder + "/RP";
        internal const string UrpAssetPath = PipelineFolder + "/URP-SimLife.asset";
        internal const string RendererAssetPath = PipelineFolder + "/URP-SimLife_Renderer.asset";

        // LoadBuiltinRendererData e o unico caminho publico do URP que monta um renderer completo; ele grava em Assets/ primeiro.
        private const string StagingRendererPath = "Assets/UniversalRenderer.asset";

        private static readonly string[] RequiredTypes =
        {
            "URP|UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset, Unity.RenderPipelines.Universal.Runtime",
            "Input System|UnityEngine.InputSystem.InputAction, Unity.InputSystem",
            "Burst|Unity.Burst.BurstCompileAttribute, Unity.Burst",
            "Mathematics|Unity.Mathematics.math, Unity.Mathematics",
            "Collections|Unity.Collections.Allocator, Unity.Collections",
            "uGUI|UnityEngine.UI.Graphic, UnityEngine.UI"
        };

        [MenuItem("SimLife/Setup - Criar asset URP e ativar", false, 0)]
        internal static void CreateUrpAssets()
        {
            if (AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(UrpAssetPath) != null)
            {
                Debug.Log("[SimLife] Asset URP ja existe em " + UrpAssetPath + ", so reativando.");
                Apply();
                return;
            }

            if (File.Exists(StagingRendererPath) && File.Exists(RendererAssetPath))
            {
                Debug.LogError("[SimLife] Renderer sobrando em " + StagingRendererPath + " e um ja existe em " + RendererAssetPath + ". Apague o sobrando e rode de novo.");
                return;
            }

            EnsureFolder(SettingsFolder, "RP");

            if (File.Exists(StagingRendererPath))
            {
                Move(StagingRendererPath, RendererAssetPath);
            }

            UniversalRenderPipelineAsset asset = UniversalRenderPipelineAsset.Create();
            asset.LoadBuiltinRendererData(RendererType.UniversalRenderer);
            AssetDatabase.CreateAsset(asset, UrpAssetPath);
            Move(StagingRendererPath, RendererAssetPath);
            EditorUtility.SetDirty(asset);

            Apply();
        }

        [MenuItem("SimLife/Setup - Aplicar configuracao base", false, 1)]
        private static void Apply()
        {
            PlayerSettings.colorSpace = ColorSpace.Linear;

            // So atribui quando o asset existe: atribuir null derrubaria um pipeline ja ativado pelo Graphics settings.
            RenderPipelineAsset pipeline = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(UrpAssetPath);
            if (pipeline != null)
            {
                GraphicsSettings.defaultRenderPipeline = pipeline;
                QualitySettings.renderPipeline = pipeline;
            }
            else
            {
                Debug.LogWarning("[SimLife] Nenhum RenderPipelineAsset em " + UrpAssetPath + ". Rode SimLife > Setup - Criar asset URP e ativar.");
            }

            AssetDatabase.SaveAssets();
            Validate();
        }

        [MenuItem("SimLife/Setup - Validar configuracao", false, 2)]
        private static void Validate()
        {
            var report = new StringBuilder();
            report.AppendLine("=== SimLife - validacao do setup ===");

            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            Row(report, "Render pipeline", pipeline == null
                ? "BUILT-IN -> rode SimLife > Setup - Criar asset URP e ativar"
                : pipeline.name + "  [OK]");

            Row(report, "Color space", PlayerSettings.colorSpace == ColorSpace.Linear ? "Linear  [OK]" : PlayerSettings.colorSpace + "  [PENDENTE]");
            Row(report, "Input handler", "checar Project Settings > Player > Other Settings (esperado: Both)");

            foreach (string entry in RequiredTypes)
            {
                int split = entry.IndexOf('|');
                Row(report, entry.Substring(0, split), Type.GetType(entry.Substring(split + 1)) != null ? "presente  [OK]" : "FALTOU: pacote nao resolvido");
            }

            Debug.Log(report.ToString());
        }

        internal static void EnsureFolder(string parent, string name)
        {
            if (!AssetDatabase.IsValidFolder(parent + "/" + name))
            {
                AssetDatabase.CreateFolder(parent, name);
            }
        }

        private static void Move(string from, string to)
        {
            string error = AssetDatabase.MoveAsset(from, to);
            if (!string.IsNullOrEmpty(error))
            {
                Debug.LogWarning("[SimLife] MoveAsset " + from + " -> " + to + ": " + error);
            }
        }

        private static void Row(StringBuilder report, string key, string value)
        {
            report.Append("  ").Append(key.PadRight(17)).Append(' ').AppendLine(value);
        }
    }
}
