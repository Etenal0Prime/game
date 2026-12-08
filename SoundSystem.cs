using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using IslandsGame.Core;
using NLayer;

namespace IslandsGame.Audio;

public sealed class SoundSystem : IDisposable
{
    private const int SampleRate = 44100;
    private const int Channels = 2;
    private const int BufferFrames = 1024;
    private const int BufferCount = 4;
    private const uint WaveMapper = 0xFFFFFFFF;
    private const uint WhdrDone = 0x00000001;
    private const uint WhdrPrepared = 0x00000002;

    private sealed class SoundClip(float[] stereoSamples)
    {
        public float[] Samples { get; } = stereoSamples;
        public int FrameCount => Samples.Length / 2;
    }

    private sealed class ActiveVoice
    {
        public SoundClip Clip = null!;
        public double FramePos;
        public float Rate = 1f;
        public float LeftGain = 1f;
        public float RightGain = 1f;
        public bool Loop;
        public bool Finished;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormatEx
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHdr
    {
        public nint lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public nint dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public nint lpNext;
        public nint reserved;
    }

    [DllImport("winmm.dll")]
    private static extern int waveOutOpen(out nint phwo, uint uDeviceId, ref WaveFormatEx pwfx, nint dwCallback, nint dwInstance, uint fdwOpen);

