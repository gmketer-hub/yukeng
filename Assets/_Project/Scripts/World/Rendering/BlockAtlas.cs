using UnityEngine;

namespace SimLife.World.Rendering
{
    public static class BlockAtlas
    {
        public const int TilePixels = 16;
        public const int SizePixels = TilePixels * BlockTiles.TilesPerRow;

        private static readonly Color[] TileBase =
        {
            new Color(0.36f, 0.60f, 0.25f), // Grama topo
            new Color(0.45f, 0.33f, 0.21f), // Grama lateral
            new Color(0.45f, 0.33f, 0.21f), // Terra
            new Color(0.52f, 0.52f, 0.55f), // Pedra
            new Color(0.46f, 0.46f, 0.49f), // Pedregulho
            new Color(0.83f, 0.77f, 0.55f), // Areia
            new Color(0.55f, 0.52f, 0.48f), // Cascalho
            new Color(0.34f, 0.25f, 0.15f), // Tronco lateral
            new Color(0.55f, 0.42f, 0.25f), // Tronco topo
            new Color(0.23f, 0.45f, 0.20f), // Folhagem
            new Color(0.52f, 0.52f, 0.55f), // Minerio de carvao
            new Color(0.52f, 0.52f, 0.55f), // Minerio de ferro
            new Color(0.25f, 0.50f, 0.75f), // Agua
            new Color(0.92f, 0.95f, 0.98f), // Neve
            new Color(0.63f, 0.60f, 0.55f), // Argila
            new Color(0.20f, 0.20f, 0.23f)  // Rocha matriz
        };

        private static readonly float[] TileGrain =
        {
            0.10f, 0.10f, 0.10f, 0.08f, 0.12f, 0.07f, 0.14f, 0.10f,
            0.08f, 0.18f, 0.08f, 0.08f, 0.05f, 0.04f, 0.09f, 0.16f
        };

        public static Texture2D Build()
        {
            var pixels = new Color32[SizePixels * SizePixels];

            for (int tile = 0; tile < TileBase.Length; tile++)
            {
                int originX = (tile % BlockTiles.TilesPerRow) * TilePixels;
                int originY = (tile / BlockTiles.TilesPerRow) * TilePixels;

                for (int y = 0; y < TilePixels; y++)
                {
                    for (int x = 0; x < TilePixels; x++)
                    {
                        pixels[(originY + y) * SizePixels + originX + x] = TilePixel(tile, x, y);
                    }
                }
            }

            var texture = new Texture2D(SizePixels, SizePixels, TextureFormat.RGBA32, true)
            {
                name = "SimLifeBlockAtlas",
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp
            };

            texture.SetPixels32(pixels);
            texture.Apply(true, false);
            return texture;
        }

        private static Color32 TilePixel(int tile, int x, int y)
        {
            Color color = TileBase[tile];
            float grain = TileGrain[tile];
            float hash = (HashPixel(x + tile * 31, y + tile * 57) & 255) / 255f;
            color *= 1f - grain * 0.5f + grain * hash;

            switch (tile)
            {
                case BlockTiles.GrassSide:
                {
                    if (y >= TilePixels - 4)
                    {
                        color = TileBase[BlockTiles.GrassTop] * (0.92f + 0.08f * hash);
                    }
                    else if (y == TilePixels - 5 && hash > 0.5f)
                    {
                        color = Color.Lerp(color, TileBase[BlockTiles.GrassTop], 0.6f);
                    }
                    break;
                }
                case BlockTiles.LogSide:
                {
                    if (x % 4 == 0)
                    {
                        color *= 0.78f;
                    }
                    break;
                }
                case BlockTiles.LogTop:
                {
                    float dx = x - TilePixels * 0.5f;
                    float dy = y - TilePixels * 0.5f;
                    if ((int)(Mathf.Sqrt(dx * dx + dy * dy) * 2f) % 2 == 0)
                    {
                        color *= 0.82f;
                    }
                    break;
                }
                case BlockTiles.CoalOre:
                {
                    if (NearBlob(x, y, 5, 11, 3) || NearBlob(x, y, 11, 5, 2))
                    {
                        color = new Color(0.10f, 0.10f, 0.11f);
                    }
                    break;
                }
                case BlockTiles.IronOre:
                {
                    if (NearBlob(x, y, 10, 10, 3) || NearBlob(x, y, 5, 5, 2))
                    {
                        color = new Color(0.72f, 0.55f, 0.40f);
                    }
                    break;
                }
                case BlockTiles.Cobblestone:
                {
                    if (x % 8 == 0 || y % 8 == 0)
                    {
                        color *= 0.65f;
                    }
                    break;
                }
                case BlockTiles.Bedrock:
                {
                    if (hash > 0.62f)
                    {
                        color *= 1.6f;
                    }
                    break;
                }
            }

            return new Color32(
                (byte)(Mathf.Clamp01(color.r) * 255f),
                (byte)(Mathf.Clamp01(color.g) * 255f),
                (byte)(Mathf.Clamp01(color.b) * 255f),
                255);
        }

