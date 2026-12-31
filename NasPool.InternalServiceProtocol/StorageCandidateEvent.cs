namespace NasPool.InternalServiceProtocol;

public sealed record StorageCandidateEvent
{
    public required string DeviceType { get; init; }  // "disk", "partition"
    public required string DeviceName { get; init; }  // "/dev/sda", "/dev/sda1"
    public required string Action { get; init; }      // "add", "remove"
    public long DiskSequence { get; init; }
    public string? Bus { get; init; }                 // "usb"
    public string? UsbSerial { get; init; }
    public string? PartitionTableType { get; init; }  // "gpt"
    public string[] DevLinks { get; init; } = [];
    public string? FileSystemUuid { get; init; }
    public string? FileSystemType { get; init; }      // "ext4"
    public string? FileSystemUsage { get; init; }     // "filesystem"
    public ulong? DeviceSize { get; init; }           // bytes
    public string? PartitionEntryUuid { get; init; }  // unique per partition
    public string? PartitionEntryType { get; init; }  // partition type GUID
}
