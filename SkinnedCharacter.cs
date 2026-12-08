using System.Numerics;
using System.Runtime.InteropServices;
using IslandsGame.Core;
using Silk.NET.Assimp;
using StbImageSharp;
using AssimpAnim = Silk.NET.Assimp.Animation;
using AssimpBone = Silk.NET.Assimp.Bone;
using AssimpMaterial = Silk.NET.Assimp.Material;
using AssimpMesh = Silk.NET.Assimp.Mesh;
using AssimpNode = Silk.NET.Assimp.Node;
using AssimpScene = Silk.NET.Assimp.Scene;
using AssimpTexture = Silk.NET.Assimp.Texture;
using SilkAssimp = Silk.NET.Assimp.Assimp;

namespace IslandsGame.Render;

public sealed class SkinnedSubMesh(GpuMesh mesh, int texLayer) : IDisposable
{
    public GpuMesh Mesh { get; } = mesh;
    public int TexLayer { get; } = texLayer;
    public void Dispose() => Mesh.Dispose();
}

public sealed class SkinnedCharacter : IDisposable
{
    public const int MaxBones = 128;
    public const int TexLayerSize = 1024;
    public const int MaxTexLayers = 16;

    private sealed class SkeletonNode
    {
        public string Name = "";
        public string NormBase = "";
        public Matrix4x4 LocalBind = Matrix4x4.Identity;
        public Matrix4x4 BindModel = Matrix4x4.Identity;
        public Vector3 BindModelPos;
        public Quaternion BindModelRot = Quaternion.Identity;
        public int Parent = -1;
        public int BoneIndex = -1;
        public int[] MeshIndices = [];
    }

    private sealed class AnimNodeTmp
    {
        public string Name = "";
        public string NormBase = "";
        public Matrix4x4 LocalBind = Matrix4x4.Identity;
        public Vector3 BindPos;
        public Quaternion BindRot = Quaternion.Identity;
        public Vector3 BindScl = Vector3.One;
        public int Parent = -1;
        public (double t, Vector3 v)[] PosKeys = [];
        public (double t, Quaternion q)[] RotKeys = [];
        public (double t, Vector3 v)[] ScaleKeys = [];
        public bool HasKeys;
    }

    private sealed class BakedBoneTrack
    {
        public Quaternion[] DeltaRotSamples = [];
        public Vector3[] HipsPosSamples = [];
    }

    private sealed class AnimClip
    {
        public string Name = "";
        public double Duration;
        public double TicksPerSecond;
        public int SampleCount;
        public Vector3 HipsBindPos;
        public float SpineLength = 1f;
        public Dictionary<string, BakedBoneTrack> Bones = new(StringComparer.OrdinalIgnoreCase);
    }

    private readonly struct CalibVert(Vector3 pos, Vector4 ids, Vector4 weights)
    {
        public readonly Vector3 Pos = pos;
        public readonly Vector4 Ids = ids;
        public readonly Vector4 Weights = weights;
    }

    private readonly List<SkinnedSubMesh> _subMeshes = [];
    private readonly List<SkeletonNode> _nodes = [];
    private readonly List<Matrix4x4> _boneOffsets = [];
    private readonly Dictionary<string, int> _boneIndexByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CalibVert> _calibVerts = [];

    private Matrix4x4 _globalInverse = Matrix4x4.Identity;
    private Matrix4x4[] _poseModel = [];
    private Vector3[] _poseModelPos = [];
    private Quaternion[] _nodeDeltaRot = [];
    private readonly Matrix4x4[] _poseMatrices = new Matrix4x4[MaxBones];

    private Matrix4x4 _correctionMatrix = Matrix4x4.Identity;
    private Quaternion _remyToCanonical = Quaternion.Identity;
    private Quaternion _canonicalToRemy = Quaternion.Identity;
    private float _autoScale = 1f;
    private float _groundOffsetY;
    private float _remySpineLength = 1f;

    private AnimClip? _idleClip;
    private AnimClip? _walkClip;
    private AnimClip? _swingClip;
    private AnimClip? _kneelClip;

    private AnimClip? _currentClip;
    private AnimClip? _prevClip;
    private double _currentTicks;
    private double _prevTicks;
    private float _blendAlpha = 1f;
    private float _animClock;

    public bool IsLoaded => _subMeshes.Count > 0;
    public IReadOnlyList<SkinnedSubMesh> SubMeshes => _subMeshes;
    public Matrix4x4[] PoseMatrices => _poseMatrices;
    public Matrix4x4 CorrectionMatrix => _correctionMatrix;
    public float AutoScale => _autoScale;
    public float GroundOffsetY => _groundOffsetY;

    private SkinnedCharacter()
    {
        for (int i = 0; i < MaxBones; i++)
            _poseMatrices[i] = Matrix4x4.Identity;
    }

    public static unsafe SkinnedCharacter? TryLoad(VulkanContext ctx)
    {
        string? modelPath = ResolveModelPath();
        if (modelPath == null) return null;

        try
        {
            using var assimp = SilkAssimp.GetApi();
            PropertyStore* props = assimp.CreatePropertyStore();
            try
            {
                // Критично для Mixamo FBX: отключаем синтетические узлы _$AssimpFbx$_*,
                // чтобы Assimp сам корректно свёл PreRotation/PostRotation/Translation в кости и треки.
                assimp.SetImportPropertyInteger(props, "IMPORT_FBX_PRESERVE_PIVOTS", 0);

                uint flags = (uint)(
                    PostProcessSteps.Triangulate |
                    PostProcessSteps.GenerateSmoothNormals |
                    PostProcessSteps.LimitBoneWeights |
                    PostProcessSteps.FlipUVs);

                AssimpScene* scene = assimp.ImportFileExWithProperties(modelPath, flags, null, props);
                if (scene == null || (scene->MFlags & (uint)SceneFlags.Incomplete) != 0 || scene->MRootNode == null || scene->MNumMeshes == 0)
                {
                    if (scene != null) assimp.ReleaseImport(scene);
                    return null;
                }

                try
                {
                    var ch = new SkinnedCharacter();
                    ch.LoadFromScene(ctx, assimp, scene, Path.GetDirectoryName(modelPath) ?? "");
                    ch.LoadExternalAnimations(assimp, props);
                    ch.CalibrateOrientationAndBounds();
                    return ch.IsLoaded ? ch : null;
                }
                finally
                {
                    assimp.ReleaseImport(scene);
                }
            }
            finally
            {
                assimp.ReleasePropertyStore(props);
            }
        }
        catch
        {
            return null;
        }
    }

