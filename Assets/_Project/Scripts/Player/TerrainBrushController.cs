using SimLife.World.Smooth;
using SimLife.World.Streaming;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;

namespace SimLife.Player
{
    public enum TerrainBrushMode : byte
    {
        Dig = 0,
        Place = 1,
        Smooth = 2,
        Flatten = 3,
        Paint = 4
    }

    /// <summary>
    /// Pincel de terreno: mira pelo centro da camera, mostra um anel de previa sobre a superficie
    /// e aplica as operacoes SDF do SmoothWorldStream com o botao esquerdo.
    /// </summary>
    public class TerrainBrushController : MonoBehaviour
    {
        public static readonly string[] ModeLabels = { "Cavar", "Aterrar", "Alisar", "Nivelar", "Pintar" };

        public static readonly SmoothMaterial[] PaintMaterials =
        {
            SmoothMaterial.Grass, SmoothMaterial.Dirt, SmoothMaterial.Stone, SmoothMaterial.Sand, SmoothMaterial.Snow,
            SmoothMaterial.Clay, SmoothMaterial.Gravel, SmoothMaterial.Bedrock, SmoothMaterial.CoalOre, SmoothMaterial.IronOre
        };

        public static readonly string[] PaintLabels =
        {
            "Grama", "Terra", "Pedra", "Areia", "Neve", "Argila", "Cascalho", "Rocha-mae", "Carvao", "Ferro"
        };

        public SmoothWorldStream world;
        public Camera viewCamera;
        public float maxReach = 34f;
        public float minRadius = 0.5f;
        public float maxRadius = 12f;
        public float radiusStep = 0.5f;
        public float defaultRadius = 3f;
        public float repeatInterval = 0.14f;

        public TerrainBrushMode Mode { get; private set; }
        public float Radius { get; private set; }
        public int PaintIndex { get; private set; }
        public SmoothMaterial PaintMaterial => PaintMaterials[PaintIndex];
        public string PaintLabel => PaintLabels[PaintIndex];
        public string ModeLabel => ModeLabels[(int)Mode];
        public bool HasHit { get; private set; }
        public float HitDistance { get; private set; }
        public Vector3 HitPoint { get; private set; }
        public Vector3 HitNormal { get; private set; } = Vector3.up;
        public bool CursorLocked => Cursor.lockState == CursorLockMode.Locked;

        private const int RingSegments = 56;
        private LineRenderer _ring;
        private Material _ringMaterial;
        private float _nextApply;
        private bool _wasCursorLocked;

        private void Awake()
        {
            // Lattice do mesher tem 0.5 m; abaixo de ~0.43 m o pincel pode nao acertar nenhum no.
            // Forcado aqui para cenas antigas que serializaram um minimo maior.
            minRadius = 0.5f;
            Radius = Mathf.Clamp(defaultRadius, minRadius, maxRadius);
            if (viewCamera == null)
            {
                viewCamera = GetComponentInChildren<Camera>();
                if (viewCamera == null)
                {
                    viewCamera = Camera.main;
                }
            }

            CreateRing();
        }

        private void OnDestroy()
        {
            if (_ring != null)
            {
                Destroy(_ring.gameObject);
            }

            if (_ringMaterial != null)
            {
                Destroy(_ringMaterial);
            }
        }

        private void Update()
        {
            if (viewCamera == null || world == null)
            {
                if (_ring != null)
                {
                    _ring.enabled = false;
                }
                return;
            }

            // O clique que trava o cursor nao deve cavar junto.
            bool lockedNow = CursorLocked;
            if (lockedNow && !_wasCursorLocked)
            {
                _nextApply = Time.unscaledTime + 0.15f;
            }
            _wasCursorLocked = lockedNow;

            ReadSelectionInput();
            UpdateTarget();
            UpdateRing();
            TryApply();
        }

        private void ReadSelectionInput()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.digit1Key.wasPressedThisFrame || keyboard.numpad1Key.wasPressedThisFrame) Mode = TerrainBrushMode.Dig;
                else if (keyboard.digit2Key.wasPressedThisFrame || keyboard.numpad2Key.wasPressedThisFrame) Mode = TerrainBrushMode.Place;
                else if (keyboard.digit3Key.wasPressedThisFrame || keyboard.numpad3Key.wasPressedThisFrame) Mode = TerrainBrushMode.Smooth;
                else if (keyboard.digit4Key.wasPressedThisFrame || keyboard.numpad4Key.wasPressedThisFrame) Mode = TerrainBrushMode.Flatten;
                else if (keyboard.digit5Key.wasPressedThisFrame || keyboard.numpad5Key.wasPressedThisFrame) Mode = TerrainBrushMode.Paint;

