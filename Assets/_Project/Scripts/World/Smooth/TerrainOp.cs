using System;
using Unity.Mathematics;

namespace SimLife.World.Smooth
{
    public enum OpType : byte
    {
        Subtract = 0,
        Add = 1,
        Smooth = 2,
        Flatten = 3,
        Paint = 4
    }

    public enum Shape : byte
    {
        Sphere = 0,
        Box = 1,
        Capsule = 2,
        Cylinder = 3
    }

    /// <summary>
    /// Operacao de edicao do terreno. E a API de autoria: o resultado e assado em deltas por chunk.
    /// </summary>
    public struct TerrainOp
    {
        public OpType Type;
        public Shape Shape;

        /// <summary>Centro da forma. Capsula: ponta A. Flatten: ponto do plano.</summary>
        public float3 Pos;

        /// <summary>Capsula: ponta B. Flatten: normal do plano (normalizada na avaliacao).</summary>
        public float3 PosB;

        /// <summary>Sphere: Size.x = raio. Box: meias-extensoes. Capsule: Size.x = raio. Cylinder: Size.x = raio, Size.y = meia-altura.</summary>
        public float3 Size;

        /// <summary>Smooth/Flatten: forca 0..1.</summary>
        public float Strength;

        /// <summary>Largura da transicao para dentro da forma, em metros (0 = borda dura).</summary>
        public float Falloff;

        /// <summary>Paint: material suave (SmoothMaterial).</summary>
        public byte Material;
    }

    public static class TerrainOpMath
    {
        private const float Epsilon = 1e-5f;

        public static TerrainOp SubtractSphere(float3 center, float radius, float falloff = 0f)
        {
            return Make(OpType.Subtract, Shape.Sphere, center, float3.zero, new float3(radius, 0f, 0f), 0f, falloff, 0);
        }

        public static TerrainOp AddSphere(float3 center, float radius, float falloff = 0f)
        {
            return Make(OpType.Add, Shape.Sphere, center, float3.zero, new float3(radius, 0f, 0f), 0f, falloff, 0);
        }

        public static TerrainOp PaintSphere(float3 center, float radius, byte material, float falloff = 0f)
        {
            return Make(OpType.Paint, Shape.Sphere, center, float3.zero, new float3(radius, 0f, 0f), 0f, falloff, material);
        }

        public static TerrainOp FlattenSphere(float3 center, float radius, float3 planeNormal, float strength, float falloff = 0f)
        {
            return Make(OpType.Flatten, Shape.Sphere, center, planeNormal, new float3(radius, 0f, 0f), strength, falloff, 0);
        }

        public static TerrainOp Make(OpType type, Shape shape, float3 pos, float3 posB, float3 size, float strength, float falloff, byte material)
        {
            return new TerrainOp
            {
                Type = type,
                Shape = shape,
                Pos = pos,
                PosB = posB,
                Size = size,
                Strength = strength,
                Falloff = falloff,
                Material = material
            };
        }

        /// <summary>SDF da forma: negativo dentro, positivo fora.</summary>
        public static float Sdf(in TerrainOp op, float3 p)
        {
            float3 q = p - op.Pos;

            switch (op.Shape)
            {
                case Shape.Box:
                {
                    float3 b = math.abs(q) - op.Size;
                    float3 outside = math.max(b, 0f);
                    return math.length(outside) + math.min(math.max(b.x, math.max(b.y, b.z)), 0f);
                }
                case Shape.Capsule:
                {
                    float3 a = op.PosB - op.Pos;
                    float h = math.clamp(math.dot(q, a) / math.max(math.dot(a, a), Epsilon), 0f, 1f);
                    return math.length(q - a * h) - op.Size.x;
                }
                case Shape.Cylinder:
                {
                    float r = math.length(new float2(q.x, q.z)) - op.Size.x;
                    float y = math.abs(q.y) - op.Size.y;
                    float2 d = new float2(math.max(r, 0f), math.max(y, 0f));
                    return math.min(math.max(r, y), 0f) + math.length(d);
                }
                default:
                    return math.length(q) - op.Size.x;
            }
        }

        /// <summary>Peso 0..1 dentro da forma, com transicao de Falloff metros.</summary>
        public static float Weight(in TerrainOp op, float3 p)
        {
            float inside = -Sdf(in op, p);
            if (inside <= 0f)
            {
                return 0f;
            }

            if (op.Falloff <= 0.001f)
            {
                return 1f;
            }

            return math.smoothstep(0f, 1f, math.saturate(inside / op.Falloff));
        }

        /// <summary>
        /// Aplica a operacao sobre a densidade atual. blurDensity so e usado por Smooth.
        /// Retorna a nova densidade (nao altera material; Paint e tratado pelo bake).
        /// </summary>
        public static float Apply(in TerrainOp op, float3 p, float density, float blurDensity)
        {
            switch (op.Type)
            {
                case OpType.Subtract:
                    return math.min(density, Sdf(in op, p));
                case OpType.Add:
                    return math.max(density, -Sdf(in op, p));
                case OpType.Smooth:
                {
                    float w = Weight(in op, p) * math.saturate(op.Strength);
                    return density + (blurDensity - density) * w;
                }
                case OpType.Flatten:
                {
                    float w = Weight(in op, p) * math.saturate(op.Strength);
                    float3 n = NormalizeOrDefault(op.PosB, new float3(0f, 1f, 0f));
                    // Abaixo do plano (lado oposto a normal) a densidade fica positiva: vira solido.
                    float plane = math.dot(n, op.Pos - p);
                    return density + (plane - density) * w;
                }
                default:
                    return density;
            }
        }

        public static bool ComputeBounds(in TerrainOp op, out float3 min, out float3 max)
        {
            float pad = op.Falloff > 0f ? op.Falloff : 0f;

            switch (op.Shape)
            {
                case Shape.Capsule:
                {
                    float r = op.Size.x + pad;
                    min = new float3(
                        math.min(op.Pos.x, op.PosB.x) - r,
                        math.min(op.Pos.y, op.PosB.y) - r,
                        math.min(op.Pos.z, op.PosB.z) - r);
                    max = new float3(
                        math.max(op.Pos.x, op.PosB.x) + r,
                        math.max(op.Pos.y, op.PosB.y) + r,
                        math.max(op.Pos.z, op.PosB.z) + r);
                    return true;
                }
                case Shape.Box:
                    min = op.Pos - op.Size - pad;
                    max = op.Pos + op.Size + pad;
                    return true;
                case Shape.Cylinder:
                    min = new float3(op.Pos.x - op.Size.x - pad, op.Pos.y - op.Size.y - pad, op.Pos.z - op.Size.x - pad);
                    max = new float3(op.Pos.x + op.Size.x + pad, op.Pos.y + op.Size.y + pad, op.Pos.z + op.Size.x + pad);
                    return true;
                default:
                {
                    float r = op.Size.x + pad;
                    min = op.Pos - r;
                    max = op.Pos + r;
                    return true;
                }
            }
        }

        public static float3 NormalizeOrDefault(float3 v, float3 fallback)
        {
            float lengthSq = math.dot(v, v);
            return lengthSq > Epsilon ? v * math.rsqrt(lengthSq) : fallback;
        }
    }
}
