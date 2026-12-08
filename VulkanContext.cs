using System.Numerics;
using System.Runtime.CompilerServices;
using IslandsGame.UI;
using Silk.NET.Core;
using Silk.NET.Core.Native;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.KHR;
using Silk.NET.Windowing;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkImage = Silk.NET.Vulkan.Image;
using VkSemaphore = Silk.NET.Vulkan.Semaphore;

namespace IslandsGame.Render;

public sealed unsafe class GpuMesh(Vk vk, Device device, VkBuffer vb, DeviceMemory vm, VkBuffer ib, DeviceMemory im, uint indexCount) : IDisposable
{
    public VkBuffer VertexBuffer { get; } = vb;
    public VkBuffer IndexBuffer { get; } = ib;
    public uint IndexCount { get; } = indexCount;

    public void Draw(CommandBuffer cmd)
    {
        ulong offset = 0;
        VkBuffer buf = VertexBuffer;
        vk.CmdBindVertexBuffers(cmd, 0, 1, &buf, &offset);
        vk.CmdBindIndexBuffer(cmd, IndexBuffer, 0, IndexType.Uint32);
        vk.CmdDrawIndexed(cmd, IndexCount, 1, 0, 0, 0);
    }

    public void Dispose()
    {
        vk.DestroyBuffer(device, IndexBuffer, null);
        vk.FreeMemory(device, im, null);
        vk.DestroyBuffer(device, VertexBuffer, null);
        vk.FreeMemory(device, vm, null);
    }
}

public sealed unsafe class VulkanContext : IDisposable
{
    public const int MaxFramesInFlight = 2;
    public const uint ShadowMapSize = 2048;

    private readonly IWindow _window;
    private readonly VulkanFontAtlas _fontAtlas;

    public Vk Vk { get; private set; } = null!;
    public Instance Instance { get; private set; }
    public SurfaceKHR Surface { get; private set; }
    public KhrSurface KhrSurface { get; private set; } = null!;
    public PhysicalDevice PhysicalDevice { get; private set; }
    public Device Device { get; private set; }
    public Queue GraphicsQueue { get; private set; }
    public Queue PresentQueue { get; private set; }
    public uint GraphicsFamily { get; private set; }
    public uint PresentFamily { get; private set; }

    public SampleCountFlags MsaaSamples { get; private set; } = SampleCountFlags.Count1Bit;
    public bool SampleRateShadingSupported { get; private set; }
    private bool _anisotropySupported;
    private float _maxAnisotropy = 1f;
    private bool _linearBlitSupported;

    public KhrSwapchain KhrSwapchain { get; private set; } = null!;
    public SwapchainKHR Swapchain { get; private set; }
    public Format SwapchainFormat { get; private set; }
    public Extent2D SwapchainExtent { get; private set; }
    public VkImage[] SwapchainImages { get; private set; } = [];
    public ImageView[] SwapchainViews { get; private set; } = [];
    public Framebuffer[] Framebuffers { get; private set; } = [];

    private VkImage _colorImage;
    private DeviceMemory _colorMemory;
    private ImageView _colorView;

    private VkImage _depthImage;
    private DeviceMemory _depthMemory;
    private ImageView _depthView;

    private VkImage _shadowImage;
    private DeviceMemory _shadowMemory;
    private ImageView _shadowView;
    private Sampler _shadowSampler;
    public RenderPass ShadowRenderPass { get; private set; }
    public Framebuffer ShadowFramebuffer { get; private set; }

    private VkImage _fontImage;
    private DeviceMemory _fontMemory;
    private ImageView _fontView;
    private Sampler _fontSampler;

    private VkImage _worldTexImage;
    private DeviceMemory _worldTexMemory;
    private ImageView _worldTexView;
    private Sampler _worldTexSampler;

    private VkImage _itemsAtlasImage;
    private DeviceMemory _itemsAtlasMemory;
    private ImageView _itemsAtlasView;
    private Sampler _itemsAtlasSampler;

    private VkImage _charTexImage;
    private DeviceMemory _charTexMemory;
    private ImageView _charTexView;
    private Sampler _charTexSampler;

    public RenderPass WorldRenderPass { get; private set; }
    public DescriptorSetLayout DescriptorSetLayout { get; private set; }
    private DescriptorPool _descriptorPool;
    public DescriptorSet[] DescriptorSets { get; private set; } = [];
    public DescriptorSet[] InventoryDescriptorSets { get; private set; } = [];
    private VkBuffer[] _uboBuffers = [];
    private DeviceMemory[] _uboMemories = [];
    private VkBuffer[] _invUboBuffers = [];
    private DeviceMemory[] _invUboMemories = [];
    private VkBuffer[] _boneBuffers = [];
    private DeviceMemory[] _boneMemories = [];
    public VkBuffer[] UiVertexBuffers { get; private set; } = [];
    private DeviceMemory[] _uiVertexMemories = [];

    public PipelineBundle Pipelines { get; private set; } = null!;

    public CommandPool CommandPool { get; private set; }
    public CommandBuffer[] CommandBuffers { get; private set; } = [];
    public VkSemaphore[] ImageAvailableSemaphores { get; private set; } = [];
    public VkSemaphore[] RenderFinishedSemaphores { get; private set; } = [];
    public Fence[] InFlightFences { get; private set; } = [];

    public VulkanContext(IWindow window, VulkanFontAtlas fontAtlas)
    {
        _window = window;
        _fontAtlas = fontAtlas;

        Vk = Vk.GetApi();
        CreateInstance();
        CreateSurface();
        PickPhysicalDevice();
        CreateLogicalDevice();
        CreateCommandPool();
        CreateSwapchainAndViews();
        CreateMsaaColorAndDepthResources();
        CreateShadowResources();
        CreateFontTexture();
        CreateWorldTextureArray();
        CreateItemsAtlasTexture();
        CreateDefaultCharacterTextureArray();
        CreateRenderPass();
        CreateShadowRenderPassAndFramebuffer();
        CreateFramebuffers();
        CreateDescriptorsAndUbos();
        CreateUiBuffers();
        Pipelines = VulkanPipelineFactory.CreateAll(Vk, Device, DescriptorSetLayout, WorldRenderPass, ShadowRenderPass, MsaaSamples, SampleRateShadingSupported);
        CreateCommandBuffersAndSync();
    }

    public GpuMesh UploadMesh(MeshData data)
    {
        ulong vbSize = (ulong)(data.Vertices.Length * sizeof(Vertex));
        ulong ibSize = (ulong)(data.Indices.Length * sizeof(uint));

        CreateBuffer(vbSize, BufferUsageFlags.VertexBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var vb, out var vm);

        fixed (Vertex* src = data.Vertices)
            CopyToMemory(vm, src, vbSize);

        CreateBuffer(ibSize, BufferUsageFlags.IndexBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var ib, out var im);

        fixed (uint* src = data.Indices)
            CopyToMemory(im, src, ibSize);

        return new GpuMesh(Vk, Device, vb, vm, ib, im, (uint)data.Indices.Length);
    }

    public GpuMesh UploadSkinnedMesh(SkinnedVertex[] verts, uint[] indices)
    {
        ulong vbSize = (ulong)(verts.Length * sizeof(SkinnedVertex));
        ulong ibSize = (ulong)(indices.Length * sizeof(uint));

        CreateBuffer(vbSize, BufferUsageFlags.VertexBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var vb, out var vm);

        fixed (SkinnedVertex* src = verts)
            CopyToMemory(vm, src, vbSize);

        CreateBuffer(ibSize, BufferUsageFlags.IndexBufferBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var ib, out var im);

        fixed (uint* src = indices)
            CopyToMemory(im, src, ibSize);

        return new GpuMesh(Vk, Device, vb, vm, ib, im, (uint)indices.Length);
    }

