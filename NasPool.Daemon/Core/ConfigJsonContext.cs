using System.Text.Json;
using System.Text.Json.Serialization;

namespace NasPool.Core;

[JsonSourceGenerationOptions(
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(Config))]
public sealed partial class ConfigJsonContext : JsonSerializerContext;