    [DllImport("winmm.dll")]
    private static extern int waveOutPrepareHeader(nint hwo, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutUnprepareHeader(nint hwo, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutWrite(nint hwo, nint pwh, uint cbwh);

    [DllImport("winmm.dll")]
    private static extern int waveOutReset(nint hwo);

    [DllImport("winmm.dll")]
    private static extern int waveOutClose(nint hwo);

    private readonly bool _enabled;
    private readonly nint _hWaveOut;
    private readonly GCHandle[] _pcmHandles = new GCHandle[BufferCount];
    private readonly GCHandle[] _hdrHandles = new GCHandle[BufferCount];
    private readonly short[][] _pcmBuffers = new short[BufferCount][];
    private readonly WaveHdr[] _headers = new WaveHdr[BufferCount];
    private readonly float[] _mixScratch = new float[BufferFrames * Channels];
    private readonly Thread? _audioThread;
    private volatile bool _running;

    private readonly object _voiceLock = new();
    private readonly List<ActiveVoice> _voices = [];

    private readonly List<SoundClip> _oceanClips = [];
    private readonly List<SoundClip> _underwaterClips = [];
    private readonly List<SoundClip> _seagullClips = [];
    private readonly List<SoundClip> _runClips = [];
    private readonly List<SoundClip> _punchClips = [];
    private readonly List<SoundClip> _thudClips = [];
    private readonly List<SoundClip> _hammerClips = [];
    private readonly List<SoundClip> _notifyClips = [];

    private readonly SoundClip _synthBow;
    private readonly SoundClip _synthRevolver;
    private readonly SoundClip _synthTurret;
    private readonly SoundClip _synthExplosion;
    private readonly SoundClip _synthSplash;
    private readonly SoundClip _synthJump;
    private readonly SoundClip _synthLand;
    private readonly SoundClip _synthDoor;
    private readonly SoundClip _synthBandage;
    private readonly SoundClip _synthStep;

    private ActiveVoice? _oceanVoice;
    private ActiveVoice? _underwaterVoice;
    private ActiveVoice? _runVoice;
    private float _oceanLeftSmooth;
    private float _oceanRightSmooth;
    private float _underwaterGainSmooth;
    private float _runGainSmooth;
    private float _seagullTimer = 7f;
    private float _stepTimer;
    private readonly Random _rng = new(42);
    private readonly Dictionary<SoundEventKind, float> _cooldowns = [];

    public SoundSystem()
    {
        _synthBow = SynthesizeBow();
        _synthRevolver = SynthesizeRevolver();
        _synthTurret = SynthesizeTurret();
        _synthExplosion = SynthesizeExplosion();
        _synthSplash = SynthesizeSplash();
        _synthJump = SynthesizeJump();
        _synthLand = SynthesizeLand();
        _synthDoor = SynthesizeDoor();
        _synthBandage = SynthesizeBandage();
        _synthStep = SynthesizeFootstep();

        if (!OperatingSystem.IsWindows())
            return;

        LoadSoundBank();

        var fmt = new WaveFormatEx
        {
            wFormatTag = 1,
            nChannels = Channels,
            nSamplesPerSec = SampleRate,
            wBitsPerSample = 16,
            nBlockAlign = Channels * 2,
            nAvgBytesPerSec = SampleRate * Channels * 2,
            cbSize = 0
        };

        if (waveOutOpen(out _hWaveOut, WaveMapper, ref fmt, 0, 0, 0) != 0 || _hWaveOut == 0)
            return;

        uint bufBytes = (uint)(BufferFrames * Channels * sizeof(short));
        uint hdrSize = (uint)Marshal.SizeOf<WaveHdr>();

        for (int i = 0; i < BufferCount; i++)
        {
            _pcmBuffers[i] = new short[BufferFrames * Channels];
            _pcmHandles[i] = GCHandle.Alloc(_pcmBuffers[i], GCHandleType.Pinned);
            _headers[i] = new WaveHdr
            {
                lpData = _pcmHandles[i].AddrOfPinnedObject(),
                dwBufferLength = bufBytes,
                dwFlags = 0
            };
            _hdrHandles[i] = GCHandle.Alloc(_headers[i], GCHandleType.Pinned);
            waveOutPrepareHeader(_hWaveOut, _hdrHandles[i].AddrOfPinnedObject(), hdrSize);
            // Отмечаем готовым к первой записи
            var hdrPtr = _hdrHandles[i].AddrOfPinnedObject();
            var h = Marshal.PtrToStructure<WaveHdr>(hdrPtr);
            h.dwFlags |= WhdrDone;
            Marshal.StructureToPtr(h, hdrPtr, false);
        }

        _enabled = true;
        _running = true;
        _audioThread = new Thread(AudioLoop)
        {
            IsBackground = true,
            Name = "IslandsAudioMixer",
            Priority = ThreadPriority.AboveNormal
        };
        _audioThread.Start();
    }

    private void LoadSoundBank()
    {
        string? soundDir = ResolveSoundDir();
        if (soundDir == null) return;

        var files = Directory.GetFiles(soundDir)
            .Where(f => f.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (string file in files)
        {
            string name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            SoundClip? clip = DecodeAudioFile(file);
            if (clip == null || clip.FrameCount == 0) continue;

            if (ContainsAny(name, "seagull", "gull"))
                _seagullClips.Add(clip);
            else if (ContainsAny(name, "underwater"))
                _underwaterClips.Add(clip);
            else if (ContainsAny(name, "ocean", "beach", "wave", "waves", "sea"))
                _oceanClips.Add(clip);
            else if (ContainsAny(name, "running", "footsteps", "step", "run", "walk"))
                _runClips.Add(clip);
            else if (ContainsAny(name, "punch", "knuckle", "melee"))
                _punchClips.Add(clip);
            else if (ContainsAny(name, "hammer", "steel", "pick", "stone", "metal"))
                _hammerClips.Add(clip);
            else if (ContainsAny(name, "thud", "wood", "chop"))
                _thudClips.Add(clip);
            else if (ContainsAny(name, "notification", "notify", "digital", "ui"))
                _notifyClips.Add(clip);
        }
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (string n in needles)
            if (haystack.Contains(n, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string? ResolveSoundDir()
    {
        string p1 = Path.Combine(AppContext.BaseDirectory, "sound");
        if (Directory.Exists(p1)) return p1;
        string p2 = Path.Combine(Directory.GetCurrentDirectory(), "sound");
        if (Directory.Exists(p2)) return p2;
        return null;
    }

    private static SoundClip? DecodeAudioFile(string path)
    {
        try
        {
            if (path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
            {
                using var mpeg = new MpegFile(path);
                int srcRate = mpeg.SampleRate > 0 ? mpeg.SampleRate : SampleRate;
                int srcCh = Math.Clamp(mpeg.Channels, 1, 2);
                var raw = new List<float>(srcRate * srcCh * 4);
                float[] chunk = new float[8192];
                int read;
                while ((read = mpeg.ReadSamples(chunk, 0, chunk.Length)) > 0)
                {
                    for (int i = 0; i < read; i++)
                        raw.Add(chunk[i]);
                }
                if (raw.Count == 0) return null;
                return new SoundClip(ResampleToStereo(raw.ToArray(), srcRate, srcCh));
            }
            if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                return DecodeWav(File.ReadAllBytes(path));
            }
        }
        catch { }
        return null;
    }

    private static SoundClip? DecodeWav(byte[] data)
    {
        if (data.Length < 44) return null;
        if (data[0] != 'R' || data[1] != 'I' || data[2] != 'F' || data[3] != 'F') return null;

        int pos = 12;
        ushort fmtTag = 1;
        int channels = 2;
        int rate = SampleRate;
        ushort bits = 16;
        byte[]? pcmData = null;

        while (pos + 8 <= data.Length)
        {
            uint chunkSize = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4, 4));
            int next = pos + 8 + (int)chunkSize + ((int)chunkSize & 1);
            if (pos + 8 + chunkSize > data.Length) break;

            if (data[pos] == 'f' && data[pos + 1] == 'm' && data[pos + 2] == 't' && data[pos + 3] == ' ' && chunkSize >= 16)
            {
                fmtTag = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 8, 2));
                channels = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 10, 2));
                rate = (int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 12, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos + 22, 2));
            }
            else if (data[pos] == 'd' && data[pos + 1] == 'a' && data[pos + 2] == 't' && data[pos + 3] == 'a')
            {
                pcmData = data.AsSpan(pos + 8, (int)chunkSize).ToArray();
            }
            pos = next;
        }

