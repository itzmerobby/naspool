using System.Text.Json.Serialization;

namespace NasPool.Protocol;

// One JSON object per line: the client sends a Request, the daemon answers with Replies.

/// <summary>A command, and the folder the client ran it from (for relative paths).</summary>
public sealed record Request(string[] Args, string Cwd);

/// <summary>A line of output or error text. The reply that carries Exit is the last one.</summary>
public sealed record Reply(string? Out = null, string? Error = null, int? Exit = null);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(Reply))]
public sealed partial class ProtocolJson : JsonSerializerContext;

public static class ControlSocket
{
    public static string Path =>
        Environment.GetEnvironmentVariable("NASPOOL_SOCKET")
        ?? (OperatingSystem.IsWindows()
            ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "naspool.sock")
            : "/run/naspool/naspool.sock");
}