        private static bool NearBlob(int x, int y, int centerX, int centerY, int radius)
        {
            int dx = x - centerX;
            int dy = y - centerY;
            return dx * dx + dy * dy <= radius * radius;
        }

        private static uint HashPixel(int x, int y)
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }

        public static Material CreateOpaqueMaterial(WorldConfig config, Texture texture)
        {
            var material = new Material(ResolveShader(config))
            {
                name = "SimLifeBlocks",
                hideFlags = HideFlags.DontSave
            };

            ConfigureOpaque(material, config, texture);
            return material;
        }

        public static Material CreateWaterMaterial(WorldConfig config, Texture texture)
        {
            var material = new Material(ResolveShader(config))
            {
                name = "SimLifeWater",
                hideFlags = HideFlags.DontSave
            };

            ConfigureWater(material, config, texture);
            return material;
        }

        public static void ConfigureWater(Material material, WorldConfig config, Texture texture)
        {
            ConfigureOpaque(material, config, texture);
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_AlphaClip", 0f);
            material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetColor("_BaseColor", config.waterColor);
            material.SetColor("_Color", config.waterColor);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.renderQueue = 3000;
        }

        /// <summary>
        /// Reaproveita o material existente: trocar atlas em Play nao precisa remalhar o mundo.
        /// </summary>
        public static void ConfigureOpaque(Material material, WorldConfig config, Texture texture)
        {
            bool urp = material.HasProperty("_Surface");

            if (urp)
            {
                material.SetTexture("_BaseMap", texture);
                material.SetColor("_BaseColor", Color.white);
            }
            else
            {
                material.mainTexture = texture;
            }

            if (config.normalMap != null)
            {
                material.SetTexture("_BumpMap", config.normalMap);
                material.SetFloat("_BumpScale", config.normalScale);
                material.EnableKeyword("_NORMALMAP");
            }
            else if (urp)
            {
                material.DisableKeyword("_NORMALMAP");
            }

            if (config.maskMap != null)
            {
                material.SetTexture("_MetallicGlossMap", config.maskMap);
                material.EnableKeyword("_METALLICSPECGLOSSMAP");
            }
            else if (urp)
            {
                material.DisableKeyword("_METALLICSPECGLOSSMAP");
            }

            if (config.occlusionMap != null)
            {
                material.SetTexture("_OcclusionMap", config.occlusionMap);
                material.SetFloat("_OcclusionStrength", config.occlusionStrength);
                material.EnableKeyword("_OCCLUSIONMAP");
            }
            else if (urp)
            {
                material.DisableKeyword("_OCCLUSIONMAP");
            }

            material.SetFloat("_Smoothness", config.smoothness);
            material.SetFloat("_Metallic", config.metallic);
        }

        public static Texture2D AlbedoFor(WorldConfig config, Texture2D procedural)
        {
            return config.baseMap != null ? config.baseMap : procedural;
        }

        /// <summary>
        /// Recuo de 1 texel na borda de cada tile, sem comer o desenho.
        /// </summary>
        public static float TileInset(Texture texture)
        {
            return 1f / Mathf.Max(BlockTiles.TilesPerRow, texture != null ? texture.width : SizePixels);
        }

        private static Shader ResolveShader(WorldConfig config)
        {
            Shader shader = Shader.Find(config.opaqueShaderName);
            if (shader != null)
            {
                return shader;
            }

            Debug.LogWarning("[SimLife] Shader \"" + config.opaqueShaderName + "\" nao encontrado, usando Standard. Converta o projeto para URP.");
            return Shader.Find("Standard");
        }
    }
}