        if (pcmData == null || channels <= 0 || rate <= 0) return null;

        int sampleCount = pcmData.Length / Math.Max(1, bits / 8);
        float[] floats = new float[sampleCount];

        if (fmtTag == 3 && bits == 32)
        {
            for (int i = 0; i < sampleCount; i++)
                floats[i] = BitConverter.ToSingle(pcmData, i * 4);
        }
        else if (bits == 16)
        {
            for (int i = 0; i < sampleCount; i++)
                floats[i] = BinaryPrimitives.ReadInt16LittleEndian(pcmData.AsSpan(i * 2, 2)) / 32768f;
        }
        else if (bits == 8)
        {
            for (int i = 0; i < sampleCount; i++)
                floats[i] = (pcmData[i] - 128) / 128f;
        }
        else
        {
            return null;
        }

        return new SoundClip(ResampleToStereo(floats, rate, Math.Clamp(channels, 1, 2)));
    }

    private static float[] ResampleToStereo(float[] src, int srcRate, int srcChannels)
    {
        int srcFrames = src.Length / srcChannels;
        if (srcFrames <= 0) return [];

        int dstFrames = srcRate == SampleRate
            ? srcFrames
            : Math.Max(1, (int)Math.Round(srcFrames * ((double)SampleRate / srcRate)));

        float[] dst = new float[dstFrames * 2];
        double ratio = srcRate == SampleRate ? 1.0 : (double)(srcFrames - 1) / Math.Max(1, dstFrames - 1);

        for (int i = 0; i < dstFrames; i++)
        {
            double pos = srcRate == SampleRate ? i : i * ratio;
            int idx0 = Math.Clamp((int)pos, 0, srcFrames - 1);
            int idx1 = Math.Min(idx0 + 1, srcFrames - 1);
            float frac = (float)(pos - idx0);

            float l0 = src[idx0 * srcChannels];
            float l1 = src[idx1 * srcChannels];
            float r0 = srcChannels > 1 ? src[idx0 * srcChannels + 1] : l0;
            float r1 = srcChannels > 1 ? src[idx1 * srcChannels + 1] : l1;

            dst[i * 2] = l0 + (l1 - l0) * frac;
            dst[i * 2 + 1] = r0 + (r1 - r0) * frac;
        }

        return dst;
    }

