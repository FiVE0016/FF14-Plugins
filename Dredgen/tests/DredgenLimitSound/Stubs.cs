using LocalToolkit;
using System.Reflection;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.Sound;
using System.Security.Cryptography;
using Dalamud.Plugin.Services;

namespace Dalamud.Hooking
{
    internal sealed class Hook<T>(T original) : IDisposable
    {
        internal T Original => original;
        internal bool IsEnabled;
        public void Enable() => IsEnabled = true;
        public void Disable() => IsEnabled = false;
        public void Dispose() => Disable();
    }
}
namespace Dalamud.Plugin.Services
{
    internal interface ISigScanner
    {
        bool IsCopy { get; }
        System.Diagnostics.ProcessModule Module { get; }
        nint SearchBase { get; }
        long TextSectionOffset { get; }
        int TextSectionSize { get; }
    }
    internal sealed class IGameInteropProvider
    {
        internal int Calls;
        public Dalamud.Hooking.Hook<T> HookFromAddress<T>(nint ptr, T detour)
        {
            Calls++;
            throw new InvalidOperationException("This harness does not install hooks.");
        }
    }
    internal sealed class IFramework
    {
        public bool IsFrameworkUnloading;
        public bool IsInFrameworkUpdateThread = true;
    }
    internal sealed class IPluginLog
    {
        internal List<string> Entries = new();
        private void Record(string template, object?[] args) => Entries.Add(template + " /// " + string.Join(",", args));
        public void Information(string template, params object?[] args) => Record(template, args);
        public void Warning(string template, params object?[] args) => Record(template, args);
    }
    internal sealed class IGameGui
    {
        public bool Fail;
        public nint Real;
        public readonly record struct Addon(nint Address);
        public Addon GetAddonByName(string name, int count) =>
            name != "_LimitBreak" || count != 1 || Fail ? throw new InvalidOperationException() : new Addon(Real);
    }
}
namespace FFXIVClientStructs.FFXIV.Client.Sound { internal struct SoundData { } }
namespace FFXIVClientStructs.FFXIV.Client.UI
{
    internal struct AddonLimitBreak { }
    internal static class UIGlobals
    {
        public static class Delegates
        {
            public unsafe delegate void PlaySoundEffect(uint id, SoundData** first, SoundData** second, byte flags);
        }
        public static class Addresses { public static class PlaySoundEffect { public static nint Value => throw new InvalidOperationException(); } }
    }
}
namespace FFXIVClientStructs.FFXIV.Client.Game.UI
{
    internal unsafe struct LimitBreakController
    {
        internal byte BarCount;
        internal ushort CurrentUnits, BarUnits;
        internal bool IsPvP;
        internal static LimitBreakController* Gauge;
        public static class Addresses { public static class Instance { public static nint Value = 1; } }
        internal static LimitBreakController* Instance() => Gauge;
    }
}
namespace LocalToolkit
{
    internal sealed class ToolboxPreferences
    {
        public Configuration Current = new();
    }
    public sealed partial class Configuration
    {
        public const int RadarSoundCount = 16;
        public bool PvpRadarSound => false;
        public bool PvpRadar => false;
        public bool PvpTacticalHud => false;
        public bool PvpRadarEnterSound => false;
        public bool PvpRadarExitSound => false;
        public bool PvpRadarStaySound => false;
        public bool PvpRadarBlockedSound => false;
        public int PvpRadarSoundId => 1;
        public int PvpRadarExitSoundId => 2;
        public int PvpRadarStaySoundId => 3;
        public int PvpRadarBlockedSoundId => 4;
    }
    [Flags] internal enum RadarCue { None = 0, Enter = 1, Exit = 2, Stay = 4, Blocked = 8, Locked = 16 }
    internal static class DiagnosticPrivacy { internal static string Error(Exception e) => e.GetType().Name; }
    internal sealed unsafe partial class PvpLimitSound
    {
        internal byte OriginalFlags; internal readonly List<uint> Forwarded = new();
        internal bool Active => barHook?.IsEnabled == true && soundHook?.IsEnabled == true;
        internal bool Available => ready?.Ready == true;
        internal bool InFlight => playing != null;
        internal bool PendingWorker => pending != null;
        internal bool VoiceSwapped => playing != null && ready != null;
        internal LimitSoundVoice? CurrentVoice => playing;
        internal int PreparedGain => ready?.Tone.Volume ?? -1;
        private Action? nesting;
        internal void FakeHooks()
        {
            barHook = new((addon, bar, fill, change, silent) => nesting?.Invoke());
            soundHook = new((id, first, second, flags) => { Forwarded.Add(id); OriginalFlags = flags; });
        }
        internal void Emit(uint sound = 67, byte flags = 0, int outArg = 0)
        {
            SoundData* dummy = null;
            OnSound(sound, outArg == 1 ? &dummy : null, outArg == 2 ? &dummy : null, flags);
        }
        internal void Bar(nint addr, Action action, int bar = 0, int fill = 10000, byte silent = 0)
        {
            var before = nesting;
            try { nesting = action; OnBar((AddonLimitBreak*)addr, bar, fill, 10, silent); }
            finally { nesting = before; }
        }
        internal void RejectDevice(Action callback)
        {
            object Get(object obj, string field) => obj.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(obj)!;
            var task = (Task<LimitWave?>)Get(ready!, "preparation");
            var stream = Get(task.Result!, "stream");
            var h = stream.GetType().GetField("handle", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handle = h.GetValue(stream);
            try { h.SetValue(stream, nint.Zero); callback(); }
            finally { h.SetValue(stream, handle); }
        }
    }
}