    public void UpdateUbo(int frameIdx, ref GlobalUbo ubo)
    {
        void* mapped = null;
        Vk.MapMemory(Device, _uboMemories[frameIdx], 0, (ulong)sizeof(GlobalUbo), 0, &mapped);
        Unsafe.Copy(mapped, ref ubo);
        Vk.UnmapMemory(Device, _uboMemories[frameIdx]);
    }

    public void UpdateInventoryUbo(int frameIdx, ref GlobalUbo ubo)
    {
        void* mapped = null;
        Vk.MapMemory(Device, _invUboMemories[frameIdx], 0, (ulong)sizeof(GlobalUbo), 0, &mapped);
        Unsafe.Copy(mapped, ref ubo);
        Vk.UnmapMemory(Device, _invUboMemories[frameIdx]);
    }

    public void UpdateBones(int frameIdx, Matrix4x4[] bones)
    {
        int count = Math.Min(bones.Length, SkinnedCharacter.MaxBones);
        ulong size = (ulong)(SkinnedCharacter.MaxBones * sizeof(Matrix4x4));
        void* mapped = null;
        Vk.MapMemory(Device, _boneMemories[frameIdx], 0, size, 0, &mapped);
        var dst = new Span<Matrix4x4>(mapped, SkinnedCharacter.MaxBones);
        for (int i = 0; i < count; i++)
            dst[i] = bones[i];
        for (int i = count; i < SkinnedCharacter.MaxBones; i++)
            dst[i] = Matrix4x4.Identity;
        Vk.UnmapMemory(Device, _boneMemories[frameIdx]);
    }

    public uint UploadUiVertices(int frameIdx, IReadOnlyList<UiVertex> verts)
    {
        if (verts.Count == 0) return 0;
        uint count = (uint)Math.Min(verts.Count, RustHudBuilder.MaxVertices);
        void* dst = null;
        ulong size = count * (ulong)sizeof(UiVertex);
        Vk.MapMemory(Device, _uiVertexMemories[frameIdx], 0, size, 0, &dst);
        var span = new Span<UiVertex>(dst, (int)count);
        for (int i = 0; i < (int)count; i++)
            span[i] = verts[i];
        Vk.UnmapMemory(Device, _uiVertexMemories[frameIdx]);
        return count;
    }

    public void RecreateSwapchain()
    {
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        Vk.DeviceWaitIdle(Device);
        CleanupSwapchain();
        CreateSwapchainAndViews();
        CreateMsaaColorAndDepthResources();
        CreateFramebuffers();
    }

    private void CleanupSwapchain()
    {
        foreach (var fb in Framebuffers) Vk.DestroyFramebuffer(Device, fb, null);
        if (_colorView.Handle != 0)
        {
            Vk.DestroyImageView(Device, _colorView, null);
            Vk.DestroyImage(Device, _colorImage, null);
            Vk.FreeMemory(Device, _colorMemory, null);
            _colorView = default;
            _colorImage = default;
            _colorMemory = default;
        }
        Vk.DestroyImageView(Device, _depthView, null);
        Vk.DestroyImage(Device, _depthImage, null);
        Vk.FreeMemory(Device, _depthMemory, null);
        foreach (var view in SwapchainViews) Vk.DestroyImageView(Device, view, null);
        KhrSwapchain.DestroySwapchain(Device, Swapchain, null);
    }

    private void CreateInstance()
    {
        byte* appName = (byte*)SilkMarshal.StringToPtr("IslandsGame", NativeStringEncoding.UTF8);
        byte* engineName = (byte*)SilkMarshal.StringToPtr("SilkVulkanEngine", NativeStringEncoding.UTF8);

        var appInfo = new ApplicationInfo
        {
            SType = StructureType.ApplicationInfo,
            PApplicationName = appName,
            ApplicationVersion = new Version32(1, 0, 0),
            PEngineName = engineName,
            EngineVersion = new Version32(1, 0, 0),
            ApiVersion = Vk.Version11
        };

        byte** glfwExt = _window.VkSurface!.GetRequiredExtensions(out uint extCount);

        var createInfo = new InstanceCreateInfo
        {
            SType = StructureType.InstanceCreateInfo,
            PApplicationInfo = &appInfo,
            EnabledExtensionCount = extCount,
            PpEnabledExtensionNames = glfwExt,
            EnabledLayerCount = 0,
            PpEnabledLayerNames = null
        };

        try
        {
            if (Vk.CreateInstance(&createInfo, null, out var inst) != Result.Success)
                throw new Exception("Не удалось создать VkInstance. Проверьте драйвер Vulkan GPU.");
            Instance = inst;
        }
        finally
        {
            SilkMarshal.Free((nint)appName);
            SilkMarshal.Free((nint)engineName);
        }
    }

    private void CreateSurface()
    {
        Surface = _window.VkSurface!.Create<AllocationCallbacks>(Instance.ToHandle(), null).ToSurface();
        if (!Vk.TryGetInstanceExtension(Instance, out KhrSurface khrSurface))
            throw new Exception("Расширение VK_KHR_surface не найдено.");
        KhrSurface = khrSurface;
    }

    private void PickPhysicalDevice()
    {
        uint count = 0;
        Vk.EnumeratePhysicalDevices(Instance, &count, null);
        if (count == 0) throw new Exception("Не найдена видеокарта с поддержкой Vulkan.");

        var devices = new PhysicalDevice[count];
        fixed (PhysicalDevice* pDevs = devices)
            Vk.EnumeratePhysicalDevices(Instance, &count, pDevs);

        int bestScore = -1;
        foreach (var dev in devices)
        {
            if (!FindQueueFamilies(dev, out uint gfx, out uint pres)) continue;
            Vk.GetPhysicalDeviceProperties(dev, out var props);
            int score = props.DeviceType == PhysicalDeviceType.DiscreteGpu ? 1000 : 100;
            if (score > bestScore)
            {
                bestScore = score;
                PhysicalDevice = dev;
                GraphicsFamily = gfx;
                PresentFamily = pres;
            }
        }

        if (bestScore < 0)
            throw new Exception("Не найдена видеокарта с Graphics/Present очередями Vulkan.");

        Vk.GetPhysicalDeviceProperties(PhysicalDevice, out var devProps);
        Vk.GetPhysicalDeviceFeatures(PhysicalDevice, out var devFeats);
        Vk.GetPhysicalDeviceFormatProperties(PhysicalDevice, Format.R8G8B8A8Unorm, out var fmtProps);

        SampleCountFlags sampleCounts = devProps.Limits.FramebufferColorSampleCounts & devProps.Limits.FramebufferDepthSampleCounts;
        if ((sampleCounts & SampleCountFlags.Count4Bit) != 0)
            MsaaSamples = SampleCountFlags.Count4Bit;
        else if ((sampleCounts & SampleCountFlags.Count2Bit) != 0)
            MsaaSamples = SampleCountFlags.Count2Bit;
        else
            MsaaSamples = SampleCountFlags.Count1Bit;

        SampleRateShadingSupported = devFeats.SampleRateShading;
        _anisotropySupported = devFeats.SamplerAnisotropy;
        _maxAnisotropy = MathF.Min(16f, devProps.Limits.MaxSamplerAnisotropy);
        _linearBlitSupported = (fmtProps.OptimalTilingFeatures & FormatFeatureFlags.SampledImageFilterLinearBit) != 0;
    }