    private static string? ResolveModelPath()
    {
        string[] roots = [AppContext.BaseDirectory, Directory.GetCurrentDirectory()];
        foreach (string root in roots)
        {
            string remy = Path.Combine(root, "models", "player", "Remy.fbx");
            if (System.IO.File.Exists(remy)) return remy;

            string dir = Path.Combine(root, "models", "player");
            if (Directory.Exists(dir))
            {
                string? anyModel = Directory.GetFiles(dir)
                    .FirstOrDefault(f => f.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase)
                                      || f.EndsWith(".glb", StringComparison.OrdinalIgnoreCase)
                                      || f.EndsWith(".gltf", StringComparison.OrdinalIgnoreCase));
                if (anyModel != null) return anyModel;
            }
        }
        return null;
    }

    private unsafe void LoadFromScene(VulkanContext ctx, SilkAssimp assimp, AssimpScene* scene, string fbxDir)
    {
        Matrix4x4 rootTransform = Matrix4x4.Transpose(scene->MRootNode->MTransformation);
        if (!Matrix4x4.Invert(rootTransform, out _globalInverse))
            _globalInverse = Matrix4x4.Identity;

        CollectNodesRecursive(scene->MRootNode, -1);

        _poseModel = new Matrix4x4[_nodes.Count];
        _poseModelPos = new Vector3[_nodes.Count];
        _nodeDeltaRot = new Quaternion[_nodes.Count];
        for (int i = 0; i < _nodes.Count; i++)
        {
            _nodeDeltaRot[i] = Quaternion.Identity;
            var n = _nodes[i];
            Matrix4x4 bindGlobal = n.Parent >= 0 ? n.LocalBind * _poseModel[n.Parent] : n.LocalBind;
            _poseModel[i] = bindGlobal;
        }
        for (int i = 0; i < _nodes.Count; i++)
        {
            var n = _nodes[i];
            n.BindModel = _poseModel[i] * _globalInverse;
            n.BindModelPos = n.BindModel.Translation;
            n.BindModelRot = ExtractOrthonormalRotation(n.BindModel);
            _poseModel[i] = n.BindModel;
            _poseModelPos[i] = n.BindModelPos;
        }

        // Вычисляем каноническое выравнивание (Y-вверх, Z-вперёд) по исходной bind-позе Remy
        _remyToCanonical = ComputeCanonicalRotationFromBindNodes(
            name => FindBindModelPos(name));
        _canonicalToRemy = Quaternion.Inverse(_remyToCanonical);

        // Текстурный атлас слоёв персонажа
        byte[] texAtlas = new byte[TexLayerSize * TexLayerSize * 4 * MaxTexLayers];
        FillSolidLayer(texAtlas, 0, 232, 224, 214, 255);
        int nextLayer = 1;
        var materialToLayer = new Dictionary<uint, int>();

        for (uint m = 0; m < scene->MNumMaterials; m++)
        {
            if (nextLayer >= MaxTexLayers)
            {
                materialToLayer[m] = 0;
                continue;
            }
            byte[]? layerRgba = TryLoadMaterialDiffuseRgba(assimp, scene, scene->MMaterials[m], fbxDir);
            if (layerRgba != null)
            {
                System.Buffer.BlockCopy(layerRgba, 0, texAtlas, nextLayer * TexLayerSize * TexLayerSize * 4, TexLayerSize * TexLayerSize * 4);
                materialToLayer[m] = nextLayer;
                nextLayer++;
            }
            else
            {
                materialToLayer[m] = 0;
            }
        }

        if (nextLayer == 1 && scene->MNumTextures > 0)
        {
            byte[]? first = DecodeEmbeddedTexture(scene->MTextures[0]);
            if (first != null)
            {
                System.Buffer.BlockCopy(first, 0, texAtlas, 1 * TexLayerSize * TexLayerSize * 4, TexLayerSize * TexLayerSize * 4);
                for (uint m = 0; m < scene->MNumMaterials; m++)
                    materialToLayer[m] = 1;
                nextLayer = 2;
            }
        }

        ctx.UploadCharacterTextureArray(texAtlas, TexLayerSize, nextLayer);

        // Карта meshIndex -> владеющий узел сцены (если подмеш имеет собственный трансформ или жёсткую привязку)
        var meshOwnerNode = new Dictionary<uint, int>();
        for (int ni = 0; ni < _nodes.Count; ni++)
        {
            foreach (int mi in _nodes[ni].MeshIndices)
                meshOwnerNode.TryAdd((uint)mi, ni);
        }

        float* ids = stackalloc float[4];
        float* ws = stackalloc float[4];

        for (uint mi = 0; mi < scene->MNumMeshes; mi++)
        {
            AssimpMesh* mesh = scene->MMeshes[mi];
            int vCount = (int)mesh->MNumVertices;
            if (vCount == 0 || mesh->MNumFaces == 0) continue;

            // Если подмеш сидит под узлом с неединичной матрицей, переводим его вершины в пространство модели,
            // чтобы MOffsetMatrix различных подмешей совпадали и не возникало смещения частей (волосы/одежда/глаза).
            Matrix4x4 ownerToModel = Matrix4x4.Identity;
            Matrix4x4 modelToOwner = Matrix4x4.Identity;
            bool bakeOwner = false;
            if (meshOwnerNode.TryGetValue(mi, out int ownerNodeIdx) && mesh->MNumBones > 0)
            {
                Matrix4x4 om = _nodes[ownerNodeIdx].BindModel;
                if (!IsNearlyIdentity(om) && Matrix4x4.Invert(om, out modelToOwner))
                {
                    ownerToModel = om;
                    bakeOwner = true;
                }
            }

            var verts = new SkinnedVertex[vCount];
            var vertWeights = new List<(int id, float w)>[vCount];

            for (int v = 0; v < vCount; v++)
            {
                Vector3 p = mesh->MVertices[v];
                Vector3 n = mesh->MNormals != null ? mesh->MNormals[v] : Vector3.UnitY;
                if (bakeOwner)
                {
                    p = Vector3.Transform(p, ownerToModel);
                    n = Vector3.Normalize(Vector3.TransformNormal(n, ownerToModel));
                }
                Vector2 uv = Vector2.Zero;
                if (mesh->MTextureCoords[0] != null)
                {
                    var tc = mesh->MTextureCoords[0][v];
                    uv = new Vector2(tc.X, tc.Y);
                }
                verts[v] = new SkinnedVertex(p, n, uv, Vector4.Zero, Vector4.Zero);
            }

            if (mesh->MNumBones > 0)
            {
                for (uint b = 0; b < mesh->MNumBones; b++)
                {
                    AssimpBone* bone = mesh->MBones[b];
                    string bName = bone->MName.AsString ?? "";
                    Matrix4x4 offset = Matrix4x4.Transpose(bone->MOffsetMatrix);
                    if (bakeOwner)
                        offset = modelToOwner * offset;

                    if (!_boneIndexByName.TryGetValue(bName, out int boneIdx))
                    {
                        if (_boneOffsets.Count >= MaxBones) continue;
                        boneIdx = _boneOffsets.Count;
                        _boneIndexByName[bName] = boneIdx;
                        _boneOffsets.Add(offset);
                        LinkNodeBone(bName, boneIdx);
                    }

                    for (uint w = 0; w < bone->MNumWeights; w++)
                    {
                        var vw = bone->MWeights[w];
                        int vid = (int)vw.MVertexId;
                        if (vid < 0 || vid >= vCount || vw.MWeight <= 0.0001f) continue;

                        vertWeights[vid] ??= new List<(int, float)>(4);
                        vertWeights[vid].Add((boneIdx, vw.MWeight));
                    }
                }
            }

            int fallbackBone = 0;
            if (meshOwnerNode.TryGetValue(mi, out int oNode))
                fallbackBone = EnsureRigidNodeBone(oNode);

            for (int v = 0; v < vCount; v++)
            {
                var list = vertWeights[v];
                Vector4 bIds = new(fallbackBone, 0f, 0f, 0f);
                Vector4 bWeights = new(1f, 0f, 0f, 0f);

                if (list != null && list.Count > 0)
                {
                    if (list.Count > 4)
                        list.Sort((a, b) => b.w.CompareTo(a.w));

                    int n = Math.Min(4, list.Count);
                    ids[0] = ids[1] = ids[2] = ids[3] = 0f;
                    ws[0] = ws[1] = ws[2] = ws[3] = 0f;
                    float sum = 0f;
                    for (int k = 0; k < n; k++)
                    {
                        ids[k] = list[k].id;
                        ws[k] = list[k].w;
                        sum += list[k].w;
                    }
                    if (sum > 0.0001f)
                    {
                        for (int k = 0; k < n; k++) ws[k] /= sum;
                        bIds = new Vector4(ids[0], ids[1], ids[2], ids[3]);
                        bWeights = new Vector4(ws[0], ws[1], ws[2], ws[3]);
                    }
                }

                verts[v].BoneIds = bIds;
                verts[v].BoneWeights = bWeights;
                _calibVerts.Add(new CalibVert(verts[v].Position, bIds, bWeights));
            }

            var indices = new List<uint>((int)mesh->MNumFaces * 3);
            for (uint f = 0; f < mesh->MNumFaces; f++)
            {
                Face face = mesh->MFaces[f];
                if (face.MNumIndices == 3)
                {
                    indices.Add(face.MIndices[0]);
                    indices.Add(face.MIndices[1]);
                    indices.Add(face.MIndices[2]);
                }
            }

            if (indices.Count > 0)
            {
                int layer = materialToLayer.GetValueOrDefault(mesh->MMaterialIndex, 0);
                var gpu = ctx.UploadSkinnedMesh(verts, [.. indices]);
                _subMeshes.Add(new SkinnedSubMesh(gpu, layer));
            }
        }

        Vector3 remyHips = FindBindModelPos("Hips");
        Vector3 remyHead = FindBindModelPos("Head", "Neck");
        float dSpine = Vector3.Distance(remyHips, remyHead);
        _remySpineLength = dSpine > 0.001f ? dSpine : 1f;

        for (uint a = 0; a < scene->MNumAnimations; a++)
        {
            var clip = ExtractClip(scene->MAnimations[a], scene, "embedded_idle");
            _idleClip ??= clip;
        }
    }

    private static bool IsNearlyIdentity(Matrix4x4 m)
    {
        return MathF.Abs(m.M11 - 1f) < 1e-3f && MathF.Abs(m.M22 - 1f) < 1e-3f && MathF.Abs(m.M33 - 1f) < 1e-3f
            && MathF.Abs(m.M41) < 1e-3f && MathF.Abs(m.M42) < 1e-3f && MathF.Abs(m.M43) < 1e-3f
            && MathF.Abs(m.M12) < 1e-3f && MathF.Abs(m.M13) < 1e-3f && MathF.Abs(m.M21) < 1e-3f
            && MathF.Abs(m.M23) < 1e-3f && MathF.Abs(m.M31) < 1e-3f && MathF.Abs(m.M32) < 1e-3f;
    }

    private int EnsureRigidNodeBone(int nodeIdx)
    {
        int cur = nodeIdx;
        while (cur >= 0)
        {
            if (_nodes[cur].BoneIndex >= 0)
                return _nodes[cur].BoneIndex;
            cur = _nodes[cur].Parent;
        }

        if (_boneOffsets.Count < MaxBones)
        {
            int idx = _boneOffsets.Count;
            if (!Matrix4x4.Invert(_nodes[nodeIdx].BindModel, out var invBind))
                invBind = Matrix4x4.Identity;
            _boneOffsets.Add(invBind);
            _nodes[nodeIdx].BoneIndex = idx;
            return idx;
        }
        return 0;
    }

    private Vector3 FindBindModelPos(params string[] normCandidates)
    {
        foreach (string cand in normCandidates)
        {
            foreach (var n in _nodes)
            {
                if (n.NormBase.Equals(cand, StringComparison.OrdinalIgnoreCase))
                    return n.BindModelPos;
            }
        }
        return Vector3.Zero;
    }

    private unsafe void LoadExternalAnimations(SilkAssimp assimp, PropertyStore* props)
    {
        string[] roots = [AppContext.BaseDirectory, Directory.GetCurrentDirectory()];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string root in roots)
        {
            string animDir = Path.Combine(root, "models", "animations");
            if (!Directory.Exists(animDir)) continue;

            foreach (string file in Directory.GetFiles(animDir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                string ext = Path.GetExtension(file);
                if (!ext.Equals(".fbx", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".glb", StringComparison.OrdinalIgnoreCase))
                    continue;

                string fname = Path.GetFileNameWithoutExtension(file);
                if (!seen.Add(fname)) continue;

                AssimpScene* animScene = assimp.ImportFileExWithProperties(file, 0, null, props);
                if (animScene == null) continue;
                try
                {
                    if (animScene->MNumAnimations == 0 || animScene->MRootNode == null) continue;
                    var clip = ExtractClip(animScene->MAnimations[0], animScene, fname);
                    string low = fname.ToLowerInvariant();

                    if (low.Contains("walk") || low.Contains("run"))
                        _walkClip ??= clip;
                    else if (low.Contains("pick") || low.Contains("attack") || low.Contains("chop") || low.Contains("swing"))
                        _swingClip ??= clip;
                    else if (low.Contains("kneel") || low.Contains("crouch") || low.Contains("swim"))
                        _kneelClip ??= clip;
                    else if (low.Contains("idle"))
                        _idleClip ??= clip;
                }
                finally
                {
                    assimp.ReleaseImport(animScene);
                }
            }
        }
    }

    private unsafe AnimClip ExtractClip(AssimpAnim* anim, AssimpScene* animScene, string clipName)
    {
        double duration = anim->MDuration > 0.0001 ? anim->MDuration : 1.0;
        double tps = anim->MTicksPerSecond > 0.0001 ? anim->MTicksPerSecond : 30.0;
        double durationSec = duration / tps;
        int sampleCount = Math.Clamp((int)Math.Ceiling(durationSec * 45.0) + 1, 2, 360);

        var clip = new AnimClip
        {
            Name = clipName,
            Duration = duration,
            TicksPerSecond = tps,
            SampleCount = sampleCount
        };

        var animNodes = new List<AnimNodeTmp>(128);
        CollectAnimNodesRecursive(animScene->MRootNode, -1, animNodes);
        if (animNodes.Count == 0) return clip;

        var nodeByExact = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nodeByNorm = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < animNodes.Count; i++)
        {
            nodeByExact.TryAdd(animNodes[i].Name, i);
            if (!string.IsNullOrEmpty(animNodes[i].NormBase))
                nodeByNorm.TryAdd(animNodes[i].NormBase, i);
        }

        var animatedBones = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (uint c = 0; c < anim->MNumChannels; c++)
        {
            NodeAnim* ch = anim->MChannels[c];
            string nodeName = ch->MNodeName.AsString ?? "";
            if (!nodeByExact.TryGetValue(nodeName, out int nodeIdx))
            {
                (string baseName, _) = SplitAssimpFbxName(nodeName);
                string norm = NormalizeBoneName(baseName);
                if (!nodeByNorm.TryGetValue(norm, out nodeIdx))
                    continue;
            }

            var target = animNodes[nodeIdx];
            target.HasKeys = true;
            if (!string.IsNullOrEmpty(target.NormBase))
                animatedBones.Add(target.NormBase);

            target.PosKeys = new (double, Vector3)[ch->MNumPositionKeys];
            target.RotKeys = new (double, Quaternion)[ch->MNumRotationKeys];
            target.ScaleKeys = new (double, Vector3)[ch->MNumScalingKeys];

            for (uint i = 0; i < ch->MNumPositionKeys; i++)
                target.PosKeys[i] = (ch->MPositionKeys[i].MTime, ch->MPositionKeys[i].MValue);

            for (uint i = 0; i < ch->MNumRotationKeys; i++)
            {
                var q = ch->MRotationKeys[i].MValue;
                target.RotKeys[i] = (ch->MRotationKeys[i].MTime, Quaternion.Normalize(new Quaternion(q.X, q.Y, q.Z, q.W)));
            }

            for (uint i = 0; i < ch->MNumScalingKeys; i++)
                target.ScaleKeys[i] = (ch->MScalingKeys[i].MTime, ch->MScalingKeys[i].MValue);
        }

        if (!Matrix4x4.Invert(animNodes[0].LocalBind, out Matrix4x4 invAnimRoot))
            invAnimRoot = Matrix4x4.Identity;

        var animBindGlobals = new Matrix4x4[animNodes.Count];
        var animBindModelRot = new Quaternion[animNodes.Count];
        for (int i = 0; i < animNodes.Count; i++)
        {
            var n = animNodes[i];
            animBindGlobals[i] = n.Parent >= 0 ? n.LocalBind * animBindGlobals[n.Parent] : n.LocalBind;
            animBindModelRot[i] = ExtractOrthonormalRotation(animBindGlobals[i] * invAnimRoot);
        }

        // Выравниваем анимационный скелет к единой канонической ориентации (Head=+Y, Forward=+Z)
        Vector3 FindAnimPos(params string[] cands)
        {
            foreach (string c in cands)
            {
                if (nodeByNorm.TryGetValue(c, out int idx))
                    return (animBindGlobals[idx] * invAnimRoot).Translation;
            }
            return Vector3.Zero;
        }
        Quaternion animToCanonical = ComputeCanonicalRotationFromBindNodes(FindAnimPos);
        Quaternion canonicalToAnim = Quaternion.Inverse(animToCanonical);

        var targetBoneNodes = new List<(string normBone, int nodeIdx)>();
        var seenNorm = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < animNodes.Count; i++)
        {
            var n = animNodes[i];
            if (string.IsNullOrEmpty(n.NormBase)) continue;
            if (!animatedBones.Contains(n.NormBase)) continue;
            if (seenNorm.Add(n.NormBase))
                targetBoneNodes.Add((n.NormBase, i));
        }

        int hipsNodeIdx = animNodes.FindIndex(n => n.NormBase.Equals("Hips", StringComparison.OrdinalIgnoreCase));
        int headNodeIdx = animNodes.FindIndex(n => n.NormBase.Equals("Head", StringComparison.OrdinalIgnoreCase) || n.NormBase.Equals("Neck", StringComparison.OrdinalIgnoreCase));
        if (hipsNodeIdx >= 0)
        {
            clip.HipsBindPos = Vector3.Transform((animBindGlobals[hipsNodeIdx] * invAnimRoot).Translation, animToCanonical);
            if (headNodeIdx >= 0)
            {
                Vector3 headBindPos = Vector3.Transform((animBindGlobals[headNodeIdx] * invAnimRoot).Translation, animToCanonical);
                float sp = Vector3.Distance(clip.HipsBindPos, headBindPos);
                clip.SpineLength = sp > 0.001f ? sp : 1f;
            }
        }

        foreach (var (normBone, _) in targetBoneNodes)
        {
            bool isHips = normBone.Equals("Hips", StringComparison.OrdinalIgnoreCase);
            clip.Bones[normBone] = new BakedBoneTrack
            {
                DeltaRotSamples = new Quaternion[sampleCount],
                HipsPosSamples = isHips ? new Vector3[sampleCount] : []
            };
        }

        var animSampleGlobals = new Matrix4x4[animNodes.Count];
        for (int s = 0; s < sampleCount; s++)
        {
            double t = (s / (double)(sampleCount - 1)) * duration;

            for (int i = 0; i < animNodes.Count; i++)
            {
                var n = animNodes[i];
                Matrix4x4 local = n.LocalBind;
                if (n.HasKeys)
                {
                    Vector3 p = n.PosKeys.Length > 0 ? InterpolateVec(n.PosKeys, t) : n.BindPos;
                    Quaternion r = n.RotKeys.Length > 0 ? InterpolateQuat(n.RotKeys, t) : n.BindRot;
                    Vector3 scl = n.ScaleKeys.Length > 0 ? InterpolateVec(n.ScaleKeys, t) : n.BindScl;
                    local = Matrix4x4.CreateScale(scl) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(p);
                }
                animSampleGlobals[i] = n.Parent >= 0 ? local * animSampleGlobals[n.Parent] : local;
            }

            foreach (var (normBone, nodeIdx) in targetBoneNodes)
            {
                var track = clip.Bones[normBone];
                Matrix4x4 sampleModel = animSampleGlobals[nodeIdx] * invAnimRoot;
                Quaternion poseGlobalRot = ExtractOrthonormalRotation(sampleModel);

                // Правильный порядок умножения кватернионов: сначала bind, затем delta => delta * bind = pose => delta = pose * inv(bind)
                Quaternion deltaAnim = poseGlobalRot * Quaternion.Inverse(animBindModelRot[nodeIdx]);
                // Переводим глобальную дельту в каноническое пространство персонажа, а затем в пространство Remy
                Quaternion deltaCanonical = animToCanonical * deltaAnim * canonicalToAnim;
                Quaternion deltaRemy = Quaternion.Normalize(_canonicalToRemy * deltaCanonical * _remyToCanonical);

                if (s > 0 && Quaternion.Dot(track.DeltaRotSamples[s - 1], deltaRemy) < 0f)
                    deltaRemy = -deltaRemy;
                track.DeltaRotSamples[s] = deltaRemy;

                if (track.HipsPosSamples.Length > 0)
                {
                    Vector3 posCanonical = Vector3.Transform(sampleModel.Translation, animToCanonical);
                    track.HipsPosSamples[s] = posCanonical;
                }
            }
        }

        return clip;
    }

    private static Quaternion ComputeCanonicalRotationFromBindNodes(Func<string[], Vector3> findPos)
    {
        Vector3 headPos = findPos(["Head", "HeadTop_End", "Neck"]);
        Vector3 lFootPos = findPos(["LeftFoot", "LeftToeBase", "LeftLeg"]);
        Vector3 rFootPos = findPos(["RightFoot", "RightToeBase", "RightLeg"]);
        Vector3 lToePos = findPos(["LeftToeBase", "LeftToe_End"]);
        Vector3 rToePos = findPos(["RightToeBase", "RightToe_End"]);
        Vector3 lArmPos = findPos(["LeftArm", "LeftShoulder"]);
        Vector3 rArmPos = findPos(["RightArm", "RightShoulder"]);

        Quaternion upFix = Quaternion.Identity;
        Vector3 midFoot = (lFootPos + rFootPos) * 0.5f;
        Vector3 upVec = headPos - midFoot;
        if (upVec.LengthSquared() > 0.0001f)
        {
            Vector3 cardinalUp = SnapToCardinal(Vector3.Normalize(upVec));
            if (cardinalUp == -Vector3.UnitY)
                upFix = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI);
            else if (cardinalUp == Vector3.UnitZ)
                upFix = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI * 0.5f);
            else if (cardinalUp == -Vector3.UnitZ)
                upFix = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI * 0.5f);
            else if (cardinalUp == Vector3.UnitX)
                upFix = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI * 0.5f);
            else if (cardinalUp == -Vector3.UnitX)
                upFix = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI * 0.5f);
        }

        Vector3 fwdRaw = Vector3.Zero;
        if (lToePos != Vector3.Zero && lFootPos != Vector3.Zero && rToePos != Vector3.Zero && rFootPos != Vector3.Zero)
            fwdRaw = (lToePos - lFootPos + (rToePos - rFootPos)) * 0.5f;
        else if (lArmPos != Vector3.Zero && rArmPos != Vector3.Zero)
            fwdRaw = Vector3.Cross(lArmPos - rArmPos, Vector3.UnitY);

        Quaternion yawFix = Quaternion.Identity;
        if (fwdRaw.LengthSquared() > 0.0001f)
        {
            Vector3 fwdAfterUp = Vector3.Transform(fwdRaw, upFix);
            Vector3 fwdXz = new(fwdAfterUp.X, 0f, fwdAfterUp.Z);
            if (fwdXz.LengthSquared() > 0.0001f)
            {
                Vector3 cardinalFwd = SnapToCardinal(Vector3.Normalize(fwdXz));
                if (cardinalFwd == -Vector3.UnitZ)
                    yawFix = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
                else if (cardinalFwd == Vector3.UnitX)
                    yawFix = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI * 0.5f);
                else if (cardinalFwd == -Vector3.UnitX)
                    yawFix = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI * 0.5f);
            }
        }

        return Quaternion.Normalize(yawFix * upFix);
    }

    private void CalibrateOrientationAndBounds()
    {
        if (!IsLoaded) return;

        AnimClip? refClip = _idleClip ?? _kneelClip ?? _walkClip;
        EvaluatePose(refClip, 0.0, null, 0.0, 1f);

        Quaternion canon = ComputeCanonicalRotationFromBindNodes(FindBoneModelPos);
        _correctionMatrix = Matrix4x4.CreateFromQuaternion(canon);

        float minY = float.MaxValue;
        float maxY = float.MinValue;
        foreach (var cv in _calibVerts)
        {
            Vector3 p = Vector3.Zero;
            if (_boneOffsets.Count > 0)
            {
                if (cv.Weights.X > 0f) p += Vector3.Transform(cv.Pos, _poseMatrices[Math.Clamp((int)(cv.Ids.X + 0.5f), 0, MaxBones - 1)]) * cv.Weights.X;
                if (cv.Weights.Y > 0f) p += Vector3.Transform(cv.Pos, _poseMatrices[Math.Clamp((int)(cv.Ids.Y + 0.5f), 0, MaxBones - 1)]) * cv.Weights.Y;
                if (cv.Weights.Z > 0f) p += Vector3.Transform(cv.Pos, _poseMatrices[Math.Clamp((int)(cv.Ids.Z + 0.5f), 0, MaxBones - 1)]) * cv.Weights.Z;
                if (cv.Weights.W > 0f) p += Vector3.Transform(cv.Pos, _poseMatrices[Math.Clamp((int)(cv.Ids.W + 0.5f), 0, MaxBones - 1)]) * cv.Weights.W;
            }
            else
            {
                p = cv.Pos;
            }

            Vector3 corr = Vector3.Transform(p, _correctionMatrix);
            if (corr.Y < minY) minY = corr.Y;
            if (corr.Y > maxY) maxY = corr.Y;
        }

        if (maxY > minY + 0.001f)
        {
            _autoScale = 1.78f / (maxY - minY);
            _groundOffsetY = -minY * _autoScale;
        }

        _calibVerts.Clear();
    }

    private Vector3 FindBoneModelPos(params string[] normCandidates)
    {
        foreach (string cand in normCandidates)
        {
            for (int i = 0; i < _nodes.Count && i < _poseModelPos.Length; i++)
            {
                var n = _nodes[i];
                if (n.NormBase.Equals(cand, StringComparison.OrdinalIgnoreCase))
                    return _poseModelPos[i];
            }
        }
        return Vector3.Zero;
    }

    public bool TryGetBoneModelMatrix(string normBoneName, out Matrix4x4 boneModel)
    {
        for (int i = 0; i < _nodes.Count && i < _poseModel.Length; i++)
        {
            if (_nodes[i].NormBase.Equals(normBoneName, StringComparison.OrdinalIgnoreCase))
            {
                boneModel = _poseModel[i];
                return true;
            }
        }
        boneModel = Matrix4x4.Identity;
        return false;
    }

    private static Vector3 SnapToCardinal(Vector3 v)
    {
        float ax = MathF.Abs(v.X);
        float ay = MathF.Abs(v.Y);
        float az = MathF.Abs(v.Z);
        if (ay >= ax && ay >= az) return v.Y >= 0f ? Vector3.UnitY : -Vector3.UnitY;
        if (az >= ax && az >= ay) return v.Z >= 0f ? Vector3.UnitZ : -Vector3.UnitZ;
        return v.X >= 0f ? Vector3.UnitX : -Vector3.UnitX;
    }

    private unsafe void CollectNodesRecursive(AssimpNode* node, int parentIdx)
    {
        int myIdx = _nodes.Count;
        string name = node->MName.AsString ?? "";
        (string baseName, _) = SplitAssimpFbxName(name);
        Matrix4x4 localBind = Matrix4x4.Transpose(node->MTransformation);

        int[] meshIds = node->MNumMeshes > 0 ? new int[node->MNumMeshes] : [];
        for (uint m = 0; m < node->MNumMeshes; m++)
            meshIds[m] = (int)node->MMeshes[m];

        _nodes.Add(new SkeletonNode
        {
            Name = name,
            NormBase = NormalizeBoneName(baseName),
            LocalBind = localBind,
            Parent = parentIdx,
            BoneIndex = -1,
            MeshIndices = meshIds
        });

        for (uint i = 0; i < node->MNumChildren; i++)
            CollectNodesRecursive(node->MChildren[i], myIdx);
    }

    private static unsafe void CollectAnimNodesRecursive(AssimpNode* node, int parentIdx, List<AnimNodeTmp> dst)
    {
        int myIdx = dst.Count;
        string name = node->MName.AsString ?? "";
        (string baseName, _) = SplitAssimpFbxName(name);
        Matrix4x4 localBind = Matrix4x4.Transpose(node->MTransformation);
        SafeDecompose(localBind, out Vector3 scl, out Quaternion rot, out Vector3 pos);

        dst.Add(new AnimNodeTmp
        {
            Name = name,
            NormBase = NormalizeBoneName(baseName),
            LocalBind = localBind,
            BindPos = pos,
            BindRot = rot,
            BindScl = scl,
            Parent = parentIdx
        });

        for (uint i = 0; i < node->MNumChildren; i++)
            CollectAnimNodesRecursive(node->MChildren[i], myIdx, dst);
    }

    private void LinkNodeBone(string boneName, int boneIdx)
    {
        for (int i = 0; i < _nodes.Count; i++)
        {
            if (_nodes[i].Name.Equals(boneName, StringComparison.OrdinalIgnoreCase))
            {
                _nodes[i].BoneIndex = boneIdx;
                return;
            }
        }
        (string baseName, _) = SplitAssimpFbxName(boneName);
        string norm = NormalizeBoneName(baseName);
        for (int i = 0; i < _nodes.Count; i++)
        {
            if (_nodes[i].BoneIndex < 0 && _nodes[i].NormBase.Equals(norm, StringComparison.OrdinalIgnoreCase))
            {
                _nodes[i].BoneIndex = boneIdx;
                return;
            }
        }
    }

    private static (string BaseName, bool IsPivot) SplitAssimpFbxName(string name)
    {
        const string marker = "_$AssimpFbx$_";
        int idx = name.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? (name[..idx], true) : (name, false);
    }

    private static string NormalizeBoneName(string name)
    {
        int colon = name.LastIndexOf(':');
        string clean = colon >= 0 ? name[(colon + 1)..] : name;
        return clean.Replace("mixamorig_", "", StringComparison.OrdinalIgnoreCase).Trim();
    }

    public void UpdateAnimation(WorldState world, float dt)
    {
        if (!IsLoaded) return;

        AnimClip? active = null;
        double animTimeTicks = 0;

        if (world.ShowInventory)
        {
            active = _idleClip ?? _kneelClip ?? _walkClip;
            if (active != null)
            {
                _animClock += dt;
                animTimeTicks = (_animClock * active.TicksPerSecond) % active.Duration;
            }
        }
        else if (world.SwingTimer > 0f && _swingClip != null)
        {
            active = _swingClip;
            double p = Math.Clamp((0.36f - world.SwingTimer) / 0.36f, 0f, 1f);
            animTimeTicks = p * active.Duration;
        }
        else if (world.IsMoving && _walkClip != null)
        {
            active = _walkClip;
            _animClock += dt * (world.IsSprinting ? 1.45f : 1.0f);
            animTimeTicks = (_animClock * active.TicksPerSecond) % active.Duration;
        }
        else if (world.InWater && (_kneelClip != null || _idleClip != null))
        {
            active = _kneelClip ?? _idleClip;
            _animClock += dt;
            animTimeTicks = (_animClock * active!.TicksPerSecond) % active.Duration;
        }
        else if (_idleClip != null || _kneelClip != null)
        {
            active = _idleClip ?? _kneelClip;
            _animClock += dt;
            animTimeTicks = (_animClock * active!.TicksPerSecond) % active.Duration;
        }

        if (active != _currentClip)
        {
            if (_currentClip != null && active != null)
            {
                _prevClip = _currentClip;
                _prevTicks = _currentTicks;
                _blendAlpha = 0f;
            }
            _currentClip = active;
        }
        _currentTicks = animTimeTicks;

        if (_blendAlpha < 1f)
        {
            _blendAlpha = MathF.Min(1f, _blendAlpha + dt / 0.14f);
            if (_prevClip != null)
                _prevTicks = (_prevTicks + dt * _prevClip.TicksPerSecond) % Math.Max(0.001, _prevClip.Duration);
            if (_blendAlpha >= 1f)
                _prevClip = null;
        }

        EvaluatePose(_currentClip, _currentTicks, _prevClip, _prevTicks, _blendAlpha);
    }

    private static void ComputeSampleIndices(AnimClip? clip, double ticks, out int i0, out int i1, out float f)
    {
        if (clip == null || clip.SampleCount <= 1)
        {
            i0 = 0; i1 = 0; f = 0f;
            return;
        }
        double u = clip.Duration > 0.0001
            ? Math.Clamp(ticks / clip.Duration, 0.0, 1.0) * (clip.SampleCount - 1)
            : 0.0;
        i0 = Math.Clamp((int)u, 0, clip.SampleCount - 2);
        i1 = i0 + 1;
        f = Math.Clamp((float)(u - i0), 0f, 1f);
    }

    private static Quaternion SampleDeltaRot(BakedBoneTrack track, int i0, int i1, float f)
    {
        Quaternion q0 = track.DeltaRotSamples[i0];
        Quaternion q1 = track.DeltaRotSamples[i1];
        if (Quaternion.Dot(q0, q1) < 0f) q1 = -q1;
        return Quaternion.Normalize(Quaternion.Slerp(q0, q1, f));
    }

    private void EvaluatePose(AnimClip? active, double activeTicks, AnimClip? prev, double prevTicks, float blendAlpha)
    {
        ComputeSampleIndices(active, activeTicks, out int a0, out int a1, out float af);
        ComputeSampleIndices(prev, prevTicks, out int p0, out int p1, out float pf);

        bool blending = prev != null && blendAlpha < 0.999f;
        float activeHipsScale = active != null && active.SpineLength > 0.001f ? _remySpineLength / active.SpineLength : 1f;
        float prevHipsScale = prev != null && prev.SpineLength > 0.001f ? _remySpineLength / prev.SpineLength : 1f;

        for (int i = 0; i < _nodes.Count; i++)
        {
            var node = _nodes[i];
            int p = node.Parent;
            Quaternion parentDelta = p >= 0 ? _nodeDeltaRot[p] : Quaternion.Identity;

            BakedBoneTrack? aTrack = null;
            bool hasActive = active != null && !string.IsNullOrEmpty(node.NormBase) && active.Bones.TryGetValue(node.NormBase, out aTrack);
            Quaternion deltaRot = hasActive && aTrack != null ? SampleDeltaRot(aTrack, a0, a1, af) : parentDelta;

            if (blending)
            {
                BakedBoneTrack? pTrack = null;
                bool hasPrev = !string.IsNullOrEmpty(node.NormBase) && prev!.Bones.TryGetValue(node.NormBase, out pTrack);
                Quaternion prevRot = hasPrev && pTrack != null ? SampleDeltaRot(pTrack, p0, p1, pf) : parentDelta;
                if (Quaternion.Dot(prevRot, deltaRot) < 0f) prevRot = -prevRot;
                deltaRot = Quaternion.Normalize(Quaternion.Slerp(prevRot, deltaRot, blendAlpha));
            }

            _nodeDeltaRot[i] = deltaRot;

            Vector3 targetModelPos;
            if (node.NormBase.Equals("Hips", StringComparison.OrdinalIgnoreCase))
            {
                Vector3 hipsDeltaCanonical = Vector3.Zero;
                if (hasActive && aTrack != null && aTrack.HipsPosSamples.Length > 0)
                    hipsDeltaCanonical = (Vector3.Lerp(aTrack.HipsPosSamples[a0], aTrack.HipsPosSamples[a1], af) - active!.HipsBindPos) * activeHipsScale;

                if (blending && prev!.Bones.TryGetValue(node.NormBase, out var pHipsTrack) && pHipsTrack.HipsPosSamples.Length > 0)
                {
                    Vector3 prevDelta = (Vector3.Lerp(pHipsTrack.HipsPosSamples[p0], pHipsTrack.HipsPosSamples[p1], pf) - prev.HipsBindPos) * prevHipsScale;
                    hipsDeltaCanonical = Vector3.Lerp(prevDelta, hipsDeltaCanonical, blendAlpha);
                }

                hipsDeltaCanonical.X *= 0.25f;
                hipsDeltaCanonical.Z *= 0.25f;
                Vector3 hipsDeltaRemy = Vector3.Transform(hipsDeltaCanonical, _canonicalToRemy);
                targetModelPos = node.BindModelPos + hipsDeltaRemy;
            }
            else if (p >= 0)
            {
                Vector3 bindOffset = node.BindModelPos - _nodes[p].BindModelPos;
                targetModelPos = _poseModelPos[p] + Vector3.Transform(bindOffset, parentDelta);
            }
            else
            {
                targetModelPos = node.BindModelPos;
            }

            _poseModelPos[i] = targetModelPos;
            _poseModel[i] = node.BindModel
                          * Matrix4x4.CreateTranslation(-node.BindModelPos)
                          * Matrix4x4.CreateFromQuaternion(deltaRot)
                          * Matrix4x4.CreateTranslation(targetModelPos);

            if (node.BoneIndex >= 0 && node.BoneIndex < _boneOffsets.Count && node.BoneIndex < MaxBones)
                _poseMatrices[node.BoneIndex] = _boneOffsets[node.BoneIndex] * _poseModel[i];
        }
    }

    private static Quaternion ExtractOrthonormalRotation(Matrix4x4 m)
    {
        Vector3 x = new(m.M11, m.M12, m.M13);
        Vector3 y = new(m.M21, m.M22, m.M23);
        Vector3 z = new(m.M31, m.M32, m.M33);

        if (x.LengthSquared() < 1e-10f || y.LengthSquared() < 1e-10f || z.LengthSquared() < 1e-10f)
            return Quaternion.Identity;

        x = Vector3.Normalize(x);
        y -= x * Vector3.Dot(x, y);
        if (y.LengthSquared() < 1e-10f)
            return Quaternion.Identity;
        y = Vector3.Normalize(y);
        z = Vector3.Cross(x, y);
        if (Vector3.Dot(z, new Vector3(m.M31, m.M32, m.M33)) < 0f)
            z = -z;
        z = Vector3.Normalize(z);

        var rotMat = new Matrix4x4(
            x.X, x.Y, x.Z, 0f,
            y.X, y.Y, y.Z, 0f,
            z.X, z.Y, z.Z, 0f,
            0f,  0f,  0f,  1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rotMat));
    }

    private static void SafeDecompose(Matrix4x4 m, out Vector3 scl, out Quaternion rot, out Vector3 pos)
    {
        if (Matrix4x4.Decompose(m, out scl, out rot, out pos))
        {
            rot = Quaternion.Normalize(rot);
            return;
        }
        scl = new Vector3(
            new Vector3(m.M11, m.M12, m.M13).Length(),
            new Vector3(m.M21, m.M22, m.M23).Length(),
            new Vector3(m.M31, m.M32, m.M33).Length());
        if (scl.X < 1e-5f) scl.X = 1f;
        if (scl.Y < 1e-5f) scl.Y = 1f;
        if (scl.Z < 1e-5f) scl.Z = 1f;
        rot = ExtractOrthonormalRotation(m);
        pos = m.Translation;
    }

    private static Vector3 InterpolateVec((double t, Vector3 v)[] keys, double time)
    {
        if (keys.Length == 1 || time <= keys[0].t) return keys[0].v;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (time < keys[i + 1].t)
            {
                double dt = keys[i + 1].t - keys[i].t;
                float f = dt > 0.00001 ? (float)((time - keys[i].t) / dt) : 0f;
                return Vector3.Lerp(keys[i].v, keys[i + 1].v, Math.Clamp(f, 0f, 1f));
            }
        }
        return keys[^1].v;
    }

    private static Quaternion InterpolateQuat((double t, Quaternion q)[] keys, double time)
    {
        if (keys.Length == 1 || time <= keys[0].t) return keys[0].q;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (time < keys[i + 1].t)
            {
                double dt = keys[i + 1].t - keys[i].t;
                float f = dt > 0.00001 ? (float)((time - keys[i].t) / dt) : 0f;
                Quaternion q0 = keys[i].q;
                Quaternion q1 = keys[i + 1].q;
                if (Quaternion.Dot(q0, q1) < 0f) q1 = -q1;
                return Quaternion.Normalize(Quaternion.Slerp(q0, q1, Math.Clamp(f, 0f, 1f)));
            }
        }
        return keys[^1].q;
    }

    private static unsafe byte[]? TryLoadMaterialDiffuseRgba(SilkAssimp assimp, AssimpScene* scene, AssimpMaterial* mat, string fbxDir)
    {
        AssimpString path = default;
        bool found = assimp.GetMaterialTexture(mat, TextureType.Diffuse, 0, &path, null, null, null, null, null, null) == Return.Success;
        if (!found)
            found = assimp.GetMaterialTexture(mat, TextureType.BaseColor, 0, &path, null, null, null, null, null, null) == Return.Success;
        if (!found) return null;

        string rawPath = path.AsString ?? "";
        if (string.IsNullOrWhiteSpace(rawPath)) return null;

        if (rawPath.StartsWith('*') && int.TryParse(rawPath.AsSpan(1), out int embIdx) &&
            embIdx >= 0 && embIdx < scene->MNumTextures)
        {
            return DecodeEmbeddedTexture(scene->MTextures[embIdx]);
        }

        string fileName = Path.GetFileName(rawPath.Replace('\\', '/'));
        for (uint i = 0; i < scene->MNumTextures; i++)
        {
            string embName = Path.GetFileName((scene->MTextures[i]->MFilename.AsString ?? "").Replace('\\', '/'));
            if (!string.IsNullOrEmpty(embName) && embName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
                return DecodeEmbeddedTexture(scene->MTextures[i]);
        }

        string candidate1 = Path.Combine(fbxDir, rawPath);
        if (System.IO.File.Exists(candidate1)) return DecodeImageBytes(System.IO.File.ReadAllBytes(candidate1));
        string candidate2 = Path.Combine(fbxDir, fileName);
        if (System.IO.File.Exists(candidate2)) return DecodeImageBytes(System.IO.File.ReadAllBytes(candidate2));
        string candidate3 = Path.Combine(fbxDir, "Remy.fbm", fileName);
        if (System.IO.File.Exists(candidate3)) return DecodeImageBytes(System.IO.File.ReadAllBytes(candidate3));

        return null;
    }

    private static unsafe byte[]? DecodeEmbeddedTexture(AssimpTexture* tex)
    {
        if (tex == null || tex->PcData == null || tex->MWidth == 0) return null;

        if (tex->MHeight == 0)
        {
            int len = (int)tex->MWidth;
            byte[] compressed = new byte[len];
            Marshal.Copy((nint)tex->PcData, compressed, 0, len);
            return DecodeImageBytes(compressed);
        }

        int w = (int)tex->MWidth;
        int h = (int)tex->MHeight;
        byte[] rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            var tx = tex->PcData[i];
            int idx = i * 4;
            rgba[idx] = tx.R;
            rgba[idx + 1] = tx.G;
            rgba[idx + 2] = tx.B;
            rgba[idx + 3] = tx.A;
        }
        return (w == TexLayerSize && h == TexLayerSize) ? rgba : ResizeBilinear(rgba, w, h, TexLayerSize, TexLayerSize);
    }

    private static byte[]? DecodeImageBytes(byte[] raw)
    {
        try
        {
            var img = ImageResult.FromMemory(raw, ColorComponents.RedGreenBlueAlpha);
            if (img.Width == TexLayerSize && img.Height == TexLayerSize)
                return img.Data;
            return ResizeBilinear(img.Data, img.Width, img.Height, TexLayerSize, TexLayerSize);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] ResizeBilinear(byte[] src, int sw, int sh, int dw, int dh)
    {
        byte[] dst = new byte[dw * dh * 4];
        for (int y = 0; y < dh; y++)
        {
            float fy = (y + 0.5f) * sh / dh - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(fy), 0, sh - 1);
            int y1 = Math.Clamp(y0 + 1, 0, sh - 1);
            float ty = Math.Clamp(fy - y0, 0f, 1f);
            for (int x = 0; x < dw; x++)
            {
                float fx = (x + 0.5f) * sw / dw - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(fx), 0, sw - 1);
                int x1 = Math.Clamp(x0 + 1, 0, sw - 1);
                float tx = Math.Clamp(fx - x0, 0f, 1f);

                int i00 = (y0 * sw + x0) * 4;
                int i10 = (y0 * sw + x1) * 4;
                int i01 = (y1 * sw + x0) * 4;
                int i11 = (y1 * sw + x1) * 4;
                int di = (y * dw + x) * 4;

                for (int c = 0; c < 4; c++)
                {
                    float top = src[i00 + c] + (src[i10 + c] - src[i00 + c]) * tx;
                    float bot = src[i01 + c] + (src[i11 + c] - src[i01 + c]) * tx;
                    dst[di + c] = (byte)Math.Clamp((int)MathF.Round(top + (bot - top) * ty), 0, 255);
                }
            }
        }
        return dst;
    }

    private static void FillSolidLayer(byte[] atlas, int layer, byte r, byte g, byte b, byte a)
    {
        int start = layer * TexLayerSize * TexLayerSize * 4;
        for (int i = 0; i < TexLayerSize * TexLayerSize; i++)
        {
            int idx = start + i * 4;
            atlas[idx] = r; atlas[idx + 1] = g; atlas[idx + 2] = b; atlas[idx + 3] = a;
        }
    }

    public void Dispose()
    {
        foreach (var sm in _subMeshes) sm.Dispose();
        _subMeshes.Clear();
    }
}
