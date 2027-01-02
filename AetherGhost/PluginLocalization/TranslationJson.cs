using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace LocalToolkit;

// Keep the metadata in this plugin's collectible context. The default JSON
// resolver otherwise holds the Screen types from every previous hot reload.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, string[]>>))]
[JsonSerializable(typeof(BossModChinese.Screen), TypeInfoPropertyName = "BossScreen")]
[JsonSerializable(typeof(VerifiedScreenTranslation.Screen), TypeInfoPropertyName = "VerifiedScreen")]
[JsonSerializable(typeof(WrathComboChinese.Screen), TypeInfoPropertyName = "WrathScreen")]
[JsonSerializable(typeof(BossModChinese.Screen[]), TypeInfoPropertyName = "BossScreens")]
[JsonSerializable(typeof(VerifiedScreenTranslation.Screen[]), TypeInfoPropertyName = "VerifiedScreens")]
[JsonSerializable(typeof(WrathComboChinese.Screen[]), TypeInfoPropertyName = "WrathScreens")]
internal sealed partial class TranslationJson : JsonSerializerContext
{
    internal static T Read<T>(Stream input, string resource)
    {
        if (Default.GetTypeInfo(typeof(T)) is not JsonTypeInfo<T> info)
            throw new NotSupportedException(resource);
        return JsonSerializer.Deserialize(input, info) ?? throw new InvalidDataException(resource);
    }
}