    private bool FindQueueFamilies(PhysicalDevice dev, out uint gfx, out uint pres)
    {
        gfx = 0;
        pres = 0;
        bool hasGfx = false, hasPres = false;

        uint count = 0;
        Vk.GetPhysicalDeviceQueueFamilyProperties(dev, &count, null);
        var props = new QueueFamilyProperties[count];
        fixed (QueueFamilyProperties* pProps = props)
            Vk.GetPhysicalDeviceQueueFamilyProperties(dev, &count, pProps);

        for (uint i = 0; i < count; i++)
        {
            if (props[i].QueueFlags.HasFlag(QueueFlags.GraphicsBit))
            {
                gfx = i;
                hasGfx = true;
            }
            KhrSurface.GetPhysicalDeviceSurfaceSupport(dev, i, Surface, out var presentSupport);
            if (presentSupport)
            {
                pres = i;
                hasPres = true;
            }
            if (hasGfx && hasPres) return true;
        }
        return false;
    }

    private void CreateLogicalDevice()
    {
        uint[] uniqueFamilies = GraphicsFamily == PresentFamily
            ? [GraphicsFamily]
            : [GraphicsFamily, PresentFamily];

        float priority = 1.0f;
        var queueCreateInfos = stackalloc DeviceQueueCreateInfo[uniqueFamilies.Length];
        for (int i = 0; i < uniqueFamilies.Length; i++)
        {
            queueCreateInfos[i] = new DeviceQueueCreateInfo
            {
                SType = StructureType.DeviceQueueCreateInfo,
                QueueFamilyIndex = uniqueFamilies[i],
                QueueCount = 1,
                PQueuePriorities = &priority
            };
        }

        byte* swapExt = (byte*)SilkMarshal.StringToPtr(KhrSwapchain.ExtensionName, NativeStringEncoding.UTF8);
        byte** devExts = &swapExt;

        var features = new PhysicalDeviceFeatures
        {
            SamplerAnisotropy = _anisotropySupported,
            SampleRateShading = SampleRateShadingSupported
        };
        var createInfo = new DeviceCreateInfo
        {
            SType = StructureType.DeviceCreateInfo,
            QueueCreateInfoCount = (uint)uniqueFamilies.Length,
            PQueueCreateInfos = queueCreateInfos,
            EnabledExtensionCount = 1,
            PpEnabledExtensionNames = devExts,
            PEnabledFeatures = &features
        };

        try
        {
            if (Vk.CreateDevice(PhysicalDevice, &createInfo, null, out var dev) != Result.Success)
                throw new Exception("Не удалось создать логическое устройство VkDevice.");
            Device = dev;
        }
        finally
        {
            SilkMarshal.Free((nint)swapExt);
        }

        Vk.GetDeviceQueue(Device, GraphicsFamily, 0, out var gq);
        Vk.GetDeviceQueue(Device, PresentFamily, 0, out var pq);
        GraphicsQueue = gq;
        PresentQueue = pq;

        if (!Vk.TryGetDeviceExtension(Instance, Device, out KhrSwapchain khrSwapchain))
            throw new Exception("Расширение VK_KHR_swapchain не найдено.");
        KhrSwapchain = khrSwapchain;
    }

