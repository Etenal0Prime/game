using System.Numerics;
using System.Runtime.InteropServices;

namespace IslandsGame.Render;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct Vertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector3 Color;
    public Vector2 Uv;

    public Vertex(Vector3 pos, Vector3 normal, Vector3 color, Vector2 uv)
    {
        Position = pos;
        Normal = normal;
        Color = color;
        Uv = uv;
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SkinnedVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 Uv;
    public Vector4 BoneIds;
    public Vector4 BoneWeights;

    public SkinnedVertex(Vector3 pos, Vector3 normal, Vector2 uv, Vector4 boneIds, Vector4 boneWeights)
    {
        Position = pos;
        Normal = normal;
        Uv = uv;
        BoneIds = boneIds;
        BoneWeights = boneWeights;
    }
}

public sealed record MeshData(Vertex[] Vertices, uint[] Indices);

public static class VulkanMeshes
{
    public static MeshData BuildTerrainGrid(float cx, float cz, float span, int res, Func<float, float, float> heightFn)
    {
        var verts = new Vertex[res * res];
        var indices = new List<uint>((res - 1) * (res - 1) * 6);
        float half = span * 0.5f;
        float eps = span / MathF.Max(1, res - 1) * 0.65f;

        for (int z = 0; z < res; z++)
        {
            float vz = (float)z / (res - 1);
            float wz = cz - half + vz * span;
            for (int x = 0; x < res; x++)
            {
                float vx = (float)x / (res - 1);
                float wx = cx - half + vx * span;
                float y = heightFn(wx, wz);

                float hL = heightFn(wx - eps, wz);
                float hR = heightFn(wx + eps, wz);
                float hD = heightFn(wx, wz - eps);
                float hU = heightFn(wx, wz + eps);
                var n = Vector3.Normalize(new Vector3(hL - hR, 2f * eps, hD - hU));

                verts[z * res + x] = new Vertex(
                    new Vector3(wx, y, wz),
                    n,
                    Vector3.One,
                    new Vector2(wx * 0.08f, wz * 0.08f)
                );
            }
        }

        for (int z = 0; z < res - 1; z++)
        {
            for (int x = 0; x < res - 1; x++)
            {
                uint p00 = (uint)(z * res + x);
                uint p10 = p00 + 1;
                uint p01 = p00 + (uint)res;
                uint p11 = p01 + 1;

                indices.Add(p00); indices.Add(p01); indices.Add(p10);
                indices.Add(p10); indices.Add(p01); indices.Add(p11);
            }
        }

        return new MeshData(verts, [.. indices]);
    }

    public static MeshData BuildOceanGrid(float halfSize, int res)
    {
        var verts = new Vertex[res * res];
        var indices = new List<uint>((res - 1) * (res - 1) * 6);

        for (int z = 0; z < res; z++)
        {
            float vz = (float)z / (res - 1);
            float wz = -halfSize + vz * (halfSize * 2f);
            for (int x = 0; x < res; x++)
            {
                float vx = (float)x / (res - 1);
                float wx = -halfSize + vx * (halfSize * 2f);
                verts[z * res + x] = new Vertex(
                    new Vector3(wx, 0f, wz),
                    Vector3.UnitY,
                    Vector3.One,
                    new Vector2(vx * 24f, vz * 24f)
                );
            }
        }

        for (int z = 0; z < res - 1; z++)
        {
            for (int x = 0; x < res - 1; x++)
            {
                uint p00 = (uint)(z * res + x);
                uint p10 = p00 + 1;
                uint p01 = p00 + (uint)res;
                uint p11 = p01 + 1;

                indices.Add(p00); indices.Add(p01); indices.Add(p10);
                indices.Add(p10); indices.Add(p01); indices.Add(p11);
            }
        }

        return new MeshData(verts, [.. indices]);
    }

