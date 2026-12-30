using System.Text.Json.Serialization;

namespace NasPool.Protocol;

// The API of naspoold: HTTP with JSON bodies over a Unix socket.
//
//   GET    /v1/devices                 -> DeviceInfo[]
//   POST   /v1/devices      AddDevice  -> DeviceInfo
//   DELETE /v1/devices/{label or id}   -> RemoveResult
//   POST   /v1/rebalance    Rebalance  -> RebalanceResult
//   GET    /v1/files?path=             -> FileLocation
//   POST   /v1/verify                  -> VerifyResult
//   POST   /v1/gc           Collect    -> CollectResult
//   POST   /v1/backup                  -> 204
//
// A failed request has a 4xx or 5xx status and an ApiError body.

public sealed record AddDevice(string Path, string? Label = null, string? Class = null);
public sealed record Rebalance(bool DryRun = false);
public sealed record Collect(bool Delete = false);

public sealed record DeviceInfo(
    string Id, string Label, string State, string Class, long SizeBytes,
    int Files, long UsedBytes, string? OnlineAt, long? FreeBytes);
public sealed record RemoveResult(string Label, bool Removed, int FilesLeft, string[] Messages);
public sealed record RebalanceResult(int Moved, long Bytes, int Skipped, string[] Messages);
public sealed record FileLocation(string Device, string? BlobPath);
public sealed record VerifyResult(int Problems, string[] Messages);
public sealed record CollectResult(int Count, long Bytes, bool Deleted, string[] Messages);
public sealed record ApiError(string Error);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AddDevice))]
[JsonSerializable(typeof(Rebalance))]
[JsonSerializable(typeof(Collect))]
[JsonSerializable(typeof(DeviceInfo))]
[JsonSerializable(typeof(DeviceInfo[]))]
[JsonSerializable(typeof(RemoveResult))]
[JsonSerializable(typeof(RebalanceResult))]
[JsonSerializable(typeof(FileLocation))]
[JsonSerializable(typeof(VerifyResult))]
[JsonSerializable(typeof(CollectResult))]
[JsonSerializable(typeof(ApiError))]
public sealed partial class ProtocolJson : JsonSerializerContext;

public static class ControlSocket
{
    public static string Path =>
        Environment.GetEnvironmentVariable("NASPOOL_SOCKET")
        ?? (OperatingSystem.IsWindows()
            ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "naspool.sock")
            : "/run/naspool/naspool.sock");
}
