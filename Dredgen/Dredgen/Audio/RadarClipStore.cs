using System.Diagnostics;
using System.Security.Cryptography;

namespace LocalToolkit;

// The original path is used only during import. Stored identifiers come from
// decoded data, never from a config-provided path or a user's filename.
internal sealed class RadarClipStore(string root)
{
    internal string? PackPath { get; init; }
    internal bool HasPack => File.Exists(PackPath);
    internal const int Rate = 48_000, Frame = 4, MaxSeconds = 30;
    internal const int MaxBytes = Rate * Frame * MaxSeconds;
    private const int MaxInput = 32 * 1024 * 1024;
    private static string Digest(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));

    private string PathFor(string id)
    {
        if (id is not { Length: 64 } || !id.All(char.IsAsciiHexDigit))
            throw new InvalidDataException("音效编号无效，请重新导入。");
        return Path.Combine(root, id + ".pcm");
    }

    private static string Decoder()
    {
        // Only use installed programs, never search the game, plugin, download
        // or source file's directory for an executable.
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles,
                     Environment.SpecialFolder.ProgramFilesX86 })
        {
            var path = Environment.GetFolderPath(folder);
            if (!Path.IsPathFullyQualified(path)) continue;
            foreach (var sub in new[] { @"ffmpeg\bin", "FormatFactory", @"FormatFactory\FFModules" })
            {
                var exe = Path.Combine(path, sub, "ffmpeg.exe");
                if (File.Exists(exe)) return exe;
            }
        }
        throw new FileNotFoundException("未找到解码器。请安装格式工厂，或将 FFmpeg 安装到 Program Files 下的 ffmpeg\\bin。");
    }

    internal static string Format(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".wav" => "wav", ".mp3" => "mp3", ".flac" => "flac", ".ogg" => "ogg",
        _ => throw new InvalidDataException("请选择 WAV、MP3、OGG 或 FLAC 文件。")
    };

    // Never pass a selected path to a shell or the demuxer. Pin the format and
    // the pipe protocol, cap both input and decoded output, and bound CPU time.
    internal static async Task<byte[]> DecodeAsync(string path, CancellationToken cancel)
    {
        var format = Format(path);
        cancel.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
            throw new InvalidDataException("请选择本机磁盘上的音效文件。");
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length is <= 0 or > MaxInput) throw new InvalidDataException("音效文件为空或大于 32 MiB。");
        var exe = Decoder();
        var start = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-hide_banner", "-v", "error", "-xerror", "-nostdin", "-max_alloc", "67108864",
            "-protocol_whitelist", "pipe", "-threads", "1", "-f", format, "-i", "pipe:0",
            "-map", "0:a:0", "-vn", "-sn", "-dn", "-t", "30.1", "-ar", "48000", "-ac", "2",
            "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("无法启动本地解码器。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (Exception) { /* The process may have just exited. */ }
        }
        using var abort = token.Register(Stop);
        async Task Send()
        {
            await using var stdin = process.StandardInput.BaseStream;
            try { await input.CopyToAsync(stdin, token).ConfigureAwait(false); }
            catch (IOException) { /* Bad/overlength input can close the pipe first. Check output and exit code. */ }
        }
        async Task<byte[]> Read()
        {
            using var data = new MemoryStream();
            var buffer = new byte[65536];
            while (true)
            {
                var n = await process.StandardOutput.BaseStream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (n == 0) break;
                if (data.Length + n > MaxBytes) { Stop(); throw new InvalidDataException("音效超过 30 秒，请裁剪后再导入。"); }
                data.Write(buffer, 0, n);
            }
            return data.ToArray();
        }
        try
        {
            var audio = Read();
            await Task.WhenAll(audio, Send(), process.StandardError.BaseStream.CopyToAsync(Stream.Null, token),
                process.WaitForExitAsync(token)).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var pcm = await audio.ConfigureAwait(false);
            if (process.ExitCode != 0 || pcm.Length == 0 || pcm.Length % Frame != 0)
                throw new InvalidDataException("音效解码失败，请检查文件内容和扩展名。");
            return pcm;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new InvalidDataException("音效解码超时，请换用较短的文件。");
        }
        finally { Stop(); }
    }

    internal readonly record struct Clip(string Id, string Name, byte[] Pcm);

    internal async Task<Clip> ImportAsync(string path, CancellationToken cancel)
    {
        var pcm = await DecodeAsync(path, cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        var id = Digest(pcm);
        var final = PathFor(id);
        Directory.CreateDirectory(root);
        if (File.Exists(final))
        {
            // Only reuse an intact copy. A re-import can repair corrupt cache data.
            try { return new(id, Path.GetFileName(path), ReadLocal(id)); }
            catch (InvalidDataException) { }
        }
        var temp = Path.Combine(root, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, pcm, cancel).ConfigureAwait(false);
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, final, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return new(id, Path.GetFileName(path), pcm);
    }

    internal byte[] ReadClip(string id)
    {
        if (PackPath == null || SoundPack.Find(id) is not { } entry) return ReadLocal(id);
        try
        {
            using var source = File.OpenRead(PackPath);
            if (entry.Size is <= 0 or > MaxBytes || entry.Size % Frame != 0 ||
                entry.Offset < 0 || source.Length - entry.Offset < entry.Size)
                throw new InvalidDataException("默认音效包不完整。");
            source.Position = entry.Offset;
            var pcm = new byte[entry.Size];
            source.ReadExactly(pcm);
            if (Digest(pcm) != id) throw new InvalidDataException("默认音效包校验失败。");
            return pcm;
        }
        catch (Exception e) when ((e is IOException or InvalidDataException or UnauthorizedAccessException) &&
            File.Exists(PathFor(id)))
        {
            // A separately imported, identical clip is still usable.
            return ReadLocal(id);
        }
    }

    private byte[] ReadLocal(string id)
    {
        using var f = File.OpenRead(PathFor(id));
        if (f.Length is <= 0 or > MaxBytes || f.Length % Frame != 0)
            throw new InvalidDataException("音效副本长度异常，请重新导入。");
        var data = new byte[(int)f.Length];
        f.ReadExactly(data);
        if (Digest(data) != id) throw new InvalidDataException("音效副本损坏，请重新导入。");
        return data;
    }
}
