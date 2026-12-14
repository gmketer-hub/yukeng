using System.IO;
using SimLife.World;
using SimLife.World.Streaming;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace SimLife.EditorTools
{
    internal static class DevSceneBuilder
    {
        private const string ScenesFolder = "Assets/_Project/Scenes";
        private const string ScenePath = ScenesFolder + "/Dev_World.unity";
        private const string ConfigPath = "Assets/_Project/Settings/WorldConfig.asset";

        [MenuItem("SimLife/Tools - Criar cena de mundo dev", false, 20)]
        private static void BuildWorldScene()
        {
            if (GraphicsSettings.currentRenderPipeline == null &&
                EditorUtility.DisplayDialog("SimLife",
                    "O projeto ainda esta em Built-in RP, entao o terreno vai renderizar sem Iluminacao/URP corretos.\n\nCriar e ativar o asset URP agora?",
                    "Criar e ativar", "Continuar mesmo assim"))
            {
                SimLifeProjectSetup.CreateUrpAssets();
            }

            Scene active = EditorSceneManager.GetActiveScene();
            if (active.isDirty && !EditorUtility.DisplayDialog("SimLife", "A cena atual tem alteracoes nao salvas. Descartar e criar a cena de mundo?", "Continuar", "Cancelar"))
            {
                return;
            }

            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            WorldConfig config = LoadOrCreateConfig();

            GameObject cameraObject = new GameObject("Main Camera") { tag = "MainCamera" };
            cameraObject.transform.position = new Vector3(0f, 96f, -64f);
            cameraObject.transform.LookAt(new Vector3(0f, 44f, 48f));
            cameraObject.AddComponent<Camera>();
            cameraObject.AddComponent<AudioListener>();

            GameObject lightObject = new GameObject("Directional Light");
            lightObject.transform.rotation = Quaternion.Euler(48f, 34f, 0f);
            var light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            light.intensity = 1.15f;

            RenderSettings.fog = true;
            RenderSettings.fogColor = new Color(0.62f, 0.74f, 0.88f);
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogDensity = 0.0035f;

            GameObject anchor = new GameObject("WorldAnchor");
            anchor.transform.position = new Vector3(0f, 90f, 0f);

            GameObject world = new GameObject("World");
            var stream = world.AddComponent<WorldStream>();
            stream.config = config;
            stream.target = anchor.transform;

            // Ceu, ambient, fog, camera e Global Volume ficam por conta do pacote visual.
            SimLifeVisualPackage.Apply();

            EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            EditorSceneManager.SaveScene(EditorSceneManager.GetActiveScene(), ScenePath);
            Debug.Log("[SimLife] Cena criada em " + ScenePath + " com config " + ConfigPath + ". Aperte Play.");
        }

        private static WorldConfig LoadOrCreateConfig()
        {
            var config = AssetDatabase.LoadAssetAtPath<WorldConfig>(ConfigPath);
            if (config != null)
            {
                return config;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath));
            config = ScriptableObject.CreateInstance<WorldConfig>();
            AssetDatabase.CreateAsset(config, ConfigPath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            return config;
        }
    }
}
