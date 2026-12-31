using System.Text.Json.Serialization;

namespace NasPool.Core;

[JsonSerializable(typeof(Marker))]
public sealed partial class MarkerJsonContext : JsonSerializerContext;
