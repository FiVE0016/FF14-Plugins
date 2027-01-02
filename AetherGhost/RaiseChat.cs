using System.Text;

namespace LocalToolkit;

public enum RaiseChannel { Off, Party, Alliance, Say }

// The only translation from user text to a command. Never substitute the current game target
// (it may already have changed), never accept a channel or macro in the body.
internal static class RaiseChat
{
    internal const string DefaultText = "{目标}，已向你发出复活邀请。";
    internal static readonly uint[] Jobs = [24, 35, 40, 28, 33, 27];
    internal static string ChannelName(RaiseChannel channel) => channel switch
    {
        RaiseChannel.Party => "小队", RaiseChannel.Alliance => "团队",
        RaiseChannel.Say => "说话（附近可见）", _ => "不发言",
    };

    internal static string JobName(uint job) => job switch
    {
        24 => "白魔法师", 28 => "学者", 33 => "占星术士", 40 => "贤者",
        27 => "召唤师", 35 => "赤魔法师", _ => "",
    };

    private static string SpellName(uint job) => RaiseTargets.ForJob(job) switch
    {
        125 => "复活", 173 => "复生", 3603 => "生辰", 24287 => "复苏", 7523 => "赤复活", _ => "",
    };

    internal static string Template(Configuration config, uint job)
    {
        var text = config.RaiseChatByJob?.GetValueOrDefault(job);
        if (job != 0 && !string.IsNullOrWhiteSpace(text)) return text;
        return string.IsNullOrWhiteSpace(config.RaiseChatDefault) ? DefaultText : config.RaiseChatDefault;
    }

    internal static void Store(Configuration config, uint job, string text)
    {
        if (job == 0)
            config.RaiseChatDefault = string.IsNullOrWhiteSpace(text) ? DefaultText : text.Trim();
        else if (RaisePolicy.PartyJob(job))
        {
            if (string.IsNullOrWhiteSpace(text)) config.RaiseChatByJob.Remove(job);
            else config.RaiseChatByJob[job] = text.Trim();
        }
    }

    internal static bool Invitation(byte kind, byte flags, ushort value) =>
        (flags & 0x80) == 0 && kind == 14 && value is 148 or 1140;

    internal static bool ForPlayer(uint player, uint job, uint caster, uint spell, uint target, bool invited) =>
        invited && player != 0 && player == caster && target is not (0 or 0xE0000000 or uint.MaxValue) &&
        target != player && RaisePolicy.PartyJob(job) && RaiseTargets.ForJob(job) == spell;

    internal static RaiseChannel Channel(Configuration config, bool inDuty, bool raid, bool alliance,
        bool ownMember, bool otherMember)
    {
        if (!config.RaiseChatEnabled || !ownMember && !(alliance && otherMember)) return RaiseChannel.Off;
        var selected = !inDuty ? config.RaiseChatOutsideChannel :
            raid ? config.RaiseChatAllianceChannel : config.RaiseChatPartyChannel;
        return selected switch
        {
            RaiseChannel.Alliance when alliance => selected,
            RaiseChannel.Party or RaiseChannel.Say => selected,
            _ => RaiseChannel.Off,
        };
    }

    internal static string? Format(string text, uint job, string target, string self)
    {
        if (!RaisePolicy.PartyJob(job) || string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(target) ||
            text.Length > 500 || text.Any(char.IsControl)) return null;
        var result = text.Trim().Replace("{目标}", target).Replace("{自己}", self)
            .Replace("{职业}", JobName(job)).Replace("{技能}", SpellName(job));
        if (string.IsNullOrWhiteSpace(result) || result.StartsWith('/') ||
            result.Any(c => c is '<' or '>' or '{' or '}' or '\u2028' or '\u2029' || char.IsControl(c)) ||
            Encoding.UTF8.GetByteCount(result) > 497) return null; // reserve 3 bytes for the fixed prefix
        return result;
    }

    internal static string? Command(RaiseChannel channel, string? message) =>
        string.IsNullOrWhiteSpace(message) ? null : channel switch
        {
            RaiseChannel.Party => "/p " + message,
            RaiseChannel.Alliance => "/a " + message,
            RaiseChannel.Say => "/s " + message,
            _ => null,
        };
}

// All receipts are resolved on the framework thread. Bound storage and never retry an uncertain send.
internal sealed class RaiseChatHistory
{
    private readonly (long At, uint Sequence, uint Target)[] recent = new (long, uint, uint)[16];
    private int next;

    internal bool Accept(long now, long received, uint sequence, uint target)
    {
        if (now < received || now - received > 2000) return false;
        foreach (var seen in recent)
        {
            if (seen.Target == 0) continue;
            var age = now - seen.At;
            if (age < 750 || seen.Target == target &&
                (age < 4000 || sequence != 0 && sequence == seen.Sequence && age < 60000)) return false;
        }
        recent[next] = (now, sequence, target);
        next = (next + 1) % recent.Length;
        return true;
    }
}
