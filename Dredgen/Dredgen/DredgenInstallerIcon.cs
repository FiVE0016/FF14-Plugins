using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace LocalToolkit;

// A dev-plugin reload keeps the installer's texture under the same working ID.
// Replace only this installation's icon; leave other plugins and files alone.
internal static class DredgenInstallerIcon
{
    internal static async Task Refresh(IDalamudPluginInterface pi, IFramework framework, IPluginLog log,
        CancellationToken token)
    {
        try
        {
            var directory = pi.AssemblyLocation.DirectoryName;
            if (directory == null || !pi.IsDev || pi.InternalName != "Dredgen") return;
            var expected = Path.Combine(directory, "images", "icon.png");
            if (PluginIconCache.Open() is not { } cache) return;
            foreach (var plugin in cache.GetInstalled())
            {
                if (PluginIconCache.Read(plugin, "IsDev") is not true ||
                    PluginIconCache.Read(plugin, "InternalName") is not "Dredgen" ||
                    PluginIconCache.Read(plugin, "EffectiveWorkingPluginId") is not Guid id || id == Guid.Empty ||
                    cache.GetLocalFile(plugin) is not { Exists: true } file ||
                    !string.Equals(file.FullName, expected, StringComparison.OrdinalIgnoreCase)) continue;
                var key = id.ToString();
                var before = cache.Get(key);
                var bytes = await PluginIconCache.ReadLocalFile(file, token).ConfigureAwait(false);
                using var candidate = await cache.Decode(bytes, "Dredgen", token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await framework.RunOnFrameworkThread(() =>
                {
                    if (token.IsCancellationRequested || framework.IsFrameworkUnloading) return;
                    if (cache.TrySet(key, before, candidate) &&
                        ReferenceEquals(PluginIconCache.Read(cache.Get(key).Value, "Texture"), candidate.Texture))
                        log.Information("[安装器图标] 已核对 DREDGEN 狼首纹理 {Width}×{Height}。",
                            candidate.Texture.Width, candidate.Texture.Height);
                }).ConfigureAwait(false);
                return;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested)
                log.Warning("[安装器图标] 本次保留卫月默认加载方式。{Error}", DiagnosticPrivacy.Error(ex));
        }
    }
}