    public static MeshData BuildUnitCube()
    {
        var verts = new List<Vertex>(24);
        var indices = new List<uint>(36);

        void AddFace(Vector3 normal, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
        {
            uint start = (uint)verts.Count;
            verts.Add(new Vertex(p0, normal, Vector3.One, new Vector2(0, 0)));
            verts.Add(new Vertex(p1, normal, Vector3.One, new Vector2(1, 0)));
            verts.Add(new Vertex(p2, normal, Vector3.One, new Vector2(1, 1)));
            verts.Add(new Vertex(p3, normal, Vector3.One, new Vector2(0, 1)));
            indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
            indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
        }

        const float h = 0.5f;
        AddFace(new Vector3(0, 0, 1),  new(-h, -h,  h), new( h, -h,  h), new( h,  h,  h), new(-h,  h,  h));
        AddFace(new Vector3(0, 0, -1), new( h, -h, -h), new(-h, -h, -h), new(-h,  h, -h), new( h,  h, -h));
        AddFace(new Vector3(1, 0, 0),  new( h, -h,  h), new( h, -h, -h), new( h,  h, -h), new( h,  h,  h));
        AddFace(new Vector3(-1, 0, 0), new(-h, -h, -h), new(-h, -h,  h), new(-h,  h,  h), new(-h,  h, -h));
        AddFace(new Vector3(0, 1, 0),  new(-h,  h,  h), new( h,  h,  h), new( h,  h, -h), new(-h,  h, -h));
        AddFace(new Vector3(0, -1, 0), new(-h, -h, -h), new( h, -h, -h), new( h, -h,  h), new(-h, -h,  h));

        return new MeshData([.. verts], [.. indices]);
    }

    public static MeshData BuildCylinder(int slices = 16)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();

        uint sideStart = (uint)verts.Count;
        for (int i = 0; i <= slices; i++)
        {
            float u = (float)i / slices;
            float a = u * MathF.Tau;
            float cx = MathF.Cos(a);
            float sz = -MathF.Sin(a);
            var n = new Vector3(cx, 0f, sz);
            verts.Add(new Vertex(new Vector3(cx, 0f, sz), n, Vector3.One, new Vector2(u, 0f)));
            verts.Add(new Vertex(new Vector3(cx, 1f, sz), n, Vector3.One, new Vector2(u, 1f)));
        }

        for (int i = 0; i < slices; i++)
        {
            uint b0 = sideStart + (uint)(i * 2);
            uint t0 = b0 + 1;
            uint b1 = b0 + 2;
            uint t1 = b0 + 3;
            indices.Add(b0); indices.Add(b1); indices.Add(t0);
            indices.Add(b1); indices.Add(t1); indices.Add(t0);
        }

        uint topCenter = (uint)verts.Count;
        verts.Add(new Vertex(new Vector3(0, 1, 0), Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));
        uint botCenter = (uint)verts.Count;
        verts.Add(new Vertex(new Vector3(0, 0, 0), -Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));

        uint capStart = (uint)verts.Count;
        for (int i = 0; i <= slices; i++)
        {
            float a = (float)i / slices * MathF.Tau;
            float cx = MathF.Cos(a);
            float sz = -MathF.Sin(a);
            verts.Add(new Vertex(new Vector3(cx, 1f, sz), Vector3.UnitY, Vector3.One, new Vector2(cx * 0.5f + 0.5f, sz * 0.5f + 0.5f)));
            verts.Add(new Vertex(new Vector3(cx, 0f, sz), -Vector3.UnitY, Vector3.One, new Vector2(cx * 0.5f + 0.5f, sz * 0.5f + 0.5f)));
        }

        for (int i = 0; i < slices; i++)
        {
            uint t0 = capStart + (uint)(i * 2);
            uint b0 = t0 + 1;
            uint t1 = t0 + 2;
            uint b1 = t0 + 3;
            indices.Add(topCenter); indices.Add(t0); indices.Add(t1);
            indices.Add(botCenter); indices.Add(b1); indices.Add(b0);
        }

        return new MeshData([.. verts], [.. indices]);
    }

    public static MeshData BuildCone(int slices = 14)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();

        float slopeLen = MathF.Sqrt(2f);
        float ny = 1f / slopeLen;
        float nr = 1f / slopeLen;

        for (int i = 0; i < slices; i++)
        {
            float a0 = (float)i / slices * MathF.Tau;
            float a1 = (float)(i + 1) / slices * MathF.Tau;
            float am = (a0 + a1) * 0.5f;

            var p0 = new Vector3(MathF.Cos(a0), 0f, -MathF.Sin(a0));
            var p1 = new Vector3(MathF.Cos(a1), 0f, -MathF.Sin(a1));
            var apex = new Vector3(0f, 1f, 0f);

            var n0 = Vector3.Normalize(new Vector3(p0.X * nr, ny, p0.Z * nr));
            var n1 = Vector3.Normalize(new Vector3(p1.X * nr, ny, p1.Z * nr));
            var nApex = Vector3.Normalize(new Vector3(MathF.Cos(am) * nr, ny, -MathF.Sin(am) * nr));

            uint s = (uint)verts.Count;
            verts.Add(new Vertex(p0, n0, Vector3.One, new Vector2(0, 0)));
            verts.Add(new Vertex(p1, n1, Vector3.One, new Vector2(1, 0)));
            verts.Add(new Vertex(apex, nApex, Vector3.One, new Vector2(0.5f, 1)));
            indices.Add(s); indices.Add(s + 1); indices.Add(s + 2);
        }