    private void AudioLoop()
    {
        uint hdrSize = (uint)Marshal.SizeOf<WaveHdr>();
        while (_running)
        {
            bool submittedAny = false;
            for (int i = 0; i < BufferCount; i++)
            {
                if (!_running) break;
                nint hdrPtr = _hdrHandles[i].AddrOfPinnedObject();
                var hdr = Marshal.PtrToStructure<WaveHdr>(hdrPtr);
                if ((hdr.dwFlags & WhdrDone) != 0)
                {
                    MixBuffer(_pcmBuffers[i]);
                    hdr.dwFlags &= ~WhdrDone;
                    Marshal.StructureToPtr(hdr, hdrPtr, false);
                    waveOutWrite(_hWaveOut, hdrPtr, hdrSize);
                    submittedAny = true;
                }
            }
            if (!submittedAny)
                Thread.Sleep(4);
        }
    }

    private void MixBuffer(short[] dst)
    {
        Array.Clear(_mixScratch);

        lock (_voiceLock)
        {
            for (int v = _voices.Count - 1; v >= 0; v--)
            {
                var voice = _voices[v];
                if (voice.Finished)
                {
                    _voices.RemoveAt(v);
                    continue;
                }

                float[] samples = voice.Clip.Samples;
                int frames = voice.Clip.FrameCount;
                if (frames <= 1)
                {
                    voice.Finished = true;
                    _voices.RemoveAt(v);
                    continue;
                }

                float lg = voice.LeftGain;
                float rg = voice.RightGain;
                if (lg <= 0.0005f && rg <= 0.0005f)
                {
                    voice.FramePos = (voice.FramePos + BufferFrames * voice.Rate) % frames;
                    continue;
                }

                double pos = voice.FramePos;
                double rate = voice.Rate;

                for (int i = 0; i < BufferFrames; i++)
                {
                    int f0 = (int)pos;
                    if (f0 >= frames)
                    {
                        if (voice.Loop)
                        {
                            pos %= frames;
                            f0 = (int)pos;
                        }
                        else
                        {
                            voice.Finished = true;
                            break;
                        }
                    }

                    int f1 = f0 + 1;
                    if (f1 >= frames)
                        f1 = voice.Loop ? 0 : frames - 1;

                    float frac = (float)(pos - f0);
                    int i0 = f0 * 2;
                    int i1 = f1 * 2;

                    float sl = samples[i0] + (samples[i1] - samples[i0]) * frac;
                    float sr = samples[i0 + 1] + (samples[i1 + 1] - samples[i0 + 1]) * frac;

                    _mixScratch[i * 2] += sl * lg;
                    _mixScratch[i * 2 + 1] += sr * rg;

                    pos += rate;
                }

                if (voice.Loop && pos >= frames)
                    pos %= frames;
                voice.FramePos = pos;

                if (voice.Finished)
                    _voices.RemoveAt(v);
            }
        }

        for (int i = 0; i < _mixScratch.Length; i++)
        {
            float limited = MathF.Tanh(_mixScratch[i]);
            dst[i] = (short)Math.Clamp((int)(limited * 32760f), short.MinValue, short.MaxValue);
        }
    }

    private SoundClip? PickRandom(List<SoundClip> bank)
        => bank.Count == 0 ? null : bank[_rng.Next(bank.Count)];

