namespace NasPool.InternalServiceProtocol;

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
