namespace NasPool.Core;

public sealed record Entry(string Path, string Name, bool IsDir, string? DeviceId,
                           string? Blob, long Size, DateTime Modified);
