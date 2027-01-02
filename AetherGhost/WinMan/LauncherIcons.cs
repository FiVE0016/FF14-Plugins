using System.Collections;
using System.Reflection;
using Dalamud.Plugin.Services;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;
using Dalamud.Plugin.Internal.Types.Manifest;

namespace LocalToolkit
{
    internal sealed partial class PluginIconCache
    {
        // The unified repository installer removed the third-party flag in API 15.
        internal static MethodInfo? FindIconRequest(Type cache, Type local)
        {
            var texture = typeof(IDalamudTextureWrap).MakeByRefType();
            var timestamp = typeof(DateTime?).MakeByRefType();
            return cache.GetMethod("TryGetIcon", Members, [local, typeof(IPluginManifest), texture, timestamp]) ??
                cache.GetMethod("TryGetIcon", Members, [local, typeof(IPluginManifest), typeof(bool), texture, timestamp]);
        }

        // The bool indicates a host cache entry, which may still be downloading.
        // Touch visible rows every frame. Never retain or dispose the host's out texture.
        internal static IDalamudTextureWrap? RequestVisibleIcon(object source, MethodInfo request,
            object? local, IPluginManifest manifest, bool thirdParty)
        {
            object?[] args = request.GetParameters().Length == 4
                ? [local, manifest, null, null] : [local, manifest, thirdParty, null, null];
            return request.Invoke(source, args) is true ? args[^2] as IDalamudTextureWrap : null;
        }
    }
}

namespace LocalToolkit.WinMan
{
    internal sealed class LauncherIcons : IDisposable
    {
        private sealed class Entry(object local)
        {
            internal readonly object Local = local;
            internal Task<IDalamudTextureWrap?>? Fallback;
        }

        private readonly Dictionary<object, Entry> entries = new(ReferenceEqualityComparer.Instance);
        private readonly ITextureProvider? textures;
        private readonly IPluginLog? log;
        private object? source;
        private MethodInfo? request;
        private CancellationTokenSource? lifetime;
        private long retryAt, indexAt;
        private volatile int indexed, localWraps;
        private bool disposed, warned, seenInstalled, seenStore;
        internal int IndexedEntries => indexed;
        internal int LocalWraps => localWraps;

        internal LauncherIcons() { }
        internal LauncherIcons(ITextureProvider textures, IPluginLog log)
        {
            this.textures = textures;
            this.log = log;
        }

        // 15.0.5 replaced pluginIconMap with a bounded host cache. Display does
        // not require access to that cache's storage or its mutation methods.
        private void Connect(long now)
        {
            if (request != null || now < retryAt) return;
            retryAt = now + 5000;
            var api = typeof(IDalamudPluginInterface).Assembly;
            source = PluginCatalog.Service(api, "Dalamud.Interface.Internal.Windows.PluginImageCache");
            var local = api.GetType("Dalamud.Plugin.Internal.Types.LocalPlugin", true)!;
            var method = PluginIconCache.FindIconRequest(source.GetType(), local);
            if (method?.ReturnType != typeof(bool)) throw new MissingMethodException("TryGetIcon");
            request = method;
        }

        private Entry? Resolve(IPluginManifest manifest, long now)
        {
            if (entries.TryGetValue(manifest, out var found) || now < indexAt) return found;
            indexAt = now + 3000;
            var manager = PluginCatalog.Service(typeof(IDalamudPluginInterface).Assembly, "Dalamud.Plugin.Internal.PluginManager");
            var installed = PluginCatalog.Get<IEnumerable>(manager, "InstalledPlugins");
            var snapshot = new Dictionary<object, Entry>(ReferenceEqualityComparer.Instance);
            foreach (var local in installed)
            {
                if (PluginIconCache.Read(local, "Manifest") is not { } key) continue;
                snapshot[key] = entries.TryGetValue(key, out var existing) && ReferenceEquals(existing.Local, local)
                    ? existing : new(local);
            }
            foreach (var (key, old) in entries)
                if (snapshot.GetValueOrDefault(key) != old && old.Fallback != null) _ = ReleaseLocal(old.Fallback);
            entries.Clear();
            foreach (var (key, entry) in snapshot) entries.Add(key, entry);
            indexed = entries.Count;
            return entries.GetValueOrDefault(manifest);
        }

