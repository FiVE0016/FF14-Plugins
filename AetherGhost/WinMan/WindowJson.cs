using System.Text.Json;
using System.Text.Json.Serialization;

namespace LocalToolkit.WinMan;

// Vector2 exposes fields. Preserve the existing X/Y layout and accept older
// Newtonsoft documents without routing plugin types through a host cache.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata,
    IncludeFields = true, WriteIndented = true, PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
    NumberHandling = JsonNumberHandling.AllowReadingFromString)]
[JsonSerializable(typeof(Configuration))]
[JsonSerializable(typeof(InstallerIconRepair.Report))]
internal sealed partial class WindowJson : JsonSerializerContext;

[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(FeatureBackup))]
[JsonSerializable(typeof(ResizeTrace.Frame))]
internal sealed partial class WindowRecordJson : JsonSerializerContext;
