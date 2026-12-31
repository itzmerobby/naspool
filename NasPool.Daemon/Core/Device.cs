namespace NasPool.Core;

public sealed record Device(string Id, string Label, long SizeBytes, string? ClassOverride, string LastPath, string State, long Seq = 0);
