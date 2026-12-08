using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using IslandsGame.UI;
using Silk.NET.Core.Native;
using Silk.NET.Shaderc;
using Silk.NET.Vulkan;

namespace IslandsGame.Render;

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct GlobalUbo
{
    public Matrix4x4 ViewProj;
    public Matrix4x4 InvViewProj;
    public Matrix4x4 LightViewProj;
    public Vector4 CamPosAndTime;
    public Vector4 SunDirAndFog;
    public Vector4 SunColorAndAlpha;
    public Vector4 ZenithColor;
    public Vector4 HorizonColor;
    public Vector4 FogColor;
    public Vector4 WaterColor;
    public Vector4 ArchipelagoInfo; // x = CenterRadius, y = OuterOrbitRadius, z = OuterIslandRadius, w = IslandCount
    public Vector4 WindInfo;        // x = windDir.X, y = windDir.Z, z = windStrength, w = waveHeightScale
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct ObjectPush
{
    public Matrix4x4 Model;
    public Vector4 ColorAndMode; // rgb = tint, w = mode (0=lit, 1=terrain, 2=wood, 3=emissive, 4=ghost, 5=stone, 6=foliage, 7=bark)
}

public sealed class PipelineBundle
{
    public PipelineLayout Layout;
    public Pipeline Shadow;
    public Pipeline SkinnedShadow;
    public Pipeline Sky;
    public Pipeline World;
    public Pipeline SkinnedWorld;
    public Pipeline Ghost;
    public Pipeline OceanOpaque;
    public Pipeline OceanAlpha;
    public Pipeline Ui;

    public unsafe void Dispose(Vk vk, Device device)
    {
        vk.DestroyPipeline(device, Shadow, null);
        vk.DestroyPipeline(device, SkinnedShadow, null);
        vk.DestroyPipeline(device, Sky, null);
        vk.DestroyPipeline(device, World, null);
        vk.DestroyPipeline(device, SkinnedWorld, null);
        vk.DestroyPipeline(device, Ghost, null);
        vk.DestroyPipeline(device, OceanOpaque, null);
        vk.DestroyPipeline(device, OceanAlpha, null);
        vk.DestroyPipeline(device, Ui, null);
        vk.DestroyPipelineLayout(device, Layout, null);
    }
}

public static unsafe class VulkanPipelineFactory
{
    public static PipelineBundle CreateAll(
        Vk vk,
        Device device,
        DescriptorSetLayout descriptorSetLayout,
        RenderPass worldRenderPass,
        RenderPass shadowRenderPass,
        SampleCountFlags msaaSamples,
        bool sampleRateShading)
    {
        var bundle = new PipelineBundle();

        var pushRange = new PushConstantRange
        {
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            Offset = 0,
            Size = (uint)sizeof(ObjectPush)
        };
        var setLayout = descriptorSetLayout;
        var pipeLayoutInfo = new PipelineLayoutCreateInfo
        {
            SType = StructureType.PipelineLayoutCreateInfo,
            SetLayoutCount = 1,
            PSetLayouts = &setLayout,
            PushConstantRangeCount = 1,
            PPushConstantRanges = &pushRange
        };
        if (vk.CreatePipelineLayout(device, &pipeLayoutInfo, null, out bundle.Layout) != Result.Success)
            throw new Exception("Не удалось создать PipelineLayout.");

        using var shaderc = Shaderc.GetApi();
        var compiler = shaderc.CompilerInitialize();

        try
        {
            var shadowVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, ShadowVertexGlsl, ShaderKind.VertexShader, "shadow.vert"));
            var skinnedShadowVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, SkinnedShadowVertexGlsl, ShaderKind.VertexShader, "skinned_shadow.vert"));
            var shadowFrag = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, ShadowFragmentGlsl, ShaderKind.FragmentShader, "shadow.frag"));

            var skyVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, SkyVertexGlsl, ShaderKind.VertexShader, "sky.vert"));
            var skyFrag = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, SkyFragmentGlsl, ShaderKind.FragmentShader, "sky.frag"));

            var worldVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, WorldVertexGlsl, ShaderKind.VertexShader, "world.vert"));
            var skinnedWorldVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, SkinnedWorldVertexGlsl, ShaderKind.VertexShader, "skinned_world.vert"));
            var worldFrag = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, WorldFragmentGlsl, ShaderKind.FragmentShader, "world.frag"));

            var oceanVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, OceanVertexGlsl, ShaderKind.VertexShader, "ocean.vert"));
            var oceanFrag = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, OceanFragmentGlsl, ShaderKind.FragmentShader, "ocean.frag"));

            var uiVert = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, UiVertexGlsl, ShaderKind.VertexShader, "ui.vert"));
            var uiFrag = CreateShaderModule(vk, device, CompileGlsl(shaderc, compiler, UiFragmentGlsl, ShaderKind.FragmentShader, "ui.frag"));

            bundle.Shadow = CreateGraphicsPipeline(vk, device, bundle.Layout, shadowVert, shadowFrag, shadowRenderPass, vertexMode: 1, depthTest: true, depthWrite: true, alphaBlend: false, cullBack: false, isShadow: true, SampleCountFlags.Count1Bit, false);
            bundle.SkinnedShadow = CreateGraphicsPipeline(vk, device, bundle.Layout, skinnedShadowVert, shadowFrag, shadowRenderPass, vertexMode: 3, depthTest: true, depthWrite: true, alphaBlend: false, cullBack: false, isShadow: true, SampleCountFlags.Count1Bit, false);
            bundle.Sky = CreateGraphicsPipeline(vk, device, bundle.Layout, skyVert, skyFrag, worldRenderPass, vertexMode: 0, depthTest: false, depthWrite: false, alphaBlend: false, cullBack: false, isShadow: false, msaaSamples, false);
            bundle.World = CreateGraphicsPipeline(vk, device, bundle.Layout, worldVert, worldFrag, worldRenderPass, vertexMode: 1, depthTest: true, depthWrite: true, alphaBlend: false, cullBack: true, isShadow: false, msaaSamples, sampleRateShading);
            bundle.SkinnedWorld = CreateGraphicsPipeline(vk, device, bundle.Layout, skinnedWorldVert, worldFrag, worldRenderPass, vertexMode: 3, depthTest: true, depthWrite: true, alphaBlend: false, cullBack: false, isShadow: false, msaaSamples, sampleRateShading);
            bundle.Ghost = CreateGraphicsPipeline(vk, device, bundle.Layout, worldVert, worldFrag, worldRenderPass, vertexMode: 1, depthTest: true, depthWrite: false, alphaBlend: true, cullBack: false, isShadow: false, msaaSamples, false);
            bundle.OceanOpaque = CreateGraphicsPipeline(vk, device, bundle.Layout, oceanVert, oceanFrag, worldRenderPass, vertexMode: 1, depthTest: true, depthWrite: true, alphaBlend: false, cullBack: true, isShadow: false, msaaSamples, sampleRateShading);
            bundle.OceanAlpha = CreateGraphicsPipeline(vk, device, bundle.Layout, oceanVert, oceanFrag, worldRenderPass, vertexMode: 1, depthTest: true, depthWrite: false, alphaBlend: true, cullBack: false, isShadow: false, msaaSamples, false);
            bundle.Ui = CreateGraphicsPipeline(vk, device, bundle.Layout, uiVert, uiFrag, worldRenderPass, vertexMode: 2, depthTest: false, depthWrite: false, alphaBlend: true, cullBack: false, isShadow: false, msaaSamples, false);

            vk.DestroyShaderModule(device, shadowVert, null);
            vk.DestroyShaderModule(device, skinnedShadowVert, null);
            vk.DestroyShaderModule(device, shadowFrag, null);
            vk.DestroyShaderModule(device, skyVert, null);
            vk.DestroyShaderModule(device, skyFrag, null);
            vk.DestroyShaderModule(device, worldVert, null);
            vk.DestroyShaderModule(device, skinnedWorldVert, null);
            vk.DestroyShaderModule(device, worldFrag, null);
            vk.DestroyShaderModule(device, oceanVert, null);
            vk.DestroyShaderModule(device, oceanFrag, null);
            vk.DestroyShaderModule(device, uiVert, null);
            vk.DestroyShaderModule(device, uiFrag, null);
        }
        finally
        {
            shaderc.CompilerRelease(compiler);
        }

        return bundle;
    }

    private static byte[] CompileGlsl(Shaderc shaderc, Compiler* compiler, string source, ShaderKind kind, string fileName)
    {
        byte[] srcBytes = Encoding.UTF8.GetBytes(source + "\0");
        byte[] nameBytes = Encoding.UTF8.GetBytes(fileName + "\0");
        byte[] entryBytes = Encoding.UTF8.GetBytes("main\0");

        fixed (byte* pSrc = srcBytes)
        fixed (byte* pName = nameBytes)
        fixed (byte* pEntry = entryBytes)
        {
            var result = shaderc.CompileIntoSpv(
                compiler,
                pSrc,
                (nuint)(srcBytes.Length - 1),
                kind,
                pName,
                pEntry,
                null
            );

            try
            {
                if (shaderc.ResultGetCompilationStatus(result) != CompilationStatus.Success)
                {
                    byte* errPtr = shaderc.ResultGetErrorMessage(result);
                    string err = SilkMarshal.PtrToString((nint)errPtr, NativeStringEncoding.UTF8) ?? "Unknown shaderc error";
                    throw new Exception($"Ошибка компиляции шейдера {fileName}:\n{err}");
                }

                byte* spvPtr = shaderc.ResultGetBytes(result);
                nuint len = shaderc.ResultGetLength(result);
                byte[] bytes = new byte[len];
                fixed (byte* pDst = bytes)
                    System.Buffer.MemoryCopy(spvPtr, pDst, len, len);
                return bytes;
            }
            finally
            {
                shaderc.ResultRelease(result);
            }
        }
    }

    private static ShaderModule CreateShaderModule(Vk vk, Device device, byte[] spv)
    {
        fixed (byte* pCode = spv)
        {
            var info = new ShaderModuleCreateInfo
            {
                SType = StructureType.ShaderModuleCreateInfo,
                CodeSize = (nuint)spv.Length,
                PCode = (uint*)pCode
            };
            if (vk.CreateShaderModule(device, &info, null, out var mod) != Result.Success)
                throw new Exception("Не удалось создать ShaderModule.");
            return mod;
        }
    }

    private static Pipeline CreateGraphicsPipeline(
        Vk vk, Device device, PipelineLayout layout,
        ShaderModule vert, ShaderModule frag, RenderPass renderPass,
        int vertexMode, bool depthTest, bool depthWrite, bool alphaBlend, bool cullBack, bool isShadow,
        SampleCountFlags msaaSamples, bool sampleShading)
    {
        byte* entry = (byte*)SilkMarshal.StringToPtr("main", NativeStringEncoding.UTF8);

        var stages = stackalloc PipelineShaderStageCreateInfo[2];
        stages[0] = new PipelineShaderStageCreateInfo
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.VertexBit,
            Module = vert,
            PName = entry
        };
        stages[1] = new PipelineShaderStageCreateInfo
        {
            SType = StructureType.PipelineShaderStageCreateInfo,
            Stage = ShaderStageFlags.FragmentBit,
            Module = frag,
            PName = entry
        };

        var worldBinding = new VertexInputBindingDescription(0, (uint)sizeof(Vertex), VertexInputRate.Vertex);
        var worldAttrs = stackalloc VertexInputAttributeDescription[4];
        worldAttrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        worldAttrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
        worldAttrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32B32Sfloat, 24);
        worldAttrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32Sfloat, 36);

        var uiBinding = new VertexInputBindingDescription(0, (uint)sizeof(UiVertex), VertexInputRate.Vertex);
        var uiAttrs = stackalloc VertexInputAttributeDescription[3];
        uiAttrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32Sfloat, 0);
        uiAttrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32Sfloat, 8);
        uiAttrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32B32A32Sfloat, 16);

        var skinBinding = new VertexInputBindingDescription(0, (uint)sizeof(SkinnedVertex), VertexInputRate.Vertex);
        var skinAttrs = stackalloc VertexInputAttributeDescription[5];
        skinAttrs[0] = new VertexInputAttributeDescription(0, 0, Format.R32G32B32Sfloat, 0);
        skinAttrs[1] = new VertexInputAttributeDescription(1, 0, Format.R32G32B32Sfloat, 12);
        skinAttrs[2] = new VertexInputAttributeDescription(2, 0, Format.R32G32Sfloat, 24);
        skinAttrs[3] = new VertexInputAttributeDescription(3, 0, Format.R32G32B32A32Sfloat, 32);
        skinAttrs[4] = new VertexInputAttributeDescription(4, 0, Format.R32G32B32A32Sfloat, 48);

        var vertexInput = new PipelineVertexInputStateCreateInfo
        {
            SType = StructureType.PipelineVertexInputStateCreateInfo,
            VertexBindingDescriptionCount = vertexMode == 0 ? 0u : 1u,
            PVertexBindingDescriptions = vertexMode == 1 ? &worldBinding : (vertexMode == 2 ? &uiBinding : (vertexMode == 3 ? &skinBinding : null)),
            VertexAttributeDescriptionCount = vertexMode == 1 ? 4u : (vertexMode == 2 ? 3u : (vertexMode == 3 ? 5u : 0u)),
            PVertexAttributeDescriptions = vertexMode == 1 ? worldAttrs : (vertexMode == 2 ? uiAttrs : (vertexMode == 3 ? skinAttrs : null))
        };

        var inputAssembly = new PipelineInputAssemblyStateCreateInfo
        {
            SType = StructureType.PipelineInputAssemblyStateCreateInfo,
            Topology = PrimitiveTopology.TriangleList
        };

        var viewportState = new PipelineViewportStateCreateInfo
        {
            SType = StructureType.PipelineViewportStateCreateInfo,
            ViewportCount = 1,
            ScissorCount = 1
        };

        var dynStates = stackalloc DynamicState[] { DynamicState.Viewport, DynamicState.Scissor };
        var dynamicState = new PipelineDynamicStateCreateInfo
        {
            SType = StructureType.PipelineDynamicStateCreateInfo,
            DynamicStateCount = 2,
            PDynamicStates = dynStates
        };

        var rasterizer = new PipelineRasterizationStateCreateInfo
        {
            SType = StructureType.PipelineRasterizationStateCreateInfo,
            PolygonMode = PolygonMode.Fill,
            LineWidth = 1f,
            CullMode = cullBack ? CullModeFlags.BackBit : CullModeFlags.None,
            FrontFace = FrontFace.CounterClockwise,
            DepthBiasEnable = isShadow,
            DepthBiasConstantFactor = isShadow ? 1.5f : 0f,
            DepthBiasSlopeFactor = isShadow ? 2.2f : 0f
        };

        var multisample = new PipelineMultisampleStateCreateInfo
        {
            SType = StructureType.PipelineMultisampleStateCreateInfo,
            RasterizationSamples = msaaSamples,
            SampleShadingEnable = sampleShading && msaaSamples != SampleCountFlags.Count1Bit,
            MinSampleShading = 0.35f
        };

        var depthStencil = new PipelineDepthStencilStateCreateInfo
        {
            SType = StructureType.PipelineDepthStencilStateCreateInfo,
            DepthTestEnable = depthTest,
            DepthWriteEnable = depthWrite,
            DepthCompareOp = CompareOp.LessOrEqual
        };

        var blendAttachment = new PipelineColorBlendAttachmentState
        {
            ColorWriteMask = ColorComponentFlags.RBit | ColorComponentFlags.GBit | ColorComponentFlags.BBit | ColorComponentFlags.ABit,
            BlendEnable = alphaBlend,
            SrcColorBlendFactor = BlendFactor.SrcAlpha,
            DstColorBlendFactor = BlendFactor.OneMinusSrcAlpha,
            ColorBlendOp = BlendOp.Add,
            SrcAlphaBlendFactor = BlendFactor.One,
            DstAlphaBlendFactor = BlendFactor.Zero,
            AlphaBlendOp = BlendOp.Add
        };

        var colorBlend = new PipelineColorBlendStateCreateInfo
        {
            SType = StructureType.PipelineColorBlendStateCreateInfo,
            AttachmentCount = isShadow ? 0u : 1u,
            PAttachments = isShadow ? null : &blendAttachment
        };

        var pipeInfo = new GraphicsPipelineCreateInfo
        {
            SType = StructureType.GraphicsPipelineCreateInfo,
            StageCount = 2,
            PStages = stages,
            PVertexInputState = &vertexInput,
            PInputAssemblyState = &inputAssembly,
            PViewportState = &viewportState,
            PRasterizationState = &rasterizer,
            PMultisampleState = &multisample,
            PDepthStencilState = &depthStencil,
            PColorBlendState = &colorBlend,
            PDynamicState = &dynamicState,
            Layout = layout,
            RenderPass = renderPass,
            Subpass = 0
        };

        try
        {
            if (vk.CreateGraphicsPipelines(device, default, 1, &pipeInfo, null, out var pipeline) != Result.Success)
                throw new Exception("Не удалось создать GraphicsPipeline.");
            return pipeline;
        }
        finally
        {
            SilkMarshal.Free((nint)entry);
        }
    }

    // ==================== GLSL 450 ШЕЙДЕРЫ (PBR + АТМОСФЕРА + ОКЕАН) ====================

    private const string UboHeaderGlsl = """
        layout(set = 0, binding = 0) uniform GlobalUbo {
            mat4 viewProj;
            mat4 invViewProj;
            mat4 lightViewProj;
            vec4 camPosAndTime;
            vec4 sunDirAndFog;
            vec4 sunColorAndAlpha;
            vec4 zenithColor;
            vec4 horizonColor;
            vec4 fogColor;
            vec4 waterColor;
            vec4 archipelagoInfo;
            vec4 windInfo;
        } ubo;
        """;

    private const string BoneUboHeaderGlsl = """
        layout(set = 0, binding = 5) uniform BoneUbo {
            mat4 bones[128];
        } boneUbo;
        """;

    private const string NoiseLibraryGlsl = """
        const float PI = 3.14159265;

        vec3 toLinear(vec3 c) {
            return pow(max(c, vec3(0.0)), vec3(2.2));
        }

        vec3 toSrgb(vec3 c) {
            return pow(max(c, vec3(0.0)), vec3(1.0 / 2.2));
        }

        float hash21(vec2 p) {
            vec3 p3 = fract(vec3(p.xyx) * 0.1031);
            p3 += dot(p3, p3.yzx + 33.33);
            return fract((p3.x + p3.y) * p3.z);
        }

        float vnoise(vec2 p) {
            vec2 i = floor(p);
            vec2 f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(
                mix(hash21(i), hash21(i + vec2(1.0, 0.0)), u.x),
                mix(hash21(i + vec2(0.0, 1.0)), hash21(i + vec2(1.0, 1.0)), u.x),
                u.y
            );
        }

        float fbm(vec2 p) {
            float v = 0.0;
            mat2 rot = mat2(0.80, -0.60, 0.60, 0.80);
            v += 0.52 * vnoise(p);
            p = rot * p * 2.07 + vec2(7.4, 3.1);
            v += 0.27 * vnoise(p);
            p = rot * p * 2.11 + vec2(3.1, 6.8);
            v += 0.14 * vnoise(p);
            p = rot * p * 2.09 + vec2(1.9, 5.2);
            v += 0.07 * vnoise(p);
            return v;
        }

        float interleavedGradientNoise(vec2 screenPos) {
            vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
            return fract(magic.z * fract(dot(screenPos, magic.xy)));
        }

        float voronoiCaustic(vec2 p, float t) {
            vec2 n = floor(p);
            vec2 f = fract(p);
            float md = 8.0;
            for (int j = -1; j <= 1; j++) {
                for (int i = -1; i <= 1; i++) {
                    vec2 g = vec2(float(i), float(j));
                    float h = hash21(n + g);
                    vec2 o = 0.5 + 0.42 * sin(t * 0.85 + 6.2831 * vec2(h, fract(h * 17.3)));
                    vec2 r = g + o - f;
                    md = min(md, dot(r, r));
                }
            }
            return pow(clamp(sqrt(md), 0.0, 1.0), 2.4);
        }

        float hgPhase(float cosTheta, float g) {
            float g2 = g * g;
            return (1.0 - g2) / max(0.001, 4.0 * PI * pow(max(0.001, 1.0 + g2 - 2.0 * g * cosTheta), 1.5));
        }

        float distributionGGX(float NdotH, float roughness) {
            float a = roughness * roughness;
            float a2 = a * a;
            float denom = NdotH * NdotH * (a2 - 1.0) + 1.0;
            return a2 / max(0.0001, PI * denom * denom);
        }

        float geometrySchlickGGX(float NdotV, float roughness) {
            float r = roughness + 1.0;
            float k = (r * r) / 8.0;
            return NdotV / max(0.0001, NdotV * (1.0 - k) + k);
        }

        float geometrySmith(float NdotV, float NdotL, float roughness) {
            return geometrySchlickGGX(NdotV, roughness) * geometrySchlickGGX(NdotL, roughness);
        }

        vec3 fresnelSchlick(float cosTheta, vec3 F0) {
            return F0 + (1.0 - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
        }

        vec3 fresnelSchlickRoughness(float cosTheta, vec3 F0, float roughness) {
            return F0 + (max(vec3(1.0 - roughness), F0) - F0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
        }

        vec3 acesFilm(vec3 x) {
            return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
        }
        """;

    private const string ShadowVertexGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        layout(push_constant) uniform Push {
            mat4 model;
            vec4 colorAndMode;
        } pc;
        layout(location = 0) in vec3 inPos;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec3 inColor;
        layout(location = 3) in vec2 inUv;
        void main() {
            vec4 wp = pc.model * vec4(inPos, 1.0);
            if (pc.colorAndMode.w > 5.5 && pc.colorAndMode.w < 6.5) {
                float t = ubo.camPosAndTime.w;
                float ws = ubo.windInfo.z;
                vec2 wDir = normalize(ubo.windInfo.xy + vec2(0.0001));
                float gust = sin(t * 0.65 + wp.x * 0.14 + wp.z * 0.12) * (0.35 + 0.25 * ws) + ws * 0.18;
                float bend = gust * 0.048 * clamp(inPos.y, 0.0, 1.0);
                wp.x += wDir.x * bend;
                wp.z += wDir.y * bend;
            }
            gl_Position = ubo.lightViewProj * wp;
        }
        """;

    private const string SkinnedShadowVertexGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        {{BoneUboHeaderGlsl}}
        layout(push_constant) uniform Push {
            mat4 model;
            vec4 colorAndMode;
        } pc;
        layout(location = 0) in vec3 inPos;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec2 inUv;
        layout(location = 3) in vec4 inBoneIds;
        layout(location = 4) in vec4 inBoneWeights;
        void main() {
            float wSum = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
            mat4 skin = mat4(1.0);
            if (wSum > 0.001) {
                skin = boneUbo.bones[clamp(int(inBoneIds.x + 0.5), 0, 127)] * inBoneWeights.x
                     + boneUbo.bones[clamp(int(inBoneIds.y + 0.5), 0, 127)] * inBoneWeights.y
                     + boneUbo.bones[clamp(int(inBoneIds.z + 0.5), 0, 127)] * inBoneWeights.z
                     + boneUbo.bones[clamp(int(inBoneIds.w + 0.5), 0, 127)] * inBoneWeights.w;
            }
            vec4 wp = pc.model * (skin * vec4(inPos, 1.0));
            gl_Position = ubo.lightViewProj * wp;
        }
        """;

    private const string ShadowFragmentGlsl = """
        #version 450
        void main() { }
        """;

    private const string SkyVertexGlsl = """
        #version 450
        layout(location = 0) out vec2 outNdc;
        void main() {
            vec2 pts[3] = vec2[](vec2(-1.0, -1.0), vec2(3.0, -1.0), vec2(-1.0, 3.0));
            outNdc = pts[gl_VertexIndex];
            gl_Position = vec4(outNdc, 0.9999, 1.0);
        }
        """;

    private const string SkyFragmentGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        layout(location = 0) in vec2 inNdc;
        layout(location = 0) out vec4 outColor;
        {{NoiseLibraryGlsl}}

        void main() {
            vec4 worldFar = ubo.invViewProj * vec4(inNdc, 1.0, 1.0);
            vec3 dir = normalize(worldFar.xyz / worldFar.w - ubo.camPosAndTime.xyz);
            float h = clamp(dir.y, 0.0, 1.0);

            vec3 sunD = normalize(ubo.sunDirAndFog.xyz);
            float sunDot = max(dot(dir, sunD), 0.0);

            vec3 zenLin = toLinear(ubo.zenithColor.rgb);
            vec3 horLin = toLinear(ubo.horizonColor.rgb);
            vec3 fogLin = toLinear(ubo.fogColor.rgb);
            vec3 sunRad = ubo.sunColorAndAlpha.rgb;

            // Атмосферный градиент Рэлея + Ми-ореол у солнца
            vec3 sky = mix(horLin, zenLin, pow(h, 0.44));
            float mie = hgPhase(dot(dir, sunD), 0.72) * 0.55 + hgPhase(dot(dir, sunD), 0.25) * 0.35;
            sky += sunRad * (mie * mix(0.32, 0.10, h) + pow(1.0 - h, 4.5) * 0.08);

            // Диск солнца с потемнением к краю и мягкой короной (облака естественно перекрывают диск)
            float corona = pow(sunDot, 16.0) * 0.12 + pow(sunDot, 180.0) * 0.65;
            float disc = smoothstep(0.9989, 0.99965, sunDot) * 4.5;
            sky += sunRad * (corona + disc);

            // Многослойные объёмные облака (постоянная скорость дрейфа, без рывков от порывов)
            if (dir.y > 0.01) {
                float t = ubo.camPosAndTime.w;
                vec2 wDir = normalize(ubo.windInfo.xy + vec2(0.0001));
                vec2 cloudUv = dir.xz / (dir.y + 0.16) * 0.46 - wDir * (t * 0.008);

                float cBase = fbm(cloudUv * 1.25);
                float cDetail = fbm(cloudUv * 2.85 - wDir * (t * 0.004));
                float density = cBase * 0.72 + cDetail * 0.28;
                float cloudMask = smoothstep(0.47, 0.76, density) * smoothstep(0.01, 0.16, dir.y);

                // Направленная тень внутри облака по вектору солнца
                vec2 sunOffset = sunD.xz / max(0.25, sunD.y + 0.35) * 0.048;
                float cSun = fbm((cloudUv + sunOffset) * 1.25) * 0.72 + fbm((cloudUv + sunOffset) * 2.85) * 0.28;
                float selfShadow = exp(-max(0.0, cSun - 0.44) * 3.8);
                float powder = 1.0 - exp(-max(0.0, density - 0.42) * 5.2);
                float silverLining = hgPhase(dot(dir, sunD), 0.78) * 1.35;

                vec3 cloudAmbient = mix(zenLin * 0.58 + vec3(0.04, 0.05, 0.07), horLin * 0.65, 0.45);
                vec3 cloudLit = sunRad * (0.34 * selfShadow * (0.45 + 0.55 * powder) + silverLining * (1.0 - cloudMask * 0.55));
                vec3 cloudCol = cloudAmbient + cloudLit;

                // Высокие перистые облака
                float cirrus = smoothstep(0.56, 0.82, fbm(cloudUv * 2.4 + vec2(12.3, -4.1))) * smoothstep(0.05, 0.35, dir.y);
                sky = mix(sky, cloudAmbient * 0.8 + sunRad * 0.24, cirrus * 0.22);
                sky = mix(sky, cloudCol, cloudMask * 0.90);
            }

            // Плавный переход горизонта в дымку
            float horBlend = pow(1.0 - h, 10.0);
            sky = mix(sky, fogLin, horBlend * 0.78);

            // Подводная атмосфера и солнечные лучи при погружении камеры
            float uw = clamp(ubo.zenithColor.w, 0.0, 1.0);
            if (uw > 0.001) {
                vec3 uwDeep = vec3(0.004, 0.038, 0.075);
                vec3 uwMid  = vec3(0.012, 0.145, 0.210);
                vec3 uwUp   = vec3(0.045, 0.340, 0.420);
                vec3 uwSky  = mix(uwDeep, uwMid, smoothstep(-0.35, 0.25, dir.y));
                uwSky = mix(uwSky, uwUp, smoothstep(0.20, 0.95, dir.y));
                float rays = pow(max(dir.y, 0.0), 3.0) * (0.55 + 0.45 * sin(dir.x * 9.0 + ubo.camPosAndTime.w * 1.4));
                uwSky += sunRad * rays * 0.09;
                sky = mix(sky, uwSky, uw);
            }

            vec3 col = toSrgb(acesFilm(sky));
            outColor = vec4(col, 1.0);
        }
        """;

    private const string WorldVertexGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        layout(push_constant) uniform Push {
            mat4 model;
            vec4 colorAndMode;
        } pc;

        layout(location = 0) in vec3 inPos;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec3 inColor;
        layout(location = 3) in vec2 inUv;

        layout(location = 0) out vec3 outWorldPos;
        layout(location = 1) out vec3 outNormal;
        layout(location = 2) out vec3 outColor;
        layout(location = 3) out vec2 outUv;
        layout(location = 4) out vec4 outLightPos;

        void main() {
            vec4 wp = pc.model * vec4(inPos, 1.0);
            if (pc.colorAndMode.w > 5.5 && pc.colorAndMode.w < 6.5) {
                float t = ubo.camPosAndTime.w;
                float ws = ubo.windInfo.z;
                vec2 wDir = normalize(ubo.windInfo.xy + vec2(0.0001));
                float gust = sin(t * 0.65 + wp.x * 0.14 + wp.z * 0.12) * (0.35 + 0.25 * ws) + ws * 0.18;
                float bend = gust * 0.048 * clamp(inPos.y, 0.0, 1.0);
                wp.x += wDir.x * bend;
                wp.z += wDir.y * bend;
            } else if (pc.colorAndMode.w > 7.5 && pc.colorAndMode.w < 8.5) {
                float t = ubo.camPosAndTime.w;
                float ws = ubo.windInfo.z;
                vec2 wDir = normalize(ubo.windInfo.xy + vec2(0.0001));
                float camD = length(ubo.camPosAndTime.xyz - wp.xyz);
                float distFade = 1.0 - smoothstep(22.0, 58.0, camD);
                float wave = sin(t * 1.15 - (wp.x * wDir.x + wp.z * wDir.y) * 0.15 + wp.x * 0.07);
                float tip = inUv.y * inUv.y;
                float push = (wave * (0.042 + ws * 0.032) + ws * 0.025) * tip * distFade;
                wp.x += wDir.x * push;
                wp.z += wDir.y * push;
                wp.y -= push * push * 0.35;
            }
            outWorldPos = wp.xyz;
            outNormal = normalize(transpose(inverse(mat3(pc.model))) * inNormal);
            outColor = inColor;
            outUv = inUv;
            outLightPos = ubo.lightViewProj * wp;
            gl_Position = ubo.viewProj * wp;
        }
        """;

    private const string SkinnedWorldVertexGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        {{BoneUboHeaderGlsl}}
        layout(push_constant) uniform Push {
            mat4 model;
            vec4 colorAndMode;
        } pc;

        layout(location = 0) in vec3 inPos;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec2 inUv;
        layout(location = 3) in vec4 inBoneIds;
        layout(location = 4) in vec4 inBoneWeights;

        layout(location = 0) out vec3 outWorldPos;
        layout(location = 1) out vec3 outNormal;
        layout(location = 2) out vec3 outColor;
        layout(location = 3) out vec2 outUv;
        layout(location = 4) out vec4 outLightPos;

        void main() {
            float wSum = inBoneWeights.x + inBoneWeights.y + inBoneWeights.z + inBoneWeights.w;
            mat4 skin = mat4(1.0);
            if (wSum > 0.001) {
                skin = boneUbo.bones[clamp(int(inBoneIds.x + 0.5), 0, 127)] * inBoneWeights.x
                     + boneUbo.bones[clamp(int(inBoneIds.y + 0.5), 0, 127)] * inBoneWeights.y
                     + boneUbo.bones[clamp(int(inBoneIds.z + 0.5), 0, 127)] * inBoneWeights.z
                     + boneUbo.bones[clamp(int(inBoneIds.w + 0.5), 0, 127)] * inBoneWeights.w;
            }
            vec4 localPos = skin * vec4(inPos, 1.0);
            vec3 localNrm = mat3(skin) * inNormal;
            vec4 wp = pc.model * localPos;
            outWorldPos = wp.xyz;
            outNormal = normalize(transpose(inverse(mat3(pc.model))) * normalize(localNrm + vec3(0.0, 1e-5, 0.0)));
            outColor = vec3(1.0);
            outUv = inUv;
            outLightPos = ubo.lightViewProj * wp;
            gl_Position = ubo.viewProj * wp;
        }
        """;

    private const string WorldFragmentGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        layout(set = 0, binding = 1) uniform sampler2D shadowMap;
        layout(set = 0, binding = 3) uniform sampler2DArray worldTex;
        layout(set = 0, binding = 6) uniform sampler2DArray charTex;

        layout(push_constant) uniform Push {
            mat4 model;
            vec4 colorAndMode;
        } pc;

        layout(location = 0) in vec3 inWorldPos;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec3 inColor;
        layout(location = 3) in vec2 inUv;
        layout(location = 4) in vec4 inLightPos;
        layout(location = 0) out vec4 outColor;

        {{NoiseLibraryGlsl}}

        const vec2 POISSON_16[16] = vec2[](
            vec2(-0.94201624, -0.39906216), vec2( 0.94558609, -0.76890725),
            vec2(-0.09418410, -0.92938870), vec2( 0.34495938,  0.29387760),
            vec2(-0.91588581,  0.45771432), vec2(-0.81544232, -0.87912464),
            vec2(-0.38277543,  0.27676845), vec2( 0.97484398,  0.75648379),
            vec2( 0.44323325, -0.97511554), vec2( 0.53742981, -0.47373420),
            vec2(-0.26496911, -0.41893023), vec2( 0.79197514,  0.19090188),
            vec2(-0.24188840,  0.99706507), vec2(-0.81409955,  0.91437590),
            vec2( 0.19984126,  0.78641367), vec2( 0.14383161, -0.14100790)
        );

        vec3 sampleTriplanar(float layer, vec3 wp, vec3 n, float scale) {
            vec3 w = pow(abs(n), vec3(4.0));
            w /= max(w.x + w.y + w.z, 0.0001);
            vec3 tx = texture(worldTex, vec3(wp.zy * scale, layer)).rgb;
            vec3 ty = texture(worldTex, vec3(wp.xz * scale, layer)).rgb;
            vec3 tz = texture(worldTex, vec3(wp.xy * scale, layer)).rgb;
            return tx * w.x + ty * w.y + tz * w.z;
        }

        vec3 bumpTriplanar(float layer, vec3 wp, vec3 n, float scale, float strength) {
            float e = 0.035;
            vec3 lumaW = vec3(0.299, 0.587, 0.114);
            float h0 = dot(sampleTriplanar(layer, wp, n, scale), lumaW);
            float hx = dot(sampleTriplanar(layer, wp + vec3(e, 0.0, 0.0), n, scale), lumaW);
            float hy = dot(sampleTriplanar(layer, wp + vec3(0.0, e, 0.0), n, scale), lumaW);
            float hz = dot(sampleTriplanar(layer, wp + vec3(0.0, 0.0, e), n, scale), lumaW);
            vec3 grad = vec3(hx - h0, hy - h0, hz - h0) / e;
            grad -= n * dot(grad, n);
            return normalize(n - grad * strength);
        }

        float calcShadowPcf(vec3 wp, vec3 geomN, float ndotl) {
            vec3 offsetPos = wp + geomN * mix(0.14, 0.03, ndotl);
            vec4 lightSpace = ubo.lightViewProj * vec4(offsetPos, 1.0);
            vec3 proj = lightSpace.xyz / lightSpace.w;
            vec2 uv = proj.xy * 0.5 + 0.5;
            if (uv.x < 0.01 || uv.x > 0.99 || uv.y < 0.01 || uv.y > 0.99 || proj.z > 1.0)
                return 1.0;

            float bias = max(0.0009 * (1.0 - ndotl), 0.0003);
            vec2 texel = 1.0 / vec2(textureSize(shadowMap, 0));
            float ang = interleavedGradientNoise(gl_FragCoord.xy) * 6.2831853;
            float ca = cos(ang);
            float sa = sin(ang);
            mat2 rot = mat2(ca, -sa, sa, ca);
            float radius = 2.1;

            float shadow = 0.0;
            for (int i = 0; i < 16; i++) {
                vec2 off = (rot * POISSON_16[i]) * texel * radius;
                float d = texture(shadowMap, uv + off).r;
                shadow += (proj.z - bias > d) ? 0.0 : 1.0;
            }
            shadow /= 16.0;

            float edge = max(abs(uv.x - 0.5), abs(uv.y - 0.5));
            float fade = smoothstep(0.41, 0.50, edge);
            return mix(shadow, 1.0, fade);
        }

        void main() {
            vec3 geomN = normalize(inNormal);
            vec3 N = geomN;
            vec3 rawColor = inColor * pc.colorAndMode.rgb;
            vec3 albedo = toLinear(rawColor);
            float mode = pc.colorAndMode.w;

            float roughness = 0.58;
            float metallic = 0.04;
            float ao = 1.0;
            float sssAmount = 0.0;

            if (mode > 3.5 && mode < 4.5) {
                float pulse = 0.42 + 0.10 * sin(ubo.camPosAndTime.w * 5.0);
                outColor = vec4(rawColor, pulse);
                return;
            }

            if (mode > 2.5 && mode < 3.5) {
                vec3 emCol = toSrgb(acesFilm(albedo * 2.5));
                outColor = vec4(emCol, 1.0);
                return;
            }

            if (mode > 0.5 && mode < 1.5) {
                float macro = fbm(inWorldPos.xz * 0.042);
                float detail = fbm(inWorldPos.xz * 0.35);

                vec3 texGrass = mix(
                    texture(worldTex, vec3(inWorldPos.xz * 0.24, 0.0)).rgb,
                    texture(worldTex, vec3(inWorldPos.xz * 0.065 + vec2(0.37, 0.19), 0.0)).rgb,
                    0.38
                );
                vec3 texSand = texture(worldTex, vec3(inWorldPos.xz * 0.28, 1.0)).rgb;
                vec3 texRock = sampleTriplanar(2.0, inWorldPos, geomN, 0.18);

                vec3 linGrass = toLinear(texGrass) * (0.82 + macro * 0.36);
                vec3 linSand = toLinear(texSand) * (0.90 + detail * 0.18);
                vec3 linWetSand = linSand * 0.44;
                vec3 linRock = toLinear(texRock) * mix(0.78, 1.10, smoothstep(7.0, 17.0, inWorldPos.y));

                float y = inWorldPos.y + (macro - 0.5) * 0.85;
                float slope = 1.0 - clamp(geomN.y, 0.0, 1.0);
                float wetMask = 1.0 - smoothstep(-0.15, 0.68, inWorldPos.y);
                float grassMask = smoothstep(0.95, 2.50, y);
                float rockMask = max(smoothstep(7.0, 11.5, y), smoothstep(0.20, 0.42, slope));

                vec3 shoreCol = mix(linSand, linWetSand, wetMask);
                vec3 biome = mix(shoreCol, linGrass, grassMask);
                biome = mix(biome, linRock, rockMask);
                albedo = biome;

                // Аналитический микрорельеф для земли, песка и скал
                vec3 nTerrain = bumpTriplanar(mix(0.0, 2.0, step(0.45, rockMask)), inWorldPos, geomN, 0.24, mix(0.14, 0.36, rockMask));
                float bx = fbm(inWorldPos.xz * 1.15 + vec2(0.08, 0.0)) - fbm(inWorldPos.xz * 1.15 - vec2(0.08, 0.0));
                float bz = fbm(inWorldPos.xz * 1.15 + vec2(0.0, 0.08)) - fbm(inWorldPos.xz * 1.15 - vec2(0.0, 0.08));
                N = normalize(nTerrain + vec3(-bx, 0.0, -bz) * 0.30);

                ao = clamp(0.62 + 0.38 * geomN.y, 0.48, 1.0);
                roughness = mix(0.84, 0.64, rockMask);
                roughness = mix(roughness, 0.22, wetMask * (1.0 - rockMask));
                metallic = 0.0;
            } else if (mode > 1.5 && mode < 2.5) {
                vec3 woodTex = toLinear(sampleTriplanar(3.0, inWorldPos, geomN, 0.42));
                albedo = woodTex * mix(vec3(1.0), albedo * 2.4, 0.45);
                N = bumpTriplanar(3.0, inWorldPos, geomN, 0.42, 0.24);
                roughness = 0.68;
                metallic = 0.0;
            } else if (mode > 4.5 && mode < 5.5) {
                vec3 rockTex = toLinear(sampleTriplanar(2.0, inWorldPos, geomN, 0.34));
                albedo = rockTex * mix(vec3(1.0), albedo * 2.5, 0.45);
                N = bumpTriplanar(2.0, inWorldPos, geomN, 0.34, 0.32);
                roughness = 0.48;
                metallic = 0.14;
            } else if (mode > 5.5 && mode < 6.5) {
                vec3 folTex = toLinear(sampleTriplanar(5.0, inWorldPos, geomN, 0.52));
                albedo = folTex * mix(vec3(1.0), albedo * 2.8, 0.50);
                N = bumpTriplanar(5.0, inWorldPos, geomN, 0.52, 0.22);
                ao = clamp(0.50 + 0.50 * (geomN.y * 0.5 + 0.5), 0.40, 1.0);
                roughness = 0.78;
                metallic = 0.0;
                sssAmount = 0.35;
            } else if (mode > 6.5 && mode < 7.5) {
                vec3 barkTex = toLinear(sampleTriplanar(4.0, inWorldPos, geomN, 0.58));
                albedo = barkTex * mix(vec3(1.0), albedo * 2.4, 0.42);
                N = bumpTriplanar(4.0, inWorldPos, geomN, 0.58, 0.34);
                roughness = 0.88;
                metallic = 0.0;
            } else if (mode > 7.5 && mode < 8.5) {
                float macro = fbm(inWorldPos.xz * 0.045);
                albedo = toLinear(inColor) * (0.86 + macro * 0.24) * mix(0.72, 1.16, inUv.y);
                ao = clamp(0.45 + 0.55 * inUv.y, 0.40, 1.0);
                roughness = 0.92;
                metallic = 0.0;
                sssAmount = 0.16;
            } else if (mode > 8.5 && mode < 9.5) {
                vec3 charCol = texture(charTex, vec3(inUv, pc.colorAndMode.x)).rgb;
                albedo = toLinear(charCol);
                ao = clamp(0.72 + 0.28 * (geomN.y * 0.5 + 0.5), 0.58, 1.0);
                roughness = 0.64;
                metallic = 0.02;
                sssAmount = 0.08;
            }

            vec3 L = normalize(ubo.sunDirAndFog.xyz);
            vec3 V = normalize(ubo.camPosAndTime.xyz - inWorldPos);
            vec3 H = normalize(L + V);
            if (!gl_FrontFacing && mode > 8.5 && mode < 9.5) {
                N = -N;
                geomN = -geomN;
            }
            float NdotL = max(dot(N, L), 0.0);
            float NdotV = max(dot(N, V), 0.001);
            float NdotH = max(dot(N, H), 0.0);
            float HdotV = max(dot(H, V), 0.0);

            float vis = calcShadowPcf(inWorldPos, geomN, max(dot(geomN, L), 0.0));

            // Cook-Torrance GGX BRDF (трава матовая, без рябящих бликов)
            vec3 F0 = mix(vec3(0.04), albedo, metallic);
            float D = distributionGGX(NdotH, roughness);
            float G = geometrySmith(NdotV, NdotL, roughness);
            vec3 F = fresnelSchlick(HdotV, F0);
            float specMask = (mode > 7.5 && mode < 8.5) ? 0.0 : 1.0;
            vec3 specular = ((D * G * F) / max(0.001, 4.0 * NdotV * NdotL)) * specMask;
            vec3 kD = (vec3(1.0) - F) * (1.0 - metallic);

            vec3 sunRad = ubo.sunColorAndAlpha.rgb;
            vec3 direct = (kD * albedo / PI + specular) * sunRad * NdotL * vis;

            // Полусферное IBL-освещение (небо + тёплый отскок от земли)
            vec3 zenLin = toLinear(ubo.zenithColor.rgb);
            vec3 horLin = toLinear(ubo.horizonColor.rgb);
            vec3 groundBounce = horLin * vec3(0.24, 0.22, 0.18);
            vec3 skyDiff = mix(groundBounce, mix(horLin, zenLin, 0.45) * 0.38, N.y * 0.5 + 0.5);
            vec3 R = reflect(-V, N);
            vec3 envSpec = mix(groundBounce * 0.6, mix(horLin, zenLin, clamp(R.y, 0.0, 1.0)), smoothstep(-0.2, 0.5, R.y));
            vec3 fIbl = fresnelSchlickRoughness(NdotV, F0, roughness);
            vec3 indirect = (kD * albedo * skyDiff + fIbl * envSpec * (1.0 - roughness * 0.72) * (0.35 + 0.65 * vis)) * ao;

            // Подповерхностное рассеяние для хвои, травы и кожи на просвет + мягкий студийный rim-свет для персонажа
            float backLight = pow(max(dot(V, -L + N * 0.35), 0.0), 3.0);
            vec3 sss = albedo * sunRad * backLight * sssAmount * (0.25 + 0.75 * vis);
            if (mode > 8.5 && mode < 9.5) {
                float rim = pow(clamp(1.0 - NdotV, 0.0, 1.0), 3.2);
                sss += mix(horLin, sunRad, 0.45) * (rim * 0.16);
            }

            vec3 lit = direct + indirect + sss;

            // Подводные каустики и поглощение красного спектра при погружении камеры
            float dist = length(ubo.camPosAndTime.xyz - inWorldPos);
            float uw = clamp(ubo.zenithColor.w, 0.0, 1.0);
            if (uw > 0.001) {
                float caust = 1.0 - voronoiCaustic(inWorldPos.xz * 0.36, ubo.camPosAndTime.w * 0.55);
                lit += albedo * sunRad * caust * max(geomN.y, 0.0) * 0.32 * uw * (0.3 + 0.7 * vis);
                lit *= mix(vec3(1.0), exp(-dist * vec3(0.075, 0.016, 0.007)), uw);
            }

            // Атмосферная дымка + Ми-подсветка от солнца на горизонте (или подводная толща воды)
            float fog = 1.0 - exp(-pow(dist * ubo.sunDirAndFog.w, 1.75));
            vec3 fogBase = toLinear(ubo.fogColor.rgb);
            float sunScatter = pow(max(dot(-V, L), 0.0), 6.0) * 0.28;
            vec3 fogCol = fogBase + sunRad * sunScatter * 0.32;

            float uwFog = 1.0 - exp(-dist * 0.042);
            vec3 uwFogCol = mix(vec3(0.010, 0.115, 0.175), vec3(0.025, 0.220, 0.280), clamp(NdotV * 0.4 + 0.3, 0.0, 1.0));
            vec3 targetFogCol = mix(fogCol, uwFogCol, uw);
            float targetFogAmt = mix(clamp(fog, 0.0, 1.0), clamp(uwFog, 0.0, 0.96), uw);

            vec3 col = mix(lit, targetFogCol, targetFogAmt);
            col = toSrgb(acesFilm(col));
            outColor = vec4(col, 1.0);
        }
        """;

    private const string OceanVertexGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        layout(push_constant) uniform Push {
            mat4 model;
            vec4 colorAndMode;
        } pc;

        layout(location = 0) in vec3 inPos;
        layout(location = 1) in vec3 inNormal;
        layout(location = 2) in vec3 inColor;
        layout(location = 3) in vec2 inUv;

        layout(location = 0) out vec3 outWorldPos;
        layout(location = 1) out float outWave;
        layout(location = 2) out vec4 outLightPos;

        void main() {
            float t = ubo.camPosAndTime.w;
            vec4 wp = pc.model * vec4(inPos, 1.0);
            vec2 wd = normalize(ubo.windInfo.xy + vec2(0.0001));
            float ws = ubo.windInfo.z;
            float amp = ubo.windInfo.w * (0.18 + ws * 0.14);
            float along = wp.x * wd.x + wp.z * wd.y;
            float crossW = -wp.x * wd.y + wp.z * wd.x;
            float w = (sin(along * 0.024 - t * 0.42) * 0.30
                     + cos(crossW * 0.029 + along * 0.014 - t * 0.31) * 0.15
                     + sin((wp.x + wp.z) * 0.042 - t * 0.54) * 0.06) * amp;
            wp.y += w;
            outWave = w;
            outWorldPos = wp.xyz;
            outLightPos = ubo.lightViewProj * wp;
            gl_Position = ubo.viewProj * wp;
        }
        """;

    private const string OceanFragmentGlsl = $$"""
        #version 450
        {{UboHeaderGlsl}}
        layout(set = 0, binding = 1) uniform sampler2D shadowMap;

        layout(location = 0) in vec3 inWorldPos;
        layout(location = 1) in float inWave;
        layout(location = 2) in vec4 inLightPos;
        layout(location = 0) out vec4 outColor;

        {{NoiseLibraryGlsl}}

        float sampleTerrainDepth(vec2 xz) {
            float centerR = ubo.archipelagoInfo.x;
            float orbitR = ubo.archipelagoInfo.y;
            float outerR = ubo.archipelagoInfo.z;
            int count = int(ubo.archipelagoInfo.w + 0.5);

            float dCenter = length(xz);
            float angC = atan(xz.y, xz.x);
            float warpC = 1.0 + sin(angC * 2.0 + 0.35) * 0.09 + sin(angC * 3.0 + 0.40) * 0.11 + cos(angC * 5.0 - 0.80) * 0.07;
            float effC = centerR * warpC;
            float maxH = -4.6;
            if (dCenter < effC + 14.0) {
                float norm = max(0.0, 1.0 - dCenter / (effC + 6.0));
                float baseShelf = pow(norm, 0.54) * 14.5;
                float cDx = xz.x + 94.0;
                float cDz = xz.y - 88.0;
                float lagoonCut = exp(-(cDx * cDx + cDz * cDz) / (54.0 * 54.0)) * 9.8;
                float shoreFade = clamp(norm * 2.6, 0.0, 1.0);
                maxH = max(maxH, -2.8 + baseShelf - lagoonCut * shoreFade);
            }

            for (int i = 0; i < 8; i++) {
                if (i >= count) break;
                float a = float(i) / float(count) * 6.2831853;
                vec2 c = vec2(cos(a) * orbitR, sin(a) * orbitR);
                vec2 rel = xz - c;
                float d = length(rel);
                float ang = atan(rel.y, rel.x);
                float seed = float(i) * 1.73;
                float warp = 1.0 + sin(ang * 3.0 + seed) * 0.15 + cos(ang * 5.0 - seed * 1.3) * 0.09;
                float effR = outerR * warp;
                if (d < effR + 10.0) {
                    float norm = max(0.0, 1.0 - d / (effR + 4.5));
                    float smoothH = min(1.0, pow(norm, 0.54) * 1.26);
                    maxH = max(maxH, -2.7 + smoothH * 7.2);
                }
            }
            return inWorldPos.y - maxH;
        }

        void main() {
            float t = ubo.camPosAndTime.w;
            vec2 wd = normalize(ubo.windInfo.xy + vec2(0.0001));
            vec2 wp = vec2(-wd.y, wd.x);
            float ws = ubo.windInfo.z;
            float amp = ubo.windInfo.w * (0.18 + ws * 0.14);
            float along = inWorldPos.x * wd.x + inWorldPos.z * wd.y;
            float crossW = -inWorldPos.x * wd.y + inWorldPos.z * wd.x;

            // Точные аналитические производные длинной зыби (синхронно с OceanVertexGlsl и GetWaveHeight)
            float dwAlong = cos(along * 0.024 - t * 0.42) * (0.30 * 0.024)
                          - sin(crossW * 0.029 + along * 0.014 - t * 0.31) * (0.15 * 0.014);
            float dwCross = -sin(crossW * 0.029 + along * 0.014 - t * 0.31) * (0.15 * 0.029);
            float dwDiag = cos((inWorldPos.x + inWorldPos.z) * 0.042 - t * 0.54) * (0.06 * 0.042);

            float dX = (wd.x * dwAlong + wp.x * dwCross + dwDiag) * amp;
            float dZ = (wd.y * dwAlong + wp.y * dwCross + dwDiag) * amp;

            float e = 0.28;
            vec2 uv1 = inWorldPos.xz * 0.075 - wd * (t * 0.10);
            vec2 uv2 = inWorldPos.xz * 0.130 + wp * (t * 0.07);
            float r0 = fbm(uv1) * 0.65 + fbm(uv2) * 0.35;
            float rx = fbm(uv1 + vec2(e, 0.0)) * 0.65 + fbm(uv2 + vec2(e, 0.0)) * 0.35;
            float rz = fbm(uv1 + vec2(0.0, e)) * 0.65 + fbm(uv2 + vec2(0.0, e)) * 0.35;

            float distCam = length(ubo.camPosAndTime.xyz - inWorldPos);
            float rippleFade = 1.0 - smoothstep(16.0, 92.0, distCam);
            float rippleScale = (0.012 + 0.006 * ws) * rippleFade;
            vec3 N = normalize(vec3(-(dX + (rx - r0) / e * rippleScale), 1.0, -(dZ + (rz - r0) / e * rippleScale)));

            vec3 V = normalize(ubo.camPosAndTime.xyz - inWorldPos);
            vec3 L = normalize(ubo.sunDirAndFog.xyz);
            vec3 H = normalize(L + V);

            vec3 sunRad = ubo.sunColorAndAlpha.rgb;
            vec3 zenLin = toLinear(ubo.zenithColor.rgb);
            vec3 horLin = toLinear(ubo.horizonColor.rgb);

            // Взгляд снизу вверх из-под воды (окно Снеллиуса + полное внутреннее отражение)
            float uw = clamp(ubo.zenithColor.w, 0.0, 1.0);
            if (uw > 0.05 && dot(N, V) < 0.0) {
                vec3 uN = -N;
                float cosI = max(dot(uN, V), 0.001);
                float snell = smoothstep(0.56, 0.72, cosI);
                vec3 skyWindow = mix(horLin, zenLin, clamp(cosI, 0.0, 1.0)) * 0.75 + sunRad * pow(max(dot(-V, L), 0.0), 12.0) * 0.45;
                vec3 tirCol = vec3(0.012, 0.16, 0.22) + vec3(0.02, 0.22, 0.28) * (1.0 - cosI);
                vec3 underSurface = mix(tirCol, skyWindow, snell);
                float uwFog = 1.0 - exp(-distCam * 0.036);
                underSurface = mix(underSurface, vec3(0.010, 0.125, 0.185), clamp(uwFog, 0.0, 0.94));
                outColor = vec4(toSrgb(acesFilm(underSurface)), mix(0.86, 0.98, uwFog));
                return;
            }

            // Мягкая тень на поверхности воды (от мостов и скал)
            vec3 proj = inLightPos.xyz / inLightPos.w;
            vec2 suv = proj.xy * 0.5 + 0.5;
            float waterVis = 1.0;
            if (suv.x > 0.01 && suv.x < 0.99 && suv.y > 0.01 && suv.y < 0.99 && proj.z <= 1.0) {
                vec2 texel = 1.0 / vec2(textureSize(shadowMap, 0));
                float sum = 0.0;
                for (int sy = -1; sy <= 1; sy++) {
                    for (int sx = -1; sx <= 1; sx++) {
                        float d = texture(shadowMap, suv + vec2(float(sx), float(sy)) * texel * 1.5).r;
                        sum += (proj.z - 0.0014 > d) ? 0.0 : 1.0;
                    }
                }
                waterVis = mix(0.40, 1.0, sum / 9.0);
            }

            // Поглощение света по закону Бугера-Ламберта + плавные каустики на мелководье
            float depth = max(0.0, sampleTerrainDepth(inWorldPos.xz));
            vec3 absorb = exp(-depth * vec3(0.52, 0.16, 0.095));
            vec3 deepLin = toLinear(ubo.waterColor.rgb);

            vec3 sandBed = vec3(0.46, 0.39, 0.24) * (0.28 + 0.72 * waterVis);
            float caustic = (1.0 - voronoiCaustic(inWorldPos.xz * 0.34, t * 0.45)) * smoothstep(3.4, 0.18, depth);
            sandBed += sunRad * (caustic * 0.14 * waterVis);

            vec3 waterScatter = mix(deepLin, vec3(0.015, 0.17, 0.21), smoothstep(6.0, 0.6, depth));
            vec3 waterBody = mix(waterScatter * (0.35 + 0.65 * waterVis), sandBed, absorb * 0.85);

            // Подповерхностное просвечивание гребней волн на контровом солнце
            float crestFactor = smoothstep(0.02, 0.24, inWave);
            float sss = pow(clamp(dot(V, -L + N * 0.45), 0.0, 1.0), 3.2) * (0.25 + 0.75 * crestFactor);
            waterBody += vec3(0.02, 0.26, 0.24) * sunRad * (sss * 0.36 * waterVis);

            // Отражение неба и солнца по Френелю + мягкий блик GGX (без стробящих искр)
            float NdotV = max(dot(N, V), 0.001);
            float F = 0.02 + 0.98 * pow(clamp(1.0 - NdotV, 0.0, 1.0), 5.0);
            vec3 R = reflect(-V, N);
            vec3 skyRefl = mix(horLin, zenLin, pow(clamp(R.y, 0.0, 1.0), 0.55));
            float sunReflMie = pow(max(dot(R, L), 0.0), 16.0) * 0.15;
            skyRefl += sunRad * sunReflMie * waterVis;

            float NdotH = max(dot(N, H), 0.0);
            float D = distributionGGX(NdotH, 0.19);
            vec3 sunSpec = sunRad * (D * 0.065 * F * waterVis);

            vec3 col = mix(waterBody, skyRefl, clamp(F * 0.90, 0.0, 1.0)) + sunSpec;

            // Мягкая береговая пена и плавные барашки
            float foamNoise = fbm(inWorldPos.xz * 0.45 - wd * (t * 0.16));
            float shoreLace = (1.0 - smoothstep(0.04, 0.95, depth)) * smoothstep(0.36, 0.68, foamNoise + 0.18 * sin(depth * 5.0 - t * 0.75));
            float crestFoam = smoothstep(mix(0.22, 0.14, clamp(ws * 0.6, 0.0, 1.0)), 0.34, inWave) * smoothstep(0.45, 0.72, foamNoise) * (0.20 + 0.25 * ws);
            float foamMask = clamp(shoreLace * 0.72 + crestFoam, 0.0, 1.0);
            vec3 foamCol = mix(horLin * 0.45, vec3(0.86, 0.90, 0.94), 0.65) * (0.45 + 0.55 * waterVis);
            col = mix(col, foamCol, foamMask);

            // Атмосферная дымка + Ми-подсветка
            float fog = 1.0 - exp(-pow(distCam * ubo.sunDirAndFog.w, 1.75));
            vec3 fogBase = toLinear(ubo.fogColor.rgb);
            float sunScatter = pow(max(dot(-V, L), 0.0), 6.0) * 0.28;
            vec3 fogCol = fogBase + sunRad * sunScatter * 0.32;

            col = mix(col, fogCol, clamp(fog, 0.0, 1.0));
            col = toSrgb(acesFilm(col));
            outColor = vec4(col, ubo.sunColorAndAlpha.w);
        }
        """;

    private const string UiVertexGlsl = """
        #version 450
        layout(location = 0) in vec2 inPos;
        layout(location = 1) in vec2 inUv;
        layout(location = 2) in vec4 inColor;
        layout(location = 0) out vec2 outUv;
        layout(location = 1) out vec4 outColor;
        void main() {
            outUv = inUv;
            outColor = inColor;
            gl_Position = vec4(inPos, 0.0, 1.0);
        }
        """;

    private const string UiFragmentGlsl = """
        #version 450
        layout(set = 0, binding = 2) uniform sampler2D fontAtlas;
        layout(set = 0, binding = 4) uniform sampler2D itemsAtlas;
        layout(location = 0) in vec2 inUv;
        layout(location = 1) in vec4 inColor;
        layout(location = 0) out vec4 outColor;
        void main() {
            if (inUv.x < 0.015 && inUv.y < 0.015) {
                outColor = inColor;
                return;
            }
            if (inUv.x >= 1.5) {
                vec4 tex = texture(itemsAtlas, inUv - vec2(2.0, 0.0));
                outColor = vec4(tex.rgb * inColor.rgb, tex.a * inColor.a);
                return;
            }
            float rawA = clamp(texture(fontAtlas, inUv).a, 0.0, 1.0);
            float a = smoothstep(0.12, 0.88, rawA);
            outColor = vec4(inColor.rgb, inColor.a * a);
        }
        """;
}
