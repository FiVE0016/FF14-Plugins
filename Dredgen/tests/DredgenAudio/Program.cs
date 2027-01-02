using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LocalToolkit;

var output = args.Length == 1 ? args[0] : Environment.GetEnvironmentVariable("DREDGEN_AUDIO_TEST_ROOT");
if (string.IsNullOrWhiteSpace(output) || !Path.IsPathFullyQualified(output))
    throw new ArgumentException("Pass the absolute path of a scratch directory as the only argument.");
var test = Directory.CreateDirectory(Path.Combine(output, $"run-{Guid.NewGuid():N}")).FullName;
var cache = Path.Combine(test, "缓存");
var store = new RadarClipStore(cache);
var ffmpeg = new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
    .SelectMany(folder => new[] { @"ffmpeg\bin", "FormatFactory", @"FormatFactory\FFModules" }
        .Select(sub => Path.Combine(Environment.GetFolderPath(folder), sub, "ffmpeg.exe")))
    .FirstOrDefault(File.Exists) ?? throw new FileNotFoundException("FFmpeg or FormatFactory is required to create the fixtures.");
var passed = 0;
var failures = new List<string>();
void Check(bool ok, string message)
{
    if (ok) ++passed;
    else failures.Add(message);
}

var packFile = Path.Combine(AppContext.BaseDirectory, SoundPack.FileName);
var bundled = new RadarClipStore(cache) { PackPath = packFile };
Check(SoundPack.Entries.GroupBy(e => e.Group).Select(g => g.Count()).SequenceEqual([11, 9, 10, 3]), "four groups");
Check(!store.HasPack, "no pack path hides the picker");
if (File.Exists(packFile))
{
    Check(bundled.HasPack, "optional pack is available");
    var offset = 0;
    foreach (var entry in SoundPack.Entries)
    {
        var audio = bundled.ReadClip(entry.Id);
        Check(entry.Offset == offset && entry.Size == audio.Length && audio.Length % 4 == 0 &&
            audio.Length <= RadarClipStore.MaxBytes && audio.Any(b => b != 0) &&
            Convert.ToHexStringLower(SHA256.HashData(audio)) == entry.Id, "verified PCM for " + entry.Label);
        offset += entry.Size;
    }
    Check(new FileInfo(packFile).Length == offset && !Directory.Exists(cache), "no trailing data or import side effects");
    Console.WriteLine("Verified all optional sound pack entries.");
}
else
{
    Check(!bundled.HasPack && !Directory.Exists(cache), "no optional pack or import side effects");
    Console.WriteLine("Running without the optional sound pack.");
}
var sample = SoundPack.Entries[0];
var damaged = Path.Combine(test, "损坏的音效包.dpack");
var damagedStore = new RadarClipStore(cache) { PackPath = damaged };
Check(!damagedStore.HasPack, "missing companion file hides the picker");
await Reject<FileNotFoundException>(() => Task.Run(() => damagedStore.ReadClip(sample.Id)), "missing default pack");
File.WriteAllBytes(damaged, [0,0,0,0]);
await Reject<InvalidDataException>(() => Task.Run(() => damagedStore.ReadClip(sample.Id)), "truncated pack");
File.WriteAllBytes(damaged, new byte[sample.Size]);
await Reject<InvalidDataException>(() => Task.Run(() => damagedStore.ReadClip(sample.Id)), "corrupt pack");

async Task Reject<T>(Func<Task> attempt, string message) where T : Exception
{
    try { await attempt(); Check(false, message + " was accepted"); }
    catch (T) { Check(true, message); }
    catch (Exception ex) { Check(false, $"{message}: expected {typeof(T).Name}, got {ex.GetType().Name}"); }
}

async Task<string> Run(params string[] args)
{
    var info = new ProcessStartInfo(ffmpeg)
    {
        UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
        WorkingDirectory = test, RedirectStandardError = true, RedirectStandardOutput = true
    };
    foreach (var arg in new[] { "-hide_banner", "-nostdin", "-n", "-v", "error" }.Concat(args))
        info.ArgumentList.Add(arg);
    using var child = Process.Start(info) ?? throw new IOException("FFmpeg did not start");
    var error = child.StandardError.ReadToEndAsync();
    var text = child.StandardOutput.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    try { await child.WaitForExitAsync(timeout.Token); }
    catch (OperationCanceledException) { child.Kill(); throw; }
    if (child.ExitCode != 0) throw new IOException("Fixture encoding failed: " + await error);
    return await text;
}

