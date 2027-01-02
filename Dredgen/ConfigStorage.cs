using System.Collections;
using System.Globalization;
using System.Reflection;
using Dalamud.Plugin.Services;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LocalToolkit;

// Host Json.NET caches contracts (and collection value types) across plugin reloads.
// Only pass it plain tokens and scalars. All knowledge of plugin types stays in this assembly.
internal sealed class ConfigStorage(Func<string?> read, Action<string> write)
{
    private JObject? original;
    private bool canSave;

    // Match LoadForType on reads (including an intentionally deleted profile). The storage
    // service would silently fall back to an older backup even on a sharing violation.
    // Writes retain the same per-plugin SQLite backup and safe replacement as SavePluginConfig.
    internal static ConfigStorage Open(string path, IReliableFileStorage files) => new(
        () =>
        {
            try { return File.ReadAllText(path); }
            catch (FileNotFoundException) { return null; }
        },
        json => files.WriteAllTextAsync(path, json).GetAwaiter().GetResult());

    internal Configuration? Load()
    {
        canSave = false;
        var text = read();
        original = text == null ? null : Parse(text);
        var result = original == null ? null : FromObject(original);
        canSave = true;
        return result;
    }

    internal void Save(Configuration config)
    {
        if (!canSave) throw new InvalidOperationException("原配置未成功读取，已阻止覆盖。");
        var next = (JObject)Encode(config, original);
        write(next.ToString(Formatting.Indented));
        original = next;
    }

    internal static JObject Parse(string text)
    {
        using var reader = new JsonTextReader(new StringReader(text.TrimStart('\uFEFF')))
            { DateParseHandling = DateParseHandling.None };
        var result = JObject.Load(reader);
        while (reader.Read())
            if (reader.TokenType != JsonToken.Comment) throw new InvalidDataException("配置含多余内容。");
        return result;
    }

    internal static Configuration FromObject(JObject obj) => (Configuration)Decode(obj, typeof(Configuration), null)!;

    private static PropertyInfo[] Properties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance);

    // $type is metadata for compatibility with existing files. Never resolve a type from the file.
    private static object? Decode(JToken token, Type target, object? defaults)
    {
        var type = Nullable.GetUnderlyingType(target) ?? target;
        if (token.Type == JTokenType.Null && (!target.IsValueType || target != type)) return null;
        if (token is JValue { Value: { } value })
        {
            if (type.IsEnum) return Enum.Parse(type, Convert.ToString(value, CultureInfo.InvariantCulture)!, true);
            if (type.IsPrimitive || type == typeof(string))
                return Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
        }
        if (token is JArray array)
        {
            if (type == typeof(string[])) return array.Select(v => (string?)v).ToArray();
            if (type == typeof(int[])) return array.Select(v => (int)v).ToArray();
            if (defaults is HashSet<uint> ids)
            {
                foreach (var item in array) ids.Add((uint)item);
                return ids;
            }
            if (defaults is HashSet<string> set)
            {
                foreach (var item in array) set.Add(((string?)item)!);
                return set;
            }
        }
        if (token is not JObject obj) throw new InvalidDataException($"配置字段类型不正确。{token.Path}");
        if (defaults is IDictionary dictionary)
        {
            var args = type.GetGenericArguments();
            foreach (var entry in obj.Properties())
            {
                if (entry.Name == "$type") continue;
                var key = Convert.ChangeType(entry.Name, args[0], CultureInfo.InvariantCulture);
                dictionary[key] = Decode(entry.Value, args[1], null);
            }
            return dictionary;
        }
        if (type.Assembly != typeof(Configuration).Assembly || type.IsEnum)
            throw new InvalidDataException($"无法读取配置字段。{token.Path}");

        // Bindings have shared static defaults. Always construct a fresh instance before setting init properties.
        object? record = type == typeof(ShortcutBinding) ? new ShortcutBinding() : defaults;
#if !DREDGEN
        if (type == typeof(RaiseSetting)) record = new RaiseSetting(null!, null!, null!, null!, null!);
#endif
        record ??= Activator.CreateInstance(type)!;
        var fields = Properties(type).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in obj.Properties())
            if (fields.TryGetValue(entry.Name, out var prop) && prop.CanWrite)
                prop.SetValue(record, Decode(entry.Value, prop.PropertyType, prop.GetValue(record)));
#if DREDGEN
        if (record is PvpRadarColors colors && obj.GetValue(nameof(colors.ProtectedOutline), StringComparison.OrdinalIgnoreCase) == null)
            return colors with { ProtectedOutline = colors.InnerAlert };
#endif
        return record;
    }

    // Match Json.NET TypeNameHandling.Objects with simple assembly names, including dictionary arguments.
    private static string Tag(Type type)
    {
        var name = type.IsGenericType
            ? type.GetGenericTypeDefinition().FullName + "[[" + string.Join("],[", type.GetGenericArguments().Select(Tag)) + "]]"
            : type.FullName;
        return name + ", " + type.Assembly.GetName().Name;
    }

    private static JToken Encode(object? value, JObject? prior)
    {
        if (value == null) return JValue.CreateNull();
        var type = value.GetType();
        if (type.IsEnum) return new JValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
        if (type.IsPrimitive || value is string) return new JValue(value);
        if (value is Array or HashSet<string> or HashSet<uint>) return new JArray(value);

        var obj = new JObject();
        if (value is not ShortcutBinding) obj["$type"] = Tag(type);
        if (value is IDictionary entries)
        {
            // Do not resurrect deleted keys when carrying unknown properties forward.
            foreach (DictionaryEntry entry in entries)
            {
                var key = Convert.ToString(entry.Key, CultureInfo.InvariantCulture)!;
                obj[key] = Encode(entry.Value, prior?[key] as JObject);
            }
            return obj;
        }

        var properties = Properties(type);
        foreach (var prop in properties)
        {
#if DREDGEN
            if (value is PvpDistanceSettings && prop.Name == nameof(PvpDistanceSettings.ResourceUsesRange)) continue;
#endif
            var old = prior?.GetValue(prop.Name, StringComparison.OrdinalIgnoreCase);
            obj[prop.Name] = Encode(prop.GetValue(value), old as JObject);
        }
        if (prior != null)
        {
            var known = properties.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in prior.Properties())
                if (entry.Name != "$type" && !known.Contains(entry.Name)) obj[entry.Name] = entry.Value;
        }
        return obj;
    }
}