        uint botCenter = (uint)verts.Count;
        verts.Add(new Vertex(Vector3.Zero, -Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));
        uint ringStart = (uint)verts.Count;
        for (int i = 0; i <= slices; i++)
        {
            float a = (float)i / slices * MathF.Tau;
            verts.Add(new Vertex(new Vector3(MathF.Cos(a), 0f, -MathF.Sin(a)), -Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));
        }
        for (int i = 0; i < slices; i++)
        {
            indices.Add(botCenter);
            indices.Add(ringStart + (uint)i + 1);
            indices.Add(ringStart + (uint)i);
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Органическая зубчатая крона хвойного дерева вместо гладкого конуса</summary>
    public static MeshData BuildPineFoliage(int lobes = 9)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();
        int segs = lobes * 2;
        var apex = new Vector3(0f, 1f, 0f);

        Vector3 RimPoint(int i)
        {
            float a = (float)i / segs * MathF.Tau;
            bool outer = (i % 2) == 0;
            float jitter = 0.90f + 0.14f * MathF.Sin(i * 2.7f);
            float rad = (outer ? 1.08f : 0.62f) * jitter;
            float droop = outer ? -0.14f : 0.04f;
            return new Vector3(MathF.Cos(a) * rad, droop, -MathF.Sin(a) * rad);
        }

        for (int i = 0; i < segs; i++)
        {
            var p0 = RimPoint(i);
            var p1 = RimPoint(i + 1);
            var n = Vector3.Normalize(Vector3.Cross(p1 - p0, apex - p0));
            if (n.Y < 0f) n = -n;

            uint s = (uint)verts.Count;
            verts.Add(new Vertex(p0, n, new Vector3(0.84f, 0.88f, 0.84f), new Vector2(0, 0)));
            verts.Add(new Vertex(p1, n, new Vector3(0.84f, 0.88f, 0.84f), new Vector2(1, 0)));
            verts.Add(new Vertex(apex, Vector3.Normalize(n + Vector3.UnitY * 0.45f), new Vector3(1.06f, 1.08f, 1.04f), new Vector2(0.5f, 1)));
            indices.Add(s); indices.Add(s + 1); indices.Add(s + 2);
        }

        uint botCenter = (uint)verts.Count;
        verts.Add(new Vertex(new Vector3(0f, 0.04f, 0f), -Vector3.UnitY, new Vector3(0.55f, 0.58f, 0.55f), new Vector2(0.5f, 0.5f)));
        uint ringStart = (uint)verts.Count;
        for (int i = 0; i <= segs; i++)
            verts.Add(new Vertex(RimPoint(i), -Vector3.UnitY, new Vector3(0.62f, 0.66f, 0.62f), new Vector2(0.5f, 0.5f)));
        for (int i = 0; i < segs; i++)
        {
            indices.Add(botCenter);
            indices.Add(ringStart + (uint)i + 1);
            indices.Add(ringStart + (uint)i);
        }

        return new MeshData([.. verts], [.. indices]);
    }

    public static MeshData BuildSphere(int stacks = 12, int slices = 18)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();

        for (int y = 0; y <= stacks; y++)
        {
            float v = (float)y / stacks;
            float phi = v * MathF.PI;
            float sinP = MathF.Sin(phi);
            float cosP = MathF.Cos(phi);

            for (int x = 0; x <= slices; x++)
            {
                float u = (float)x / slices;
                float theta = u * MathF.Tau;
                var dir = new Vector3(sinP * MathF.Cos(theta), cosP, -sinP * MathF.Sin(theta));
                verts.Add(new Vertex(dir, dir, Vector3.One, new Vector2(u, v)));
            }
        }