    private void PlayClip(SoundClip? clip, float volume, float pitchJitter = 0f, Vector3? worldPos = null, WorldState? world = null)
    {
        if (!_enabled || clip == null) return;

        float lGain = volume;
        float rGain = volume;

        if (worldPos.HasValue && world != null)
        {
            Vector3 to = worldPos.Value - world.EyePosition;
            float dist = to.Length();
            float atten = 1f / (1f + dist * dist * 0.0045f + dist * 0.025f);
            if (atten < 0.02f) return;

            Vector3 right = new(MathF.Cos(world.CamYaw), 0f, -MathF.Sin(world.CamYaw));
            float pan = dist > 0.25f ? Math.Clamp(Vector3.Dot(right, to / dist), -0.85f, 0.85f) : 0f;
            float lPan = MathF.Sqrt(0.5f * (1f - pan));
            float rPan = MathF.Sqrt(0.5f * (1f + pan));
            lGain = volume * atten * lPan * 1.35f;
            rGain = volume * atten * rPan * 1.35f;
        }

        if (world?.InWater == true)
        {
            lGain *= 0.45f;
            rGain *= 0.45f;
        }

        float rate = 1f + ((_rng.NextSingle() * 2f - 1f) * pitchJitter);

        lock (_voiceLock)
        {
            if (_voices.Count >= 40)
            {
                for (int i = 0; i < _voices.Count; i++)
                {
                    if (!_voices[i].Loop)
                    {
                        _voices.RemoveAt(i);
                        break;
                    }
                }
            }

            _voices.Add(new ActiveVoice
            {
                Clip = clip,
                FramePos = 0,
                Rate = Math.Clamp(rate, 0.6f, 1.5f),
                LeftGain = lGain,
                RightGain = rGain,
                Loop = false
            });
        }
    }

    private ActiveVoice? EnsureLoopVoice(ActiveVoice? current, SoundClip? clip)
    {
        if (current != null || clip == null) return current;
        var v = new ActiveVoice
        {
            Clip = clip,
            FramePos = 0,
            Rate = 1f,
            LeftGain = 0f,
            RightGain = 0f,
            Loop = true
        };
        lock (_voiceLock)
            _voices.Add(v);
        return v;
    }

