namespace NasPool.Core;

public sealed record Device(string Id, string Label, long SizeBytes, string? ClassOverride, string LastPath, string State, long Seq = 0);

public sealed record Entry(string Path, string Name, bool IsDir, string? DeviceId,
                           string? Blob, long Size, DateTime Modified);

public sealed record Marker(string Id, string Label, DateTime Created);

/// <summary>An error that maps directly to an HTTP status code.</summary>
public sealed class PoolException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public static class Format
{
    public static string Size(long b) => b >= 1L << 30
        ? $"{b / (double)(1L << 30):0.0} GiB"
        : $"{b / (double)(1L << 20):0.0} MiB";
}