        internal IDalamudTextureWrap? Get(IExposedPlugin plugin) =>
            disposed ? null : Read(plugin.Manifest, plugin);

        internal IDalamudTextureWrap? Get(CenterRow row) =>
            row.Plugin != null ? Get(row.Plugin) : Read(row.Offer?.Remote as IPluginManifest, null);

        private IDalamudTextureWrap? Read(IPluginManifest? manifest, IExposedPlugin? plugin)
        {
            if (disposed || manifest == null) return null;
            var now = Environment.TickCount64;
            Entry? entry = null;
            if (plugin != null)
            {
                try { entry = Resolve(manifest, now); }
                catch (Exception error) { Warn(error); }
            }
            try
            {
                Connect(now);
                if (source != null && request != null)
                {
                    var legacyThirdParty = request.GetParameters().Length == 5 &&
                        (plugin == null || typeof(IExposedPlugin).GetProperty("IsThirdParty")?.GetValue(plugin) is true);
                    var borrowed = PluginIconCache.RequestVisibleIcon(source, request, entry?.Local, manifest, legacyThirdParty);
                    if (borrowed != null)
                    {
                        if (entry?.Fallback is { } pending)
                        {
                            entry.Fallback = null;
                            _ = ReleaseLocal(pending);
                        }
                        NoteReady(plugin == null, false);
                        return borrowed;
                    }
                }
            }
            catch (Exception error) { Warn(error); }

            // Official installs can carry their own artwork even without a URL.
            // Keep PNG bounds and thumbnail generation independent of host internals.
            if (entry == null || textures == null) return null;
            if (entry.Fallback == null)
            {
                lifetime ??= new();
                var token = lifetime.Token;
                if (PluginIconCache.Read(entry.Local, "DllFile") is not FileInfo { DirectoryName: { } dir }) return null;
                entry.Fallback = Task.Run(() => ReadLocal(textures, dir, token), token);
            }
            if (entry.Fallback is not { IsCompletedSuccessfully: true, Result: { } wrap }) return null;
            NoteReady(false, true);
            return wrap;
        }

        private void NoteReady(bool store, bool local)
        {
            if (store ? seenStore : seenInstalled) return;
            if (store) seenStore = true;
            else seenInstalled = true;
            log?.Information("[插件中心图标] {List} 已取得可绘制纹理，来源 {Source}，本地索引 {Count}。",
                store ? "商店" : "已安装或速启", local ? "本地文件" : "卫月", indexed);
        }

        private void Warn(Exception ex)
        {
            if (warned) return;
            warned = true;
            log?.Warning("[插件中心图标] 读取卫月接口失败，将尝试本地文件。{Reason}", DiagnosticPrivacy.Error(ex));
        }

        private async Task<IDalamudTextureWrap?> ReadLocal(ITextureProvider provider, string directory, CancellationToken token)
        {
            try
            {
                var file = new FileInfo(Path.Combine(directory, "images", "icon.png"));
                if (!file.Exists) return null;
                var bytes = await PluginIconCache.ReadLocalFile(file, token).ConfigureAwait(false);
                var png = PluginIconCache.PrepareLocalPng(bytes, token);
                var wrap = await provider.CreateFromImageAsync(png, "LocalToolkit.LauncherIcon", token).ConfigureAwait(false);
                Interlocked.Increment(ref localWraps);
                return wrap;
            }
            catch (Exception) { return null; }
        }

        private async Task ReleaseLocal(Task<IDalamudTextureWrap?> pending)
        {
            try
            {
                if (await pending.ConfigureAwait(false) is { } wrap)
                {
                    Interlocked.Decrement(ref localWraps);
                    wrap.Dispose();
                }
            }
            catch (OperationCanceledException) { }
        }

        internal void Invalidate()
        {
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            foreach (var entry in entries.Values)
                if (entry.Fallback != null) _ = ReleaseLocal(entry.Fallback);
            entries.Clear();
            indexed = 0;
            source = null;
            request = null;
            retryAt = indexAt = 0;
        }

        public void Dispose()
        {
            disposed = true;
            Invalidate();
        }
    }
}
