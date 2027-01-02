namespace LocalToolkit;

// A prepared voice owns its validated PCM and a private, single-use endpoint.
// The game thread only checks readiness and the synchronous submission result.
internal sealed class LimitSoundVoice : IDisposable
{
    private readonly CancellationTokenSource lifetime = new();
    private readonly Task<LimitWave?> preparation;
    private bool retired;
    internal RadarTone Tone { get; }
    internal long Created { get; }
    internal bool Complete => preparation.IsCompleted;
    internal bool Ready => !retired && preparation.IsCompletedSuccessfully;
    internal bool Finished => Ready && (preparation.Result?.Finished ?? true);
    internal string Failure => preparation.Exception?.GetBaseException() switch
    {
        UnauthorizedAccessException or InvalidDataException or IOException => "副本丢失、损坏或不可读，请重新导入",
        _ => "播放设备不可用"
    };

    internal LimitSoundVoice(RadarClipStore store, RadarTone tone, long now)
    {
        Tone = tone;
        Created = now;
        var token = lifetime.Token;
        preparation = Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var pcm = store.ReadClip(tone.ClipId);
            token.ThrowIfCancellationRequested();
            // Zero volume is an explicit choice, also requiring an intact file.
            return tone.Volume == 0 ? null : LimitWave.Prepare(pcm, tone.Volume, token);
        }, token);
    }

    internal bool TryStart() => Ready && (Tone.Volume == 0 || preparation.Result?.TryStart() == true);

    public void Dispose()
    {
        if (retired) return;
        retired = true;
        lifetime.Cancel();
        _ = preparation.ContinueWith(t =>
        {
            try
            {
                if (t.IsCompletedSuccessfully) t.Result?.Dispose();
                else _ = t.Exception;
            }
            catch (InvalidOperationException) { /* Device was removed during close. */ }
            finally { lifetime.Dispose(); }
        }, TaskScheduler.Default);
    }
}
