namespace NasPool.Data;

public sealed class DeviceEntity
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public long SizeBytes { get; set; }
    public string? Class { get; set; }
    public long Seq { get; set; }
    public string LastPath { get; set; } = "";
    public string State { get; set; } = "active";
}
