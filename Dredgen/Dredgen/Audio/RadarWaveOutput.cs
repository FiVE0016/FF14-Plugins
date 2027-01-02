using System.Runtime.InteropServices;

namespace LocalToolkit;

// Play runs on a worker. Each call owns a waveOut stream and a private copy of
// its PCM. No callback, GC pin, or shared mixer setting survives plugin unload.
internal static unsafe class RadarWaveOutput
{
    private const uint WaveMapper = uint.MaxValue, Done = 1, StillPlaying = 33;
    private const int BytesPerMs = 48 * 2 * sizeof(short);
    private static int liveBuffers, retainedByDriver;
    private static long liveBufferBytes;
    internal static int BufferCount => Volatile.Read(ref liveBuffers);
    internal static long BufferBytes => Volatile.Read(ref liveBufferBytes);
    internal static int DriverRetained => Volatile.Read(ref retainedByDriver);

    internal static void ApplyVolume(ReadOnlySpan<byte> pcm, Span<byte> output, int volume)
    {
        if (pcm.IsEmpty || pcm.Length % 4 != 0 || output.Length != pcm.Length || pcm.Overlaps(output))
            throw new ArgumentException("提示音需要独立的双声道 PCM 缓冲区。");
        if (volume is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(volume));
        if (volume == 0) { output.Clear(); return; }
        if (volume == 100) { pcm.CopyTo(output); return; }
        var source = MemoryMarshal.Cast<byte, short>(pcm);
        var dest = MemoryMarshal.Cast<byte, short>(output);
        for (var i = 0; i < source.Length; ++i) dest[i] = (short)(source[i] * volume / 100);
    }

    internal static void Play(byte[] pcm, int volume, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (volume == 0) return;
        using var wave = Prepared.Open(pcm, volume, token);
        wave.Submit();
        while (!wave.DonePlaying)
        {
            token.ThrowIfCancellationRequested();
            if (wave.TimedOut) throw new TimeoutException("提示音输出设备响应超时。");
            Thread.Sleep(10);
        }
    }

    // Each prepared stream is exclusively owned by a worker or by LimitWave.
    // The latter serializes the short submission against cancellation/disposal.
    internal sealed class Prepared : IDisposable
    {
        private static readonly uint Size = (uint)sizeof(WaveHeader);
        private WaveHeader* header;
        private nint handle;
        private bool prepared, submitted;
        private long deadline;
        internal bool DonePlaying => (Volatile.Read(ref header->Flags) & Done) != 0;
        internal bool TimedOut => submitted && Environment.TickCount64 >= deadline;

        private Prepared() { }

        internal static Prepared Open(byte[] pcm, int volume, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(pcm);
            if (volume is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(volume));
            var wave = new Prepared();
            try
            {
                wave.header = (WaveHeader*)NativeMemory.Alloc((nuint)Size + (nuint)pcm.Length);
                var header = wave.header;
                *header = new WaveHeader { Data = (byte*)(header + 1), Length = (uint)pcm.Length };
                Interlocked.Add(ref liveBufferBytes, Size + (long)pcm.Length);
                Interlocked.Increment(ref liveBuffers);
                ApplyVolume(pcm, new Span<byte>(header->Data, pcm.Length), volume);
                token.ThrowIfCancellationRequested();
                var format = new WaveFormat
                {
                    Tag = 1, Channels = 2, SamplesPerSec = 48000, BytesPerSec = 192000,
                    BlockAlign = 4, BitsPerSample = 16
                };
                nint device = 0;
                Check(waveOutOpen(&device, WaveMapper, &format, 0, 0, 0), "打开设备");
                wave.handle = device;
                Check(waveOutPrepareHeader(device, header, Size), "准备音频");
                wave.prepared = true;
                token.ThrowIfCancellationRequested();
                return wave;
            }
            catch
            {
                wave.Dispose();
                throw;
            }
        }

