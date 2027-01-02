using System.Buffers.Binary;
using System.Collections;
using System.Reflection;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Plugin;

namespace LocalToolkit;

internal sealed partial class PluginIconCache
{
    internal const int MaxIconBytes = 4 * 1024 * 1024;
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags StaticMembers = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly object imageCache;
    private readonly object manager;
    private readonly object textureManager;
    private readonly object map;
    private readonly Type iconType;
    private readonly MethodInfo getLocalFile;
    private readonly MethodInfo createTexture;
    private readonly MethodInfo tryGet;
    private readonly MethodInfo tryAdd;
    private readonly MethodInfo tryUpdate;
    private readonly PropertyInfo installedPlugins;

    private PluginIconCache(object imageCache, object manager, object textureManager, object map, Type iconType,
        MethodInfo getLocalFile, MethodInfo createTexture, MethodInfo tryGet, MethodInfo tryAdd, MethodInfo tryUpdate,
        PropertyInfo installedPlugins)
    {
        this.imageCache = imageCache;
        this.manager = manager;
        this.textureManager = textureManager;
        this.map = map;
        this.iconType = iconType;
        this.getLocalFile = getLocalFile;
        this.createTexture = createTexture;
        this.tryGet = tryGet;
        this.tryAdd = tryAdd;
        this.tryUpdate = tryUpdate;
        this.installedPlugins = installedPlugins;
    }

    internal static PluginIconCache? Open()
    {
        var assembly = typeof(IDalamudPluginInterface).Assembly;
        var imageCacheType = assembly.GetType("Dalamud.Interface.Internal.Windows.PluginImageCache");
        var managerType = assembly.GetType("Dalamud.Plugin.Internal.PluginManager");
        var textureManagerType = assembly.GetType("Dalamud.Interface.Textures.Internal.TextureManager");
        if (imageCacheType == null || managerType == null || textureManagerType == null)
            return null;

        var imageCache = GetService(assembly, imageCacheType);
        var manager = GetService(assembly, managerType);
        var textureManager = GetService(assembly, textureManagerType);
        if (imageCache == null || manager == null || textureManager == null)
            return null;

        var map = imageCacheType.GetField("pluginIconMap", Members)?.GetValue(imageCache);
        var iconType = imageCacheType.GetNestedType("LoadedIcon", BindingFlags.NonPublic);
        var local = imageCacheType.GetMethod("GetPluginIconFileInfo", Members);
        var installed = managerType.GetProperty("InstalledPlugins", Members);
        var create = textureManagerType.GetMethod("CreateFromImageAsync", Members,
            [typeof(ReadOnlyMemory<byte>), typeof(string), typeof(CancellationToken)]);
        if (map == null || iconType == null || local == null || installed == null || create == null)
            return null;

        var mapType = map.GetType();
        var get = mapType.GetMethod("TryGetValue", [typeof(string), iconType.MakeByRefType()]);
        var add = mapType.GetMethod("TryAdd", [typeof(string), iconType]);
        var update = mapType.GetMethod("TryUpdate", [typeof(string), iconType, iconType]);
        return get != null && add != null && update != null
            ? new PluginIconCache(imageCache, manager, textureManager, map, iconType, local, create, get, add, update, installed)
            : null;
    }

    private static object? GetService(Assembly assembly, Type type)
    {
        var service = assembly.GetType("Dalamud.Service`1")?.MakeGenericType(type);
        var get = service?.GetMethod("GetNullable", StaticMembers);
        var parameters = get?.GetParameters();
        return parameters is { Length: 1 } && parameters[0].ParameterType.IsEnum &&
               Enum.TryParse(parameters[0].ParameterType, "None", out var mode)
            ? get!.Invoke(null, [mode])
            : null;
    }

    internal IEnumerable<object> GetInstalled() =>
        (installedPlugins.GetValue(manager) as IEnumerable ?? Array.Empty<object>()).Cast<object>().ToArray();

    internal FileInfo? GetLocalFile(object plugin) => getLocalFile.Invoke(imageCache, [plugin]) as FileInfo;

    internal static object? Read(object? source, string property) =>
        source?.GetType().GetProperty(property, Members)?.GetValue(source);

    internal (bool Exists, object? Value) Get(string key)
    {
        object?[] args = [key, null];
        bool exists = (bool)tryGet.Invoke(map, args)!;
        return (exists, args[1]);
    }

    internal bool TrySet(string key, (bool Exists, object? Value) expected, OwnedIcon candidate)
    {
        var replacement = Activator.CreateInstance(iconType, Members, null, [candidate.Texture, DateTime.Now], null)
            ?? throw new InvalidOperationException("未能创建缓存条目");
        bool updated = expected.Exists
            ? (bool)tryUpdate.Invoke(map, [key, replacement, expected.Value])!
            : (bool)tryAdd.Invoke(map, [key, replacement])!;
        if (!updated)
            return false;

        candidate.TransferToCache();
        // 卫月纹理的 Dispose 会把实际释放延后到当前绘制帧结束。
        (Read(expected.Value, "Texture") as IDalamudTextureWrap)?.Dispose();
        return true;
    }

    internal async Task<OwnedIcon> Decode(byte[] bytes, string name, CancellationToken token)
    {
        if (!IsPng(bytes))
            throw new InvalidDataException("PNG 无效或尺寸超出 512×512 像素");
        if (createTexture.Invoke(textureManager, [new ReadOnlyMemory<byte>(bytes), $"LocalToolkit.IconFix({name})", token])
            is not Task<IDalamudTextureWrap> task)
            throw new InvalidOperationException("当前卫月的纹理接口不可用");
        return new OwnedIcon(await task.ConfigureAwait(false));
    }

    internal static async Task<byte[]> ReadLocalFile(FileInfo file, CancellationToken token)
    {
        if (file.Length > MaxIconBytes)
            throw new InvalidDataException("本地图标文件过大");
        await using var stream = file.OpenRead();
        return await ReadBounded(stream, token).ConfigureAwait(false);
    }

    internal static async Task<byte[]> ReadBounded(Stream stream, CancellationToken token)
    {
        using var content = new MemoryStream();
        byte[] chunk = new byte[32 * 1024];
        int length;
        while ((length = await stream.ReadAsync(chunk, token).ConfigureAwait(false)) > 0)
        {
            if (content.Length + length > MaxIconBytes)
                throw new InvalidDataException("图标文件过大");
            content.Write(chunk, 0, length);
        }
        return content.ToArray();
    }

    internal static bool IsPng(byte[] data) => IsSquarePng(data, 512);

    private static bool IsSquarePng(byte[] data, uint limit)
    {
        ReadOnlySpan<byte> signature = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        if (data.Length < 33 || !data.AsSpan(0, 8).SequenceEqual(signature) ||
            !data.AsSpan(12, 4).SequenceEqual("IHDR"u8))
            return false;

        uint width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4));
        uint height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4));
        return width > 0 && width <= limit && width == height;
    }

    internal sealed class OwnedIcon(IDalamudTextureWrap texture) : IDisposable
    {
        private bool owned = true;
        internal IDalamudTextureWrap Texture { get; } = texture;
        internal void TransferToCache() => owned = false;

        public void Dispose()
        {
            if (owned)
                Texture.Dispose();
        }
    }
}