// Two non-overlapping numerical test pulses. Verify the decoded interleaved
// channels and sample times without opening an audio device or playing anything.
const int rate = 48_000;
var pcm = new short[rate * 2 / 2];
for (var i = 0; i < pcm.Length / 2; ++i)
{
    if (i is >= 960 and < 9600) pcm[i * 2] = (short)(9000 * Math.Sin(i * .065));
    if (i is >= 11520 and < 21600) pcm[i * 2 + 1] = (short)(12000 * Math.Sin(i * .077));
}
var original = MemoryMarshal.AsBytes(pcm.AsSpan()).ToArray();
File.WriteAllBytes(Path.Combine(test, "input.raw"), original);
int Peak(byte[] bytes, int channel, int ms)
{
    var samples = MemoryMarshal.Cast<byte, short>(bytes);
    var peak = 0;
    for (var i = ms * 48 * 2 + channel; i < (ms + 60) * 48 * 2 && i < samples.Length; i += 2)
        peak = Math.Max(peak, Math.Abs((int)samples[i]));
    return peak;
}

var encoders = await Run("-encoders");
var formats = new List<(string Name, string Codec, int Rate, int Channels)>
{
    ("立体声 PCM [01] # % & ; ' 💠.WAV", "pcm_s16le", 48000, 2),
    ("单声道浮点.wav", "pcm_f32le", 22050, 1),
    ("提示.24bit.Wav", "pcm_s24le", 44100, 2),
    ("带空格 的声音.MP3", "libmp3lame", 44100, 2),
    ("回声 #2.ogg", "libvorbis", 44100, 2),
    ("无损.FLaC", "flac", 48000, 2)
};
if (encoders.Contains("libopus", StringComparison.Ordinal))
    formats.Add(("锁定-Opus.OGG", "libopus", 48000, 2));
var files = new Dictionary<string, string>();
foreach (var (name, encoder, hz, channels) in formats)
{
    // The generated test input never goes through a shell, even for names
    // containing percent, apostrophes, semicolons or non-BMP characters.
    var filename = encoder + Path.GetExtension(name).ToLowerInvariant();
    await Run("-f", "s16le", "-ar", "48000", "-ac", "2", "-i", "input.raw",
        "-c:a", encoder, "-ar", hz.ToString(), "-ac", channels.ToString(), filename);
    var file = files[encoder] = Path.Combine(test, name);
    File.Copy(Path.Combine(test, filename), file);
    var clip = await store.ImportAsync(file, default);
    var bytes = clip.Pcm;
    Check(clip.Name == name, encoder + " exact filename");
    Check(clip.Id == Convert.ToHexStringLower(SHA256.HashData(bytes)), encoder + " decoded content id");
    Check(store.ReadClip(clip.Id).SequenceEqual(bytes), encoder + " cache round trip");
    Check(bytes.Length % 4 == 0 && Math.Abs(bytes.Length - original.Length) <= 50 * 48 * 4, encoder + " 48k stereo duration");
    Check(Peak(bytes, 0, 80) > 4000 && Peak(bytes, 1, 310) > 4000, encoder + " nonempty decoded pulses");
    if (channels == 1)
        Check(Peak(bytes, 0, 80) == Peak(bytes, 1, 80) && Peak(bytes, 0, 310) == Peak(bytes, 1, 310),
            encoder + " mono expanded to both channels");
    else
        Check(Peak(bytes, 1, 80) < 1500 && Peak(bytes, 0, 310) < 1500, encoder + " separate L/R");
    if (encoder is "pcm_s16le" or "flac") Check(bytes.SequenceEqual(original), encoder + " lossless");
    var header = Path.Combine(test, "header-" + filename);
    File.WriteAllBytes(header, File.ReadAllBytes(file)[..11]);
    await Reject<InvalidDataException>(() => store.ImportAsync(header, default), encoder + " truncated header");
    Console.WriteLine($"{encoder} {hz}Hz x{channels} -> {bytes.Length / 192d:0.##}ms");
}

var source = files["pcm_s16le"];
var first = await store.ImportAsync(source, default);
var noPack = new RadarClipStore(cache) { PackPath = Path.Combine(test, "absent.dpack") };
Check(!noPack.HasPack && noPack.ReadClip(first.Id).SequenceEqual(first.Pcm),
    "imported clips remain available when the optional pack is absent");
var stored = Path.Combine(cache, first.Id + ".pcm");
var count = Directory.GetFiles(cache).Length;
var written = File.GetLastWriteTimeUtc(stored);
var repeat = await store.ImportAsync(source, default);
Check(repeat.Id == first.Id && repeat.Pcm.SequenceEqual(first.Pcm) &&
    File.GetLastWriteTimeUtc(stored) == written, "re-import reuses the corresponding intact file");
var again = await store.ImportAsync(files["flac"], default);
Check(again.Id == first.Id && again.Name != first.Name && Directory.GetFiles(cache).Length == count,
    "cross-format deduplication with specific display names");
