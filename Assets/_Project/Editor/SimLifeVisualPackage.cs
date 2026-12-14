using System;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace SimLife.EditorTools
{
    /// <summary>
    /// Pacote visual do mundo: HDR + ACES + MSAA + sombras em cascata, SSAO no renderer,
    /// Volume global, ceu procedural, ambient triluz, fog e camera. Nao toca em gameplay.
    /// </summary>
    internal static class SimLifeVisualPackage
    {
        private const string VolumeAssetPath = SimLifeProjectSetup.PipelineFolder + "/SimLifeVolume.asset";
        private const string SkyAssetPath = SimLifeProjectSetup.PipelineFolder + "/SimLifeSky.mat";
        private const string ProceduralSkyShader = "Skybox/Procedural";

        private const int MsaaSamples = 4;
        private const int MainLightShadowResolution = 2048;
        private const float ShadowDistance = 160f;

        // SSAO desta versao do URP so e configuravel pelo renderer feature (o volume moderno exige MODERN_SSAO).
        private const float SsaoIntensity = 2.2f;
        private const float SsaoRadius = 0.05f;
        private const float SsaoDirectLighting = 0.6f;

        [MenuItem("SimLife/Visual - Aplicar pacote visual (iluminacao + ssao + volume)", false, 20)]
        internal static void ApplyFromMenu()
        {
            Apply();
        }

        internal static bool Apply()
        {
            UniversalRenderPipelineAsset asset = EnsurePipeline();
            if (asset == null)
            {
                return false;
            }

            ConfigurePipeline(asset);

            bool ssao = EnsureSsao();
            VolumeProfile profile = EnsureVolume();
            ConfigureScene(profile);

            AssetDatabase.SaveAssets();
            Report(asset, ssao, profile);
            return true;
        }

        private static UniversalRenderPipelineAsset EnsurePipeline()
        {
            var asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(SimLifeProjectSetup.UrpAssetPath);
            if (asset != null)
            {
                return asset;
            }

            SimLifeProjectSetup.CreateUrpAssets();
            asset = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(SimLifeProjectSetup.UrpAssetPath);

            if (asset == null)
            {
                Debug.LogError("[SimLife] Nao encontrei o asset URP em " + SimLifeProjectSetup.UrpAssetPath + ". Rode Setup - Criar asset URP e ativar.");
            }

            return asset;
        }

        private static void ConfigurePipeline(UniversalRenderPipelineAsset asset)
        {
            asset.supportsHDR = true;
            asset.msaaSampleCount = MsaaSamples;
            asset.supportsCameraDepthTexture = true;
            asset.supportsCameraOpaqueTexture = false;
            asset.shadowDistance = ShadowDistance;
            asset.shadowCascadeCount = 4;
            asset.mainLightShadowmapResolution = MainLightShadowResolution;
            asset.colorGradingMode = ColorGradingMode.HighDynamicRange;
            asset.renderScale = 1f;

            // Suporta sombra suave e ligadas vem com setter interno: so da para escrever pela serializacao.
            var serialized = new SerializedObject(asset);
            Write(serialized, "m_MainLightShadowsSupported", p => p.boolValue = true);
            Write(serialized, "m_SoftShadowsSupported", p => p.boolValue = true);
            Write(serialized, "m_ShadowDepthBias", p => p.floatValue = 1f);
            Write(serialized, "m_ShadowNormalBias", p => p.floatValue = 1f);
            Write(serialized, "m_Cascade4Split", p => p.vector3Value = new Vector3(0.067f, 0.2f, 0.467f));
            serialized.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(asset);
        }

        private static bool EnsureSsao()
        {
            var data = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(SimLifeProjectSetup.RendererAssetPath);
            if (data == null)
            {
                Debug.LogError("[SimLife] Renderer ausente em " + SimLifeProjectSetup.RendererAssetPath + ", SSAO nao aplicado.");
                return false;
            }

            ScreenSpaceAmbientOcclusion feature = null;
            foreach (ScriptableRendererFeature candidate in data.rendererFeatures)
            {
                if (candidate is ScreenSpaceAmbientOcclusion match)
                {
                    feature = match;
                    break;
                }
            }

            if (feature == null)
            {
                feature = ScriptableObject.CreateInstance<ScreenSpaceAmbientOcclusion>();
                feature.name = "Screen Space Ambient Occlusion";
                AssetDatabase.AddObjectToAsset(feature, data);

                var list = new SerializedObject(data).FindProperty("m_RendererFeatures");
                if (list == null)
                {
                    Debug.LogError("[SimLife] m_RendererFeatures sumiu do renderer data, SSAO nao foi na lista.");
                    return false;
                }

                list.arraySize++;
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = feature;
                list.serializedObject.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(data);
            }

            TuneSsao(feature);
            return true;
        }

        private static void TuneSsao(ScreenSpaceAmbientOcclusion feature)
        {
            var serialized = new SerializedObject(feature);
            SerializedProperty settings = serialized.FindProperty("m_Settings");

            if (settings == null)
            {
                Debug.LogWarning("[SimLife] m_Settings nao existe mais no SSAO do URP, deixei os valores padrao.");
                return;
            }

            Write(settings, "Intensity", p => p.floatValue = SsaoIntensity);
            Write(settings, "Radius", p => p.floatValue = SsaoRadius);
            Write(settings, "DirectLightingStrength", p => p.floatValue = SsaoDirectLighting);
            Write(settings, "Samples", p => p.enumValueIndex = 0);        // 0 = High (12 amostras)
            Write(settings, "Source", p => p.enumValueIndex = 1);         // 1 = DepthNormals
            Write(settings, "BlurQuality", p => p.enumValueIndex = 0);    // 0 = bilateral
            Write(settings, "Downsample", p => p.boolValue = false);
            Write(settings, "AfterOpaque", p => p.boolValue = false);
            serialized.ApplyModifiedPropertiesWithoutUndo();

            EditorUtility.SetDirty(feature);
        }

        private static VolumeProfile EnsureVolume()
        {
            SimLifeProjectSetup.EnsureFolder(SimLifeProjectSetup.SettingsFolder, "RP");

            var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(VolumeAssetPath);
            if (profile == null)
            {
                profile = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(profile, VolumeAssetPath);
            }

            Tonemapping tone = GetOrAdd<Tonemapping>(profile);
            tone.mode.value = TonemappingMode.ACES;

            Bloom bloom = GetOrAdd<Bloom>(profile);
            bloom.intensity.value = 0.32f;
            bloom.threshold.value = 1.1f;
            bloom.scatter.value = 0.62f;
            bloom.highQualityFiltering.value = true;

            ColorAdjustments grade = GetOrAdd<ColorAdjustments>(profile);
            grade.postExposure.value = 0.12f;
            grade.contrast.value = 14f;
            grade.saturation.value = 8f;

            Vignette vignette = GetOrAdd<Vignette>(profile);
            vignette.intensity.value = 0.12f;
            vignette.smoothness.value = 0.4f;

            EditorUtility.SetDirty(profile);
            return profile;
        }

        private static T GetOrAdd<T>(VolumeProfile profile) where T : VolumeComponent
        {
            if (profile.TryGet<T>(out T existing))
            {
                return existing;
            }

            // AddObjectToAsset e o que faz o componente sobreviver ao salvar do asset.
            T component = profile.Add<T>(true);
            AssetDatabase.AddObjectToAsset(component, profile);
            EditorUtility.SetDirty(component);
            return component;
        }

        private static void ConfigureScene(VolumeProfile profile)
        {
            Material sky = EnsureSky();
            if (sky != null)
            {
                RenderSettings.skybox = sky;
            }

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.44f, 0.60f, 0.88f);
            RenderSettings.ambientEquatorColor = new Color(0.36f, 0.42f, 0.48f);
            RenderSettings.ambientGroundColor = new Color(0.20f, 0.17f, 0.14f);

            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.ExponentialSquared;
            RenderSettings.fogColor = new Color(0.68f, 0.79f, 0.92f);
            RenderSettings.fogDensity = 0.0022f;

            foreach (Light light in UnityEngine.Object.FindObjectsByType<Light>())
            {
                if (light.type != LightType.Directional)
                {
                    continue;
                }

                light.shadows = LightShadows.Soft;
                light.shadowStrength = 0.86f;
                light.color = new Color(1f, 0.96f, 0.88f);
                light.intensity = 1.35f;
            }

            Camera camera = Camera.main;
            if (camera != null)
            {
                camera.clearFlags = CameraClearFlags.Skybox;
                camera.allowHDR = true;
                camera.allowMSAA = true;
                camera.nearClipPlane = 0.1f;
                camera.farClipPlane = 420f;

                UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
                data.renderPostProcessing = true;
                data.requiresDepthTexture = true;

                // MSAA ja vem do asset (4x); antialiasing de pos aqui so ia amolecer a borda do voxel.
                data.antialiasing = AntialiasingMode.None;
            }

            EnsureGlobalVolume(profile);
        }

        private static void EnsureGlobalVolume(VolumeProfile profile)
        {
            Volume volume = UnityEngine.Object.FindAnyObjectByType<Volume>();

            if (volume == null)
            {
                var anchor = GameObject.Find("WorldAnchor");
                var go = new GameObject("Global Volume")
                {
                    transform = { position = anchor != null ? anchor.transform.position : Vector3.zero }
                };
                volume = go.AddComponent<Volume>();
            }

            volume.isGlobal = true;
            volume.priority = 10f;
            volume.sharedProfile = profile;

            if (!EditorApplication.isPlaying)
            {
                EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
            }
        }

        private static Material EnsureSky()
        {
            Shader shader = Shader.Find(ProceduralSkyShader);
            if (shader == null)
            {
                Debug.LogWarning("[SimLife] Shader \"" + ProceduralSkyShader + "\" indisponivel, mantive o ceu atual.");
                return AssetDatabase.LoadAssetAtPath<Material>(SkyAssetPath);
            }

            var sky = AssetDatabase.LoadAssetAtPath<Material>(SkyAssetPath);
            if (sky == null)
            {
                sky = new Material(shader) { name = "SimLifeSky" };
                AssetDatabase.CreateAsset(sky, SkyAssetPath);
            }
            else
            {
                sky.shader = shader;
            }

            sky.SetFloat("_SunSize", 0.045f);
            sky.SetFloat("_SunSizeConvergence", 5f);
            sky.SetFloat("_AtmosphereThickness", 1.1f);
            sky.SetFloat("_Exposure", 1.15f);
            sky.SetColor("_SkyTint", new Color(0.62f, 0.74f, 0.94f));
            sky.SetColor("_GroundColor", new Color(0.30f, 0.28f, 0.25f));
            EditorUtility.SetDirty(sky);
            return sky;
        }

        private static void Write(SerializedObject target, string name, Action<SerializedProperty> write)
        {
            SerializedProperty property = target.FindProperty(name);
            if (property == null)
            {
                Debug.LogWarning("[SimLife] Campo \"" + name + "\" nao existe mais no asset, deixei o valor padrao do URP.");
                return;
            }

            write(property);
        }

        private static void Write(SerializedProperty parent, string name, Action<SerializedProperty> write)
        {
            SerializedProperty property = parent.FindPropertyRelative(name);
            if (property == null)
            {
                Debug.LogWarning("[SimLife] Campo \"" + name + "\" nao existe mais em " + parent.propertyPath + ", deixei o padrao.");
                return;
            }

            write(property);
        }

        private static void Report(UniversalRenderPipelineAsset asset, bool ssao, VolumeProfile profile)
        {
            var builder = new StringBuilder();
            builder.Append("[SimLife] Pacote visual aplicado\n");
            builder.Append("  HDR ................ ").Append(asset.supportsHDR).Append('\n');
            builder.Append("  MSAA ............... ").Append(asset.msaaSampleCount).Append("x\n");
            builder.Append("  Sombras ............ ").Append(asset.shadowCascadeCount).Append(" cascatas, ")
                .Append(asset.mainLightShadowmapResolution).Append("px, ").Append(asset.shadowDistance).Append("m\n");
            builder.Append("  Depth texture ...... ").Append(asset.supportsCameraDepthTexture).Append('\n');
            builder.Append("  SSAO ............... ").Append(ssao ? "ativo no renderer" : "FALHOU").Append('\n');
            builder.Append("  Volume ............. ").Append(profile != null ? VolumeAssetPath : "FALHOU").Append('\n');
            builder.Append("  Ceu/fog/camera ..... ").Append(SkyAssetPath).Append(" + Global Volume na cena");
            Debug.Log(builder.ToString());
        }
    }
}