        internal void Submit()
        {
            if (!prepared || submitted || header == null) throw new InvalidOperationException("音频不可提交。");
            Check(waveOutWrite(handle, header, Size), "播放音频");
            submitted = true;
            deadline = Environment.TickCount64 + header->Length / BytesPerMs + 3000;
        }

        public void Dispose()
        {
            if (header == null) return;
            // Reset only this stream. The driver must return the header before
            // its memory can be released, including after a failed write.
            uint unprepare = 0, close = 0;
            if (prepared)
            {
                if (submitted && !DonePlaying) waveOutReset(handle);
                unprepare = waveOutUnprepareHeader(handle, header, Size);
                for (var i = 0; unprepare == StillPlaying && i < 20; ++i)
                {
                    waveOutReset(handle);
                    Thread.Sleep(5);
                    unprepare = waveOutUnprepareHeader(handle, header, Size);
                }
            }
            if (handle != 0) close = waveOutClose(handle);
            // A broken driver can refuse both unprepare and close. In that case
            // never free memory that may still be used by the device.
            if (unprepare == 0 || close == 0)
            {
                var bytes = Size + (long)header->Length;
                NativeMemory.Free(header);
                Interlocked.Add(ref liveBufferBytes, -bytes);
                Interlocked.Decrement(ref liveBuffers);
            }
            else Interlocked.Increment(ref retainedByDriver);
            header = null;
            Check(unprepare, "回收音频");
            Check(close, "关闭设备");
        }
    }

    private static void Check(uint code, string operation)
    {
        if (code != 0) throw new InvalidOperationException($"提示音{operation}失败（WinMM {code}）。");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        internal ushort Tag, Channels;
        internal uint SamplesPerSec, BytesPerSec;
        internal ushort BlockAlign, BitsPerSample, ExtraSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader
    {
        internal byte* Data;
        internal uint Length, Recorded;
        internal nuint User;
        internal uint Flags, Loops;
        internal WaveHeader* Next;
        internal nuint Reserved;
    }

    [DllImport("winmm.dll")] private static extern uint waveOutOpen(nint* device, uint id, WaveFormat* format, nuint callback, nuint instance, uint flags);
    [DllImport("winmm.dll")] private static extern uint waveOutPrepareHeader(nint device, WaveHeader* header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutWrite(nint device, WaveHeader* header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutReset(nint device);
    [DllImport("winmm.dll")] private static extern uint waveOutUnprepareHeader(nint device, WaveHeader* header, uint size);
    [DllImport("winmm.dll")] private static extern uint waveOutClose(nint device);
}

// The game may omit its own sound only after this private stream has accepted
// the replacement. Open, scale and prepare on a worker. Poll Finished and
// dispose on completion, cancellation, scene change or a rejected submission.
internal sealed class LimitWave : IDisposable
{
    private readonly object gate = new();
    private readonly CancellationToken token;
    private RadarWaveOutput.Prepared? stream;
    private bool attempted, started;

    private LimitWave(CancellationToken token) => this.token = token;

    internal static LimitWave Prepare(byte[] pcm, int volume, CancellationToken token) =>
        new(token) { stream = RadarWaveOutput.Prepared.Open(pcm, volume, token) };

    internal bool TryStart()
    {
        // Do not queue a late sound if another thread is already retiring it.
        if (!Monitor.TryEnter(gate)) return false;
        try
        {
            if (attempted || stream == null || token.IsCancellationRequested) return false;
            attempted = true;
            stream.Submit();
            started = true;
            return true;
        }
        catch (Exception) { return false; }
        finally { Monitor.Exit(gate); }
    }

    internal bool Finished
    {
        get
        {
            lock (gate)
                return stream == null || token.IsCancellationRequested ||
                    attempted && (!started || stream.DonePlaying || stream.TimedOut);
        }
    }

    public void Dispose()
    {
        RadarWaveOutput.Prepared? retiring;
        lock (gate)
        {
            retiring = stream;
            stream = null;
        }
        retiring?.Dispose();
    }
}
