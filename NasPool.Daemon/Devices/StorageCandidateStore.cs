using System.Text;
using NasPool.InternalServiceProtocol;

namespace NasPool.Devices;

/// <summary>
/// The storage candidates reported by naspool-watcherd. This is the sole source of
/// device discovery: no filesystem polling of ScanPaths or DriveInfo.GetDrives().
/// </summary>
public sealed class StorageCandidateStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, StorageCandidateEvent> _candidates = new(StringComparer.Ordinal);

    /// <summary>Replaces the candidate list with a full watcher scan.</summary>
    public void Initial(IEnumerable<StorageCandidateEvent> candidates)
    {
        lock (_gate)
        {
            _candidates.Clear();
            foreach (var c in candidates)
                if (!string.IsNullOrEmpty(c.DeviceName))
                    _candidates[c.DeviceName] = c;
        }
    }

    /// <summary>Applies one udev add/remove event. Unknown removals are ignored.</summary>
    public void Incremental(StorageCandidateEvent candidate)
    {
        if (string.IsNullOrEmpty(candidate.DeviceName)) return;
        lock (_gate)
        {
            switch (candidate.Action)
            {
                case "add":
                    _candidates[candidate.DeviceName] = candidate;
                    break;
                case "remove":
                    _candidates.Remove(candidate.DeviceName);
                    break;
            }
        }
    }

    public IReadOnlyList<StorageCandidateEvent> Snapshot()
    {
        lock (_gate) return [.. _candidates.Values];
    }

    /// <summary>Mount points of the current candidates, resolved from /proc/mounts.</summary>
    public IReadOnlyList<string> Roots()
    {
        var current = Snapshot();
        if (current.Count == 0) return [];

        var byDevice = new HashSet<string>(current.Select(c => c.DeviceName), StringComparer.Ordinal);
        var byLink = new Dictionary<string, string>(StringComparer.Ordinal);
        var byUuid = new Dictionary<string, string>(StringComparer.Ordinal);
        var byPartUuid = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var c in current)
        {
            foreach (var link in c.DevLinks)
                if (Normalize(link) is { } path) byLink[path] = c.DeviceName;
            if (c.FileSystemUuid is { Length: > 0 }) byUuid["UUID=" + c.FileSystemUuid] = c.DeviceName;
            if (c.PartitionEntryUuid is { Length: > 0 }) byPartUuid["PARTUUID=" + c.PartitionEntryUuid] = c.DeviceName;
        }

        var roots = new List<string>();
        foreach (var (source, target) in ReadMounts())
        {
            if (!Matches(source, byDevice, byLink, byUuid, byPartUuid)) continue;
            var root = Path.TrimEndingDirectorySeparator(target);
            if (!roots.Contains(root, StringComparer.Ordinal)) roots.Add(root);
        }
        return roots;
    }

    private static bool Matches(
        string source,
        HashSet<string> byDevice,
        Dictionary<string, string> byLink,
        Dictionary<string, string> byUuid,
        Dictionary<string, string> byPartUuid)
    {
        if (byDevice.Contains(source) || byLink.ContainsKey(source) ||
            byUuid.ContainsKey(source) || byPartUuid.ContainsKey(source))
            return true;

        // /proc/mounts often records the symlink used at mount time (/dev/disk/by-uuid/...).
        if (Normalize(source) is not { } path) return false;
        if (byDevice.Contains(path) || byLink.ContainsKey(path)) return true;
        return ResolveLink(path) is { } real && byDevice.Contains(real);
    }

    private static string? Normalize(string path) =>
        path.StartsWith('/') ? Path.GetFullPath(path) : null;

    private static string? ResolveLink(string path)
    {
        try { return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // /proc/mounts: "<source> <target> <fstype> <options> <dump> <pass>", with octal escapes.
    private static IEnumerable<(string Source, string Target)> ReadMounts()
    {
        if (!OperatingSystem.IsLinux()) yield break;
        string[] lines;
        try { lines = File.ReadAllLines("/proc/mounts"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }

        foreach (var line in lines)
        {
            var parts = line.Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2) yield return (Unescape(parts[0]), Unescape(parts[1]));
        }
    }

    private static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 3 < s.Length &&
                s[i + 1] is >= '0' and <= '7' && s[i + 2] is >= '0' and <= '7' && s[i + 3] is >= '0' and <= '7')
            {
                sb.Append((char)((s[i + 1] - '0') * 64 + (s[i + 2] - '0') * 8 + (s[i + 3] - '0')));
                i += 3;
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }
}
