namespace NasPool.Data;

public sealed class EntryEntity
{
    public string Path { get; set; } = "";
    public string Parent { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsDir { get; set; }
    public string? DeviceId { get; set; }
    public string? Blob { get; set; }
    public long Size { get; set; }
    public long Modified { get; set; }
}
