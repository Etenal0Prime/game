using System.Numerics;
using IslandsGame.Core;
using IslandsGame.UI;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Vulkan;
using Silk.NET.Windowing;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace IslandsGame.Render;

public interface IRenderer : IDisposable
{
    void Init(string title, int width, int height);
    bool ShouldClose();
    InputState PollInput(WorldState world);
    void Render(WorldState world);
}

public sealed unsafe class VulkanRenderer : IRenderer
{
    private IWindow _window = null!;
    private IInputContext _input = null!;
    private IKeyboard? _keyboard;
    private IMouse? _mouse;

    private VulkanFontAtlas _fontAtlas = null!;
    private VulkanContext _ctx = null!;
    private readonly RustHudBuilder _hudBuilder = new();

    private int _currentFrame;
    private bool _framebufferResized;

    // Геометрия
    private GpuMesh _oceanMesh = null!;
    private GpuMesh _cubeMesh = null!;
    private GpuMesh _cylMesh = null!;
    private GpuMesh _coneMesh = null!;
    private GpuMesh _pineMesh = null!;
    private GpuMesh _sphereMesh = null!;
    private GpuMesh _rockMesh = null!;
    private GpuMesh _crystalMesh = null!;
    private GpuMesh _beveledCubeMesh = null!;
    private GpuMesh _capsuleMesh = null!;
    private GpuMesh _taperCylMesh = null!;
    private GpuMesh _bowMesh = null!;
    private GpuMesh _pickBladeMesh = null!;
    private readonly List<GpuMesh> _terrainMeshes = [];
    private readonly List<GpuMesh> _grassMeshes = [];
    private SkinnedCharacter? _remy;
    private float _lastAnimTime;
    private int _builtTopologyVersion = -1;

    // Ввод и камера
    private bool _manualUnlockCursor;
    private bool _lastUiOpen;
    private bool _hasLastMouse;
    private Vector2 _lastMousePos;
    private Vector2 _pendingMouseDelta;
    private bool _prevLeftClick;
    private bool _prevRightClick;
    private readonly HashSet<Key> _prevKeys = [];

    private Vector3 _camPos = new(210f, 5f, 4f);
    private float _fovCurrent = 72f;
    private float _camSubmerged;
    private float _invCharYaw = 0.28f;
    private bool _draggingInvChar;
    private int _fpsFrames;
    private int _fpsDisplay;
    private DateTime _fpsTimer = DateTime.UtcNow;

    public void Init(string title, int width, int height)
    {
        var options = WindowOptions.DefaultVulkan;
        options.Size = new Vector2D<int>(width, height);
        options.Title = title;
        options.VSync = true;

        _window = Window.Create(options);
        _window.Resize += _ => _framebufferResized = true;
        _window.Initialize();

        _fontAtlas = new VulkanFontAtlas();
        InitInput();
        _ctx = new VulkanContext(_window, _fontAtlas);

        _oceanMesh = _ctx.UploadMesh(VulkanMeshes.BuildOceanGrid(1050f, 320));
        _cubeMesh = _ctx.UploadMesh(VulkanMeshes.BuildUnitCube());
        _cylMesh = _ctx.UploadMesh(VulkanMeshes.BuildCylinder(16));
        _coneMesh = _ctx.UploadMesh(VulkanMeshes.BuildCone(14));
        _pineMesh = _ctx.UploadMesh(VulkanMeshes.BuildPineFoliage(9));
        _sphereMesh = _ctx.UploadMesh(VulkanMeshes.BuildSphere(12, 18));
        _rockMesh = _ctx.UploadMesh(VulkanMeshes.BuildFacetedRock());
        _crystalMesh = _ctx.UploadMesh(VulkanMeshes.BuildOctahedron());
        _beveledCubeMesh = _ctx.UploadMesh(VulkanMeshes.BuildBeveledBox(0.10f));
        _capsuleMesh = _ctx.UploadMesh(VulkanMeshes.BuildCapsule(14, 4));
        _taperCylMesh = _ctx.UploadMesh(VulkanMeshes.BuildTaperedCylinder(1f, 0.72f, 14));
        _bowMesh = _ctx.UploadMesh(VulkanMeshes.BuildBowArc(20, 10));
        _pickBladeMesh = _ctx.UploadMesh(VulkanMeshes.BuildPickaxeBlade());
        _remy = SkinnedCharacter.TryLoad(_ctx);
    }

    private void InitInput()
    {
        _input = _window.CreateInput();
        if (_input.Keyboards.Count > 0)
            _keyboard = _input.Keyboards[0];

        if (_input.Mice.Count > 0)
        {
            _mouse = _input.Mice[0];
            _mouse.Cursor.CursorMode = CursorMode.Disabled;
            _mouse.MouseMove += (_, pos) =>
            {
                bool locked = _mouse.Cursor.CursorMode == CursorMode.Disabled;
                bool allowUnlockedDrag = _mouse.IsButtonPressed(MouseButton.Right) || _mouse.IsButtonPressed(MouseButton.Left);
                if (!locked && !allowUnlockedDrag)
                {
                    _hasLastMouse = false;
                    return;
                }
                if (!_hasLastMouse)
                {
                    _lastMousePos = pos;
                    _hasLastMouse = true;
                    return;
                }
                _pendingMouseDelta += pos - _lastMousePos;
                _lastMousePos = pos;
            };
        }
    }

    public bool ShouldClose() => _window.IsClosing;

    private bool WasKeyJustPressed(Key key)
    {
        if (_keyboard == null) return false;
        return _keyboard.IsKeyPressed(key) && !_prevKeys.Contains(key);
    }

    public InputState PollInput(WorldState world)
    {
        _window.DoEvents();

        if (WasKeyJustPressed(Key.Escape))
        {
            if (world.ShowResearch)
            {
                world.ShowResearch = false;
            }
            else if (world.ShowInventory)
            {
                world.ShowInventory = false;
                world.Inv.CancelDrag();
            }
            else
            {
                _window.Close();
            }
        }

        if (WasKeyJustPressed(Key.F9))
            _manualUnlockCursor = !_manualUnlockCursor;

        bool toggleInv = WasKeyJustPressed(Key.Tab) || WasKeyJustPressed(Key.C);

        bool wantUnlock = world.UiOpen || _manualUnlockCursor;
        if (_mouse != null)
        {
            var desiredMode = wantUnlock ? CursorMode.Normal : CursorMode.Disabled;
            if (_mouse.Cursor.CursorMode != desiredMode || world.UiOpen != _lastUiOpen)
            {
                _mouse.Cursor.CursorMode = desiredMode;
                _hasLastMouse = false;
                _pendingMouseDelta = Vector2.Zero;
                _lastUiOpen = world.UiOpen;
            }
        }

        bool IsDown(Key k) => _keyboard?.IsKeyPressed(k) ?? false;

        float mx = (IsDown(Key.D) ? 1f : 0f) - (IsDown(Key.A) ? 1f : 0f);
        float my = (IsDown(Key.W) ? 1f : 0f) - (IsDown(Key.S) ? 1f : 0f);

        int? beltSlot = null;
        if (WasKeyJustPressed(Key.Number1)) beltSlot = 0;
        if (WasKeyJustPressed(Key.Number2)) beltSlot = 1;
        if (WasKeyJustPressed(Key.Number3)) beltSlot = 2;
        if (WasKeyJustPressed(Key.Number4)) beltSlot = 3;
        if (WasKeyJustPressed(Key.Number5)) beltSlot = 4;
        if (WasKeyJustPressed(Key.Number6)) beltSlot = 5;

        int? count = null;
        if (WasKeyJustPressed(Key.F4)) count = 4;
        if (WasKeyJustPressed(Key.F5)) count = 6;
        if (WasKeyJustPressed(Key.F6)) count = 8;

        AtmospherePreset? atm = null;
        if (WasKeyJustPressed(Key.F1)) atm = AtmospherePreset.Noon;
        if (WasKeyJustPressed(Key.F2)) atm = AtmospherePreset.Golden;
        if (WasKeyJustPressed(Key.F3)) atm = AtmospherePreset.Storm;

        bool lmbDown = _mouse?.IsButtonPressed(MouseButton.Left) ?? false;
        bool lmbPressed = lmbDown && !_prevLeftClick;
        bool lmbReleased = !lmbDown && _prevLeftClick;
        _prevLeftClick = lmbDown;

        bool rmbDown = _mouse?.IsButtonPressed(MouseButton.Right) ?? false;
        bool rmbPressed = rmbDown && !_prevRightClick;
        _prevRightClick = rmbDown;

        Vector2 mousePos = _mouse?.Position ?? Vector2.Zero;

        var state = new InputState(
            Move: new Vector2(mx, my),
            LookDelta: _pendingMouseDelta,
            MousePos: mousePos,
            MouseLeftDown: lmbDown,
            MouseLeftPressed: !_manualUnlockCursor && lmbPressed,
            MouseLeftReleased: lmbReleased,
            MouseRightPressed: !_manualUnlockCursor && rmbPressed,
            Jump: WasKeyJustPressed(Key.Space),
            Sprint: IsDown(Key.ShiftLeft) || IsDown(Key.ShiftRight),
            Gather: WasKeyJustPressed(Key.E),
            ToggleOverview: WasKeyJustPressed(Key.V),
            ToggleThirdPerson: WasKeyJustPressed(Key.F7),
            ToggleInvertY: WasKeyJustPressed(Key.I),
            ToggleInventory: toggleInv,
            MapHeld: IsDown(Key.G),
            RotateBuild: WasKeyJustPressed(Key.R),
            DemolishBuild: WasKeyJustPressed(Key.X),
            CycleBuildShape: WasKeyJustPressed(Key.B) || WasKeyJustPressed(Key.Q),
            SelectBeltSlot: beltSlot,
            SetIslandCount: count,
            SetAtmosphere: atm
        );

        // Клики, перетаскивание и вращение 3D-персонажа в открытых окнах
        if (world.UiOpen)
        {
            float sx = _ctx.SwapchainExtent.Width / MathF.Max(1f, _window.Size.X);
            float sy = _ctx.SwapchainExtent.Height / MathF.Max(1f, _window.Size.Y);

            if (world.ShowInventory)
            {
                if (lmbPressed && world.Inv.DragSource == null && _hudBuilder.IsPointInCharCard(mousePos, sx, sy))
                    _draggingInvChar = true;
                if (!lmbDown)
                    _draggingInvChar = false;
                if (_draggingInvChar && lmbDown && world.Inv.DragSource == null)
                    _invCharYaw += _pendingMouseDelta.X * 0.014f;
            }
            else
            {
                _draggingInvChar = false;
            }

            if (!_draggingInvChar)
            {
                var invInput = state with { MouseLeftPressed = lmbPressed };
                _hudBuilder.ProcessMouseDragAndDrop(world, invInput, sx, sy);
            }
        }
        else
        {
            _draggingInvChar = false;
        }

        _pendingMouseDelta = Vector2.Zero;

        _prevKeys.Clear();
        if (_keyboard != null)
        {
            Span<Key> tracked =
            [
                Key.Escape, Key.Tab, Key.Space, Key.E, Key.V, Key.I,
                Key.B, Key.C, Key.Q, Key.G, Key.R, Key.X, Key.F7, Key.F9,
                Key.Number1, Key.Number2, Key.Number3, Key.Number4, Key.Number5, Key.Number6,
                Key.F1, Key.F2, Key.F3, Key.F4, Key.F5, Key.F6
            ];
            foreach (var k in tracked)
                if (_keyboard.IsKeyPressed(k)) _prevKeys.Add(k);
        }

        return state;
    }

