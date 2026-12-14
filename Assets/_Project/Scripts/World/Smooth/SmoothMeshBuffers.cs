using Unity.Collections;
using Unity.Mathematics;

namespace SimLife.World.Smooth
{
    public struct SmoothMeshBuffers
    {
        public NativeList<float3> Positions;
        public NativeList<float3> Normals;
        public NativeList<float2> Uvs0;
        public NativeList<float2> Uvs1;
        public NativeList<int> Triangles;

        public NativeList<float3> WaterPositions;
        public NativeList<float3> WaterNormals;
        public NativeList<float2> WaterUvs;
        public NativeList<int> WaterTriangles;

        public void Allocate(Allocator allocator, int capacity = 4096)
        {
            Positions = new NativeList<float3>(capacity, allocator);
            Normals = new NativeList<float3>(capacity, allocator);
            Uvs0 = new NativeList<float2>(capacity, allocator);
            Uvs1 = new NativeList<float2>(capacity, allocator);
            Triangles = new NativeList<int>(capacity * 2, allocator);

            WaterPositions = new NativeList<float3>(4, allocator);
            WaterNormals = new NativeList<float3>(4, allocator);
            WaterUvs = new NativeList<float2>(4, allocator);
            WaterTriangles = new NativeList<int>(6, allocator);
        }

        public void Dispose()
        {
            if (Positions.IsCreated) Positions.Dispose();
            if (Normals.IsCreated) Normals.Dispose();
            if (Uvs0.IsCreated) Uvs0.Dispose();
            if (Uvs1.IsCreated) Uvs1.Dispose();
            if (Triangles.IsCreated) Triangles.Dispose();
            if (WaterPositions.IsCreated) WaterPositions.Dispose();
            if (WaterNormals.IsCreated) WaterNormals.Dispose();
            if (WaterUvs.IsCreated) WaterUvs.Dispose();
            if (WaterTriangles.IsCreated) WaterTriangles.Dispose();
        }

        public void Clear()
        {
            Positions.Clear();
            Normals.Clear();
            Uvs0.Clear();
            Uvs1.Clear();
            Triangles.Clear();
            WaterPositions.Clear();
            WaterNormals.Clear();
            WaterUvs.Clear();
            WaterTriangles.Clear();
        }
    }
}
