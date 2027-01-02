using System.Reflection;

namespace LocalToolkit;

// Reborn loads its own zh-Hans resource. Loc.Load filters out unchanged English
// strings and Loc.Update replaces the whole dictionary on a language change.
internal sealed class BossModRebornTranslation : IPluginTranslation
{
    private readonly Dictionary<string, string> words;
    private readonly PropertyInfo language;
    private readonly FieldInfo table;
    private bool disposed;
    public string Status { get; private set; } = "等待 BMR 加载简中资源。";

    internal BossModRebornTranslation(Assembly plugin)
    {
        if (!BossModRotationBuild.IsReborn(plugin))
            throw new InvalidOperationException("此版 BMR 尚未核对，保留原生中文。");
        var type = plugin.GetType("BossMod.Loc", true)!;
        if (type.GetProperty("Current", BindingFlags.Public | BindingFlags.Static) is not { CanRead: true } current ||
            current.PropertyType != plugin.GetType("BossMod.UILanguage") || !current.PropertyType.IsEnum ||
            !Enum.IsDefined(current.PropertyType, "ChineseSimplified") ||
            type.GetField("_table", BindingFlags.NonPublic | BindingFlags.Static) is not { IsInitOnly: false } target ||
            target.FieldType != typeof(Dictionary<string, string>))
            throw new InvalidOperationException("BMR 语言或译文表结构不匹配，保留原生中文。");
        language = current;
        table = target;
        words = TranslationResource.Read<Dictionary<string, string>>("BossModReborn");
        Refresh();
    }

    public void Refresh()
    {
        if (disposed) return;
        var zh = language.GetValue(null)?.ToString() == "ChineseSimplified";
        var count = Update(zh);
        Status = !zh ? "在 BMR 里选择简体中文后生效。" :
            count < 0 ? "等待 BMR 加载简中资源。" :
            count == 0 ? "已使用 BMR 原生译文。" : $"已补充 {count} 条简体中文。";
    }

    private int Update(bool enable)
    {
        if (table.GetValue(null) is not Dictionary<string, string> current) return -1;
        Dictionary<string, string>? next = null;
        var count = 0;
        foreach (var (key, text) in words)
        {
            if (current.TryGetValue(key, out var existing))
            {
                // A language reload or another translator may now own the same key.
                if (!ReferenceEquals(existing, text)) continue;
                if (!enable) (next ??= new(current, current.Comparer)).Remove(key);
            }
            else if (enable) (next ??= new(current, current.Comparer)).Add(key, text);
            if (enable) count++;
        }
        if (next != null && ReferenceEquals(current, table.GetValue(null))) table.SetValue(null, next);
        return count;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Update(false);
    }
}