                if (keyboard.rKey.wasPressedThisFrame)
                {
                    PaintIndex = (PaintIndex + 1) % PaintMaterials.Length;
                }
            }

            Mouse mouse = Mouse.current;
            if (mouse != null)
            {
                float scroll = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(scroll) > 0.01f)
                {
                    float direction = scroll > 0f ? 1f : -1f;
                    // Passo fino perto do minimo, mais rapido em raios grandes.
                    float step = Mathf.Clamp(Radius * 0.15f, 0.1f, radiusStep);
                    Radius = Mathf.Clamp(Radius + direction * step, minRadius, maxRadius);
                    Radius = Mathf.Round(Radius * 20f) / 20f;
                    Radius = Mathf.Clamp(Radius, minRadius, maxRadius);
                }
            }
        }

        private void UpdateTarget()
        {
            Ray ray = viewCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
            if (Physics.Raycast(ray, out RaycastHit hit, maxReach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                SetTarget(hit.point, hit.normal, hit.distance);
                return;
            }

            if (TryAnalyticTarget(ray, out Vector3 point, out Vector3 normal, out float distance))
            {
                SetTarget(point, normal, distance);
                return;
            }

            HasHit = false;
            HitDistance = 0f;
        }

        private void SetTarget(Vector3 point, Vector3 normal, float distance)
        {
            HasHit = true;
            HitPoint = point;
            HitNormal = normal.sqrMagnitude > 0f ? normal.normalized : Vector3.up;
            HitDistance = distance;
        }

        // Fallback quando o colisor do chunk ainda nao subiu: marcha contra o campo de altura.
        private bool TryAnalyticTarget(Ray ray, out Vector3 point, out Vector3 normal, out float distance)
        {
            point = default;
            normal = Vector3.up;
            distance = 0f;

            if (world == null || world.Edits == null)
            {
                return false;
            }

            const float step = 0.35f;
            float prevT = 0f;
            for (float t = step; t <= maxReach; t += step)
            {
                Vector3 p = ray.origin + ray.direction * t;
                if (p.y < -8f)
                {
                    break;
                }

                float ground = SampleGround(p.x, p.z);
                if (p.y <= ground)
                {
                    float lo = prevT;
                    float hi = t;
                    for (int i = 0; i < 6; i++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        Vector3 m = ray.origin + ray.direction * mid;
                        if (m.y <= SampleGround(m.x, m.z))
                        {
                            hi = mid;
                        }
                        else
                        {
                            lo = mid;
                        }
                    }

                    point = ray.origin + ray.direction * hi;
                    int gx = Mathf.FloorToInt(point.x);
                    int gz = Mathf.FloorToInt(point.z);
                    float hL = world.SurfaceHeight(gx - 1, gz);
                    float hR = world.SurfaceHeight(gx + 1, gz);
                    float hD = world.SurfaceHeight(gx, gz - 1);
                    float hU = world.SurfaceHeight(gx, gz + 1);
                    Vector3 n = new Vector3(hL - hR, 2f, hD - hU);
                    normal = n.sqrMagnitude > 0f ? n.normalized : Vector3.up;
                    distance = hi;
                    return true;
                }

                prevT = t;
            }

            return false;
        }

        private float SampleGround(float worldX, float worldZ)
        {
            return world.SurfaceHeight(Mathf.FloorToInt(worldX), Mathf.FloorToInt(worldZ)) - SmoothTerrainField.SurfaceOffset;
        }

        private void TryApply()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null || !HasHit || !CursorLocked || !mouse.leftButton.isPressed)
            {
                return;
            }

            float now = Time.unscaledTime;
            if (now < _nextApply)
            {
                return;
            }

            _nextApply = now + repeatInterval;
            Apply();
        }

        private void Apply()
        {
            switch (Mode)
            {
                case TerrainBrushMode.Dig:
                    world.Dig(HitPoint, Radius);
                    break;
                case TerrainBrushMode.Place:
                    world.Place(HitPoint + HitNormal * (Radius * 0.25f), Radius);
                    break;
                case TerrainBrushMode.Smooth:
                    world.Smooth(HitPoint, Radius, 0.65f);
                    break;
                case TerrainBrushMode.Flatten:
                    world.Flatten(HitPoint, HitNormal, Radius, 0.8f, Mathf.Max(1f, Radius * 0.35f));
                    break;
                case TerrainBrushMode.Paint:
                    world.Paint(HitPoint, Radius, PaintMaterial);
                    break;
            }
        }

        private void CreateRing()
        {
            Shader shader = Shader.Find("SimLife/BrushPreview");
            if (shader == null)
            {
                shader = Shader.Find("Sprites/Default");
            }
            if (shader == null)
            {
                shader = Shader.Find("Universal Render Pipeline/Unlit");
            }
            if (shader == null)
            {
                Debug.LogWarning("[SimLife] Nenhum shader disponivel para o anel do pincel.");
                return;
            }

            _ringMaterial = new Material(shader) { name = "SimLifeBrushPreview" };

            var ringObject = new GameObject("BrushPreview") { transform = { parent = transform } };
            _ring = ringObject.AddComponent<LineRenderer>();
            _ring.useWorldSpace = true;
            _ring.loop = true;
            _ring.positionCount = RingSegments;
            _ring.widthMultiplier = 0.15f;
            _ring.alignment = LineAlignment.View;
            _ring.textureMode = LineTextureMode.Stretch;
            _ring.numCapVertices = 0;
            _ring.numCornerVertices = 2;
            _ring.shadowCastingMode = ShadowCastingMode.Off;
            _ring.receiveShadows = false;
            _ring.sharedMaterial = _ringMaterial;
            _ring.startColor = Color.white;
            _ring.endColor = Color.white;
            _ring.enabled = false;
        }

        private void UpdateRing()
        {
            if (_ring == null)
            {
                return;
            }

            if (!HasHit)
            {
                _ring.enabled = false;
                return;
            }

            _ring.enabled = true;
            Color color = ModeColor();
            if (_ringMaterial != null)
            {
                if (_ringMaterial.HasProperty("_Color"))
                {
                    _ringMaterial.SetColor("_Color", color);
                }
                if (_ringMaterial.HasProperty("_BaseColor"))
                {
                    _ringMaterial.SetColor("_BaseColor", color);
                }
            }

            Vector3 normal = HitNormal;
            Vector3 tangent = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.92f ? Vector3.up : Vector3.right).normalized;
            Vector3 bitangent = Vector3.Cross(normal, tangent);
            float radius = Radius + 0.02f;
            _ring.widthMultiplier = Mathf.Clamp(Radius * 0.05f, 0.04f, 0.15f);
            Vector3 center = HitPoint + normal * 0.05f;
            const float lift = 0.12f;
            int mask = Physics.DefaultRaycastLayers;

            for (int i = 0; i < RingSegments; i++)
            {
                float angle = (i / (float)RingSegments) * Mathf.PI * 2f;
                Vector3 flat = center + (Mathf.Cos(angle) * tangent + Mathf.Sin(angle) * bitangent) * radius;

                // Projeta cada ponto na superficie para o anel nao afundar em relevo concavo.
                Vector3 probe = flat + normal * 4f;
                Vector3 point;
                if (Physics.Raycast(probe, -normal, out RaycastHit ground, 8f, mask, QueryTriggerInteraction.Ignore))
                {
                    point = ground.point + normal * lift;
                }
                else
                {
                    point = flat + normal * lift;
                }

                _ring.SetPosition(i, point);
            }
        }

        private Color ModeColor()
        {
            switch (Mode)
            {
                case TerrainBrushMode.Dig:
                    return new Color(1f, 0.42f, 0.22f, 1f);
                case TerrainBrushMode.Place:
                    return new Color(0.45f, 1f, 0.45f, 1f);
                case TerrainBrushMode.Smooth:
                    return new Color(0.4f, 0.75f, 1f, 1f);
                case TerrainBrushMode.Flatten:
                    return new Color(0.35f, 1f, 0.92f, 1f);
                default:
                    return PaintColor(PaintMaterial);
            }
        }

        private static Color PaintColor(SmoothMaterial material)
        {
            switch (material)
            {
                case SmoothMaterial.Grass: return new Color(0.42f, 0.85f, 0.3f, 1f);
                case SmoothMaterial.Dirt: return new Color(0.62f, 0.44f, 0.26f, 1f);
                case SmoothMaterial.Stone: return new Color(0.72f, 0.74f, 0.78f, 1f);
                case SmoothMaterial.Sand: return new Color(1f, 0.88f, 0.5f, 1f);
                case SmoothMaterial.Snow: return new Color(0.95f, 0.98f, 1f, 1f);
                case SmoothMaterial.Clay: return new Color(0.85f, 0.5f, 0.35f, 1f);
                case SmoothMaterial.Gravel: return new Color(0.7f, 0.66f, 0.6f, 1f);
                case SmoothMaterial.Bedrock: return new Color(0.35f, 0.35f, 0.4f, 1f);
                case SmoothMaterial.CoalOre: return new Color(0.2f, 0.2f, 0.22f, 1f);
                default: return new Color(0.85f, 0.55f, 0.4f, 1f);
            }
        }
    }
}