    public void Update(WorldState world, float dt)
    {
        if (!_enabled)
        {
            world.PendingSounds.Clear();
            return;
        }

        // Одноразовые события геймплея
        for (int i = 0; i < world.PendingSounds.Count; i++)
        {
            var ev = world.PendingSounds[i];
            if (_cooldowns.TryGetValue(ev.Kind, out float last) && world.ElapsedTime - last < 0.055f)
                continue;
            _cooldowns[ev.Kind] = world.ElapsedTime;

            float g = ev.Gain;
            switch (ev.Kind)
            {
                case SoundEventKind.Punch:
                    PlayClip(PickRandom(_punchClips) ?? PickRandom(_thudClips), 0.78f * g, 0.08f, ev.WorldPos, world);
                    break;
                case SoundEventKind.WoodHit:
                    PlayClip(PickRandom(_thudClips) ?? PickRandom(_punchClips), 0.80f * g, 0.09f, ev.WorldPos, world);
                    break;
                case SoundEventKind.StoneHit:
                    PlayClip(PickRandom(_hammerClips) ?? PickRandom(_thudClips), 0.76f * g, 0.10f, ev.WorldPos, world);
                    break;
                case SoundEventKind.Notify:
                    PlayClip(PickRandom(_notifyClips), 0.52f * g, 0.02f);
                    break;
                case SoundEventKind.BowShoot:
                    PlayClip(_synthBow, 0.65f * g, 0.06f, ev.WorldPos, world);
                    break;
                case SoundEventKind.RevolverShoot:
                    PlayClip(_synthRevolver, 0.82f * g, 0.05f, ev.WorldPos, world);
                    break;
                case SoundEventKind.TurretShoot:
                    PlayClip(_synthTurret, 0.56f * g, 0.07f, ev.WorldPos, world);
                    break;
                case SoundEventKind.Explosion:
                    PlayClip(_synthExplosion, 0.95f * g, 0.06f, ev.WorldPos, world);
                    PlayClip(PickRandom(_thudClips), 0.65f * g, 0.15f, ev.WorldPos, world);
                    break;
                case SoundEventKind.Splash:
                    PlayClip(_synthSplash, 0.62f * g, 0.10f, ev.WorldPos, world);
                    break;
                case SoundEventKind.Jump:
                    PlayClip(_synthJump, 0.36f * g, 0.06f);
                    break;
                case SoundEventKind.Land:
                    PlayClip(PickRandom(_thudClips) ?? _synthLand, 0.38f * g, 0.08f);
                    break;
                case SoundEventKind.DoorToggle:
                    PlayClip(_synthDoor, 0.58f * g, 0.05f, ev.WorldPos, world);
                    break;
                case SoundEventKind.BuildPlace:
                    PlayClip(PickRandom(_thudClips) ?? _synthLand, 0.62f * g, 0.08f, ev.WorldPos, world);
                    break;
                case SoundEventKind.BandageUse:
                    PlayClip(_synthBandage, 0.55f * g, 0.04f);
                    break;
                case SoundEventKind.Footstep:
                    PlayClip(_synthStep, 0.24f * g, 0.12f);
                    break;
            }
        }
        world.PendingSounds.Clear();

        float blend = 1f - MathF.Exp(-6.5f * dt);

        // Вычисляем расстояние до ближайшего берега и направление к морю для реалистичного затухания прибоя в глубине острова
        float minWaterDist = 999f;
        Vector3 nearestWaterDir = Vector3.Zero;
        ReadOnlySpan<float> sampleRadii = [4f, 10f, 18f, 28f, 40f, 54f, 70f];
        if (world.GetTerrainHeight(world.PlayerPos.X, world.PlayerPos.Z) < 0.25f)
        {
            minWaterDist = 0f;
        }
        else
        {
            for (int rIdx = 0; rIdx < sampleRadii.Length && minWaterDist > 900f; rIdx++)
            {
                float rad = sampleRadii[rIdx];
                for (int d = 0; d < 12; d++)
                {
                    float a = d * (MathF.Tau / 12f);
                    float dx = MathF.Cos(a);
                    float dz = MathF.Sin(a);
                    float sx = world.PlayerPos.X + dx * rad;
                    float sz = world.PlayerPos.Z + dz * rad;
                    if (world.GetTerrainHeight(sx, sz) < 0.25f)
                    {
                        minWaterDist = rad;
                        nearestWaterDir = new Vector3(dx, 0f, dz);
                        break;
                    }
                }
            }
        }

        static float SmoothStep(float e0, float e1, float x)
        {
            float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
            return t * t * (3f - 2f * t);
        }

        float distAtten = 1f - SmoothStep(8f, 62f, minWaterDist);
        float elevAtten = 1f - SmoothStep(4.5f, 16f, MathF.Max(0f, world.PlayerPos.Y));
        float shoreFactor = distAtten * elevAtten;

        // 1. Фоновый шум океана (слышен у берега/мостов, полностью затихает в глубине суши)
        _oceanVoice = EnsureLoopVoice(_oceanVoice, PickRandom(_oceanClips));
        if (_oceanVoice != null)
        {
            float targetBase = world.InWater
                ? 0.06f
                : Math.Clamp(0.24f + world.WindStrength * 0.22f, 0.20f, 0.54f) * shoreFactor;

            float targetL = targetBase;
            float targetR = targetBase;
            if (!world.InWater && minWaterDist > 0.5f && nearestWaterDir.LengthSquared() > 0.5f && shoreFactor > 0.01f)
            {
                Vector3 right = new(MathF.Cos(world.CamYaw), 0f, -MathF.Sin(world.CamYaw));
                float pan = Math.Clamp(Vector3.Dot(right, nearestWaterDir), -0.72f, 0.72f) * SmoothStep(4f, 22f, minWaterDist);
                targetL = targetBase * MathF.Sqrt(1f - pan * 0.7f);
                targetR = targetBase * MathF.Sqrt(1f + pan * 0.7f);
            }

            _oceanLeftSmooth += (targetL - _oceanLeftSmooth) * blend;
            _oceanRightSmooth += (targetR - _oceanRightSmooth) * blend;
            lock (_voiceLock)
            {
                _oceanVoice.LeftGain = _oceanLeftSmooth;
                _oceanVoice.RightGain = _oceanRightSmooth;
            }
        }

        // 2. Подводный гул
        _underwaterVoice = EnsureLoopVoice(_underwaterVoice, PickRandom(_underwaterClips));
        if (_underwaterVoice != null)
        {
            float targetUw = world.InWater ? 0.58f : 0f;
            _underwaterGainSmooth += (targetUw - _underwaterGainSmooth) * blend;
            lock (_voiceLock)
            {
                _underwaterVoice.LeftGain = _underwaterGainSmooth;
                _underwaterVoice.RightGain = _underwaterGainSmooth;
            }
        }

        // 3. Шаги и бег по суше (настоящий MP3-луп + fallback шаги)
        bool shouldStep = !world.UiOpen && !world.OverviewCamera && world.IsMoving && world.OnGround && !world.InWater;
        _runVoice = EnsureLoopVoice(_runVoice, PickRandom(_runClips));
        if (_runVoice != null)
        {
            float targetRun = shouldStep ? (world.IsSprinting ? 0.55f : 0.36f) : 0f;
            _runGainSmooth += (targetRun - _runGainSmooth) * MathF.Min(1f, dt * 14f);
            lock (_voiceLock)
            {
                _runVoice.LeftGain = _runGainSmooth;
                _runVoice.RightGain = _runGainSmooth;
                _runVoice.Rate = world.IsSprinting ? 1.18f : 0.94f;
            }
        }
        else if (shouldStep)
        {
            _stepTimer -= dt * (world.IsSprinting ? 1.55f : 1.0f);
            if (_stepTimer <= 0f)
            {
                _stepTimer = 0.42f;
                PlayClip(_synthStep, world.IsSprinting ? 0.32f : 0.22f, 0.12f);
            }
        }

        // 4. Чайки у побережья со случайным стерео-панорамированием
        if (_seagullClips.Count > 0 && !world.InWater && shoreFactor > 0.12f)
        {
            _seagullTimer -= dt;
            if (_seagullTimer <= 0f)
            {
                _seagullTimer = 13f + _rng.NextSingle() * 15f;
                float a = _rng.NextSingle() * MathF.Tau;
                Vector3 gullPos = world.EyePosition + new Vector3(MathF.Cos(a) * 18f, 9f, MathF.Sin(a) * 18f);
                PlayClip(PickRandom(_seagullClips), 0.34f * Math.Clamp(shoreFactor + 0.2f, 0f, 1f), 0.08f, gullPos, world);
            }
        }
    }