    public void Render(WorldState world)
    {
        if (_window.FramebufferSize.X <= 0 || _window.FramebufferSize.Y <= 0)
            return;

        if (_builtTopologyVersion != world.TopologyVersion)
            RebuildTerrainMeshes(world);

        UpdateFpsAndTitle(world);

        var vk = _ctx.Vk;
        var fence = _ctx.InFlightFences[_currentFrame];
        vk.WaitForFences(_ctx.Device, 1, &fence, true, ulong.MaxValue);

        uint imageIndex = 0;
        Result acquireRes = _ctx.KhrSwapchain.AcquireNextImage(
            _ctx.Device, _ctx.Swapchain, ulong.MaxValue, _ctx.ImageAvailableSemaphores[_currentFrame], default, ref imageIndex);

        if (acquireRes == Result.ErrorOutOfDateKhr)
        {
            _ctx.RecreateSwapchain();
            return;
        }
        if (acquireRes != Result.Success && acquireRes != Result.SuboptimalKhr)
            throw new Exception($"AcquireNextImage failed: {acquireRes}");

        vk.ResetFences(_ctx.Device, 1, &fence);

        float animDt = Math.Clamp(world.ElapsedTime - _lastAnimTime, 0f, 0.1f);
        _lastAnimTime = world.ElapsedTime;
        if (_remy != null)
        {
            _remy.UpdateAnimation(world, animDt);
            _ctx.UpdateBones(_currentFrame, _remy.PoseMatrices);
        }

        UpdateCameraAndUbo(world);

        float sx = _ctx.SwapchainExtent.Width / MathF.Max(1f, _window.Size.X);
        float sy = _ctx.SwapchainExtent.Height / MathF.Max(1f, _window.Size.Y);
        Vector2 mouseFbPos = (_mouse?.Position ?? Vector2.Zero) * new Vector2(sx, sy);

        _hudBuilder.Build(world, _fontAtlas, _ctx.SwapchainExtent.Width, _ctx.SwapchainExtent.Height, _fpsDisplay, mouseFbPos);
        uint uiVertCount = _ctx.UploadUiVertices(_currentFrame, _hudBuilder.Vertices);

        if (world.ShowInventory && _hudBuilder.InventoryCharScreenRect is var charRect && charRect.W > 8f && charRect.H > 8f)
            UpdateInventoryUbo(world, charRect);

        var cmd = _ctx.CommandBuffers[_currentFrame];
        vk.ResetCommandBuffer(cmd, 0);
        RecordCommandBuffer(cmd, imageIndex, world, uiVertCount);

        var waitSem = _ctx.ImageAvailableSemaphores[_currentFrame];
        var sigSem = _ctx.RenderFinishedSemaphores[_currentFrame];
        var waitStage = PipelineStageFlags.ColorAttachmentOutputBit;

        var submitInfo = new SubmitInfo
        {
            SType = StructureType.SubmitInfo,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &waitSem,
            PWaitDstStageMask = &waitStage,
            CommandBufferCount = 1,
            PCommandBuffers = &cmd,
            SignalSemaphoreCount = 1,
            PSignalSemaphores = &sigSem
        };

        if (vk.QueueSubmit(_ctx.GraphicsQueue, 1, &submitInfo, fence) != Result.Success)
            throw new Exception("QueueSubmit failed");

        var swapchain = _ctx.Swapchain;
        var presentInfo = new PresentInfoKHR
        {
            SType = StructureType.PresentInfoKhr,
            WaitSemaphoreCount = 1,
            PWaitSemaphores = &sigSem,
            SwapchainCount = 1,
            PSwapchains = &swapchain,
            PImageIndices = &imageIndex
        };

        Result presentRes = _ctx.KhrSwapchain.QueuePresent(_ctx.PresentQueue, &presentInfo);
        if (presentRes == Result.ErrorOutOfDateKhr || presentRes == Result.SuboptimalKhr || _framebufferResized)
        {
            _framebufferResized = false;
            _ctx.RecreateSwapchain();
        }

        _currentFrame = (_currentFrame + 1) % VulkanContext.MaxFramesInFlight;
    }

    private void UpdateFpsAndTitle(WorldState _)
    {
        _fpsFrames++;
        var now = DateTime.UtcNow;
        double elapsedFps = (now - _fpsTimer).TotalSeconds;
        if (elapsedFps >= 0.5)
        {
            _fpsDisplay = (int)Math.Round(_fpsFrames / elapsedFps);
            _fpsFrames = 0;
            _fpsTimer = now;
        }
    }

    private void UpdateCameraAndUbo(WorldState world)
    {
        Vector3 target;

        if (world.OverviewCamera)
        {
            var desiredPos = new Vector3(
                MathF.Sin(world.ElapsedTime * 0.08f) * 520f,
                255f,
                MathF.Cos(world.ElapsedTime * 0.08f) * 520f
            );
            _camPos = Vector3.Lerp(_camPos, desiredPos, 0.14f);
            target = new Vector3(0f, 8f, 0f);
        }
        else if (world.ThirdPersonCamera)
        {
            Vector3 fwd = world.LookDirection3D;
            Vector3 right = Vector3.Cross(fwd, Vector3.UnitY);
            right = right.LengthSquared() > 1e-5f ? Vector3.Normalize(right) : Vector3.UnitX;

            Vector3 desiredCam = world.EyePosition - fwd * 3.15f + right * 0.62f + Vector3.UnitY * 0.34f;
            float groundCam = world.GetTerrainHeight(desiredCam.X, desiredCam.Z) + 0.36f;
            if (desiredCam.Y < groundCam) desiredCam.Y = groundCam;
            _camPos = Vector3.Lerp(_camPos, desiredCam, 0.25f);
            target = world.EyePosition + fwd * 14f + right * 0.26f;
        }
        else
        {
            float bobScale = world.InWater ? 0.35f : 1f;
            float headBob = (world.IsMoving && world.OnGround) ? MathF.Sin(world.WalkCycle * 2f) * 0.036f * bobScale : 0f;
            _camPos = world.EyePosition + new Vector3(0f, headBob, 0f);
            target = _camPos + world.LookDirection3D * 10f;
        }

        float waveAtCam = world.GetWaveHeight(_camPos.X, _camPos.Z);
        float submergeDepth = MathF.Max(0f, waveAtCam - _camPos.Y);
        _camSubmerged = Math.Clamp(submergeDepth * 4.0f, 0f, 1f);

        float targetFov = world.OverviewCamera ? 58f : (world.ThirdPersonCamera ? 68f : (world.IsSprinting ? 77f : 72f));
        _fovCurrent += (targetFov - _fovCurrent) * 0.14f;
        float aspect = (float)_ctx.SwapchainExtent.Width / MathF.Max(1f, _ctx.SwapchainExtent.Height);
        var view = Matrix4x4.CreateLookAt(_camPos, target, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(_fovCurrent * MathF.PI / 180f, aspect, 0.12f, 1600f);
        var vp = view * proj;
        Matrix4x4.Invert(vp, out var invVp);

        (Vector3 zenith, Vector3 horizon, Vector3 fogCol, float fogDens, Vector3 sunDir, Vector3 sunCol, Vector3 waterCol) = world.Atmosphere switch
        {
            AtmospherePreset.Golden => (
                new Vector3(0.11f, 0.17f, 0.34f), new Vector3(0.88f, 0.54f, 0.32f),
                new Vector3(0.72f, 0.48f, 0.34f), 0.0013f,
                Vector3.Normalize(new Vector3(0.82f, 0.28f, -0.52f)), new Vector3(3.15f, 1.95f, 1.05f), new Vector3(0.03f, 0.14f, 0.25f)),
            AtmospherePreset.Storm => (
                new Vector3(0.06f, 0.09f, 0.16f), new Vector3(0.25f, 0.31f, 0.39f),
                new Vector3(0.22f, 0.27f, 0.34f), 0.0020f,
                Vector3.Normalize(new Vector3(-0.5f, 0.56f, -0.6f)), new Vector3(1.55f, 1.72f, 1.95f), new Vector3(0.02f, 0.09f, 0.15f)),
            _ => (
                new Vector3(0.12f, 0.34f, 0.72f), new Vector3(0.58f, 0.76f, 0.90f),
                new Vector3(0.54f, 0.70f, 0.85f), 0.0010f,
                Vector3.Normalize(new Vector3(0.55f, 0.74f, 0.48f)), new Vector3(3.25f, 2.95f, 2.50f), new Vector3(0.02f, 0.15f, 0.29f))
        };

        Vector3 lightFocus = world.OverviewCamera ? Vector3.Zero : new Vector3(world.PlayerPos.X, 2f, world.PlayerPos.Z);
        float shadowHalf = world.OverviewCamera ? 480f : 112f;
        var baseLightView = Matrix4x4.CreateLookAt(sunDir * 240f, Vector3.Zero, Vector3.UnitY);
        if (Matrix4x4.Invert(baseLightView, out var invBaseLightView))
        {
            Vector3 lsFocus = Vector3.Transform(lightFocus, baseLightView);
            float texelWorld = (shadowHalf * 2f) / VulkanContext.ShadowMapSize;
            float snapX = MathF.Round(lsFocus.X / texelWorld) * texelWorld;
            float snapY = MathF.Round(lsFocus.Y / texelWorld) * texelWorld;
            lightFocus = Vector3.Transform(new Vector3(snapX, snapY, lsFocus.Z), invBaseLightView);
        }
        var lightView = Matrix4x4.CreateLookAt(lightFocus + sunDir * 240f, lightFocus, Vector3.UnitY);
        var lightProj = Matrix4x4.CreateOrthographicOffCenter(-shadowHalf, shadowHalf, -shadowHalf, shadowHalf, 5f, 540f);
        var lightVp = lightView * lightProj;

        var ubo = new GlobalUbo
        {
            ViewProj = vp,
            InvViewProj = invVp,
            LightViewProj = lightVp,
            CamPosAndTime = new Vector4(_camPos, world.ElapsedTime),
            SunDirAndFog = new Vector4(sunDir, fogDens),
            SunColorAndAlpha = new Vector4(sunCol, 1.0f),
            ZenithColor = new Vector4(zenith, _camSubmerged),
            HorizonColor = new Vector4(horizon, 0f),
            FogColor = new Vector4(fogCol, 0f),
            WaterColor = new Vector4(waterCol, submergeDepth),
            ArchipelagoInfo = new Vector4(WorldState.CenterRadius, WorldState.OuterOrbitRadius, WorldState.OuterIslandRadius, world.IslandCount),
            WindInfo = new Vector4(world.WindDir.X, world.WindDir.Y, world.WindStrength, world.WaveHeightScale)
        };

        _ctx.UpdateUbo(_currentFrame, ref ubo);
    }

    private void UpdateInventoryUbo(WorldState world, (float X, float Y, float W, float H) rect)
    {
        float aspect = rect.W / MathF.Max(1f, rect.H);
        var studioCam = new Vector3(0f, 1.02f, 2.98f);
        var studioTarget = new Vector3(0f, 0.89f, 0f);
        var view = Matrix4x4.CreateLookAt(studioCam, studioTarget, Vector3.UnitY);
        var proj = Matrix4x4.CreatePerspectiveFieldOfView(38f * MathF.PI / 180f, aspect, 0.1f, 30f);
        var vp = view * proj;
        Matrix4x4.Invert(vp, out var invVp);

        var studioSunDir = Vector3.Normalize(new Vector3(0.55f, 0.72f, 0.85f));
        var invUbo = new GlobalUbo
        {
            ViewProj = vp,
            InvViewProj = invVp,
            LightViewProj = Matrix4x4.CreateTranslation(500f, 500f, 500f),
            CamPosAndTime = new Vector4(studioCam, world.ElapsedTime),
            SunDirAndFog = new Vector4(studioSunDir, 0f),
            SunColorAndAlpha = new Vector4(2.85f, 2.68f, 2.42f, 1.0f),
            ZenithColor = new Vector4(0.18f, 0.36f, 0.58f, 0f),
            HorizonColor = new Vector4(0.45f, 0.56f, 0.68f, 0f),
            FogColor = new Vector4(0.32f, 0.42f, 0.52f, 0f),
            WaterColor = Vector4.Zero,
            ArchipelagoInfo = new Vector4(WorldState.CenterRadius, WorldState.OuterOrbitRadius, WorldState.OuterIslandRadius, world.IslandCount),
            WindInfo = new Vector4(world.WindDir.X, world.WindDir.Y, world.WindStrength, world.WaveHeightScale)
        };

        _ctx.UpdateInventoryUbo(_currentFrame, ref invUbo);
    }

    private void RecordCommandBuffer(CommandBuffer cmd, uint imageIndex, WorldState world, uint uiVertCount)
    {
        var vk = _ctx.Vk;
        var pipes = _ctx.Pipelines;

        var beginInfo = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo };
        vk.BeginCommandBuffer(cmd, &beginInfo);

        var descSet = _ctx.DescriptorSets[_currentFrame];
        vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipes.Layout, 0, 1, &descSet, 0, null);

