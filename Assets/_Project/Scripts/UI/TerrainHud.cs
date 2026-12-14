using SimLife.Player;
using SimLife.World.Streaming;
using UnityEngine;

namespace SimLife.UI
{
    /// <summary>HUD em IMGUI do terreno suave: modos do pincel, raio, material e estado do streaming.</summary>
    public class TerrainHud : MonoBehaviour
    {
        public TerrainBrushController brush;
        public FirstPersonController player;
        public SmoothWorldStream world;

        private GUIStyle _title;
        private GUIStyle _text;
        private GUIStyle _chip;
        private GUIStyle _chipActive;
        private bool _stylesReady;
        private float _fps = 60f;

        private void Update()
        {
            if (Time.unscaledDeltaTime > 0.0001f)
            {
                _fps = Mathf.Lerp(_fps, 1f / Time.unscaledDeltaTime, 0.05f);
            }
        }

        private void OnGUI()
        {
            if (brush == null && world == null)
            {
                return;
            }

            EnsureStyles();
            const float width = 620f;
            const float height = 186f;
            var panel = new Rect(12f, 12f, width, height);
            Color previous = GUI.color;
            GUI.color = new Color(0.04f, 0.05f, 0.07f, 0.74f);
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = previous;

            float x = panel.x + 12f;
            float y = panel.y + 8f;
            GUI.Label(new Rect(x, y, width - 24f, 22f), "SimLife - Terreno Suave", _title);
            y += 26f;

            if (brush != null)
            {
                int activeMode = (int)brush.Mode;
                for (int i = 0; i < TerrainBrushController.ModeLabels.Length; i++)
                {
                    string label = (i + 1) + " " + TerrainBrushController.ModeLabels[i];
                    bool active = i == activeMode;
                    GUIStyle style = active ? _chipActive : _chip;
                    float chipWidth = style.CalcSize(new GUIContent(label)).x + 14f;
                    if (active)
                    {
                        GUI.color = new Color(0.95f, 0.65f, 0.2f, 0.95f);
                        GUI.DrawTexture(new Rect(x, y, chipWidth, 24f), Texture2D.whiteTexture);
                        GUI.color = previous;
                    }

                    GUI.Label(new Rect(x, y, chipWidth, 24f), label, style);
                    x += chipWidth + 6f;
                }

                x = panel.x + 12f;
                y += 30f;
                GUI.Label(new Rect(x, y, width - 24f, 20f),
                    "Raio: " + brush.Radius.ToString("0.0#") + " m (roda do mouse)   |   Tinta: " + brush.PaintLabel + " (R alterna)", _text);
                y += 20f;
                string target = brush.HasHit
                    ? "Alvo a " + brush.HitDistance.ToString("0.0") + " m"
                    : "Sem alvo ao alcance (" + brush.maxReach.ToString("0") + " m)";
                string locomotion = player != null ? (player.FlyMode ? "Voando" : "Andando") : "-";
                GUI.Label(new Rect(x, y, width - 24f, 20f), target + "   |   " + locomotion, _text);
                y += 22f;
            }

            if (world != null)
            {
                int editedChunks = world.Edits != null ? world.Edits.EditedChunkCount : 0;
                int editedNodes = world.Edits != null ? world.Edits.EditedNodeCount : 0;
                GUI.Label(new Rect(x, y, width - 24f, 20f),
                    "Chunks prontos: " + world.LoadedChunks + "   na fila: " + world.PendingChunks +
                    "   |   Edicoes: " + editedChunks + " chunks, " + editedNodes + " nos   |   " + _fps.ToString("0") + " FPS", _text);
                y += 20f;
            }

            GUI.Label(new Rect(x, y, width - 24f, 20f),
                "WASD mover | Mouse olhar | Shift correr | Espaco pular/voar | F voar | Ctrl/C descer | Esc soltar cursor", _text);

            if (brush != null && !brush.CursorLocked)
            {
                GUI.Label(new Rect(x, panel.y + height - 26f, width - 24f, 20f), "CURSOR LIVRE - clique para travar e usar o pincel", _chipActive);
            }
        }

        private void EnsureStyles()
        {
            if (_stylesReady)
            {
                return;
            }

            _stylesReady = true;
            _title = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold };
            _title.normal.textColor = new Color(1f, 0.92f, 0.78f);
            _text = new GUIStyle(GUI.skin.label) { fontSize = 13 };
            _text.normal.textColor = new Color(0.92f, 0.94f, 0.97f);
            _chip = new GUIStyle(GUI.skin.label) { fontSize = 13, alignment = TextAnchor.MiddleCenter };
            _chip.normal.textColor = new Color(0.82f, 0.86f, 0.92f);
            _chipActive = new GUIStyle(GUI.skin.label) { fontSize = 13, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            _chipActive.normal.textColor = new Color(0.08f, 0.07f, 0.05f);
        }
    }
}