    // ==================== ПРОЦЕДУРНЫЕ SFX (для событий без отдельных .mp3) ====================

    private static SoundClip MakeMonoClip(float durationSec, Func<float, float, float> sampleFn)
    {
        int frames = Math.Max(1, (int)(SampleRate * durationSec));
        float[] stereo = new float[frames * 2];
        uint rng = 0x9E3779B9u;
        for (int i = 0; i < frames; i++)
        {
            rng ^= rng << 13;
            rng ^= rng >> 17;
            rng ^= rng << 5;
            float noise = ((rng & 0xFFFF) / 32768f) - 1f;
            float t = (float)i / SampleRate;
            float v = sampleFn(t, noise);
            stereo[i * 2] = v;
            stereo[i * 2 + 1] = v;
        }
        return new SoundClip(stereo);
    }

    private static SoundClip SynthesizeBow() => MakeMonoClip(0.26f, (t, n) =>
    {
        float env = MathF.Exp(-t * 16f);
        float twang = MathF.Sin(MathF.Tau * (165f - t * 210f) * t) * 0.65f;
        float whoosh = n * MathF.Exp(-t * 28f) * 0.45f;
        return (twang + whoosh) * env;
    });

    private static SoundClip SynthesizeRevolver() => MakeMonoClip(0.34f, (t, n) =>
    {
        float crack = n * MathF.Exp(-t * 36f) * 0.95f;
        float punch = MathF.Sin(MathF.Tau * (180f * MathF.Exp(-t * 18f) + 55f) * t) * MathF.Exp(-t * 19f) * 0.85f;
        float tail = n * MathF.Exp(-t * 9f) * 0.25f;
        return MathF.Tanh((crack + punch + tail) * 1.4f);
    });