        // PASS 1: Карта теней 2048x2048
        var shadowClear = new ClearValue { DepthStencil = new ClearDepthStencilValue(1f, 0) };
        var shadowRpBegin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _ctx.ShadowRenderPass,
            Framebuffer = _ctx.ShadowFramebuffer,
            RenderArea = new Rect2D(new Offset2D(0, 0), new Extent2D(VulkanContext.ShadowMapSize, VulkanContext.ShadowMapSize)),
            ClearValueCount = 1,
            PClearValues = &shadowClear
        };
        vk.CmdBeginRenderPass(cmd, &shadowRpBegin, SubpassContents.Inline);

        var shadowVp = new Viewport { X = 0, Y = 0, Width = VulkanContext.ShadowMapSize, Height = VulkanContext.ShadowMapSize, MinDepth = 0f, MaxDepth = 1f };
        var shadowSc = new Rect2D(new Offset2D(0, 0), new Extent2D(VulkanContext.ShadowMapSize, VulkanContext.ShadowMapSize));
        vk.CmdSetViewport(cmd, 0, 1, &shadowVp);
        vk.CmdSetScissor(cmd, 0, 1, &shadowSc);
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipes.Shadow);

        DrawSceneGeometry(cmd, world, shadowPass: true);

        vk.CmdEndRenderPass(cmd);

        // PASS 2: Основной рендер мира + мягкие тени + Rust HUD
        var clearValues = stackalloc ClearValue[2];
        clearValues[0] = new ClearValue { Color = new ClearColorValue(0.05f, 0.08f, 0.13f, 1f) };
        clearValues[1] = new ClearValue { DepthStencil = new ClearDepthStencilValue(1f, 0) };

        var rpBegin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _ctx.WorldRenderPass,
            Framebuffer = _ctx.Framebuffers[imageIndex],
            RenderArea = new Rect2D(new Offset2D(0, 0), _ctx.SwapchainExtent),
            ClearValueCount = 2,
            PClearValues = clearValues
        };

        vk.CmdBeginRenderPass(cmd, &rpBegin, SubpassContents.Inline);

        var viewport = new Viewport
        {
            X = 0f,
            Y = _ctx.SwapchainExtent.Height,
            Width = _ctx.SwapchainExtent.Width,
            Height = -(float)_ctx.SwapchainExtent.Height,
            MinDepth = 0f,
            MaxDepth = 1f
        };
        var scissor = new Rect2D(new Offset2D(0, 0), _ctx.SwapchainExtent);
        vk.CmdSetViewport(cmd, 0, 1, &viewport);
        vk.CmdSetScissor(cmd, 0, 1, &scissor);

        // 1. Небо с облаками
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipes.Sky);
        vk.CmdDraw(cmd, 3, 1, 0, 0);

        // 2. Мир с тенями и 1-м лицом
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipes.World);
        DrawSceneGeometry(cmd, world, shadowPass: false);

        // 3. Море с береговым прибоем, тенями мостов и видом снизу из-под воды
        vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, _camSubmerged > 0.01f ? pipes.OceanAlpha : pipes.OceanOpaque);
        PushObject(cmd, Matrix4x4.Identity, Vector3.One, mode: 0f);
        _oceanMesh.Draw(cmd);

        // 4. Призрак стройки
        if (!world.UiOpen && (world.HoldingPlan || world.HoldingTurret || world.HoldingDoor || world.HoldingWorkbench))
        {
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipes.Ghost);
            var ghostKind = world.HoldingTurret ? BuildKind.Turret :
                (world.HoldingDoor ? BuildKind.Door :
                (world.HoldingWorkbench ? BuildKind.Workbench : world.ActiveBlueprint.Kind));
            var ghostCol = world.BuildPreviewValid ? new Vector3(0.24f, 0.90f, 0.48f) : new Vector3(0.95f, 0.25f, 0.24f);
            DrawStructureGeometry(cmd, ghostKind, BuildTier.Twig, world.BuildPreviewPos, world.BuildPreviewYaw, world.BuildPreviewYaw, false, world.ElapsedTime, mode: 4f, tintOverride: ghostCol);
        }

        // 5. Базовый Rust HUD (до превью персонажа в инвентаре)
        uint baseUiCount = (uint)Math.Clamp(_hudBuilder.OverlayStartVertex, 0, (int)uiVertCount);
        if (baseUiCount > 0)
        {
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipes.Ui);
            ulong offset = 0;
            VkBuffer uiBuf = _ctx.UiVertexBuffers[_currentFrame];
            vk.CmdBindVertexBuffers(cmd, 0, 1, &uiBuf, &offset);
            vk.CmdDraw(cmd, baseUiCount, 1, 0, 0);
        }

        // 6. Живая 3D-модель персонажа в окне инвентаря
        if (world.ShowInventory && _remy != null && _hudBuilder.InventoryCharScreenRect is var charR && charR.W > 8f && charR.H > 8f)
        {
            int sx0 = Math.Clamp((int)MathF.Floor(charR.X), 0, (int)_ctx.SwapchainExtent.Width);
            int sy0 = Math.Clamp((int)MathF.Floor(charR.Y), 0, (int)_ctx.SwapchainExtent.Height);
            int sx1 = Math.Clamp((int)MathF.Ceiling(charR.X + charR.W), 0, (int)_ctx.SwapchainExtent.Width);
            int sy1 = Math.Clamp((int)MathF.Ceiling(charR.Y + charR.H), 0, (int)_ctx.SwapchainExtent.Height);

            if (sx1 > sx0 && sy1 > sy0)
            {
                var invViewport = new Viewport
                {
                    X = charR.X,
                    Y = charR.Y + charR.H,
                    Width = charR.W,
                    Height = -charR.H,
                    MinDepth = 0f,
                    MaxDepth = 1f
                };
                var invScissor = new Rect2D(new Offset2D(sx0, sy0), new Extent2D((uint)(sx1 - sx0), (uint)(sy1 - sy0)));
                vk.CmdSetViewport(cmd, 0, 1, &invViewport);
                vk.CmdSetScissor(cmd, 0, 1, &invScissor);

                var clearAtt = new ClearAttachment
                {
                    AspectMask = ImageAspectFlags.DepthBit,
                    ColorAttachment = 0,
                    ClearValue = new ClearValue { DepthStencil = new ClearDepthStencilValue(1f, 0) }
                };
                var clearRect = new ClearRect
                {
                    Rect = invScissor,
                    BaseArrayLayer = 0,
                    LayerCount = 1
                };
                vk.CmdClearAttachments(cmd, 1, &clearAtt, 1, &clearRect);

                var invDesc = _ctx.InventoryDescriptorSets[_currentFrame];
                vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipes.Layout, 0, 1, &invDesc, 0, null);

                DrawRemyCharacterAt(cmd, world, Vector3.Zero, _invCharYaw, shadowPass: false);

                vk.CmdSetViewport(cmd, 0, 1, &viewport);
                vk.CmdSetScissor(cmd, 0, 1, &scissor);
                vk.CmdBindDescriptorSets(cmd, PipelineBindPoint.Graphics, pipes.Layout, 0, 1, &descSet, 0, null);
            }
        }

        // 7. Оверлей интерфейса (перетаскиваемая иконка поверх превью)
        if (uiVertCount > baseUiCount)
        {
            vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipes.Ui);
            ulong offset = 0;
            VkBuffer uiBuf = _ctx.UiVertexBuffers[_currentFrame];
            vk.CmdBindVertexBuffers(cmd, 0, 1, &uiBuf, &offset);
            vk.CmdDraw(cmd, uiVertCount - baseUiCount, 1, baseUiCount, 0);
        }

        vk.CmdEndRenderPass(cmd);
        vk.EndCommandBuffer(cmd);
    }

    private void DrawSceneGeometry(CommandBuffer cmd, WorldState world, bool shadowPass)
    {
        foreach (var terrain in _terrainMeshes)
        {
            PushObject(cmd, Matrix4x4.Identity, Vector3.One, mode: 1f);
            terrain.Draw(cmd);
        }

        if (!shadowPass)
        {
            foreach (var grass in _grassMeshes)
            {
                PushObject(cmd, Matrix4x4.Identity, Vector3.One, mode: 8f);
                grass.Draw(cmd);
            }
        }

        DrawAltarAndOre(cmd, world, shadowPass);
        DrawSceneryRocks(cmd, world, shadowPass);
        DrawTrees(cmd, world);
        DrawOutpostsAndBridges(cmd, world, shadowPass);
        DrawClaimFlags(cmd, world);
        DrawPlacedStructures(cmd, world);
        DrawBots(cmd, world);
        DrawProjectilesAndLoot(cmd, world, shadowPass);
        if (!shadowPass)
        {
            DrawParticles(cmd, world);
            if (world.Atmosphere == AtmospherePreset.Storm && !world.OverviewCamera)
                DrawStormRain(cmd, world);
        }

        if (shadowPass || world.OverviewCamera || world.ThirdPersonCamera)
        {
            if (_remy != null)
                DrawRemyCharacter(cmd, world, shadowPass);
            else
                DrawThirdPersonBody(cmd, world);
        }
        else
        {
            DrawFirstPersonViewmodel(cmd, world);
        }
    }

    private void PushObject(CommandBuffer cmd, Matrix4x4 model, Vector3 color, float mode = 0f)
    {
        var pc = new ObjectPush
        {
            Model = model,
            ColorAndMode = new Vector4(color, mode)
        };
        _ctx.Vk.CmdPushConstants(
            cmd,
            _ctx.Pipelines.Layout,
            ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit,
            0,
            (uint)sizeof(ObjectPush),
            &pc
        );
    }

    private static Matrix4x4 Trs(Vector3 pos, float yawRad, Vector3 scale)
        => Matrix4x4.CreateScale(scale) * Matrix4x4.CreateRotationY(yawRad) * Matrix4x4.CreateTranslation(pos);

    private void DrawAltarAndOre(CommandBuffer cmd, WorldState world, bool shadowPass)
    {
        float cy = WorldState.GetCenterIslandHeight(0f, 0f) - 0.25f;
        var stone = new Vector3(0.36f, 0.39f, 0.44f);
        float stoneMode = shadowPass ? 0f : 5f;

        PushObject(cmd, Trs(new Vector3(0f, cy, 0f), 0f, new Vector3(5.2f, 1.1f, 5.2f)), stone, stoneMode);
        _cylMesh.Draw(cmd);

        PushObject(cmd, Trs(new Vector3(0f, cy + 1.1f, 0f), 0f, new Vector3(1.25f, 6.8f, 1.25f)), stone, stoneMode);
        _cylMesh.Draw(cmd);

        float bobY = cy + 9.1f + MathF.Sin(world.ElapsedTime * 2f) * 0.28f;
        PushObject(cmd, Trs(new Vector3(0f, bobY, 0f), world.ElapsedTime * 0.9f, new Vector3(1.35f, 1.55f, 1.35f)), new Vector3(0.24f, 0.80f, 0.98f), mode: shadowPass ? 0f : 3f);
        _crystalMesh.Draw(cmd);

        // Орбитальные осколки вокруг алтаря
        for (int s = 0; s < 3; s++)
        {
            float oa = world.ElapsedTime * 1.4f + s * (MathF.Tau / 3f);
            var orbPos = new Vector3(MathF.Cos(oa) * 2.1f, bobY - 0.35f + MathF.Sin(oa * 2f) * 0.3f, MathF.Sin(oa) * 2.1f);
            PushObject(cmd, Trs(orbPos, -oa, new Vector3(0.32f, 0.45f, 0.32f)), new Vector3(0.36f, 0.88f, 1.0f), mode: shadowPass ? 0f : 3f);
            _crystalMesh.Draw(cmd);
        }

        for (int i = 0; i < world.OreNodes.Count; i++)
        {
            var node = world.OreNodes[i];
            if (node.Collected) continue;

            float rot = i * 1.1f;
            Vector3 shake = node.HitShake > 0f
                ? new Vector3(MathF.Sin(node.HitShake * 45f) * 0.08f * node.HitShake, 0f, MathF.Cos(node.HitShake * 38f) * 0.06f * node.HitShake)
                : Vector3.Zero;
            Vector3 np = node.Position + shake;

            PushObject(cmd, Trs(np + new Vector3(0f, 0.58f, 0f), rot, new Vector3(1.22f, 0.88f, 1.18f)), new Vector3(0.34f, 0.36f, 0.40f), stoneMode);
            _rockMesh.Draw(cmd);

            Vector3 veinCol = node.IsCrystal ? new Vector3(0.22f, 0.78f, 0.98f) : new Vector3(0.80f, 0.48f, 0.16f);
            float veinMode = (!shadowPass && node.IsCrystal) ? 3f : 0f;

            PushObject(cmd, Trs(np + new Vector3(0.35f, 0.95f, 0.18f), rot + 0.4f, new Vector3(0.45f, 0.78f, 0.45f)), veinCol, veinMode);
            _crystalMesh.Draw(cmd);
            PushObject(cmd, Trs(np + new Vector3(-0.32f, 0.82f, -0.24f), rot + 1.8f, new Vector3(0.36f, 0.60f, 0.36f)), veinCol, veinMode);
            _crystalMesh.Draw(cmd);
        }
    }

    private void DrawSceneryRocks(CommandBuffer cmd, WorldState world, bool shadowPass)
    {
        float rockMode = shadowPass ? 0f : 5f;
        var rockCol = new Vector3(0.30f, 0.32f, 0.35f);
        foreach (var r in world.SceneryRocks)
        {
            PushObject(cmd, Trs(r.Position, r.YawRad, r.Scale), rockCol, rockMode);
            _rockMesh.Draw(cmd);
        }
    }

    private void DrawTrees(CommandBuffer cmd, WorldState world)
    {
        var trunkCol = new Vector3(0.28f, 0.19f, 0.12f);

        for (int i = 0; i < world.Trees.Count; i++)
        {
            var t = world.Trees[i];
            float yaw = t.YawDeg * (MathF.PI / 180f);
            if (t.Cooldown > 0f)
            {
                PushObject(cmd, Trs(t.Position, yaw, new Vector3(0.42f * t.Scale, 0.85f * t.Scale, 0.42f * t.Scale)), trunkCol, mode: 7f);
                _cylMesh.Draw(cmd);
                continue;
            }

            float hueShift = (i % 5 - 2) * 0.018f;
            var crown1 = new Vector3(0.10f, 0.24f + hueShift, 0.13f);
            var crown2 = new Vector3(0.13f, 0.29f + hueShift, 0.16f);
            var crown3 = new Vector3(0.16f, 0.34f + hueShift, 0.18f);
            var crown4 = new Vector3(0.19f, 0.38f + hueShift, 0.20f);

            Vector3 shake = t.HitShake > 0f
                ? new Vector3(MathF.Sin(t.HitShake * 48f) * 0.11f * t.HitShake, 0f, MathF.Cos(t.HitShake * 41f) * 0.08f * t.HitShake)
                : Vector3.Zero;
            Vector3 tp = t.Position + shake;

            PushObject(cmd, Trs(tp, yaw, new Vector3(0.36f * t.Scale, 5.2f * t.Scale, 0.36f * t.Scale)), trunkCol, mode: 7f);
            _cylMesh.Draw(cmd);

            PushObject(cmd, Trs(tp + new Vector3(0f, 2.1f * t.Scale, 0f), yaw, new Vector3(2.45f * t.Scale, 2.35f * t.Scale, 2.45f * t.Scale)), crown1, mode: 6f);
            _pineMesh.Draw(cmd);

            PushObject(cmd, Trs(tp + new Vector3(0f, 3.4f * t.Scale, 0f), yaw + 0.55f, new Vector3(1.98f * t.Scale, 2.25f * t.Scale, 1.98f * t.Scale)), crown2, mode: 6f);
            _pineMesh.Draw(cmd);

            PushObject(cmd, Trs(tp + new Vector3(0f, 4.7f * t.Scale, 0f), yaw + 1.1f, new Vector3(1.45f * t.Scale, 2.05f * t.Scale, 1.45f * t.Scale)), crown3, mode: 6f);
            _pineMesh.Draw(cmd);

            PushObject(cmd, Trs(tp + new Vector3(0f, 5.9f * t.Scale, 0f), yaw + 1.65f, new Vector3(0.92f * t.Scale, 1.75f * t.Scale, 0.92f * t.Scale)), crown4, mode: 6f);
            _pineMesh.Draw(cmd);
        }
    }

    private void DrawOutpostsAndBridges(CommandBuffer cmd, WorldState world, bool shadowPass)
    {
        var woodCol = new Vector3(0.44f, 0.30f, 0.19f);
        var roofCol = new Vector3(0.52f, 0.24f, 0.17f);
        var postCol = new Vector3(0.28f, 0.19f, 0.12f);

        for (int i = 0; i < world.Islands.Count; i++)
        {
            var isl = world.Islands[i];
            float angle = isl.Angle;
            float baseY = WorldState.GetOuterIslandHeight(isl.Center.X, isl.Center.Z, isl);

            PushObject(cmd, Trs(new Vector3(isl.Center.X, baseY + 0.15f, isl.Center.Z), -angle, new Vector3(6.2f, 0.42f, 6.2f)), woodCol, mode: 2f);
            _cubeMesh.Draw(cmd);

            PushObject(cmd, Trs(new Vector3(isl.Center.X, baseY + 2.8f, isl.Center.Z), -angle + MathF.PI * 0.25f, new Vector3(4.5f, 2.0f, 4.5f)), roofCol);
            _coneMesh.Draw(cmd);

            PushObject(cmd, Trs(new Vector3(isl.Center.X - 2.6f, baseY + 0.25f, isl.Center.Z - 2.6f), 0f, new Vector3(0.18f, 2.7f, 0.18f)), postCol);
            _cylMesh.Draw(cmd);

            PushObject(cmd, Trs(new Vector3(isl.Center.X + 2.6f, baseY + 0.25f, isl.Center.Z + 2.6f), 0f, new Vector3(0.18f, 2.7f, 0.18f)), postCol);
            _cylMesh.Draw(cmd);

            // Костёр рядом с аванпостом
            float cx = isl.Center.X + 4.4f;
            float cz = isl.Center.Z - 2.0f;
            float cy = WorldState.GetOuterIslandHeight(cx, cz, isl);
            PushObject(cmd, Trs(new Vector3(cx, cy + 0.10f, cz), 0f, new Vector3(0.85f, 0.20f, 0.85f)), new Vector3(0.35f, 0.35f, 0.38f), mode: 5f);
            _rockMesh.Draw(cmd);
            PushObject(cmd, Trs(new Vector3(cx, cy + 0.14f, cz), 0.6f, new Vector3(0.95f, 0.16f, 0.20f)), postCol, mode: 2f);
            _cubeMesh.Draw(cmd);
            PushObject(cmd, Trs(new Vector3(cx, cy + 0.14f, cz), -0.6f, new Vector3(0.95f, 0.16f, 0.20f)), postCol, mode: 2f);
            _cubeMesh.Draw(cmd);
            float flicker = 0.90f + 0.18f * MathF.Sin(world.ElapsedTime * 11f + i);
            PushObject(cmd, Trs(new Vector3(cx, cy + 0.22f, cz), world.ElapsedTime * 2f, new Vector3(0.32f, 0.65f * flicker, 0.32f)), new Vector3(1.0f, 0.56f, 0.12f), mode: shadowPass ? 0f : 3f);
            _coneMesh.Draw(cmd);

            // Мост к центральному острову
            const int segs = 84;
            float totalLen = WorldState.BridgeEndR - WorldState.BridgeStartR;
            float segLen = totalLen / segs;
            float cosA = MathF.Cos(angle);
            float sinA = MathF.Sin(angle);

            for (int s = 0; s < segs; s++)
            {
                float t = (s + 0.5f) / segs;
                float r = WorldState.BridgeStartR + t * totalLen;
                float y = WorldState.BridgeDeckY(isl, t);
                float bx = cosA * r;
                float bz = sinA * r;

                PushObject(cmd, Trs(new Vector3(bx, y - 0.12f, bz), -angle, new Vector3(segLen * 0.96f, 0.24f, 4.0f)), woodCol, mode: 2f);
                _cubeMesh.Draw(cmd);

                if (s % 4 == 0)
                {
                    foreach (float side in (ReadOnlySpan<float>)[-1.9f, 1.9f])
                    {
                        float px = bx - sinA * side;
                        float pz = bz + cosA * side;
                        PushObject(cmd, Trs(new Vector3(px, y - 0.1f, pz), 0f, new Vector3(0.12f, 1.40f, 0.12f)), postCol);
                        _cylMesh.Draw(cmd);

                        PushObject(cmd, Trs(new Vector3(px, -4.0f, pz), 0f, new Vector3(0.18f, y + 4.0f, 0.18f)), postCol);
                        _cylMesh.Draw(cmd);
                    }
                }
            }
        }
    }

    private void DrawClaimFlags(CommandBuffer cmd, WorldState world)
    {
        foreach (var isl in world.Islands)
        {
            if (isl.OwnerId < 0) continue;

            Vector3 basePos = WorldState.GetIslandFlagPosition(isl);
            // Каменный постамент + высокий флагшток
            PushObject(cmd, Trs(basePos + new Vector3(0f, 0.08f, 0f), 0f, new Vector3(0.55f, 0.26f, 0.55f)), new Vector3(0.32f, 0.34f, 0.38f), mode: 5f);
            _cylMesh.Draw(cmd);

            PushObject(cmd, Trs(basePos + new Vector3(0f, 0.25f, 0f), 0f, new Vector3(0.09f, 3.85f, 0.09f)), new Vector3(0.26f, 0.18f, 0.12f), mode: 2f);
            _cylMesh.Draw(cmd);

            PushObject(cmd, Trs(basePos + new Vector3(0f, 4.15f, 0f), 0f, new Vector3(0.15f, 0.15f, 0.15f)), new Vector3(0.92f, 0.74f, 0.24f));
            _sphereMesh.Draw(cmd);

            float windYaw = -MathF.Atan2(world.WindDir.Y, world.WindDir.X);
            float flutter = MathF.Sin(world.ElapsedTime * (3.5f + world.WindStrength * 5.0f) + isl.Id) * (0.12f + world.WindStrength * 0.14f);
            float waveYaw = windYaw + flutter;
            Vector3 bannerDir = new(MathF.Cos(waveYaw), 0f, -MathF.Sin(waveYaw));
            Vector3 bannerPos = basePos + new Vector3(0f, 3.55f, 0f) + bannerDir * 0.72f;

            if (isl.OwnerId == 0)
            {
                // Красный флаг игрока (ставится автоматически с 1-го фундамента)
                PushObject(cmd, Trs(bannerPos, waveYaw, new Vector3(1.38f, 0.85f, 0.08f)), new Vector3(0.92f, 0.12f, 0.12f));
                _cubeMesh.Draw(cmd);
                PushObject(cmd, Trs(bannerPos, waveYaw, new Vector3(0.45f, 0.22f, 0.10f)), new Vector3(0.95f, 0.90f, 0.85f));
                _cubeMesh.Draw(cmd);
            }
            else
            {
                // Чужой флаг (остров занят другим игроком)
                PushObject(cmd, Trs(bannerPos, waveYaw, new Vector3(1.38f, 0.85f, 0.08f)), new Vector3(0.62f, 0.16f, 0.08f));
                _cubeMesh.Draw(cmd);
                PushObject(cmd, Trs(bannerPos, waveYaw, new Vector3(1.10f, 0.22f, 0.10f)), new Vector3(0.14f, 0.14f, 0.16f));
                _cubeMesh.Draw(cmd);
            }
        }
    }

    private void DrawPlacedStructures(CommandBuffer cmd, WorldState world)
    {
        for (int i = 0; i < world.Structures.Count; i++)
        {
            var st = world.Structures[i];
            Vector3? tint = (world.HoldingHammer && world.TargetedStructureIdx == i)
                ? new Vector3(1.10f, 0.85f, 0.45f)
                : (st.OwnerId != 0 ? new Vector3(0.78f, 0.64f, 0.60f) : null);
            DrawStructureGeometry(cmd, st.Kind, st.Tier, st.Position, st.Yaw, st.AimYaw, st.IsOpen, world.ElapsedTime, mode: 0f, tintOverride: tint);
        }
    }

    private void DrawStructureGeometry(CommandBuffer cmd, BuildKind kind, BuildTier tier, Vector3 pos, float yaw, float aimYaw, bool isOpen, float time, float mode, Vector3? tintOverride)
    {
        Vector3 tierMain = tier switch
        {
            BuildTier.Twig => new Vector3(0.68f, 0.56f, 0.38f),
            BuildTier.Wood => new Vector3(0.45f, 0.30f, 0.18f),
            _ => new Vector3(0.42f, 0.45f, 0.49f),
        };
        Vector3 tierTrim = tier switch
        {
            BuildTier.Twig => new Vector3(0.54f, 0.44f, 0.28f),
            BuildTier.Wood => new Vector3(0.29f, 0.19f, 0.12f),
            _ => new Vector3(0.28f, 0.31f, 0.35f),
        };

        Vector3 C(Vector3 c) => tintOverride ?? c;
        float mainMode = tintOverride.HasValue && mode > 3.5f ? mode : (tier == BuildTier.Wood ? 2f : (tier == BuildTier.Stone ? 5f : 0f));

        switch (kind)
        {
            case BuildKind.Foundation:
            {
                var mainCol = C(tierMain);
                var postCol = C(tierTrim);
                PushObject(cmd, Trs(pos + new Vector3(0f, 0.24f, 0f), yaw, new Vector3(3.6f, 0.42f, 3.6f)), mainCol, mainMode);
                _cubeMesh.Draw(cmd);
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                foreach (float ox in (ReadOnlySpan<float>)[-1.55f, 1.55f])
                {
                    foreach (float oz in (ReadOnlySpan<float>)[-1.55f, 1.55f])
                    {
                        var off = new Vector3(ox * c + oz * s, -0.7f, -ox * s + oz * c);
                        PushObject(cmd, Trs(pos + off, 0f, new Vector3(0.22f, 1.0f, 0.22f)), postCol, mode);
                        _cylMesh.Draw(cmd);
                    }
                }
                break;
            }
            case BuildKind.Wall:
            {
                var mainCol = C(tierMain);
                var beamCol = C(tierTrim);
                float thick = tier == BuildTier.Twig ? 0.16f : 0.32f;
                PushObject(cmd, Trs(pos + new Vector3(0f, 0.725f, 0f), yaw, new Vector3(3.6f, 1.45f, thick)), mainCol, mainMode);
                _cubeMesh.Draw(cmd);
                PushObject(cmd, Trs(pos + new Vector3(0f, 2.075f, 0f), yaw, new Vector3(3.6f, 1.25f, thick)), mainCol, mainMode);
                _cubeMesh.Draw(cmd);
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                foreach (float ox in (ReadOnlySpan<float>)[-1.65f, 1.65f])
                {
                    PushObject(cmd, Trs(pos + new Vector3(ox * c, 1.35f, -ox * s), yaw, new Vector3(0.28f, 2.7f, 0.38f)), beamCol, mode);
                    _cubeMesh.Draw(cmd);
                }
                break;
            }
            case BuildKind.Doorway:
            {
                var mainCol = C(tierMain);
                var beamCol = C(tierTrim);
                float thick = tier == BuildTier.Twig ? 0.16f : 0.32f;
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                foreach (float ox in (ReadOnlySpan<float>)[-1.22f, 1.22f])
                {
                    PushObject(cmd, Trs(pos + new Vector3(ox * c, 1.35f, -ox * s), yaw, new Vector3(1.15f, 2.7f, thick)), mainCol, mainMode);
                    _cubeMesh.Draw(cmd);
                }
                PushObject(cmd, Trs(pos + new Vector3(0f, 2.4f, 0f), yaw, new Vector3(1.4f, 0.6f, thick + 0.04f)), beamCol, mode);
                _cubeMesh.Draw(cmd);
                break;
            }
            case BuildKind.Door:
            {
                var doorCol = C(new Vector3(0.52f, 0.33f, 0.18f));
                var knobCol = C(new Vector3(0.86f, 0.72f, 0.28f));
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                Vector3 hinge = pos + new Vector3(-0.64f * c, 1.08f, 0.64f * s);
                float doorYaw = yaw + (isOpen ? 1.48f : 0f);
                Vector3 panelCenter = hinge + new Vector3(0.64f * MathF.Cos(doorYaw), 0f, -0.64f * MathF.Sin(doorYaw));
                PushObject(cmd, Trs(panelCenter, doorYaw, new Vector3(1.30f, 2.12f, 0.14f)), doorCol, mode > 3.5f ? mode : 2f);
                _cubeMesh.Draw(cmd);
                Vector3 knobPos = hinge + new Vector3(1.10f * MathF.Cos(doorYaw), -0.05f, -1.10f * MathF.Sin(doorYaw));
                PushObject(cmd, Trs(knobPos, doorYaw, new Vector3(0.11f, 0.11f, 0.24f)), knobCol, mode);
                _cubeMesh.Draw(cmd);
                break;
            }
            case BuildKind.Ceiling:
            {
                var mainCol = C(tierMain);
                var trimCol = C(tierTrim);
                PushObject(cmd, Trs(pos + new Vector3(0f, 0.12f, 0f), yaw, new Vector3(3.6f, 0.24f, 3.6f)), mainCol, mainMode);
                _cubeMesh.Draw(cmd);
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                foreach (float oz in (ReadOnlySpan<float>)[-1.15f, 1.15f])
                {
                    var beamPos = pos + new Vector3(oz * s, -0.02f, oz * c);
                    PushObject(cmd, Trs(beamPos, yaw, new Vector3(3.55f, 0.14f, 0.20f)), trimCol, mode);
                    _cubeMesh.Draw(cmd);
                }
                break;
            }
            case BuildKind.Stairs:
            {
                var mainCol = C(tierMain);
                var trimCol = C(tierTrim);
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                const int stepCount = 8;
                for (int stp = 0; stp < stepCount; stp++)
                {
                    float lz = -1.80f + (stp + 0.5f) * (3.60f / stepCount);
                    float topY = ((stp + 1) / (float)stepCount) * 2.70f;
                    var stepPos = pos + new Vector3(lz * s, topY - 0.13f, lz * c);
                    PushObject(cmd, Trs(stepPos, yaw, new Vector3(3.18f, 0.26f, 0.48f)), mainCol, mainMode);
                    _cubeMesh.Draw(cmd);
                }
                float slope = -MathF.Atan2(2.70f, 3.60f);
                foreach (float lx in (ReadOnlySpan<float>)[-1.62f, 1.62f])
                {
                    var railMat = Matrix4x4.CreateScale(0.22f, 0.24f, 4.50f)
                                  * Matrix4x4.CreateRotationX(slope)
                                  * Matrix4x4.CreateRotationY(yaw)
                                  * Matrix4x4.CreateTranslation(pos + new Vector3(lx * c, 1.35f, -lx * s));
                    PushObject(cmd, railMat, trimCol, mode);
                    _cubeMesh.Draw(cmd);
                }
                break;
            }
            case BuildKind.Turret:
            {
                var metal = C(new Vector3(0.26f, 0.29f, 0.33f));
                var sensor = C(new Vector3(0.22f, 0.76f, 0.96f));
                PushObject(cmd, Trs(pos, 0f, new Vector3(0.75f, 1.35f, 0.75f)), metal, mode);
                _coneMesh.Draw(cmd);
                PushObject(cmd, Trs(pos + new Vector3(0f, 1.45f, 0f), aimYaw, new Vector3(0.85f, 0.52f, 1.1f)), metal, mode);
                _cubeMesh.Draw(cmd);
                var barrelDir = new Vector3(MathF.Sin(aimYaw), 0f, MathF.Cos(aimYaw));
                PushObject(cmd, Trs(pos + new Vector3(0f, 1.45f, 0f) + barrelDir * 0.8f, aimYaw, new Vector3(0.18f, 0.18f, 1.35f)), metal, mode);
                _cubeMesh.Draw(cmd);
                PushObject(cmd, Trs(pos + new Vector3(0f, 1.82f, 0f), aimYaw, new Vector3(0.26f, 0.26f, 0.26f)), sensor, mode > 3.5f ? mode : 3f);
                _sphereMesh.Draw(cmd);
                break;
            }
            case BuildKind.Workbench:
            {
                var woodCol = C(new Vector3(0.46f, 0.30f, 0.17f));
                var darkWood = C(new Vector3(0.30f, 0.19f, 0.11f));
                var blueprintCol = C(new Vector3(0.18f, 0.48f, 0.86f));
                var metalVice = C(new Vector3(0.22f, 0.40f, 0.62f));
                float c = MathF.Cos(yaw), s = MathF.Sin(yaw);
                float woodMode = mode > 3.5f ? mode : 2f;

                // Столешница и нижняя полка
                PushObject(cmd, Trs(pos + new Vector3(0f, 0.94f, 0f), yaw, new Vector3(1.76f, 0.11f, 0.92f)), woodCol, woodMode);
                _cubeMesh.Draw(cmd);
                PushObject(cmd, Trs(pos + new Vector3(0f, 0.32f, 0f), yaw, new Vector3(1.56f, 0.08f, 0.78f)), darkWood, woodMode);
                _cubeMesh.Draw(cmd);

                // 4 ножки
                foreach (float lx in (ReadOnlySpan<float>)[-0.76f, 0.76f])
                {
                    foreach (float lz in (ReadOnlySpan<float>)[-0.36f, 0.36f])
                    {
                        var lp = pos + new Vector3(lx * c + lz * s, 0.47f, -lx * s + lz * c);
                        PushObject(cmd, Trs(lp, yaw, new Vector3(0.12f, 0.94f, 0.12f)), darkWood, woodMode);
                        _cubeMesh.Draw(cmd);
                    }
                }

                // Синий чертёж на столешнице и тиски сбоку
                var bpPos = pos + new Vector3(-0.18f * c, 1.005f, 0.18f * s);
                PushObject(cmd, Trs(bpPos, yaw + 0.06f, new Vector3(0.92f, 0.02f, 0.58f)), blueprintCol, mode);
                _cubeMesh.Draw(cmd);

                var vicePos = pos + new Vector3(0.62f * c + 0.20f * s, 1.12f, -0.62f * s + 0.20f * c);
                PushObject(cmd, Trs(vicePos, yaw, new Vector3(0.26f, 0.24f, 0.28f)), metalVice, mode > 3.5f ? mode : 5f);
                _cubeMesh.Draw(cmd);

                // Ящики инструментов на нижней полке
                var boxPos = pos + new Vector3(0.25f * c, 0.48f, -0.25f * s);
                PushObject(cmd, Trs(boxPos, yaw, new Vector3(0.46f, 0.24f, 0.34f)), metalVice, mode > 3.5f ? mode : 5f);
                _cubeMesh.Draw(cmd);
                break;
            }
        }
    }

    private void DrawBots(CommandBuffer cmd, WorldState world)
    {
        foreach (var bot in world.Bots)
        {
            if (bot.Dead) continue;

            float legAngle = MathF.Sin(bot.WalkCycle) * 0.55f;
            float bob = MathF.Abs(MathF.Sin(bot.WalkCycle)) * 0.045f;
            float sw = bot.SwingTimer > 0f ? MathF.Sin(bot.SwingTimer / 0.35f * MathF.PI) : 0f;
            float flash = Math.Clamp(bot.HitFlash, 0f, 1f);
            var hitTint = new Vector3(1.0f, 0.42f, 0.32f);

            Vector3 Tint(Vector3 c) => Vector3.Lerp(c, hitTint, flash * 0.85f);

            Vector3 fwd = new(MathF.Sin(bot.Yaw), 0f, MathF.Cos(bot.Yaw));
            Vector3 right = new(MathF.Cos(bot.Yaw), 0f, -MathF.Sin(bot.Yaw));
            Vector3 up = Vector3.UnitY;

            Vector3 armor = Tint(new Vector3(0.24f, 0.36f, 0.46f));
            Vector3 plate = Tint(new Vector3(0.38f, 0.42f, 0.48f));
            Vector3 dark = Tint(new Vector3(0.14f, 0.15f, 0.18f));
            Vector3 leather = Tint(new Vector3(0.32f, 0.20f, 0.12f));
            Vector3 visor = new Vector3(0.24f, 0.84f, 1.0f);
            Vector3 steel = Tint(new Vector3(0.62f, 0.66f, 0.72f));

            Matrix4x4 PartMat(Vector3 localOff, Vector3 scale, float pitch = 0f, float roll = 0f, float yawOff = 0f)
                => Matrix4x4.CreateScale(scale)
                   * Matrix4x4.CreateRotationZ(roll)
                   * Matrix4x4.CreateRotationX(pitch)
                   * Matrix4x4.CreateRotationY(bot.Yaw + yawOff)
                   * Matrix4x4.CreateTranslation(bot.Position + right * localOff.X + up * (localOff.Y + bob) + fwd * localOff.Z);

            // Ноги (бедро + голень + сапог; _cylMesh радиус 1.0, высота 0..1)
            foreach (float side in (ReadOnlySpan<float>)[-0.15f, 0.15f])
            {
                float swing = side < 0f ? legAngle : -legAngle;
                Vector3 hip = bot.Position + right * side + up * (0.76f + bob);
                Matrix4x4 legBase = Matrix4x4.CreateRotationX(swing) * Matrix4x4.CreateRotationY(bot.Yaw) * Matrix4x4.CreateTranslation(hip);

                PushObject(cmd, Matrix4x4.CreateScale(0.095f, 0.38f, 0.095f) * Matrix4x4.CreateTranslation(0f, -0.38f, 0f) * legBase, dark);
                _cylMesh.Draw(cmd);
                PushObject(cmd, Matrix4x4.CreateScale(0.082f, 0.34f, 0.082f) * Matrix4x4.CreateTranslation(0f, -0.70f, 0f) * legBase, leather);
                _cylMesh.Draw(cmd);
                PushObject(cmd, Matrix4x4.CreateScale(0.20f, 0.13f, 0.28f) * Matrix4x4.CreateTranslation(0f, -0.69f, 0.05f) * legBase, dark, mode: 5f);
                _beveledCubeMesh.Draw(cmd);
            }

            // Пояс + пряжка + туловище + нагрудник + ранец
            float torsoPitch = sw * 0.24f;
            PushObject(cmd, PartMat(new Vector3(0f, 0.80f, 0f), new Vector3(0.56f, 0.12f, 0.35f), pitch: torsoPitch), leather, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, PartMat(new Vector3(0f, 0.80f, 0.185f), new Vector3(0.14f, 0.10f, 0.04f), pitch: torsoPitch), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);

            PushObject(cmd, PartMat(new Vector3(0f, 1.13f, 0f), new Vector3(0.54f, 0.58f, 0.32f), pitch: torsoPitch), armor);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, PartMat(new Vector3(0f, 1.18f, 0.03f), new Vector3(0.46f, 0.40f, 0.33f), pitch: torsoPitch), plate, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, PartMat(new Vector3(0f, 1.16f, -0.22f), new Vector3(0.40f, 0.46f, 0.18f), pitch: torsoPitch), leather, mode: 2f);
            _beveledCubeMesh.Draw(cmd);

            // Наплечники (_sphereMesh радиус 1.0)
            PushObject(cmd, PartMat(new Vector3(-0.33f, 1.38f, 0f), new Vector3(0.125f, 0.105f, 0.135f), pitch: torsoPitch), plate, mode: 5f);
            _sphereMesh.Draw(cmd);
            PushObject(cmd, PartMat(new Vector3(0.33f, 1.38f, 0f), new Vector3(0.125f, 0.105f, 0.135f), pitch: torsoPitch), plate, mode: 5f);
            _sphereMesh.Draw(cmd);

            // Шлем, гребень и светящийся визор стража
            PushObject(cmd, PartMat(new Vector3(0f, 1.66f, 0f), new Vector3(0.185f, 0.21f, 0.195f), pitch: torsoPitch * 0.5f), plate, mode: 5f);
            _sphereMesh.Draw(cmd);
            PushObject(cmd, PartMat(new Vector3(0f, 1.77f, 0f), new Vector3(0.205f, 0.08f, 0.205f)), steel, mode: 5f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, PartMat(new Vector3(0f, 1.66f, 0.175f), new Vector3(0.22f, 0.065f, 0.06f)), visor, mode: 3f);
            _beveledCubeMesh.Draw(cmd);

            // Левая рука
            Vector3 lShoulder = bot.Position + right * -0.35f + up * (1.36f + bob);
            Matrix4x4 lArmBase = Matrix4x4.CreateRotationX(-legAngle * 0.7f - 0.15f)
                               * Matrix4x4.CreateRotationZ(-0.14f)
                               * Matrix4x4.CreateRotationY(bot.Yaw)
                               * Matrix4x4.CreateTranslation(lShoulder);
            PushObject(cmd, Matrix4x4.CreateScale(0.072f, 0.48f, 0.072f) * Matrix4x4.CreateTranslation(0f, -0.48f, 0f) * lArmBase, dark);
            _capsuleMesh.Draw(cmd);
            PushObject(cmd, Matrix4x4.CreateScale(0.14f, 0.14f, 0.14f) * Matrix4x4.CreateTranslation(0f, -0.50f, 0f) * lArmBase, leather, mode: 2f);
            _beveledCubeMesh.Draw(cmd);

            // Правая рука + боевое копьё стража
            Vector3 rShoulder = bot.Position + right * 0.35f + up * (1.36f + bob);
            float armPitch = legAngle * 0.65f - 0.35f - sw * 1.45f;
            Matrix4x4 rArmBase = Matrix4x4.CreateRotationX(armPitch)
                               * Matrix4x4.CreateRotationZ(0.12f)
                               * Matrix4x4.CreateRotationY(bot.Yaw)
                               * Matrix4x4.CreateTranslation(rShoulder);
            PushObject(cmd, Matrix4x4.CreateScale(0.072f, 0.48f, 0.072f) * Matrix4x4.CreateTranslation(0f, -0.48f, 0f) * rArmBase, dark);
            _capsuleMesh.Draw(cmd);

            Matrix4x4 weaponHand = Matrix4x4.CreateRotationX(-MathF.PI * 0.38f)
                                 * Matrix4x4.CreateTranslation(0f, -0.50f, 0.05f)
                                 * rArmBase;
            PushObject(cmd, Matrix4x4.CreateScale(0.030f, 1.02f, 0.030f) * Matrix4x4.CreateTranslation(0f, -0.18f, 0f) * weaponHand, leather, mode: 2f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, Matrix4x4.CreateScale(0.10f, 0.32f, 0.10f) * Matrix4x4.CreateTranslation(0f, 0.86f, 0f) * weaponHand, visor, mode: 3f);
            _crystalMesh.Draw(cmd);
        }
    }

    private void DrawProjectilesAndLoot(CommandBuffer cmd, WorldState world, bool shadowPass)
    {
        foreach (var p in world.Projectiles)
        {
            if (p.IsArrow)
            {
                float yaw = MathF.Atan2(p.Velocity.X, p.Velocity.Z);
                PushObject(cmd, Trs(p.Position, yaw, new Vector3(0.06f, 0.06f, 0.75f)), new Vector3(0.68f, 0.45f, 0.22f), mode: 2f);
                _cubeMesh.Draw(cmd);
            }
            else
            {
                Vector3 boltCol = p.OwnerId == 0 ? new Vector3(0.24f, 0.86f, 1.0f) : new Vector3(1.0f, 0.36f, 0.16f);
                PushObject(cmd, Trs(p.Position, 0f, new Vector3(0.16f, 0.16f, 0.16f)), boltCol, mode: shadowPass ? 0f : 3f);
                _sphereMesh.Draw(cmd);
            }
        }

        foreach (var bag in world.LootBags)
        {
            PushObject(cmd, Trs(bag.Position + new Vector3(0f, 0.24f, 0f), 0.4f, new Vector3(0.75f, 0.46f, 0.55f)), new Vector3(0.46f, 0.32f, 0.18f), mode: 2f);
            _cubeMesh.Draw(cmd);

            float bob = 0.88f + MathF.Sin(world.ElapsedTime * 3.5f) * 0.14f;
            PushObject(cmd, Trs(bag.Position + new Vector3(0f, bob, 0f), world.ElapsedTime * 2f, new Vector3(0.22f, 0.36f, 0.22f)), new Vector3(0.98f, 0.72f, 0.22f), mode: shadowPass ? 0f : 3f);
            _crystalMesh.Draw(cmd);
        }

        foreach (var cr in world.Crates)
        {
            Vector3 crateCol = cr.Looted
                ? new Vector3(0.24f, 0.19f, 0.14f)
                : (cr.IsRivalChest ? new Vector3(0.68f, 0.48f, 0.18f) : new Vector3(0.46f, 0.33f, 0.18f));
            Vector3 trimCol = cr.IsRivalChest ? new Vector3(0.92f, 0.76f, 0.26f) : new Vector3(0.26f, 0.28f, 0.32f);

            PushObject(cmd, Trs(cr.Position + new Vector3(0f, 0.36f, 0f), cr.Yaw, new Vector3(1.10f, 0.72f, 0.76f)), crateCol, mode: 2f);
            _cubeMesh.Draw(cmd);
            PushObject(cmd, Trs(cr.Position + new Vector3(0f, 0.70f, 0f), cr.Yaw, new Vector3(1.14f, 0.10f, 0.80f)), trimCol, mode: 5f);
            _cubeMesh.Draw(cmd);

            if (!cr.Looted)
            {
                float bob = 1.15f + MathF.Sin(world.ElapsedTime * 3.0f + cr.Position.X) * 0.12f;
                Vector3 glow = cr.IsRivalChest ? new Vector3(1.0f, 0.82f, 0.22f) : new Vector3(0.32f, 0.88f, 1.0f);
                PushObject(cmd, Trs(cr.Position + new Vector3(0f, bob, 0f), world.ElapsedTime * 1.8f, new Vector3(0.18f, 0.30f, 0.18f)), glow, mode: shadowPass ? 0f : 3f);
                _crystalMesh.Draw(cmd);
            }
        }

        foreach (var bomb in world.Bombs)
        {
            float blinkFreq = 6f + (2.5f - Math.Clamp(bomb.FuseTimer, 0f, 2.5f)) * 12f;
            bool flash = MathF.Sin(world.ElapsedTime * blinkFreq) > 0f;
            PushObject(cmd, Trs(bomb.Position + new Vector3(0f, 0.12f, 0f), 0.3f, new Vector3(0.42f, 0.24f, 0.32f)), new Vector3(0.20f, 0.22f, 0.26f), mode: 5f);
            _cubeMesh.Draw(cmd);
            PushObject(cmd, Trs(bomb.Position + new Vector3(0f, 0.28f, 0f), world.ElapsedTime * 4f, new Vector3(0.16f, 0.24f, 0.16f)),
                flash ? new Vector3(1.0f, 0.34f, 0.12f) : new Vector3(0.22f, 0.88f, 1.0f), mode: shadowPass ? 0f : 3f);
            _crystalMesh.Draw(cmd);
        }
    }

    private void DrawParticles(CommandBuffer cmd, WorldState world)
    {
        for (int i = 0; i < world.Particles.Count; i++)
        {
            var p = world.Particles[i];
            float t = 1f - Math.Clamp(p.Life / p.MaxLife, 0f, 1f);
            float s = MathF.Max(0.01f, p.Scale + (p.EndScale - p.Scale) * t);
            float rot = world.ElapsedTime * 3.8f + i * 0.7f;
            float mode = p.Emissive ? 3f : 0f;

            PushObject(cmd, Trs(p.Position, rot, new Vector3(s)), p.Color, mode);
            switch (p.Kind)
            {
                case ParticleMeshKind.Cube:
                    _cubeMesh.Draw(cmd);
                    break;
                case ParticleMeshKind.Crystal:
                    _crystalMesh.Draw(cmd);
                    break;
                default:
                    _sphereMesh.Draw(cmd);
                    break;
            }
        }
    }

    private void DrawStormRain(CommandBuffer cmd, WorldState world)
    {
        float tiltZ = -world.WindDir.X * world.WindStrength * 0.28f;
        float tiltX = world.WindDir.Y * world.WindStrength * 0.28f;
        var rainCol = new Vector3(0.46f, 0.56f, 0.68f);

        for (int i = 0; i < 64; i++)
        {
            float hx = MathF.Sin(i * 12.9898f) * 43758.5453f;
            float hz = MathF.Sin(i * 78.233f) * 24634.6345f;
            float fx = (hx - MathF.Floor(hx)) * 2f - 1f;
            float fz = (hz - MathF.Floor(hz)) * 2f - 1f;

            float rx = world.PlayerPos.X + fx * 17f;
            float rz = world.PlayerPos.Z + fz * 17f;
            float phase = ((i * 0.37f + world.ElapsedTime * 1.45f) % 1f);
            float ry = world.PlayerPos.Y + 13f - phase * 18f;

            var m = Matrix4x4.CreateScale(0.018f, 0.95f, 0.018f)
                  * Matrix4x4.CreateRotationZ(tiltZ)
                  * Matrix4x4.CreateRotationX(tiltX)
                  * Matrix4x4.CreateTranslation(rx, ry, rz);
            PushObject(cmd, m, rainCol, mode: 3f);
            _cubeMesh.Draw(cmd);
        }
    }

    private void DrawFirstPersonViewmodel(CommandBuffer cmd, WorldState world)
    {
        Vector3 fwd = world.LookDirection3D;
        Vector3 right = Vector3.Normalize(Vector3.Cross(fwd, Vector3.UnitY));
        Vector3 up = Vector3.Cross(right, fwd);

        var camBasis = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X,    up.Y,    up.Z,    0f,
            -fwd.X,  -fwd.Y,  -fwd.Z,  0f,
            0f,      0f,      0f,      1f
        );

        float idleY = MathF.Sin(world.ElapsedTime * 2.0f) * 0.0040f;
        float idleX = MathF.Cos(world.ElapsedTime * 1.3f) * 0.0022f;
        float bobScale = world.InWater ? 0.45f : 1f;
        float bobX = (world.IsMoving ? MathF.Cos(world.WalkCycle) * 0.014f * bobScale : 0f) + idleX;
        float bobY = (world.IsMoving ? MathF.Sin(world.WalkCycle * 2f) * 0.016f * bobScale : 0f) + idleY;

        float equipT = Math.Clamp(world.EquipTimer / 0.24f, 0f, 1f);
        float equipDrop = equipT * equipT * 0.24f;
        float equipPitch = -equipT * 0.42f;

        float swayX = -world.LookSway.X * 0.030f;
        float swayY = world.LookSway.Y * 0.025f;
        float swayRoll = -world.LookSway.X * 0.14f;

        float swing = world.SwingTimer > 0f ? MathF.Sin(world.SwingTimer / 0.35f * MathF.PI) * 0.96f : 0f;
        float recoil = (world.HoldingBow || world.HoldingRevolver) ? Math.Clamp(world.BowCooldown / 0.45f, 0f, 1f) : 0f;
        float sprintPitch = world.IsSprinting ? -0.15f : 0f;

        Matrix4x4 Vm(Vector3 localPos, Vector3 scale, float localPitch = 0f, float localYaw = 0f, float localRoll = 0f)
            => Matrix4x4.CreateScale(scale)
               * Matrix4x4.CreateRotationZ(localRoll + swayRoll)
               * Matrix4x4.CreateRotationX(localPitch - swing + recoil * 0.28f + sprintPitch + equipPitch)
               * Matrix4x4.CreateRotationY(localYaw)
               * Matrix4x4.CreateTranslation(localPos + new Vector3(
                   bobX + swayX,
                   bobY + swayY - equipDrop - swing * 0.055f + recoil * 0.02f,
                   -swing * 0.085f + recoil * 0.06f))
               * camBasis
               * Matrix4x4.CreateTranslation(_camPos);

        void DrawFingers(Vector3 basePalmPos, float palmYaw, float palmPitch, float curlScale)
        {
            var skinCol = new Vector3(0.86f, 0.68f, 0.57f);
            // Большой палец
            PushObject(cmd, Vm(basePalmPos + new Vector3(-0.044f, 0.022f, -0.024f), new Vector3(0.015f, 0.058f, 0.015f), localPitch: palmPitch - 0.55f, localYaw: palmYaw + 0.32f, localRoll: 0.48f), skinCol);
            _capsuleMesh.Draw(cmd);

            // 4 сочленённых пальца с фалангами
            for (int f = 0; f < 4; f++)
            {
                float lat = (f - 1.5f) * 0.0185f;
                float len = 0.054f - MathF.Abs(f - 1.5f) * 0.005f;
                Vector3 knuckle = basePalmPos + new Vector3(lat, 0.018f, -0.046f);
                PushObject(cmd, Vm(knuckle, new Vector3(0.012f, len, 0.012f), localPitch: palmPitch - 0.85f * curlScale, localYaw: palmYaw), skinCol);
                _capsuleMesh.Draw(cmd);
            }
        }

        var skin = new Vector3(0.86f, 0.68f, 0.57f);
        var sleeve = new Vector3(0.18f, 0.34f, 0.46f);
        var cuff = new Vector3(0.12f, 0.22f, 0.30f);
        var wood = new Vector3(0.42f, 0.27f, 0.16f);
        var leather = new Vector3(0.28f, 0.18f, 0.11f);
        var stone = new Vector3(0.46f, 0.50f, 0.55f);
        var steel = new Vector3(0.62f, 0.66f, 0.72f);
        var brass = new Vector3(0.88f, 0.70f, 0.26f);

        // Правое скульптурное предплечье + манжета + запястье + ладонь
        PushObject(cmd, Vm(new Vector3(0.39f, -0.39f, -0.15f), new Vector3(0.056f, 0.32f, 0.056f), localPitch: -1.32f, localYaw: 0.18f), sleeve);
        _capsuleMesh.Draw(cmd);
        PushObject(cmd, Vm(new Vector3(0.34f, -0.32f, -0.39f), new Vector3(0.059f, 0.055f, 0.059f), localPitch: -1.32f, localYaw: 0.18f), cuff);
        _cylMesh.Draw(cmd);
        PushObject(cmd, Vm(new Vector3(0.32f, -0.29f, -0.44f), new Vector3(0.042f, 0.09f, 0.042f), localPitch: -1.32f, localYaw: 0.16f), skin);
        _capsuleMesh.Draw(cmd);

        if (world.HoldingNothing)
        {
            PushObject(cmd, Vm(new Vector3(0.28f, -0.24f, -0.52f), new Vector3(0.088f, 0.042f, 0.105f), localPitch: 0.10f, localYaw: 0.14f), skin);
            _beveledCubeMesh.Draw(cmd);
            DrawFingers(new Vector3(0.28f, -0.24f, -0.53f), 0.14f, 0.10f, 0.65f);
            return;
        }

        if (!world.HoldingBow)
        {
            PushObject(cmd, Vm(new Vector3(0.28f, -0.24f, -0.50f), new Vector3(0.088f, 0.058f, 0.11f), localPitch: 0.14f, localYaw: 0.15f), skin);
            _beveledCubeMesh.Draw(cmd);
            DrawFingers(new Vector3(0.28f, -0.24f, -0.51f), 0.15f, 0.14f, 1.35f);
        }

        if (world.HoldingPick)
        {
            PushObject(cmd, Vm(new Vector3(0.28f, -0.33f, -0.51f), new Vector3(0.025f, 0.46f, 0.025f), localPitch: -0.25f), wood, mode: 2f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, -0.27f, -0.52f), new Vector3(0.029f, 0.14f, 0.029f), localPitch: -0.25f), leather, mode: 2f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, 0.08f, -0.62f), new Vector3(0.075f, 0.068f, 0.072f), localPitch: -0.25f), stone, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, 0.105f, -0.625f), new Vector3(1.0f, 1.0f, 1.0f), localPitch: -0.25f, localYaw: 0.12f), steel, mode: 5f);
            _pickBladeMesh.Draw(cmd);
        }
        else if (world.HoldingPlan)
        {
            PushObject(cmd, Vm(new Vector3(-0.22f, -0.35f, -0.18f), new Vector3(0.054f, 0.30f, 0.054f), localPitch: -1.30f, localYaw: -0.24f), sleeve);
            _capsuleMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.04f, -0.22f, -0.52f), new Vector3(0.082f, 0.052f, 0.095f), localYaw: -0.18f), skin);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.18f, -0.18f, -0.54f), new Vector3(0.30f, 0.014f, 0.34f), localPitch: 0.55f, localYaw: 0.12f), new Vector3(0.16f, 0.50f, 0.90f));
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.05f, -0.24f, -0.38f), new Vector3(0.021f, 0.36f, 0.021f), localPitch: -1.02f, localYaw: 0.12f), wood, mode: 2f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.31f, -0.24f, -0.38f), new Vector3(0.021f, 0.36f, 0.021f), localPitch: -1.02f, localYaw: 0.12f), wood, mode: 2f);
            _taperCylMesh.Draw(cmd);
        }
        else if (world.HoldingHammer)
        {
            PushObject(cmd, Vm(new Vector3(0.28f, -0.31f, -0.50f), new Vector3(0.026f, 0.40f, 0.026f), localPitch: -0.22f), wood, mode: 2f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, -0.27f, -0.51f), new Vector3(0.031f, 0.13f, 0.031f), localPitch: -0.22f), leather, mode: 2f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, 0.06f, -0.59f), new Vector3(0.115f, 0.12f, 0.22f), localPitch: -0.22f), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, 0.03f, -0.45f), new Vector3(0.058f, 0.27f, 0.058f), localPitch: -1.79f), stone, mode: 5f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.28f, 0.08f, -0.71f), new Vector3(0.055f, 0.035f, 0.055f), localPitch: -1.79f), brass, mode: 5f);
            _cylMesh.Draw(cmd);
        }
        else if (world.HoldingTurret)
        {
            PushObject(cmd, Vm(new Vector3(0.22f, -0.25f, -0.58f), new Vector3(0.09f, 0.12f, 0.09f), localPitch: 0.10f), stone, mode: 5f);
            _coneMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.22f, -0.11f, -0.58f), new Vector3(0.145f, 0.092f, 0.185f), localPitch: 0.10f), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.22f, -0.11f, -0.66f), new Vector3(0.018f, 0.19f, 0.018f), localPitch: -1.47f), steel, mode: 5f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.22f, -0.04f, -0.58f), new Vector3(0.036f, 0.036f, 0.036f)), new Vector3(0.22f, 0.80f, 1.0f), mode: 3f);
            _sphereMesh.Draw(cmd);
        }
        else if (world.HoldingBow)
        {
            // Левая рука вытянута вперёд и держит изогнутый лук
            PushObject(cmd, Vm(new Vector3(-0.21f, -0.34f, -0.20f), new Vector3(0.052f, 0.30f, 0.052f), localPitch: -1.36f, localYaw: -0.32f), sleeve);
            _capsuleMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(-0.04f, -0.16f, -0.54f), new Vector3(0.082f, 0.068f, 0.095f), localYaw: -0.25f), skin);
            _beveledCubeMesh.Draw(cmd);
            DrawFingers(new Vector3(-0.04f, -0.16f, -0.55f), -0.25f, 0f, 1.25f);

            // Правая тянущая кисть
            PushObject(cmd, Vm(new Vector3(0.14f, -0.14f, -0.38f), new Vector3(0.074f, 0.052f, 0.086f), localPitch: 0.20f, localYaw: 0.25f), skin);
            _beveledCubeMesh.Draw(cmd);

            // Цельный рекурсивный лук + кожаная накладка + тетива + стрела с наконечником
            PushObject(cmd, Vm(new Vector3(-0.02f, -0.08f, -0.56f), new Vector3(1.1f, 0.92f, 1.1f), localPitch: 0.04f, localRoll: 0.08f), wood, mode: 2f);
            _bowMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(-0.02f, -0.16f, -0.56f), new Vector3(0.025f, 0.16f, 0.029f), localPitch: 0.04f, localRoll: 0.08f), leather, mode: 2f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.02f, -0.52f, -0.45f), new Vector3(0.0042f, 0.88f, 0.0042f), localPitch: 0.04f, localRoll: 0.08f), new Vector3(0.88f, 0.84f, 0.74f));
            _cylMesh.Draw(cmd);

            float pullBack = recoil * 0.10f;
            PushObject(cmd, Vm(new Vector3(0.04f, -0.06f, -0.38f + pullBack), new Vector3(0.0085f, 0.52f, 0.0085f), localPitch: -1.55f), new Vector3(0.76f, 0.62f, 0.38f), mode: 2f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.04f, -0.06f, -0.89f + pullBack), new Vector3(0.018f, 0.072f, 0.018f), localPitch: -1.55f), steel, mode: 5f);
            _coneMesh.Draw(cmd);
        }
        else if (world.HoldingBandage)
        {
            PushObject(cmd, Vm(new Vector3(0.24f, -0.24f, -0.52f), new Vector3(0.056f, 0.13f, 0.056f)), new Vector3(0.92f, 0.92f, 0.94f));
            _cylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.105f, -0.52f), new Vector3(0.068f, 0.014f, 0.022f)), new Vector3(0.88f, 0.18f, 0.18f));
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.105f, -0.52f), new Vector3(0.022f, 0.014f, 0.068f)), new Vector3(0.88f, 0.18f, 0.18f));
            _beveledCubeMesh.Draw(cmd);
        }
        else if (world.HoldingDoor)
        {
            PushObject(cmd, Vm(new Vector3(0.22f, -0.14f, -0.55f), new Vector3(0.18f, 0.28f, 0.028f), localYaw: 0.25f), wood, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.27f, -0.14f, -0.53f), new Vector3(0.025f, 0.035f, 0.045f), localYaw: 0.25f), brass, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
        }
        else if (world.HoldingBomb)
        {
            PushObject(cmd, Vm(new Vector3(0.24f, -0.16f, -0.53f), new Vector3(0.16f, 0.11f, 0.14f), localPitch: 0.18f), new Vector3(0.20f, 0.23f, 0.28f), mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.11f, -0.53f), new Vector3(0.17f, 0.026f, 0.036f), localPitch: 0.18f), leather, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.07f, -0.53f), new Vector3(0.06f, 0.09f, 0.06f), localYaw: world.ElapsedTime * 2.5f), new Vector3(0.24f, 0.88f, 1.0f), mode: 3f);
            _crystalMesh.Draw(cmd);
        }
        else if (world.HoldingRevolver)
        {
            PushObject(cmd, Vm(new Vector3(0.24f, -0.18f, -0.50f), new Vector3(0.044f, 0.13f, 0.065f), localPitch: -0.32f), wood, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.11f, -0.57f), new Vector3(0.046f, 0.062f, 0.14f)), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.095f, -0.60f), new Vector3(0.017f, 0.23f, 0.017f), localPitch: -MathF.PI * 0.5f), steel, mode: 5f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.072f, -0.80f), new Vector3(0.012f, 0.022f, 0.018f)), brass, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.24f, -0.105f, -0.53f), new Vector3(0.031f, 0.078f, 0.031f), localPitch: -MathF.PI * 0.5f), new Vector3(0.22f, 0.24f, 0.28f), mode: 5f);
            _cylMesh.Draw(cmd);
            if (world.BowCooldown > 0.28f)
            {
                PushObject(cmd, Vm(new Vector3(0.24f, -0.095f, -0.85f), new Vector3(0.052f, 0.052f, 0.052f)), new Vector3(1.0f, 0.68f, 0.22f), mode: 3f);
                _sphereMesh.Draw(cmd);
            }
        }
        else if (world.HoldingWorkbench)
        {
            PushObject(cmd, Vm(new Vector3(0.22f, -0.16f, -0.57f), new Vector3(0.22f, 0.12f, 0.14f), localYaw: 0.22f), wood, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, Vm(new Vector3(0.22f, -0.095f, -0.57f), new Vector3(0.14f, 0.015f, 0.09f), localYaw: 0.22f), new Vector3(0.18f, 0.50f, 0.88f));
            _beveledCubeMesh.Draw(cmd);
        }
    }

    private void DrawThirdPersonBody(CommandBuffer cmd, WorldState world)
    {
        float legAngle = world.IsMoving ? MathF.Sin(world.WalkCycle) * 0.5f : 0f;
        Vector3 fwd = new(MathF.Sin(world.PlayerYaw), 0f, MathF.Cos(world.PlayerYaw));
        Vector3 right = new(MathF.Cos(world.PlayerYaw), 0f, -MathF.Sin(world.PlayerYaw));

        var cloth = new Vector3(0.18f, 0.38f, 0.50f);
        var leather = new Vector3(0.34f, 0.22f, 0.14f);
        var skin = new Vector3(0.86f, 0.68f, 0.57f);
        var crate = new Vector3(0.48f, 0.34f, 0.20f);

        Matrix4x4 LegMat(float side, float swing)
            => Matrix4x4.CreateScale(0.095f, 0.72f, 0.095f)
               * Matrix4x4.CreateTranslation(0f, -0.72f, 0f)
               * Matrix4x4.CreateRotationX(swing)
               * Matrix4x4.CreateRotationY(world.PlayerYaw)
               * Matrix4x4.CreateTranslation(world.PlayerPos + right * side + new Vector3(0f, 0.76f, 0f));

        PushObject(cmd, LegMat(-0.15f, legAngle), leather);
        _capsuleMesh.Draw(cmd);
        PushObject(cmd, LegMat(0.15f, -legAngle), leather);
        _capsuleMesh.Draw(cmd);

        PushObject(cmd, Trs(world.PlayerPos + new Vector3(0f, 1.06f, 0f), world.PlayerYaw, new Vector3(0.56f, 0.68f, 0.34f)), cloth);
        _beveledCubeMesh.Draw(cmd);

        PushObject(cmd, Trs(world.PlayerPos - fwd * 0.25f + new Vector3(0f, 1.08f, 0f), world.PlayerYaw, new Vector3(0.44f, 0.50f, 0.22f)), crate, mode: 2f);
        _beveledCubeMesh.Draw(cmd);

        PushObject(cmd, Trs(world.PlayerPos + new Vector3(0f, 1.66f, 0f), world.PlayerYaw, new Vector3(0.185f, 0.205f, 0.185f)), skin);
        _sphereMesh.Draw(cmd);

        PushObject(cmd, Trs(world.PlayerPos + new Vector3(0f, 1.82f, 0f), world.PlayerYaw, new Vector3(0.205f, 0.095f, 0.205f)), leather, mode: 2f);
        _sphereMesh.Draw(cmd);
    }

    private void DrawRemyCharacter(CommandBuffer cmd, WorldState world, bool shadowPass)
        => DrawRemyCharacterAt(cmd, world, world.PlayerPos, world.PlayerYaw, shadowPass);

    private void DrawRemyCharacterAt(CommandBuffer cmd, WorldState world, Vector3 pos, float yaw, bool shadowPass)
    {
        if (_remy == null) return;

        var pipe = shadowPass ? _ctx.Pipelines.SkinnedShadow : _ctx.Pipelines.SkinnedWorld;
        _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, pipe);

        var model = _remy.CorrectionMatrix
                  * Matrix4x4.CreateScale(_remy.AutoScale)
                  * Matrix4x4.CreateRotationY(yaw)
                  * Matrix4x4.CreateTranslation(pos + new Vector3(0f, _remy.GroundOffsetY, 0f));

        foreach (var sm in _remy.SubMeshes)
        {
            PushObject(cmd, model, new Vector3(sm.TexLayer, 1f, 1f), mode: 9f);
            sm.Mesh.Draw(cmd);
        }

        if (!world.HoldingNothing)
            DrawHeldItemInHand(cmd, world, model, shadowPass);
    }

    private void DrawHeldItemInHand(CommandBuffer cmd, WorldState world, Matrix4x4 charWorldMatrix, bool shadowPass)
    {
        if (_remy == null || !_remy.TryGetBoneModelMatrix("RightHand", out var handModel))
            return;

        _ctx.Vk.CmdBindPipeline(cmd, PipelineBindPoint.Graphics, shadowPass ? _ctx.Pipelines.Shadow : _ctx.Pipelines.World);

        Matrix4x4 handWorld = handModel * charWorldMatrix;
        Vector3 wristPos = handWorld.Translation;

        Vector3 fingerPos = _remy.TryGetBoneModelMatrix("RightHandMiddle1", out var midModel)
            ? (midModel * charWorldMatrix).Translation
            : wristPos + Vector3.Normalize(new Vector3(handWorld.M21, handWorld.M22, handWorld.M23)) * 0.085f;

        Vector3 fingerDir = fingerPos - wristPos;
        float fingerLen = fingerDir.Length();
        fingerDir = fingerLen > 1e-4f ? fingerDir / fingerLen : Vector3.UnitY;

        Vector3 palmCenter = wristPos + fingerDir * MathF.Min(0.065f, MathF.Max(0.038f, fingerLen * 0.65f));

        Vector3 approxAxis = Vector3.Normalize(new Vector3(handWorld.M11, handWorld.M12, handWorld.M13));
        Vector3 gripAxis = Vector3.Cross(fingerDir, approxAxis);
        if (gripAxis.LengthSquared() < 1e-4f)
            gripAxis = Vector3.Cross(fingerDir, Vector3.UnitZ);
        gripAxis = Vector3.Normalize(gripAxis);

        if (_remy.TryGetBoneModelMatrix("RightHandThumb1", out var thumbModel))
        {
            Vector3 thumbDir = (thumbModel * charWorldMatrix).Translation - wristPos;
            if (Vector3.Dot(thumbDir, gripAxis) < 0f)
                gripAxis = -gripAxis;
        }
        Vector3 palmNormal = Vector3.Normalize(Vector3.Cross(gripAxis, fingerDir));

        var handAnchor = new Matrix4x4(
            palmNormal.X, palmNormal.Y, palmNormal.Z, 0f,
            gripAxis.X,   gripAxis.Y,   gripAxis.Z,   0f,
            fingerDir.X,  fingerDir.Y,  fingerDir.Z,  0f,
            palmCenter.X, palmCenter.Y, palmCenter.Z, 1f
        );

        Matrix4x4 H(Vector3 localPos, Vector3 scale, float pitch = 0f, float yaw = 0f, float roll = 0f)
            => Matrix4x4.CreateScale(scale)
               * Matrix4x4.CreateRotationZ(roll)
               * Matrix4x4.CreateRotationX(pitch)
               * Matrix4x4.CreateRotationY(yaw)
               * Matrix4x4.CreateTranslation(localPos)
               * handAnchor;

        var wood = new Vector3(0.42f, 0.27f, 0.16f);
        var leather = new Vector3(0.28f, 0.18f, 0.11f);
        var stone = new Vector3(0.46f, 0.50f, 0.55f);
        var steel = new Vector3(0.62f, 0.66f, 0.72f);
        var brass = new Vector3(0.88f, 0.70f, 0.26f);

        if (world.HoldingPick)
        {
            PushObject(cmd, H(new Vector3(0f, -0.14f, 0f), new Vector3(0.022f, 0.56f, 0.022f)), wood, mode: 2f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, -0.05f, 0f), new Vector3(0.027f, 0.15f, 0.027f)), leather, mode: 2f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.39f, 0f), new Vector3(0.075f, 0.068f, 0.075f)), stone, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.41f, 0f), new Vector3(1.1f, 1.1f, 1.1f), yaw: MathF.PI * 0.5f), steel, mode: 5f);
            _pickBladeMesh.Draw(cmd);
        }
        else if (world.HoldingHammer)
        {
            PushObject(cmd, H(new Vector3(0f, -0.12f, 0f), new Vector3(0.024f, 0.48f, 0.024f)), wood, mode: 2f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.34f, 0f), new Vector3(0.11f, 0.12f, 0.22f)), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.34f, 0.11f), new Vector3(0.052f, 0.22f, 0.052f), pitch: -MathF.PI * 0.5f), stone, mode: 5f);
            _cylMesh.Draw(cmd);
        }
        else if (world.HoldingBow)
        {
            PushObject(cmd, H(new Vector3(0f, 0f, 0f), new Vector3(1.25f, 1.15f, 1.25f)), wood, mode: 2f);
            _bowMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0f, 0f), new Vector3(0.024f, 0.18f, 0.028f)), leather, mode: 2f);
            _cylMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, -0.56f, 0.11f), new Vector3(0.005f, 1.12f, 0.005f)), new Vector3(0.88f, 0.84f, 0.74f));
            _cylMesh.Draw(cmd);
        }
        else if (world.HoldingRevolver)
        {
            PushObject(cmd, H(new Vector3(0f, -0.03f, 0f), new Vector3(0.042f, 0.13f, 0.058f), pitch: -0.25f), wood, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.065f, 0.065f), new Vector3(0.044f, 0.060f, 0.14f)), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.075f, 0.11f), new Vector3(0.016f, 0.24f, 0.016f), pitch: MathF.PI * 0.5f), steel, mode: 5f);
            _taperCylMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.095f, 0.32f), new Vector3(0.012f, 0.022f, 0.018f)), brass, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
        }
        else if (world.HoldingPlan)
        {
            PushObject(cmd, H(new Vector3(0f, 0.04f, 0.08f), new Vector3(0.24f, 0.018f, 0.28f), pitch: 0.45f), new Vector3(0.16f, 0.50f, 0.90f));
            _beveledCubeMesh.Draw(cmd);
        }
        else if (world.HoldingBomb)
        {
            PushObject(cmd, H(new Vector3(0f, 0.02f, 0.04f), new Vector3(0.16f, 0.11f, 0.14f)), new Vector3(0.20f, 0.23f, 0.28f), mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.09f, 0.04f), new Vector3(0.06f, 0.09f, 0.06f)), new Vector3(0.24f, 0.88f, 1.0f), mode: shadowPass ? 0f : 3f);
            _crystalMesh.Draw(cmd);
        }
        else if (world.HoldingBandage)
        {
            PushObject(cmd, H(new Vector3(0f, -0.02f, 0.02f), new Vector3(0.048f, 0.12f, 0.048f)), new Vector3(0.92f, 0.92f, 0.94f));
            _cylMesh.Draw(cmd);
        }
        else if (world.HoldingDoor)
        {
            PushObject(cmd, H(new Vector3(0f, 0.05f, 0.05f), new Vector3(0.18f, 0.28f, 0.032f)), wood, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
        }
        else if (world.HoldingTurret)
        {
            PushObject(cmd, H(new Vector3(0f, 0.04f, 0.04f), new Vector3(0.14f, 0.12f, 0.18f)), steel, mode: 5f);
            _beveledCubeMesh.Draw(cmd);
            PushObject(cmd, H(new Vector3(0f, 0.11f, 0.04f), new Vector3(0.04f, 0.04f, 0.04f)), new Vector3(0.22f, 0.80f, 1.0f), mode: shadowPass ? 0f : 3f);
            _sphereMesh.Draw(cmd);
        }
        else if (world.HoldingWorkbench)
        {
            PushObject(cmd, H(new Vector3(0f, 0.04f, 0.04f), new Vector3(0.22f, 0.12f, 0.14f)), wood, mode: 2f);
            _beveledCubeMesh.Draw(cmd);
        }
    }

    private void RebuildTerrainMeshes(WorldState world)
    {
        _ctx.Vk.DeviceWaitIdle(_ctx.Device);
        foreach (var m in _terrainMeshes) m.Dispose();
        _terrainMeshes.Clear();
        foreach (var g in _grassMeshes) g.Dispose();
        _grassMeshes.Clear();

        _terrainMeshes.Add(_ctx.UploadMesh(VulkanMeshes.BuildTerrainGrid(0f, 0f, WorldState.CenterRadius * 2.4f, 208, WorldState.GetCenterIslandHeight)));
        _grassMeshes.Add(_ctx.UploadMesh(VulkanMeshes.BuildGrassField(0f, 0f, WorldState.CenterRadius * 2.25f, 2200, 7711, WorldState.GetCenterIslandHeight, excludeCenterR: 13.5f)));

        foreach (var isl in world.Islands)
        {
            _terrainMeshes.Add(_ctx.UploadMesh(VulkanMeshes.BuildTerrainGrid(isl.Center.X, isl.Center.Z, WorldState.OuterIslandRadius * 2.4f, 96, (x, z) => WorldState.GetOuterIslandHeight(x, z, isl))));
            _grassMeshes.Add(_ctx.UploadMesh(VulkanMeshes.BuildGrassField(isl.Center.X, isl.Center.Z, WorldState.OuterIslandRadius * 2.15f, 260, 8801 + isl.Id * 37, (x, z) => WorldState.GetOuterIslandHeight(x, z, isl), excludeCenterR: 6.2f)));
        }

        _builtTopologyVersion = world.TopologyVersion;
    }

    public void Dispose()
    {
        _ctx.Vk.DeviceWaitIdle(_ctx.Device);

        foreach (var m in _terrainMeshes) m.Dispose();
        foreach (var g in _grassMeshes) g.Dispose();
        _oceanMesh.Dispose();
        _cubeMesh.Dispose();
        _cylMesh.Dispose();
        _coneMesh.Dispose();
        _pineMesh.Dispose();
        _sphereMesh.Dispose();
        _rockMesh.Dispose();
        _crystalMesh.Dispose();
        _beveledCubeMesh.Dispose();
        _capsuleMesh.Dispose();
        _taperCylMesh.Dispose();
        _bowMesh.Dispose();
        _pickBladeMesh.Dispose();
        _remy?.Dispose();

        _ctx.Dispose();
        _input.Dispose();
        _window.Dispose();
    }
}