    private void CreateCommandPool()
    {
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            Flags = CommandPoolCreateFlags.ResetCommandBufferBit,
            QueueFamilyIndex = GraphicsFamily
        };
        if (Vk.CreateCommandPool(Device, &poolInfo, null, out var pool) != Result.Success)
            throw new Exception("Не удалось создать CommandPool.");
        CommandPool = pool;
    }

    private void CreateSwapchainAndViews()
    {
        KhrSurface.GetPhysicalDeviceSurfaceCapabilities(PhysicalDevice, Surface, out var caps);

        uint fmtCount = 0;
        KhrSurface.GetPhysicalDeviceSurfaceFormats(PhysicalDevice, Surface, &fmtCount, null);
        var formats = new SurfaceFormatKHR[fmtCount];
        fixed (SurfaceFormatKHR* pFmts = formats)
            KhrSurface.GetPhysicalDeviceSurfaceFormats(PhysicalDevice, Surface, &fmtCount, pFmts);

        SurfaceFormatKHR chosenFmt = formats[0];
        foreach (var f in formats)
        {
            if (f.Format == Format.B8G8R8A8Unorm && f.ColorSpace == ColorSpaceKHR.SpaceSrgbNonlinearKhr)
            {
                chosenFmt = f;
                break;
            }
        }

        uint modeCount = 0;
        KhrSurface.GetPhysicalDeviceSurfacePresentModes(PhysicalDevice, Surface, &modeCount, null);
        var modes = new PresentModeKHR[modeCount];
        fixed (PresentModeKHR* pModes = modes)
            KhrSurface.GetPhysicalDeviceSurfacePresentModes(PhysicalDevice, Surface, &modeCount, pModes);

        PresentModeKHR presentMode = PresentModeKHR.FifoKhr;
        foreach (var m in modes)
            if (m == PresentModeKHR.MailboxKhr) { presentMode = m; break; }

        Extent2D extent = caps.CurrentExtent.Width != uint.MaxValue
            ? caps.CurrentExtent
            : new Extent2D(
                Math.Clamp((uint)_window.FramebufferSize.X, caps.MinImageExtent.Width, caps.MaxImageExtent.Width),
                Math.Clamp((uint)_window.FramebufferSize.Y, caps.MinImageExtent.Height, caps.MaxImageExtent.Height));

        uint imageCount = caps.MinImageCount + 1;
        if (caps.MaxImageCount > 0 && imageCount > caps.MaxImageCount)
            imageCount = caps.MaxImageCount;

        var queueIndices = stackalloc uint[] { GraphicsFamily, PresentFamily };
        var createInfo = new SwapchainCreateInfoKHR
        {
            SType = StructureType.SwapchainCreateInfoKhr,
            Surface = Surface,
            MinImageCount = imageCount,
            ImageFormat = chosenFmt.Format,
            ImageColorSpace = chosenFmt.ColorSpace,
            ImageExtent = extent,
            ImageArrayLayers = 1,
            ImageUsage = ImageUsageFlags.ColorAttachmentBit,
            PreTransform = caps.CurrentTransform,
            CompositeAlpha = CompositeAlphaFlagsKHR.OpaqueBitKhr,
            PresentMode = presentMode,
            Clipped = true,
            ImageSharingMode = GraphicsFamily != PresentFamily ? SharingMode.Concurrent : SharingMode.Exclusive,
            QueueFamilyIndexCount = GraphicsFamily != PresentFamily ? 2u : 0u,
            PQueueFamilyIndices = GraphicsFamily != PresentFamily ? queueIndices : null
        };

        if (KhrSwapchain.CreateSwapchain(Device, &createInfo, null, out var sc) != Result.Success)
            throw new Exception("Не удалось создать Swapchain.");
        Swapchain = sc;
        SwapchainFormat = chosenFmt.Format;
        SwapchainExtent = extent;

        uint scCount = 0;
        KhrSwapchain.GetSwapchainImages(Device, Swapchain, &scCount, null);
        SwapchainImages = new VkImage[scCount];
        fixed (VkImage* pImgs = SwapchainImages)
            KhrSwapchain.GetSwapchainImages(Device, Swapchain, &scCount, pImgs);

        SwapchainViews = new ImageView[scCount];
        for (int i = 0; i < scCount; i++)
            SwapchainViews[i] = CreateImageView(SwapchainImages[i], SwapchainFormat, ImageAspectFlags.ColorBit);
    }

    private void CreateMsaaColorAndDepthResources()
    {
        if (MsaaSamples != SampleCountFlags.Count1Bit)
        {
            var colInfo = new ImageCreateInfo
            {
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = SwapchainFormat,
                Extent = new Extent3D(SwapchainExtent.Width, SwapchainExtent.Height, 1),
                MipLevels = 1,
                ArrayLayers = 1,
                Samples = MsaaSamples,
                Tiling = ImageTiling.Optimal,
                Usage = ImageUsageFlags.TransientAttachmentBit | ImageUsageFlags.ColorAttachmentBit,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined
            };
            Vk.CreateImage(Device, &colInfo, null, out _colorImage);
            Vk.GetImageMemoryRequirements(Device, _colorImage, out var colReq);
            var colAlloc = new MemoryAllocateInfo
            {
                SType = StructureType.MemoryAllocateInfo,
                AllocationSize = colReq.Size,
                MemoryTypeIndex = FindMemoryType(colReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
            };
            Vk.AllocateMemory(Device, &colAlloc, null, out _colorMemory);
            Vk.BindImageMemory(Device, _colorImage, _colorMemory, 0);
            _colorView = CreateImageView(_colorImage, SwapchainFormat, ImageAspectFlags.ColorBit);
        }

        var imgInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.D32Sfloat,
            Extent = new Extent3D(SwapchainExtent.Width, SwapchainExtent.Height, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = MsaaSamples,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };

        Vk.CreateImage(Device, &imgInfo, null, out _depthImage);
        Vk.GetImageMemoryRequirements(Device, _depthImage, out var memReq);

        var allocInfo = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = memReq.Size,
            MemoryTypeIndex = FindMemoryType(memReq.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        Vk.AllocateMemory(Device, &allocInfo, null, out _depthMemory);
        Vk.BindImageMemory(Device, _depthImage, _depthMemory, 0);

        _depthView = CreateImageView(_depthImage, Format.D32Sfloat, ImageAspectFlags.DepthBit);
    }

    private void CreateShadowResources()
    {
        var imgInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.D32Sfloat,
            Extent = new Extent3D(ShadowMapSize, ShadowMapSize, 1),
            MipLevels = 1,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.DepthStencilAttachmentBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Vk.CreateImage(Device, &imgInfo, null, out _shadowImage);
        Vk.GetImageMemoryRequirements(Device, _shadowImage, out var req);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        Vk.AllocateMemory(Device, &alloc, null, out _shadowMemory);
        Vk.BindImageMemory(Device, _shadowImage, _shadowMemory, 0);
        _shadowView = CreateImageView(_shadowImage, Format.D32Sfloat, ImageAspectFlags.DepthBit);

        var sampInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            AddressModeU = SamplerAddressMode.ClampToBorder,
            AddressModeV = SamplerAddressMode.ClampToBorder,
            AddressModeW = SamplerAddressMode.ClampToBorder,
            BorderColor = BorderColor.FloatOpaqueWhite,
            MipmapMode = SamplerMipmapMode.Nearest
        };
        Vk.CreateSampler(Device, &sampInfo, null, out _shadowSampler);
    }

    private void CreateFontTexture()
    {
        ulong imgSize = (ulong)_fontAtlas.PixelsRgba.Length;
        CreateBuffer(imgSize, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var stagingBuf, out var stagingMem);

        fixed (byte* pPixels = _fontAtlas.PixelsRgba)
            CopyToMemory(stagingMem, pPixels, imgSize);

        uint mipLevels = _linearBlitSupported
            ? (uint)MathF.Floor(MathF.Log2(Math.Max(VulkanFontAtlas.AtlasWidth, VulkanFontAtlas.AtlasHeight))) + 1u
            : 1u;

        var imgInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D(VulkanFontAtlas.AtlasWidth, VulkanFontAtlas.AtlasHeight, 1),
            MipLevels = mipLevels,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Vk.CreateImage(Device, &imgInfo, null, out _fontImage);
        Vk.GetImageMemoryRequirements(Device, _fontImage, out var req);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        Vk.AllocateMemory(Device, &alloc, null, out _fontMemory);
        Vk.BindImageMemory(Device, _fontImage, _fontMemory, 0);

        ImmediateSubmit(cmd =>
        {
            TransitionImageLayout(cmd, _fontImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 1, mipLevels);
            var copy = new BufferImageCopy
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D(VulkanFontAtlas.AtlasWidth, VulkanFontAtlas.AtlasHeight, 1)
            };
            Vk.CmdCopyBufferToImage(cmd, stagingBuf, _fontImage, ImageLayout.TransferDstOptimal, 1, &copy);

            if (mipLevels > 1)
                GenerateMipmaps(cmd, _fontImage, VulkanFontAtlas.AtlasWidth, VulkanFontAtlas.AtlasHeight, mipLevels, 1);
            else
                TransitionImageLayout(cmd, _fontImage, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, 1, 1);
        });

        Vk.DestroyBuffer(Device, stagingBuf, null);
        Vk.FreeMemory(Device, stagingMem, null);

        _fontView = CreateImageView(_fontImage, Format.R8G8B8A8Unorm, ImageAspectFlags.ColorBit, ImageViewType.Type2D, 1, mipLevels);

        var sampInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Linear,
            MipLodBias = -0.35f,
            MinLod = 0f,
            MaxLod = mipLevels
        };
        Vk.CreateSampler(Device, &sampInfo, null, out _fontSampler);
    }

    private void CreateWorldTextureArray()
    {
        byte[] texData = TextureLoader.BuildTextureArrayData();
        ulong imgSize = (ulong)texData.Length;
        CreateBuffer(imgSize, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var stagingBuf, out var stagingMem);

        fixed (byte* pPixels = texData)
            CopyToMemory(stagingMem, pPixels, imgSize);

        uint mipLevels = _linearBlitSupported
            ? (uint)MathF.Floor(MathF.Log2(TextureLoader.LayerSize)) + 1u
            : 1u;

        var imgInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D(TextureLoader.LayerSize, TextureLoader.LayerSize, 1),
            MipLevels = mipLevels,
            ArrayLayers = TextureLoader.LayerCount,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Vk.CreateImage(Device, &imgInfo, null, out _worldTexImage);
        Vk.GetImageMemoryRequirements(Device, _worldTexImage, out var req);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        Vk.AllocateMemory(Device, &alloc, null, out _worldTexMemory);
        Vk.BindImageMemory(Device, _worldTexImage, _worldTexMemory, 0);

        ImmediateSubmit(cmd =>
        {
            TransitionImageLayout(cmd, _worldTexImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, TextureLoader.LayerCount, mipLevels);
            var copy = new BufferImageCopy
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, TextureLoader.LayerCount),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D(TextureLoader.LayerSize, TextureLoader.LayerSize, 1)
            };
            Vk.CmdCopyBufferToImage(cmd, stagingBuf, _worldTexImage, ImageLayout.TransferDstOptimal, 1, &copy);

            if (mipLevels > 1)
                GenerateMipmaps(cmd, _worldTexImage, TextureLoader.LayerSize, TextureLoader.LayerSize, mipLevels, TextureLoader.LayerCount);
            else
                TransitionImageLayout(cmd, _worldTexImage, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, TextureLoader.LayerCount, 1);
        });

        Vk.DestroyBuffer(Device, stagingBuf, null);
        Vk.FreeMemory(Device, stagingMem, null);

        _worldTexView = CreateImageView(_worldTexImage, Format.R8G8B8A8Unorm, ImageAspectFlags.ColorBit, ImageViewType.Type2DArray, TextureLoader.LayerCount, mipLevels);

        var sampInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.Repeat,
            AddressModeV = SamplerAddressMode.Repeat,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Linear,
            AnisotropyEnable = _anisotropySupported,
            MaxAnisotropy = _anisotropySupported ? _maxAnisotropy : 1f,
            MinLod = 0f,
            MaxLod = mipLevels
        };
        Vk.CreateSampler(Device, &sampInfo, null, out _worldTexSampler);
    }

    private void CreateItemsAtlasTexture()
    {
        byte[] texData = TextureLoader.BuildItemAtlasData(out int atlasW, out int atlasH);
        ulong imgSize = (ulong)texData.Length;
        CreateBuffer(imgSize, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var stagingBuf, out var stagingMem);

        fixed (byte* pPixels = texData)
            CopyToMemory(stagingMem, pPixels, imgSize);

        uint mipLevels = _linearBlitSupported
            ? (uint)MathF.Floor(MathF.Log2(Math.Max(atlasW, atlasH))) + 1u
            : 1u;

        var imgInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D((uint)atlasW, (uint)atlasH, 1),
            MipLevels = mipLevels,
            ArrayLayers = 1,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Vk.CreateImage(Device, &imgInfo, null, out _itemsAtlasImage);
        Vk.GetImageMemoryRequirements(Device, _itemsAtlasImage, out var req);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        Vk.AllocateMemory(Device, &alloc, null, out _itemsAtlasMemory);
        Vk.BindImageMemory(Device, _itemsAtlasImage, _itemsAtlasMemory, 0);

        ImmediateSubmit(cmd =>
        {
            TransitionImageLayout(cmd, _itemsAtlasImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 1, mipLevels);
            var copy = new BufferImageCopy
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D((uint)atlasW, (uint)atlasH, 1)
            };
            Vk.CmdCopyBufferToImage(cmd, stagingBuf, _itemsAtlasImage, ImageLayout.TransferDstOptimal, 1, &copy);

            if (mipLevels > 1)
                GenerateMipmaps(cmd, _itemsAtlasImage, atlasW, atlasH, mipLevels, 1);
            else
                TransitionImageLayout(cmd, _itemsAtlasImage, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, 1, 1);
        });

        Vk.DestroyBuffer(Device, stagingBuf, null);
        Vk.FreeMemory(Device, stagingMem, null);

        _itemsAtlasView = CreateImageView(_itemsAtlasImage, Format.R8G8B8A8Unorm, ImageAspectFlags.ColorBit, ImageViewType.Type2D, 1, mipLevels);

        var sampInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MipmapMode = SamplerMipmapMode.Linear,
            MinLod = 0f,
            MaxLod = mipLevels
        };
        Vk.CreateSampler(Device, &sampInfo, null, out _itemsAtlasSampler);
    }

    private void CreateDefaultCharacterTextureArray()
    {
        byte[] dummy = new byte[SkinnedCharacter.MaxTexLayers * 4];
        for (int i = 0; i < SkinnedCharacter.MaxTexLayers; i++)
        {
            dummy[i * 4 + 0] = 232;
            dummy[i * 4 + 1] = 224;
            dummy[i * 4 + 2] = 214;
            dummy[i * 4 + 3] = 255;
        }
        CreateCharacterTextureResources(dummy, 1, SkinnedCharacter.MaxTexLayers, createSampler: true);
    }

    public void UploadCharacterTextureArray(byte[] data, int layerSize, int activeLayers)
    {
        Vk.DeviceWaitIdle(Device);

        if (_charTexView.Handle != 0)
        {
            Vk.DestroyImageView(Device, _charTexView, null);
            _charTexView = default;
        }
        if (_charTexImage.Handle != 0)
        {
            Vk.DestroyImage(Device, _charTexImage, null);
            Vk.FreeMemory(Device, _charTexMemory, null);
            _charTexImage = default;
            _charTexMemory = default;
        }

        uint layers = (uint)Math.Max(1, Math.Min(SkinnedCharacter.MaxTexLayers, Math.Max(activeLayers, data.Length / Math.Max(1, layerSize * layerSize * 4))));
        CreateCharacterTextureResources(data, layerSize, layers, createSampler: _charTexSampler.Handle == 0);

        var writes = stackalloc WriteDescriptorSet[2];
        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            var charInfo = new DescriptorImageInfo(_charTexSampler, _charTexView, ImageLayout.ShaderReadOnlyOptimal);
            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 6,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &charInfo
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = InventoryDescriptorSets[i],
                DstBinding = 6,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &charInfo
            };
            Vk.UpdateDescriptorSets(Device, 2, writes, 0, null);
        }
    }

    private void CreateCharacterTextureResources(byte[] data, int layerSize, uint layerCount, bool createSampler)
    {
        ulong imgSize = (ulong)layerSize * (ulong)layerSize * 4UL * layerCount;
        if (imgSize > (ulong)data.Length)
            imgSize = (ulong)data.Length;

        CreateBuffer(imgSize, BufferUsageFlags.TransferSrcBit,
            MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
            out var stagingBuf, out var stagingMem);

        fixed (byte* pPixels = data)
            CopyToMemory(stagingMem, pPixels, imgSize);

        uint mipLevels = (_linearBlitSupported && layerSize > 1)
            ? (uint)MathF.Floor(MathF.Log2(layerSize)) + 1u
            : 1u;

        var imgInfo = new ImageCreateInfo
        {
            SType = StructureType.ImageCreateInfo,
            ImageType = ImageType.Type2D,
            Format = Format.R8G8B8A8Unorm,
            Extent = new Extent3D((uint)layerSize, (uint)layerSize, 1),
            MipLevels = mipLevels,
            ArrayLayers = layerCount,
            Samples = SampleCountFlags.Count1Bit,
            Tiling = ImageTiling.Optimal,
            Usage = ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.SampledBit,
            SharingMode = SharingMode.Exclusive,
            InitialLayout = ImageLayout.Undefined
        };
        Vk.CreateImage(Device, &imgInfo, null, out _charTexImage);
        Vk.GetImageMemoryRequirements(Device, _charTexImage, out var req);
        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
        };
        Vk.AllocateMemory(Device, &alloc, null, out _charTexMemory);
        Vk.BindImageMemory(Device, _charTexImage, _charTexMemory, 0);

        ImmediateSubmit(cmd =>
        {
            TransitionImageLayout(cmd, _charTexImage, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, layerCount, mipLevels);
            var copy = new BufferImageCopy
            {
                BufferOffset = 0,
                BufferRowLength = 0,
                BufferImageHeight = 0,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, layerCount),
                ImageOffset = new Offset3D(0, 0, 0),
                ImageExtent = new Extent3D((uint)layerSize, (uint)layerSize, 1)
            };
            Vk.CmdCopyBufferToImage(cmd, stagingBuf, _charTexImage, ImageLayout.TransferDstOptimal, 1, &copy);

            if (mipLevels > 1)
                GenerateMipmaps(cmd, _charTexImage, layerSize, layerSize, mipLevels, layerCount);
            else
                TransitionImageLayout(cmd, _charTexImage, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal, layerCount, 1);
        });

        Vk.DestroyBuffer(Device, stagingBuf, null);
        Vk.FreeMemory(Device, stagingMem, null);

        _charTexView = CreateImageView(_charTexImage, Format.R8G8B8A8Unorm, ImageAspectFlags.ColorBit, ImageViewType.Type2DArray, layerCount, mipLevels);

        if (createSampler)
        {
            var sampInfo = new SamplerCreateInfo
            {
                SType = StructureType.SamplerCreateInfo,
                MagFilter = Filter.Linear,
                MinFilter = Filter.Linear,
                AddressModeU = SamplerAddressMode.Repeat,
                AddressModeV = SamplerAddressMode.Repeat,
                AddressModeW = SamplerAddressMode.ClampToEdge,
                MipmapMode = SamplerMipmapMode.Linear,
                AnisotropyEnable = _anisotropySupported,
                MaxAnisotropy = _anisotropySupported ? _maxAnisotropy : 1f,
                MinLod = 0f,
                MaxLod = 12f
            };
            Vk.CreateSampler(Device, &sampInfo, null, out _charTexSampler);
        }
    }

    private void GenerateMipmaps(CommandBuffer cmd, VkImage image, int texWidth, int texHeight, uint mipLevels, uint layerCount)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            Image = image,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, layerCount)
        };

        int mipW = texWidth;
        int mipH = texHeight;

        for (uint i = 1; i < mipLevels; i++)
        {
            barrier.SubresourceRange.BaseMipLevel = i - 1;
            barrier.OldLayout = ImageLayout.TransferDstOptimal;
            barrier.NewLayout = ImageLayout.TransferSrcOptimal;
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.TransferReadBit;

            Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &barrier);

            int nextW = mipW > 1 ? mipW / 2 : 1;
            int nextH = mipH > 1 ? mipH / 2 : 1;

            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, i - 1, 0, layerCount),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, i, 0, layerCount)
            };
            blit.SrcOffsets[0] = new Offset3D(0, 0, 0);
            blit.SrcOffsets[1] = new Offset3D(mipW, mipH, 1);
            blit.DstOffsets[0] = new Offset3D(0, 0, 0);
            blit.DstOffsets[1] = new Offset3D(nextW, nextH, 1);

            Vk.CmdBlitImage(cmd, image, ImageLayout.TransferSrcOptimal, image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

            barrier.OldLayout = ImageLayout.TransferSrcOptimal;
            barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
            barrier.SrcAccessMask = AccessFlags.TransferReadBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;

            Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &barrier);

            mipW = nextW;
            mipH = nextH;
        }

        barrier.SubresourceRange.BaseMipLevel = mipLevels - 1;
        barrier.OldLayout = ImageLayout.TransferDstOptimal;
        barrier.NewLayout = ImageLayout.ShaderReadOnlyOptimal;
        barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
        barrier.DstAccessMask = AccessFlags.ShaderReadBit;

        Vk.CmdPipelineBarrier(cmd, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &barrier);
    }

    private void ImmediateSubmit(Action<CommandBuffer> record)
    {
        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = CommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1
        };
        Vk.AllocateCommandBuffers(Device, &allocInfo, out var cmd);
        var beginInfo = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit
        };
        Vk.BeginCommandBuffer(cmd, &beginInfo);
        record(cmd);
        Vk.EndCommandBuffer(cmd);

        var submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd
        };
        Vk.QueueSubmit(GraphicsQueue, 1, &submitInfo, default);
        Vk.QueueWaitIdle(GraphicsQueue);
        Vk.FreeCommandBuffers(Device, CommandPool, 1, &cmd);
    }

    private void TransitionImageLayout(CommandBuffer cmd, VkImage image, ImageLayout oldLayout, ImageLayout newLayout, uint layerCount = 1, uint mipLevels = 1)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, mipLevels, 0, layerCount)
        };

        PipelineStageFlags srcStage, dstStage;
        if (oldLayout == ImageLayout.Undefined && newLayout == ImageLayout.TransferDstOptimal)
        {
            barrier.SrcAccessMask = 0;
            barrier.DstAccessMask = AccessFlags.TransferWriteBit;
            srcStage = PipelineStageFlags.TopOfPipeBit;
            dstStage = PipelineStageFlags.TransferBit;
        }
        else
        {
            barrier.SrcAccessMask = AccessFlags.TransferWriteBit;
            barrier.DstAccessMask = AccessFlags.ShaderReadBit;
            srcStage = PipelineStageFlags.TransferBit;
            dstStage = PipelineStageFlags.FragmentShaderBit;
        }

        Vk.CmdPipelineBarrier(cmd, srcStage, dstStage, 0, 0, null, 0, null, 1, &barrier);
    }

    private ImageView CreateImageView(VkImage image, Format format, ImageAspectFlags aspect, ImageViewType viewType = ImageViewType.Type2D, uint layerCount = 1, uint mipLevels = 1)
    {
        var viewInfo = new ImageViewCreateInfo
        {
            SType = StructureType.ImageViewCreateInfo,
            Image = image,
            ViewType = viewType,
            Format = format,
            SubresourceRange = new ImageSubresourceRange(aspect, 0, mipLevels, 0, layerCount)
        };
        Vk.CreateImageView(Device, &viewInfo, null, out var view);
        return view;
    }

    private void CreateRenderPass()
    {
        bool msaa = MsaaSamples != SampleCountFlags.Count1Bit;
        var attachments = stackalloc AttachmentDescription[3];
        attachments[0] = new AttachmentDescription
        {
            Format = SwapchainFormat,
            Samples = MsaaSamples,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = msaa ? AttachmentStoreOp.DontCare : AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = msaa ? ImageLayout.ColorAttachmentOptimal : ImageLayout.PresentSrcKhr
        };
        attachments[1] = new AttachmentDescription
        {
            Format = Format.D32Sfloat,
            Samples = MsaaSamples,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.DontCare,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.DepthStencilAttachmentOptimal
        };
        attachments[2] = new AttachmentDescription
        {
            Format = SwapchainFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.DontCare,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.PresentSrcKhr
        };

        var colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        var depthRef = new AttachmentReference(1, ImageLayout.DepthStencilAttachmentOptimal);
        var resolveRef = new AttachmentReference(2, ImageLayout.ColorAttachmentOptimal);

        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
            PDepthStencilAttachment = &depthRef,
            PResolveAttachments = msaa ? &resolveRef : null
        };

        var dependency = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit,
            SrcAccessMask = 0,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit | PipelineStageFlags.EarlyFragmentTestsBit,
            DstAccessMask = AccessFlags.ColorAttachmentWriteBit | AccessFlags.DepthStencilAttachmentWriteBit
        };

        var rpInfo = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = msaa ? 3u : 2u,
            PAttachments = attachments,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 1,
            PDependencies = &dependency
        };

        if (Vk.CreateRenderPass(Device, &rpInfo, null, out var rp) != Result.Success)
            throw new Exception("Не удалось создать RenderPass.");
        WorldRenderPass = rp;
    }

    private void CreateShadowRenderPassAndFramebuffer()
    {
        var depthAttach = new AttachmentDescription
        {
            Format = Format.D32Sfloat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Clear,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.Undefined,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal
        };
        var depthRef = new AttachmentReference(0, ImageLayout.DepthStencilAttachmentOptimal);
        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 0,
            PDepthStencilAttachment = &depthRef
        };

        var deps = stackalloc SubpassDependency[2];
        deps[0] = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.FragmentShaderBit,
            SrcAccessMask = AccessFlags.ShaderReadBit,
            DstStageMask = PipelineStageFlags.EarlyFragmentTestsBit,
            DstAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            DependencyFlags = DependencyFlags.ByRegionBit
        };
        deps[1] = new SubpassDependency
        {
            SrcSubpass = 0,
            DstSubpass = Vk.SubpassExternal,
            SrcStageMask = PipelineStageFlags.LateFragmentTestsBit,
            SrcAccessMask = AccessFlags.DepthStencilAttachmentWriteBit,
            DstStageMask = PipelineStageFlags.FragmentShaderBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            DependencyFlags = DependencyFlags.ByRegionBit
        };

        var rpInfo = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &depthAttach,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 2,
            PDependencies = deps
        };
        if (Vk.CreateRenderPass(Device, &rpInfo, null, out var srp) != Result.Success)
            throw new Exception("Не удалось создать Shadow RenderPass.");
        ShadowRenderPass = srp;

        var attach = _shadowView;
        var fbInfo = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = ShadowRenderPass,
            AttachmentCount = 1,
            PAttachments = &attach,
            Width = ShadowMapSize,
            Height = ShadowMapSize,
            Layers = 1
        };
        if (Vk.CreateFramebuffer(Device, &fbInfo, null, out var sfb) != Result.Success)
            throw new Exception("Не удалось создать Shadow Framebuffer.");
        ShadowFramebuffer = sfb;
    }

    private void CreateFramebuffers()
    {
        bool msaa = MsaaSamples != SampleCountFlags.Count1Bit;
        Framebuffers = new Framebuffer[SwapchainViews.Length];
        var views = stackalloc ImageView[3];
        for (int i = 0; i < SwapchainViews.Length; i++)
        {
            if (msaa)
            {
                views[0] = _colorView;
                views[1] = _depthView;
                views[2] = SwapchainViews[i];
            }
            else
            {
                views[0] = SwapchainViews[i];
                views[1] = _depthView;
            }
            var fbInfo = new FramebufferCreateInfo
            {
                SType = StructureType.FramebufferCreateInfo,
                RenderPass = WorldRenderPass,
                AttachmentCount = msaa ? 3u : 2u,
                PAttachments = views,
                Width = SwapchainExtent.Width,
                Height = SwapchainExtent.Height,
                Layers = 1
            };
            Vk.CreateFramebuffer(Device, &fbInfo, null, out Framebuffers[i]);
        }
    }

    private void CreateDescriptorsAndUbos()
    {
        var bindings = stackalloc DescriptorSetLayoutBinding[7];
        bindings[0] = new DescriptorSetLayoutBinding
        {
            Binding = 0,
            DescriptorType = DescriptorType.UniformBuffer,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit
        };
        bindings[1] = new DescriptorSetLayoutBinding
        {
            Binding = 1,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };
        bindings[2] = new DescriptorSetLayoutBinding
        {
            Binding = 2,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };
        bindings[3] = new DescriptorSetLayoutBinding
        {
            Binding = 3,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };
        bindings[4] = new DescriptorSetLayoutBinding
        {
            Binding = 4,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };
        bindings[5] = new DescriptorSetLayoutBinding
        {
            Binding = 5,
            DescriptorType = DescriptorType.UniformBuffer,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.VertexBit
        };
        bindings[6] = new DescriptorSetLayoutBinding
        {
            Binding = 6,
            DescriptorType = DescriptorType.CombinedImageSampler,
            DescriptorCount = 1,
            StageFlags = ShaderStageFlags.FragmentBit
        };

        var layoutInfo = new DescriptorSetLayoutCreateInfo
        {
            SType = StructureType.DescriptorSetLayoutCreateInfo,
            BindingCount = 7,
            PBindings = bindings
        };
        Vk.CreateDescriptorSetLayout(Device, &layoutInfo, null, out var dsl);
        DescriptorSetLayout = dsl;

        var poolSizes = stackalloc DescriptorPoolSize[2];
        poolSizes[0] = new DescriptorPoolSize(DescriptorType.UniformBuffer, MaxFramesInFlight * 4);
        poolSizes[1] = new DescriptorPoolSize(DescriptorType.CombinedImageSampler, MaxFramesInFlight * 10);

        var poolInfo = new DescriptorPoolCreateInfo
        {
            SType = StructureType.DescriptorPoolCreateInfo,
            PoolSizeCount = 2,
            PPoolSizes = poolSizes,
            MaxSets = MaxFramesInFlight * 2
        };
        Vk.CreateDescriptorPool(Device, &poolInfo, null, out _descriptorPool);

        _uboBuffers = new VkBuffer[MaxFramesInFlight];
        _uboMemories = new DeviceMemory[MaxFramesInFlight];
        _invUboBuffers = new VkBuffer[MaxFramesInFlight];
        _invUboMemories = new DeviceMemory[MaxFramesInFlight];
        _boneBuffers = new VkBuffer[MaxFramesInFlight];
        _boneMemories = new DeviceMemory[MaxFramesInFlight];
        DescriptorSets = new DescriptorSet[MaxFramesInFlight];
        InventoryDescriptorSets = new DescriptorSet[MaxFramesInFlight];

        var setLayouts = stackalloc DescriptorSetLayout[MaxFramesInFlight];
        for (int i = 0; i < MaxFramesInFlight; i++) setLayouts[i] = DescriptorSetLayout;

        var allocSetInfo = new DescriptorSetAllocateInfo
        {
            SType = StructureType.DescriptorSetAllocateInfo,
            DescriptorPool = _descriptorPool,
            DescriptorSetCount = MaxFramesInFlight,
            PSetLayouts = setLayouts
        };
        fixed (DescriptorSet* pSets = DescriptorSets)
            Vk.AllocateDescriptorSets(Device, &allocSetInfo, pSets);
        fixed (DescriptorSet* pInvSets = InventoryDescriptorSets)
            Vk.AllocateDescriptorSets(Device, &allocSetInfo, pInvSets);

        ulong uboSize = (ulong)sizeof(GlobalUbo);
        ulong boneSize = (ulong)(SkinnedCharacter.MaxBones * sizeof(Matrix4x4));
        var identityBones = new Matrix4x4[SkinnedCharacter.MaxBones];
        for (int b = 0; b < SkinnedCharacter.MaxBones; b++) identityBones[b] = Matrix4x4.Identity;

        var writes = stackalloc WriteDescriptorSet[7];
        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            CreateBuffer(uboSize, BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out _uboBuffers[i], out _uboMemories[i]);

            CreateBuffer(uboSize, BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out _invUboBuffers[i], out _invUboMemories[i]);

            CreateBuffer(boneSize, BufferUsageFlags.UniformBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out _boneBuffers[i], out _boneMemories[i]);
            UpdateBones(i, identityBones);

            var bufInfo = new DescriptorBufferInfo(_uboBuffers[i], 0, uboSize);
            var invBufInfo = new DescriptorBufferInfo(_invUboBuffers[i], 0, uboSize);
            var shadowInfo = new DescriptorImageInfo(_shadowSampler, _shadowView, ImageLayout.ShaderReadOnlyOptimal);
            var fontInfo = new DescriptorImageInfo(_fontSampler, _fontView, ImageLayout.ShaderReadOnlyOptimal);
            var worldTexInfo = new DescriptorImageInfo(_worldTexSampler, _worldTexView, ImageLayout.ShaderReadOnlyOptimal);
            var itemsInfo = new DescriptorImageInfo(_itemsAtlasSampler, _itemsAtlasView, ImageLayout.ShaderReadOnlyOptimal);
            var boneInfo = new DescriptorBufferInfo(_boneBuffers[i], 0, boneSize);
            var charTexInfo = new DescriptorImageInfo(_charTexSampler, _charTexView, ImageLayout.ShaderReadOnlyOptimal);

            writes[0] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 0,
                DescriptorType = DescriptorType.UniformBuffer,
                DescriptorCount = 1,
                PBufferInfo = &bufInfo
            };
            writes[1] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 1,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &shadowInfo
            };
            writes[2] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 2,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &fontInfo
            };
            writes[3] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 3,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &worldTexInfo
            };
            writes[4] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 4,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &itemsInfo
            };
            writes[5] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 5,
                DescriptorType = DescriptorType.UniformBuffer,
                DescriptorCount = 1,
                PBufferInfo = &boneInfo
            };
            writes[6] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = DescriptorSets[i],
                DstBinding = 6,
                DescriptorType = DescriptorType.CombinedImageSampler,
                DescriptorCount = 1,
                PImageInfo = &charTexInfo
            };
            Vk.UpdateDescriptorSets(Device, 7, writes, 0, null);

            for (int w = 0; w < 7; w++)
                writes[w].DstSet = InventoryDescriptorSets[i];
            writes[0].PBufferInfo = &invBufInfo;
            Vk.UpdateDescriptorSets(Device, 7, writes, 0, null);
        }
    }

    private void CreateUiBuffers()
    {
        UiVertexBuffers = new VkBuffer[MaxFramesInFlight];
        _uiVertexMemories = new DeviceMemory[MaxFramesInFlight];
        ulong uiSize = (ulong)(RustHudBuilder.MaxVertices * sizeof(UiVertex));
        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            CreateBuffer(uiSize, BufferUsageFlags.VertexBufferBit,
                MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
                out UiVertexBuffers[i], out _uiVertexMemories[i]);
        }
    }

    private void CreateCommandBuffersAndSync()
    {
        CommandBuffers = new CommandBuffer[MaxFramesInFlight];
        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = CommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = MaxFramesInFlight
        };
        fixed (CommandBuffer* pCmds = CommandBuffers)
            Vk.AllocateCommandBuffers(Device, &allocInfo, pCmds);

        ImageAvailableSemaphores = new VkSemaphore[MaxFramesInFlight];
        RenderFinishedSemaphores = new VkSemaphore[MaxFramesInFlight];
        InFlightFences = new Fence[MaxFramesInFlight];

        var semInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo };
        var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo, Flags = FenceCreateFlags.SignaledBit };

        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            Vk.CreateSemaphore(Device, &semInfo, null, out ImageAvailableSemaphores[i]);
            Vk.CreateSemaphore(Device, &semInfo, null, out RenderFinishedSemaphores[i]);
            Vk.CreateFence(Device, &fenceInfo, null, out InFlightFences[i]);
        }
    }

    private void CopyToMemory(DeviceMemory mem, void* src, ulong size)
    {
        void* dst = null;
        Vk.MapMemory(Device, mem, 0, size, 0, &dst);
        System.Buffer.MemoryCopy(src, dst, (long)size, (long)size);
        Vk.UnmapMemory(Device, mem);
    }

    private void CreateBuffer(ulong size, BufferUsageFlags usage, MemoryPropertyFlags props, out VkBuffer buffer, out DeviceMemory memory)
    {
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = usage,
            SharingMode = SharingMode.Exclusive
        };
        Vk.CreateBuffer(Device, &info, null, out buffer);
        Vk.GetBufferMemoryRequirements(Device, buffer, out var req);

        var alloc = new MemoryAllocateInfo
        {
            SType = StructureType.MemoryAllocateInfo,
            AllocationSize = req.Size,
            MemoryTypeIndex = FindMemoryType(req.MemoryTypeBits, props)
        };
        Vk.AllocateMemory(Device, &alloc, null, out memory);
        Vk.BindBufferMemory(Device, buffer, memory, 0);
    }

    private uint FindMemoryType(uint typeFilter, MemoryPropertyFlags properties)
    {
        Vk.GetPhysicalDeviceMemoryProperties(PhysicalDevice, out var memProps);
        for (uint i = 0; i < memProps.MemoryTypeCount; i++)
        {
            if ((typeFilter & (1u << (int)i)) != 0 && (memProps.MemoryTypes[(int)i].PropertyFlags & properties) == properties)
                return i;
        }
        throw new Exception("Не найден подходящий тип памяти Vulkan GPU.");
    }

    public void Dispose()
    {
        Vk.DeviceWaitIdle(Device);

        for (int i = 0; i < MaxFramesInFlight; i++)
        {
            Vk.DestroyBuffer(Device, _uboBuffers[i], null);
            Vk.FreeMemory(Device, _uboMemories[i], null);
            Vk.DestroyBuffer(Device, _invUboBuffers[i], null);
            Vk.FreeMemory(Device, _invUboMemories[i], null);
            Vk.DestroyBuffer(Device, _boneBuffers[i], null);
            Vk.FreeMemory(Device, _boneMemories[i], null);
            Vk.DestroyBuffer(Device, UiVertexBuffers[i], null);
            Vk.FreeMemory(Device, _uiVertexMemories[i], null);
            Vk.DestroySemaphore(Device, ImageAvailableSemaphores[i], null);
            Vk.DestroySemaphore(Device, RenderFinishedSemaphores[i], null);
            Vk.DestroyFence(Device, InFlightFences[i], null);
        }

        Vk.DestroySampler(Device, _shadowSampler, null);
        Vk.DestroyImageView(Device, _shadowView, null);
        Vk.DestroyImage(Device, _shadowImage, null);
        Vk.FreeMemory(Device, _shadowMemory, null);
        Vk.DestroyFramebuffer(Device, ShadowFramebuffer, null);
        Vk.DestroyRenderPass(Device, ShadowRenderPass, null);

        Vk.DestroySampler(Device, _fontSampler, null);
        Vk.DestroyImageView(Device, _fontView, null);
        Vk.DestroyImage(Device, _fontImage, null);
        Vk.FreeMemory(Device, _fontMemory, null);

        Vk.DestroySampler(Device, _worldTexSampler, null);
        Vk.DestroyImageView(Device, _worldTexView, null);
        Vk.DestroyImage(Device, _worldTexImage, null);
        Vk.FreeMemory(Device, _worldTexMemory, null);

        Vk.DestroySampler(Device, _itemsAtlasSampler, null);
        Vk.DestroyImageView(Device, _itemsAtlasView, null);
        Vk.DestroyImage(Device, _itemsAtlasImage, null);
        Vk.FreeMemory(Device, _itemsAtlasMemory, null);

        if (_charTexSampler.Handle != 0) Vk.DestroySampler(Device, _charTexSampler, null);
        if (_charTexView.Handle != 0) Vk.DestroyImageView(Device, _charTexView, null);
        if (_charTexImage.Handle != 0)
        {
            Vk.DestroyImage(Device, _charTexImage, null);
            Vk.FreeMemory(Device, _charTexMemory, null);
        }

        Vk.DestroyDescriptorPool(Device, _descriptorPool, null);
        Vk.DestroyDescriptorSetLayout(Device, DescriptorSetLayout, null);

        Pipelines.Dispose(Vk, Device);

        CleanupSwapchain();
        Vk.DestroyRenderPass(Device, WorldRenderPass, null);
        Vk.DestroyCommandPool(Device, CommandPool, null);

        Vk.DestroyDevice(Device, null);
        KhrSurface.DestroySurface(Instance, Surface, null);
        Vk.DestroyInstance(Instance, null);
        Vk.Dispose();
    }
}