    private static SoundClip SynthesizeTurret() => MakeMonoClip(0.20f, (t, n) =>
    {
        float freq = 520f * MathF.Exp(-t * 16f) + 140f;
        float zap = MathF.Sin(MathF.Tau * freq * t) * MathF.Exp(-t * 20f) * 0.6f;
        float snap = n * MathF.Exp(-t * 42f) * 0.5f;
        return zap + snap;
    });

    private static SoundClip SynthesizeExplosion() => MakeMonoClip(0.95f, (t, n) =>
    {
        float boomFreq = 95f * MathF.Exp(-t * 5.5f) + 32f;
        float sub = MathF.Sin(MathF.Tau * boomFreq * t) * MathF.Exp(-t * 3.8f) * 0.9f;
        float rumble = n * MathF.Exp(-t * 3.2f) * 0.85f;
        float crack = n * MathF.Exp(-t * 28f) * 0.7f;
        return MathF.Tanh((sub + rumble + crack) * 1.3f);
    });

    private static SoundClip SynthesizeSplash() => MakeMonoClip(0.45f, (t, n) =>
    {
        float env = MathF.Sin(MathF.Min(1f, t / 0.04f) * MathF.PI * 0.5f) * MathF.Exp(-t * 7.5f);
        float drop = MathF.Sin(MathF.Tau * (380f - t * 520f) * t) * MathF.Exp(-t * 18f) * 0.25f;
        return (n * 0.65f + drop) * env;
    });

    private static SoundClip SynthesizeJump() => MakeMonoClip(0.14f, (t, n) =>
    {
        float thump = MathF.Sin(MathF.Tau * (110f + t * 240f) * t) * MathF.Exp(-t * 26f) * 0.45f;
        return (thump + n * MathF.Exp(-t * 38f) * 0.25f);
    });

    private static SoundClip SynthesizeLand() => MakeMonoClip(0.16f, (t, n) =>
    {
        float thump = MathF.Sin(MathF.Tau * (95f * MathF.Exp(-t * 12f) + 42f) * t) * MathF.Exp(-t * 24f) * 0.7f;
        return thump + n * MathF.Exp(-t * 34f) * 0.35f;
    });

    private static SoundClip SynthesizeDoor() => MakeMonoClip(0.22f, (t, n) =>
    {
        float wood = MathF.Sin(MathF.Tau * (140f + MathF.Sin(t * 40f) * 28f) * t) * MathF.Exp(-t * 14f) * 0.55f;
        float latch = n * MathF.Exp(-t * 45f) * 0.45f;
        return wood + latch;
    });

    private static SoundClip SynthesizeBandage() => MakeMonoClip(0.28f, (t, n) =>
    {
        float env = MathF.Sin(Math.Clamp(t / 0.28f, 0f, 1f) * MathF.PI);
        return n * env * 0.35f;
    });

    private static SoundClip SynthesizeFootstep() => MakeMonoClip(0.11f, (t, n) =>
    {
        float thump = MathF.Sin(MathF.Tau * 88f * t) * MathF.Exp(-t * 36f) * 0.55f;
        return thump + n * MathF.Exp(-t * 44f) * 0.35f;
    });

    public void Dispose()
    {
        if (!_enabled) return;
        _running = false;
        _audioThread?.Join(500);

        waveOutReset(_hWaveOut);
        uint hdrSize = (uint)Marshal.SizeOf<WaveHdr>();
        for (int i = 0; i < BufferCount; i++)
        {
            if (_hdrHandles[i].IsAllocated)
            {
                nint hdrPtr = _hdrHandles[i].AddrOfPinnedObject();
                var hdr = Marshal.PtrToStructure<WaveHdr>(hdrPtr);
                if ((hdr.dwFlags & WhdrPrepared) != 0)
                    waveOutUnprepareHeader(_hWaveOut, hdrPtr, hdrSize);
                _hdrHandles[i].Free();
            }
            if (_pcmHandles[i].IsAllocated)
                _pcmHandles[i].Free();
        }
        waveOutClose(_hWaveOut);
    }
}
