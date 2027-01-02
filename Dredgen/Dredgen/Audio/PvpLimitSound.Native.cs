using System.Diagnostics;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Sound;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace LocalToolkit;

internal sealed unsafe partial class PvpLimitSound
{
    // CN 2026.11.25, API 15. This inner method only updates one limit gauge
    // segment. It has one sound branch, on the first non-silent fill to 10000.
    // Refuse a different client/layout; never fall back to matching SE 67 alone.
    private const int SegmentRva = 0x15A0D60;
    private const int SoundRva = 0xE1010;
    private delegate void UpdateBar(AddonLimitBreak* addon, int bar, int fill, int change, byte silent);
    private Hook<UpdateBar>? barHook;
    private Hook<UIGlobals.Delegates.PlaySoundEffect>? soundHook;
    private readonly LimitSoundGate gate = new();
    private nint scopeAddon;
    private bool enabled;
    private bool unsupported;

    internal static bool LayoutMatches(ReadOnlySpan<byte> segment) =>
        segment.Length >= 0xBA &&
        segment[..15].SequenceEqual(new byte[] { 0x48, 0x89, 0x5c, 0x24, 8, 0x48, 0x89, 0x6c, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18 }) &&
        segment.Slice(0x5d, 6).SequenceEqual(new byte[] { 0x81, 0xfb, 0x10, 0x27, 0, 0 }) &&
        segment.Slice(0xa5, 6).SequenceEqual(new byte[] { 0x41, 0xb8, LimitSoundGate.SoundId, 0, 0, 0 }) &&
        segment.Slice(0xb7, 3).SequenceEqual(new byte[] { 0xff, 0x50, 0x10 });

    // A hot reload may leave a Dalamud hook at the entry. Validate the
    // original layout on the host copy, and the entire remaining live body.
    // Never call the copy or use it as the target of a hook.
    internal static bool ReloadMatches(ReadOnlySpan<byte> live, ReadOnlySpan<byte> copy) =>
        live.Length >= 0xba && LayoutMatches(copy) && live[15..0xba].SequenceEqual(copy[15..0xba]);

    internal static nint VerifiedSegment(string? version, ISigScanner? scanner, out string detail)
    {
        detail = "客户端或结构版本不符";
        try
        {
            if (!PvpClientCompatibility.SupportsLayout(version, typeof(AddonLimitBreak).Assembly.GetName().Version))
                return 0;
            detail = "极限槽窗口或槽量结构不符";
            if (!PvpClientCompatibility.LimitLayout) return 0;
            using var process = Process.GetCurrentProcess();
            using var module = process.MainModule;
            detail = "游戏模块不符";
            if (module == null || module.ModuleMemorySize < SegmentRva + 0x100 ||
                !string.Equals(module.ModuleName, "ffxiv_dx11.exe", StringComparison.OrdinalIgnoreCase)) return 0;
            detail = "游戏音效接口不符";
            if (UIGlobals.Addresses.PlaySoundEffect.Value != module.BaseAddress + SoundRva) return 0;
            var address = module.BaseAddress + SegmentRva;
            var live = new ReadOnlySpan<byte>((void*)address, 0xba);
            if (LayoutMatches(live))
            {
                detail = "当前极限槽";
                return address;
            }
            detail = "当前入口不符且无卫月副本";
            if (scanner is not { IsCopy: true } || scanner.Module.BaseAddress != module.BaseAddress ||
                scanner.SearchBase == 0 || scanner.SearchBase == module.BaseAddress) return 0;
            var offset = (long)SegmentRva - scanner.TextSectionOffset;
            detail = "极限槽超出副本代码段";
            if (offset < 0 || offset + live.Length > scanner.TextSectionSize) return 0;
            var copy = new ReadOnlySpan<byte>((void*)(scanner.SearchBase + SegmentRva), live.Length);
            detail = "卫月副本或极限槽逻辑不符";
            if (!ReloadMatches(live, copy)) return 0;
            detail = "入口有变化，卫月副本与当前极限槽逻辑一致";
            return address;
        }
        catch (Exception e) { detail += "，" + e.GetType().Name; return 0; }
    }

    private bool EnableNative()
    {
        if (unsupported) return false;
        if (enabled) return true;
        try
        {
            if (barHook == null)
            {
                var source = VerifiedSegment(gameVersion, scanner, out var detail);
                if (source == 0)
                {
                    unsupported = true;
                    Status = $"极限槽校验失败（{detail}），已保留游戏原声。";
                    log.Warning("[极限技音效] {Reason}", Status);
                    return false;
                }
                soundHook = interop.HookFromAddress<UIGlobals.Delegates.PlaySoundEffect>(UIGlobals.Addresses.PlaySoundEffect.Value, OnSound);
                barHook = interop.HookFromAddress<UpdateBar>(source, OnBar);
            }
            soundHook!.Enable();
            barHook.Enable();
            enabled = true;
            return true;
        }
        catch (Exception e)
        {
            unsupported = true;
            ReleaseNative();
            Status = "极限槽音效接口启用失败，已保留游戏原声。";
            log.Warning("[极限技音效] {Reason} {Error}", Status, DiagnosticPrivacy.Error(e));
            return false;
        }
    }

    private void OnBar(AddonLimitBreak* addon, int bar, int fill, int change, byte silent)
    {
        var original = barHook!.Original;
        if (!enabled || !framework.IsInFrameworkUpdateThread)
        {
            original(addon, bar, fill, change, silent);
            return;
        }
        var previous = scopeAddon;
        scopeAddon = (nint)addon;
        gate.Begin(bar, fill, silent, addon != null);
        try { original(addon, bar, fill, change, silent); }
        finally
        {
            gate.End();
            scopeAddon = previous;
        }
    }

    private void OnSound(uint id, SoundData** first, SoundData** second, byte flags)
    {
        if (id == LimitSoundGate.SoundId && enabled && scopeAddon != 0 &&
            gate.Take(id, first == null && second == null && flags == 0))
        {
            try
            {
                if (gameGui.GetAddonByName("_LimitBreak", 1).Address != scopeAddon)
                    Record("极限槽窗口不匹配，放行原声");
                else if (ReplaceNow()) return;
            }
            catch (Exception) { Record("来源或状态检查异常，放行原声"); }
        }
        soundHook!.Original(id, first, second, flags);
    }

    private void DisableNative()
    {
        enabled = false;
        try { if (barHook?.IsEnabled == true) barHook.Disable(); } catch (Exception) { }
        try { if (soundHook?.IsEnabled == true) soundHook.Disable(); } catch (Exception) { }
    }

    private void ReleaseNative()
    {
        DisableNative();
        try { barHook?.Dispose(); } catch (Exception) { }
        try { soundHook?.Dispose(); } catch (Exception) { }
        barHook = null;
        soundHook = null;
    }
}