File.WriteAllBytes(stored, new byte[original.Length]);
await Reject<InvalidDataException>(() => Task.FromResult(store.ReadClip(first.Id)), "same-length corrupt cache");
Check((await store.ImportAsync(source, default)).Pcm.SequenceEqual(original) &&
    store.ReadClip(first.Id).SequenceEqual(original), "re-import repairs overwritten data");
File.WriteAllBytes(stored, new byte[71]);
await Reject<InvalidDataException>(() => Task.FromResult(store.ReadClip(first.Id)), "partial cache frame");
File.WriteAllBytes(stored, []);
await Reject<InvalidDataException>(() => Task.FromResult(store.ReadClip(first.Id)), "empty cache");
using (var stream = File.OpenWrite(stored)) stream.SetLength(RadarClipStore.MaxBytes + 4L);
await Reject<InvalidDataException>(() => Task.FromResult(store.ReadClip(first.Id)), "oversized cache");
await store.ImportAsync(source, default);
await Reject<FileNotFoundException>(() => Task.FromResult(store.ReadClip(new string('a', 64))), "missing cache");
foreach (var id in new[] { "", "../file.wav", new string('z', 64), new string('1', 65) })
    await Reject<InvalidDataException>(() => Task.FromResult(store.ReadClip(id)), "invalid cache key");

var more = new RadarClipStore(Path.Combine(test, "invalid"));
Task Invalid(string path) => Reject<InvalidDataException>(() => more.ImportAsync(path, default), Path.GetFileName(path));
string[] extensions = ["wav", "mp3", "ogg", "flac"];
foreach (var (codec, sourceFile) in files)
foreach (var ext in extensions)
{
    if (Path.GetExtension(sourceFile).Equals("." + ext, StringComparison.OrdinalIgnoreCase)) continue;
    var file = Path.Combine(test, "wrong-extension-" + codec + "." + ext);
    File.Copy(sourceFile, file);
    await Invalid(file);
}
foreach (var extension in extensions)
{
    var path = Path.Combine(test, "corrupt." + extension);
    File.WriteAllBytes(path, new byte[4096]);
    await Invalid(path);
}

var cropped = Path.Combine(test, "truncated.wav");
File.WriteAllBytes(cropped, File.ReadAllBytes(source)[..30177]);
await Invalid(cropped);
await Invalid("relative.wav");
await Invalid(@"\\host\share\not-accessed.wav");
await Invalid(Path.Combine(test, "audio.m3u"));
await Reject<FileNotFoundException>(() => more.ImportAsync(Path.Combine(test, "missing.mp3"), default), "missing input");
var empty = Path.Combine(test, "empty.wav");
File.WriteAllBytes(empty, []);
await Invalid(empty);
using (var stream = File.OpenWrite(empty)) stream.SetLength(32L * 1024 * 1024 + 1);
await Invalid(empty);
using (var stream = File.OpenWrite(empty)) stream.SetLength(0);
await Run("-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "30.5", "-c:a", "flac", "over.flac");
var over = Path.Combine(test, "over.flac");
await Invalid(over);
await Run("-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "30", "-c:a", "pcm_s16le", "max.wav");
var limit = Path.Combine(test, "max.wav");
Check((await RadarClipStore.DecodeAsync(limit, default)).Length == RadarClipStore.MaxBytes, "exactly 30 seconds allowed");
await Reject<OperationCanceledException>(() => more.ImportAsync(source, new CancellationToken(true)), "pre-cancel");
using (var cancellation = new CancellationTokenSource())
{
    var decode = more.ImportAsync(limit, cancellation.Token);
    cancellation.Cancel();
    await Reject<OperationCanceledException>(() => decode, "in-progress cancel");
}
Check(!Directory.Exists(Path.Combine(test, "invalid")), "failed and cancelled imports leave no cache");
File.Copy(files["pcm_s24le"], source, true);
var replacement = await store.ImportAsync(source, default);
Check(replacement.Name == first.Name && replacement.Id != first.Id &&
    store.ReadClip(first.Id).SequenceEqual(original), "same filename with changed samples does not overwrite previous clip");
File.WriteAllBytes(source, []);
Check(store.ReadClip(first.Id).SequenceEqual(original), "cached audio remains intact when source disappears");
Check(!Directory.EnumerateFiles(cache, "*.tmp").Any(), "no leftover staging files");
foreach (var error in failures) Console.Error.WriteLine("FAIL " + error);
Console.WriteLine($"DREDGEN radar import: {passed} passed, {failures.Count} failed, {formats.Count} input variants.");
return failures.Count == 0 ? 0 : 1;