        int stride = slices + 1;
        for (int y = 0; y < stacks; y++)
        {
            for (int x = 0; x < slices; x++)
            {
                uint p00 = (uint)(y * stride + x);
                uint p01 = p00 + 1;
                uint p10 = p00 + (uint)stride;
                uint p11 = p10 + 1;

                indices.Add(p00); indices.Add(p10); indices.Add(p01);
                indices.Add(p01); indices.Add(p10); indices.Add(p11);
            }
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Гранёный стилизованный камень для руды и скал</summary>
    public static MeshData BuildFacetedRock()
    {
        float t = (1f + MathF.Sqrt(5f)) * 0.5f;
        Vector3[] rawVerts =
        [
            new(-1,  t,  0), new( 1,  t,  0), new(-1, -t,  0), new( 1, -t,  0),
            new( 0, -1,  t), new( 0,  1,  t), new( 0, -1, -t), new( 0,  1, -t),
            new( t,  0, -1), new( t,  0,  1), new(-t,  0, -1), new(-t,  0,  1)
        ];

        for (int i = 0; i < rawVerts.Length; i++)
        {
            var v = Vector3.Normalize(rawVerts[i]);
            float bump = 0.84f + 0.24f * MathF.Sin(i * 2.17f + 0.7f);
            rawVerts[i] = new Vector3(v.X * bump * 1.12f, v.Y * bump * 0.86f, v.Z * bump);
        }

        int[] faces =
        [
            0,11,5,  0,5,1,   0,1,7,   0,7,10,  0,10,11,
            1,5,9,   5,11,4,  11,10,2, 10,7,6,  7,1,8,
            3,9,4,   3,4,2,   3,2,6,   3,6,8,   3,8,9,
            4,9,5,   2,4,11,  6,2,10,  8,6,7,   9,8,1
        ];

        return BuildFlatFacetMesh(rawVerts, faces);
    }

    /// <summary>Острый гранёный кристалл (октаэдр)</summary>
    public static MeshData BuildOctahedron()
    {
        Vector3[] v =
        [
            new( 0f,  1.25f,  0f),
            new( 0f, -0.85f,  0f),
            new( 0.65f, 0f,  0f),
            new(-0.65f, 0f,  0f),
            new( 0f,  0f,  0.65f),
            new( 0f,  0f, -0.65f)
        ];

        int[] faces =
        [
            0, 4, 2,
            0, 2, 5,
            0, 5, 3,
            0, 3, 4,
            1, 2, 4,
            1, 5, 2,
            1, 3, 5,
            1, 4, 3
        ];

        return BuildFlatFacetMesh(v, faces);
    }

    private static MeshData BuildFlatFacetMesh(Vector3[] points, int[] faces)
    {
        var verts = new List<Vertex>(faces.Length);
        var indices = new List<uint>(faces.Length);

        for (int i = 0; i < faces.Length; i += 3)
        {
            var p0 = points[faces[i]];
            var p1 = points[faces[i + 1]];
            var p2 = points[faces[i + 2]];

            // Гарантируем внешнюю ориентацию нормали относительно центра (0,0,0)
            var n = Vector3.Cross(p1 - p0, p2 - p0);
            if (Vector3.Dot(n, (p0 + p1 + p2) / 3f) < 0f)
            {
                (p1, p2) = (p2, p1);
                n = -n;
            }
            n = Vector3.Normalize(n);

            uint s = (uint)verts.Count;
            verts.Add(new Vertex(p0, n, Vector3.One, new Vector2(0f, 0f)));
            verts.Add(new Vertex(p1, n, Vector3.One, new Vector2(1f, 0f)));
            verts.Add(new Vertex(p2, n, Vector3.One, new Vector2(0.5f, 1f)));
            indices.Add(s); indices.Add(s + 1); indices.Add(s + 2);
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Поле 3D-травы с изогнутыми стеблями и затенением у корня (Uv.y = 0..1 для ветра)</summary>
    public static MeshData BuildGrassField(
        float cx, float cz, float span, int attempts, int seed,
        Func<float, float, float> heightFn, float excludeCenterR = 0f, float excludeRadiusFromCenter = 0f)
    {
        var rng = new Random(seed);
        var verts = new List<Vertex>(attempts * 16);
        var indices = new List<uint>(attempts * 24);
        float maxRadius = span * 0.47f;

        for (int i = 0; i < attempts; i++)
        {
            float rx = (rng.NextSingle() * 2f - 1f) * maxRadius;
            float rz = (rng.NextSingle() * 2f - 1f) * maxRadius;
            if (rx * rx + rz * rz > maxRadius * maxRadius) continue;

            float wx = cx + rx;
            float wz = cz + rz;

            if (excludeRadiusFromCenter > 0f && (wx * wx + wz * wz) < excludeRadiusFromCenter * excludeRadiusFromCenter)
                continue;
            if (excludeCenterR > 0f && (rx * rx + rz * rz) < excludeCenterR * excludeCenterR)
                continue;

            float y = heightFn(wx, wz);
            if (y < 1.32f || y > 10.4f) continue;

            float hL = heightFn(wx - 0.7f, wz);
            float hR = heightFn(wx + 0.7f, wz);
            float hD = heightFn(wx, wz - 0.7f);
            float hU = heightFn(wx, wz + 0.7f);
            float slope = MathF.Max(MathF.Abs(hR - hL), MathF.Abs(hU - hD));
            if (slope > 1.25f) continue;

            // Пятнистость луга (мягкий естественный переход без кислотных оттенков)
            float patch = 0.5f + 0.5f * MathF.Sin(wx * 0.085f + MathF.Cos(wz * 0.075f));
            float dryMix = y < 2.1f ? 0.42f : patch * 0.22f;
            var rootTint = Vector3.Lerp(new Vector3(0.68f, 0.72f, 0.64f), new Vector3(0.76f, 0.74f, 0.58f), dryMix);
            var midTint = Vector3.Lerp(new Vector3(0.84f, 0.88f, 0.76f), new Vector3(0.92f, 0.88f, 0.68f), dryMix);
            var tipTint = Vector3.Lerp(new Vector3(0.94f, 0.98f, 0.84f), new Vector3(1.00f, 0.95f, 0.74f), dryMix);

            int blades = 3 + (i % 2);
            float tuftH = 0.28f + rng.NextSingle() * 0.24f;
            float baseAngle = rng.NextSingle() * MathF.Tau;

            for (int b = 0; b < blades; b++)
            {
                float ang = baseAngle + b * (MathF.Tau / blades) + (rng.NextSingle() - 0.5f) * 0.45f;
                float dirX = MathF.Cos(ang);
                float dirZ = MathF.Sin(ang);
                float sideX = -dirZ;
                float sideZ = dirX;

                float bh = tuftH * (0.80f + rng.NextSingle() * 0.35f);
                float hw = 0.095f + rng.NextSingle() * 0.042f;
                float lean = 0.14f + rng.NextSingle() * 0.15f;
                float ox = dirX * (0.04f + rng.NextSingle() * 0.08f);
                float oz = dirZ * (0.04f + rng.NextSingle() * 0.08f);

                Vector3 rootL = new(wx + ox - sideX * hw, y - 0.05f, wz + oz - sideZ * hw);
                Vector3 rootR = new(wx + ox + sideX * hw, y - 0.05f, wz + oz + sideZ * hw);
                Vector3 midL = new(wx + ox + dirX * (lean * 0.40f) - sideX * (hw * 0.62f), y + bh * 0.56f, wz + oz + dirZ * (lean * 0.40f) - sideZ * (hw * 0.62f));
                Vector3 midR = new(wx + ox + dirX * (lean * 0.40f) + sideX * (hw * 0.62f), y + bh * 0.56f, wz + oz + dirZ * (lean * 0.40f) + sideZ * (hw * 0.62f));
                Vector3 tip = new(wx + ox + dirX * lean, y + bh, wz + oz + dirZ * lean);

                var nFront = Vector3.Normalize(new Vector3(dirX * 0.12f, 0.99f, dirZ * 0.12f));
                var nBack = Vector3.Normalize(new Vector3(-dirX * 0.12f, 0.99f, -dirZ * 0.12f));

                // Лицевая сторона травинки
                uint f0 = (uint)verts.Count;
                verts.Add(new Vertex(rootL, nFront, rootTint, new Vector2(0f, 0f)));
                verts.Add(new Vertex(rootR, nFront, rootTint, new Vector2(1f, 0f)));
                verts.Add(new Vertex(midL, nFront, midTint, new Vector2(0f, 0.56f)));
                verts.Add(new Vertex(midR, nFront, midTint, new Vector2(1f, 0.56f)));
                verts.Add(new Vertex(tip, nFront, tipTint, new Vector2(0.5f, 1f)));
                indices.Add(f0); indices.Add(f0 + 1); indices.Add(f0 + 2);
                indices.Add(f0 + 1); indices.Add(f0 + 3); indices.Add(f0 + 2);
                indices.Add(f0 + 2); indices.Add(f0 + 3); indices.Add(f0 + 4);

                // Обратная сторона (чтобы трава была видна со всех сторон при cullBack: true)
                uint b0 = (uint)verts.Count;
                verts.Add(new Vertex(rootL, nBack, rootTint, new Vector2(0f, 0f)));
                verts.Add(new Vertex(rootR, nBack, rootTint, new Vector2(1f, 0f)));
                verts.Add(new Vertex(midL, nBack, midTint, new Vector2(0f, 0.56f)));
                verts.Add(new Vertex(midR, nBack, midTint, new Vector2(1f, 0.56f)));
                verts.Add(new Vertex(tip, nBack, tipTint, new Vector2(0.5f, 1f)));
                indices.Add(b0); indices.Add(b0 + 2); indices.Add(b0 + 1);
                indices.Add(b0 + 1); indices.Add(b0 + 2); indices.Add(b0 + 3);
                indices.Add(b0 + 2); indices.Add(b0 + 4); indices.Add(b0 + 3);
            }
        }

        if (verts.Count == 0)
        {
            verts.Add(new Vertex(new Vector3(cx, -10f, cz), Vector3.UnitY, Vector3.One, Vector2.Zero));
            verts.Add(new Vertex(new Vector3(cx + 0.01f, -10f, cz), Vector3.UnitY, Vector3.One, Vector2.Zero));
            verts.Add(new Vertex(new Vector3(cx, -10f, cz + 0.01f), Vector3.UnitY, Vector3.One, Vector2.Zero));
            indices.Add(0); indices.Add(1); indices.Add(2);
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Фасочный куб [-0.5..0.5] с мягкими гранями для рукояток, ладоней и деталей</summary>
    public static MeshData BuildBeveledBox(float bevel = 0.08f)
    {
        float b = Math.Clamp(bevel, 0.01f, 0.22f);
        float c = 0.5f - b;
        var verts = new List<Vertex>(160);
        var indices = new List<uint>(260);

        void AddQuad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 nHint)
        {
            var n = Vector3.Cross(p1 - p0, p2 - p0);
            if (n.LengthSquared() < 1e-8f) return;
            n = Vector3.Normalize(n);
            if (Vector3.Dot(n, nHint) < 0f)
            {
                (p1, p3) = (p3, p1);
                n = -n;
            }
            uint s = (uint)verts.Count;
            verts.Add(new Vertex(p0, n, Vector3.One, new Vector2(0f, 0f)));
            verts.Add(new Vertex(p1, n, Vector3.One, new Vector2(1f, 0f)));
            verts.Add(new Vertex(p2, n, Vector3.One, new Vector2(1f, 1f)));
            verts.Add(new Vertex(p3, n, Vector3.One, new Vector2(0f, 1f)));
            indices.Add(s); indices.Add(s + 1); indices.Add(s + 2);
            indices.Add(s); indices.Add(s + 2); indices.Add(s + 3);
        }

        void AddTri(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 nHint)
        {
            var n = Vector3.Cross(p1 - p0, p2 - p0);
            if (n.LengthSquared() < 1e-8f) return;
            n = Vector3.Normalize(n);
            if (Vector3.Dot(n, nHint) < 0f)
            {
                (p1, p2) = (p2, p1);
                n = -n;
            }
            uint s = (uint)verts.Count;
            verts.Add(new Vertex(p0, n, Vector3.One, new Vector2(0f, 0f)));
            verts.Add(new Vertex(p1, n, Vector3.One, new Vector2(1f, 0f)));
            verts.Add(new Vertex(p2, n, Vector3.One, new Vector2(0.5f, 1f)));
            indices.Add(s); indices.Add(s + 1); indices.Add(s + 2);
        }

        // 6 основных граней
        AddQuad(new(-c, -c, 0.5f), new(c, -c, 0.5f), new(c, c, 0.5f), new(-c, c, 0.5f), Vector3.UnitZ);
        AddQuad(new(c, -c, -0.5f), new(-c, -c, -0.5f), new(-c, c, -0.5f), new(c, c, -0.5f), -Vector3.UnitZ);
        AddQuad(new(0.5f, -c, c), new(0.5f, -c, -c), new(0.5f, c, -c), new(0.5f, c, c), Vector3.UnitX);
        AddQuad(new(-0.5f, -c, -c), new(-0.5f, -c, c), new(-0.5f, c, c), new(-0.5f, c, -c), -Vector3.UnitX);
        AddQuad(new(-c, 0.5f, c), new(c, 0.5f, c), new(c, 0.5f, -c), new(-c, 0.5f, -c), Vector3.UnitY);
        AddQuad(new(-c, -0.5f, -c), new(c, -0.5f, -c), new(c, -0.5f, c), new(-c, -0.5f, c), -Vector3.UnitY);

        // 12 фасок по рёбрам
        for (int sy = -1; sy <= 1; sy += 2)
        {
            AddQuad(new(-c, sy * c, sy > 0 ? 0.5f : -0.5f), new(c, sy * c, sy > 0 ? 0.5f : -0.5f), new(c, sy * 0.5f, sy * c), new(-c, sy * 0.5f, sy * c), new(0f, sy, sy));
            AddQuad(new(-c, sy * c, sy > 0 ? -0.5f : 0.5f), new(c, sy * c, sy > 0 ? -0.5f : 0.5f), new(c, sy * 0.5f, -sy * c), new(-c, sy * 0.5f, -sy * c), new(0f, sy, -sy));
            AddQuad(new(sy > 0 ? 0.5f : -0.5f, sy * c, -c), new(sy > 0 ? 0.5f : -0.5f, sy * c, c), new(sy * c, sy * 0.5f, c), new(sy * c, sy * 0.5f, -c), new(sy, sy, 0f));
            AddQuad(new(sy > 0 ? -0.5f : 0.5f, sy * c, -c), new(sy > 0 ? -0.5f : 0.5f, sy * c, c), new(-sy * c, sy * 0.5f, c), new(-sy * c, sy * 0.5f, -c), new(-sy, sy, 0f));
        }
        for (int sx = -1; sx <= 1; sx += 2)
        {
            for (int sz = -1; sz <= 1; sz += 2)
                AddQuad(new(sx * 0.5f, -c, sz * c), new(sx * 0.5f, c, sz * c), new(sx * c, c, sz * 0.5f), new(sx * c, -c, sz * 0.5f), new(sx, 0f, sz));
        }

        // 8 угловых треугольников фаски
        for (int sx = -1; sx <= 1; sx += 2)
        for (int sy = -1; sy <= 1; sy += 2)
        for (int sz = -1; sz <= 1; sz += 2)
        {
            AddTri(
                new(sx * 0.5f, sy * c, sz * c),
                new(sx * c, sy * 0.5f, sz * c),
                new(sx * c, sy * c, sz * 0.5f),
                new(sx, sy, sz));
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Сглаженная капсула по оси Y [0..1] для предплечий, кистей и пальцев</summary>
    public static MeshData BuildCapsule(int slices = 14, int rings = 4)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();
        var profile = new List<(float r, float y, float nr, float ny)>();

        for (int i = 0; i <= rings; i++)
        {
            float a = -MathF.PI * 0.5f + (float)i / rings * (MathF.PI * 0.5f);
            float ca = MathF.Cos(a);
            float sa = MathF.Sin(a);
            profile.Add((ca, 0.18f + sa * 0.18f, ca, sa));
        }
        for (int i = 0; i <= rings; i++)
        {
            float a = (float)i / rings * (MathF.PI * 0.5f);
            float ca = MathF.Cos(a);
            float sa = MathF.Sin(a);
            profile.Add((ca, 0.82f + sa * 0.18f, ca, sa));
        }

        int ringStride = slices + 1;
        for (int p = 0; p < profile.Count; p++)
        {
            var (rad, y, nr, ny) = profile[p];
            float v = y;
            for (int x = 0; x <= slices; x++)
            {
                float u = (float)x / slices;
                float ang = u * MathF.Tau;
                float cx = MathF.Cos(ang);
                float sz = -MathF.Sin(ang);
                var pos = new Vector3(cx * rad, y, sz * rad);
                var n = Vector3.Normalize(new Vector3(cx * nr, ny, sz * nr));
                verts.Add(new Vertex(pos, n, Vector3.One, new Vector2(u, v)));
            }
        }

        for (int p = 0; p < profile.Count - 1; p++)
        {
            for (int x = 0; x < slices; x++)
            {
                uint p00 = (uint)(p * ringStride + x);
                uint p01 = p00 + 1;
                uint p10 = p00 + (uint)ringStride;
                uint p11 = p10 + 1;
                indices.Add(p00); indices.Add(p01); indices.Add(p10);
                indices.Add(p01); indices.Add(p11); indices.Add(p10);
            }
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Конусно-усечённый цилиндр по оси Y [0..1] (для рукояток, стволов и стрел)</summary>
    public static MeshData BuildTaperedCylinder(float bottomRadius = 1f, float topRadius = 0.72f, int slices = 14)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();

        float dy = 1f;
        float dr = bottomRadius - topRadius;
        float len = MathF.Sqrt(dy * dy + dr * dr);
        float nr = dy / len;
        float ny = dr / len;

        uint sideStart = (uint)verts.Count;
        for (int i = 0; i <= slices; i++)
        {
            float u = (float)i / slices;
            float a = u * MathF.Tau;
            float cx = MathF.Cos(a);
            float sz = -MathF.Sin(a);
            var n = Vector3.Normalize(new Vector3(cx * nr, ny, sz * nr));
            verts.Add(new Vertex(new Vector3(cx * bottomRadius, 0f, sz * bottomRadius), n, Vector3.One, new Vector2(u, 0f)));
            verts.Add(new Vertex(new Vector3(cx * topRadius, 1f, sz * topRadius), n, Vector3.One, new Vector2(u, 1f)));
        }

        for (int i = 0; i < slices; i++)
        {
            uint b0 = sideStart + (uint)(i * 2);
            uint t0 = b0 + 1;
            uint b1 = b0 + 2;
            uint t1 = b0 + 3;
            indices.Add(b0); indices.Add(b1); indices.Add(t0);
            indices.Add(b1); indices.Add(t1); indices.Add(t0);
        }

        uint topCenter = (uint)verts.Count;
        verts.Add(new Vertex(new Vector3(0f, 1f, 0f), Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));
        uint botCenter = (uint)verts.Count;
        verts.Add(new Vertex(Vector3.Zero, -Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));

        uint capStart = (uint)verts.Count;
        for (int i = 0; i <= slices; i++)
        {
            float a = (float)i / slices * MathF.Tau;
            float cx = MathF.Cos(a);
            float sz = -MathF.Sin(a);
            verts.Add(new Vertex(new Vector3(cx * topRadius, 1f, sz * topRadius), Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));
            verts.Add(new Vertex(new Vector3(cx * bottomRadius, 0f, sz * bottomRadius), -Vector3.UnitY, Vector3.One, new Vector2(0.5f, 0.5f)));
        }
        for (int i = 0; i < slices; i++)
        {
            uint t0 = capStart + (uint)(i * 2);
            uint b0 = t0 + 1;
            uint t1 = t0 + 2;
            uint b1 = t0 + 3;
            indices.Add(topCenter); indices.Add(t0); indices.Add(t1);
            indices.Add(botCenter); indices.Add(b1); indices.Add(b0);
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Изогнутое древко рекурсивного охотничьего лука по оси Y [-0.55..0.55]</summary>
    public static MeshData BuildBowArc(int segs = 18, int radialSegs = 8)
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();

        static Vector3 CurveAt(float t)
        {
            // t in [-1..1]: плавный изгиб плеч назад (-Z) и рекурсивные законцовки вперёд (+Z)
            float y = t * 0.54f;
            float absT = MathF.Abs(t);
            float z = -0.14f * MathF.Pow(absT, 1.55f) + 0.045f * MathF.Pow(MathF.Max(0f, absT - 0.65f) / 0.35f, 2f);
            return new Vector3(0f, y, z);
        }

        static (float rx, float rz) RadiusAt(float t)
        {
            float absT = MathF.Abs(t);
            float grip = MathF.Exp(-(t * t) * 28f);
            float taper = 1f - 0.55f * absT;
            return (0.015f * taper + 0.008f * grip, 0.022f * taper + 0.010f * grip);
        }

        int stride = radialSegs + 1;
        for (int i = 0; i <= segs; i++)
        {
            float t = -1f + 2f * i / segs;
            Vector3 c = CurveAt(t);
            Vector3 cNext = CurveAt(MathF.Min(1f, t + 0.02f));
            Vector3 cPrev = CurveAt(MathF.Max(-1f, t - 0.02f));
            Vector3 tangent = Vector3.Normalize(cNext - cPrev);
            Vector3 side = Vector3.UnitX;
            Vector3 binorm = Vector3.Normalize(Vector3.Cross(tangent, side));
            var (rx, rz) = RadiusAt(t);

            for (int r = 0; r <= radialSegs; r++)
            {
                float u = (float)r / radialSegs;
                float a = u * MathF.Tau;
                float ca = MathF.Cos(a);
                float sa = MathF.Sin(a);
                Vector3 off = side * (ca * rx) + binorm * (sa * rz);
                Vector3 n = Vector3.Normalize(side * (ca / rx) + binorm * (sa / rz));
                verts.Add(new Vertex(c + off, n, Vector3.One, new Vector2(u, (t + 1f) * 0.5f)));
            }
        }

        for (int i = 0; i < segs; i++)
        {
            for (int r = 0; r < radialSegs; r++)
            {
                uint p00 = (uint)(i * stride + r);
                uint p01 = p00 + 1;
                uint p10 = p00 + (uint)stride;
                uint p11 = p10 + 1;
                indices.Add(p00); indices.Add(p01); indices.Add(p10);
                indices.Add(p01); indices.Add(p11); indices.Add(p10);
            }
        }

        return new MeshData([.. verts], [.. indices]);
    }

    /// <summary>Кованая изогнутая головка кирки с двумя острыми гранями</summary>
    public static MeshData BuildPickaxeBlade()
    {
        var verts = new List<Vertex>();
        var indices = new List<uint>();

        // Профиль вдоль X [-0.26..0.26] с изгибом вниз (-Y) на концах и гранёным сечением
        Vector3[][] rings = new Vector3[7][];
        float[] xs = [-0.26f, -0.17f, -0.07f, 0f, 0.07f, 0.17f, 0.26f];
        float[] ys = [-0.085f, -0.032f, -0.004f, 0.006f, -0.004f, -0.032f, -0.085f];
        float[] hw = [0.003f, 0.014f, 0.024f, 0.030f, 0.024f, 0.014f, 0.003f];
        float[] hh = [0.004f, 0.016f, 0.024f, 0.028f, 0.024f, 0.016f, 0.004f];

        for (int i = 0; i < xs.Length; i++)
        {
            float x = xs[i], y = ys[i], w = hw[i], h = hh[i];
            rings[i] =
            [
                new(x, y + h, 0f),
                new(x, y, w),
                new(x, y - h, 0f),
                new(x, y, -w)
            ];
        }

        void AddQuad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            var n = Vector3.Cross(b - a, c - a);
            if (n.LengthSquared() < 1e-10f) return;
            n = Vector3.Normalize(n);
            uint s = (uint)verts.Count;
            verts.Add(new Vertex(a, n, Vector3.One, new Vector2(0f, 0f)));
            verts.Add(new Vertex(b, n, Vector3.One, new Vector2(1f, 0f)));
            verts.Add(new Vertex(c, n, Vector3.One, new Vector2(1f, 1f)));
            verts.Add(new Vertex(d, n, Vector3.One, new Vector2(0f, 1f)));
            indices.Add(s); indices.Add(s + 1); indices.Add(s + 2);
            indices.Add(s); indices.Add(s + 2); indices.Add(s + 3);
        }

        for (int i = 0; i < rings.Length - 1; i++)
        {
            for (int k = 0; k < 4; k++)
            {
                int kn = (k + 1) % 4;
                AddQuad(rings[i][k], rings[i][kn], rings[i + 1][kn], rings[i + 1][k]);
            }
        }
        AddQuad(rings[0][3], rings[0][2], rings[0][1], rings[0][0]);
        AddQuad(rings[^1][0], rings[^1][1], rings[^1][2], rings[^1][3]);

        return new MeshData([.. verts], [.. indices]);
    }
}

