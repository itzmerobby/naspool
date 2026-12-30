using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using NasPool.Core;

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

public sealed class CursorEntity
{
    public string Class { get; set; } = "";
    public long Seq { get; set; }
}

public sealed class MetaEntity
{
    public int Id { get; set; } = 1;
    public long Revision { get; set; }
}

public sealed class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<DeviceEntity> Devices => Set<DeviceEntity>();
    public DbSet<EntryEntity> Entries => Set<EntryEntity>();
    public DbSet<CursorEntity> Cursors => Set<CursorEntity>();
    public DbSet<MetaEntity> Meta => Set<MetaEntity>();

    public static string ConnectionString(string dbPath) =>
        new SqliteConnectionStringBuilder { DataSource = Path.GetFullPath(dbPath), DefaultTimeout = 30 }.ToString();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<DeviceEntity>(e =>
        {
            e.ToTable("devices");
            e.HasKey(x => x.Id);
            e.Property(x => x.Label).IsRequired();
            e.Property(x => x.LastPath).IsRequired();
            e.Property(x => x.State).HasDefaultValue("active");
        });

        model.Entity<EntryEntity>(e =>
        {
            e.ToTable("entries");
            e.HasKey(x => x.Path);
            e.Property(x => x.Path).UseCollation("NOCASE");
            e.Property(x => x.Parent).UseCollation("NOCASE").IsRequired();
            e.Property(x => x.Name).IsRequired();
            e.HasIndex(x => x.Parent);
            e.HasIndex(x => x.DeviceId);
            e.HasIndex(x => x.Blob).IsUnique();
        });

        model.Entity<CursorEntity>(e =>
        {
            e.ToTable("cursors");
            e.HasKey(x => x.Class);
        });

        model.Entity<MetaEntity>(e =>
        {
            e.ToTable("meta");
            e.HasKey(x => x.Id);
            e.HasData(new MetaEntity { Id = 1, Revision = 0 });
        });
    }
}

/// <summary>
/// The SQLite catalog is the source of truth for "which device holds which file".
/// Round robin only decides where NEW data goes, so changing the device count never loses track of anything.
/// </summary>
public sealed class Catalog
{
    private readonly DbContextOptions<CatalogDbContext> _options;
    private readonly ILogger<Catalog> _logger;
    public string DbPath { get; }

    public Catalog(DbContextOptions<CatalogDbContext> options, ILogger<Catalog> logger)
    {
        _options = options;
        _logger = logger;
        using var db = Open();
        db.Database.EnsureCreated();
        db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
        DbPath = new SqliteConnectionStringBuilder(db.Database.GetConnectionString()!).DataSource;
        _logger.LogInformation("Catalog opened at {DbPath}", DbPath);
    }

    private CatalogDbContext Open() => new(_options);

    private static Device ToDevice(DeviceEntity e) =>
        new(e.Id, e.Label, e.SizeBytes, e.Class, e.LastPath, e.State, e.Seq);

    private static Entry ToEntry(EntryEntity e) =>
        new(e.Path, e.Name, e.IsDir, e.DeviceId, e.Blob, e.Size, new DateTime(e.Modified, DateTimeKind.Utc));

    private static readonly Entry Root = new("/", "", true, null, null, 0, DateTime.UnixEpoch);

    public static string Parent(string path)
    {
        var i = path.LastIndexOf('/');
        return i <= 0 ? "/" : path[..i];
    }

    private static string NameOf(string path) => path[(path.LastIndexOf('/') + 1)..];

    /// <summary>Use the parent's stored spelling so children always match it, whatever case the client sent.</summary>
    private static string Canonical(Entry parent, string name) =>
        parent.Path == "/" ? "/" + name : parent.Path + "/" + name;

    private static void BumpRevision(CatalogDbContext db) =>
        db.Database.ExecuteSqlRaw(
            "INSERT INTO \"meta\" (\"Id\", \"Revision\") VALUES (1, 1) ON CONFLICT(\"Id\") DO UPDATE SET \"Revision\" = \"Revision\" + 1;");

    private static EntryEntity? FindEntry(CatalogDbContext db, string path)
    {
        if (path == "/") return null;
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) conn.Open();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = "SELECT Path, Parent, Name, IsDir, DeviceId, Blob, Size, Modified FROM entries WHERE Path = @p LIMIT 1";
            var param = cmd.CreateParameter();
            param.ParameterName = "@p";
            param.Value = path;
            cmd.Parameters.Add(param);
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            return new EntryEntity
            {
                Path = r.GetString(0),
                Parent = r.GetString(1),
                Name = r.GetString(2),
                IsDir = r.GetInt64(3) != 0,
                DeviceId = r.IsDBNull(4) ? null : r.GetString(4),
                Blob = r.IsDBNull(5) ? null : r.GetString(5),
                Size = r.GetInt64(6),
                Modified = r.GetInt64(7)
            };
        }
        finally
        {
            if (opened) conn.Close();
        }
    }

    private static Entry RequireParent(CatalogDbContext db, string path)
    {
        if (path == "/") throw new PoolException(403, "Cannot create the root");
        var parentPath = Parent(path);
        if (parentPath == "/") return Root;
        var parent = FindEntry(db, parentPath);
        return parent is { IsDir: true } ? ToEntry(parent) : throw new PoolException(409, "Parent folder does not exist");
    }

    // substr/length are done inside SQLite so that non-BMP characters are counted consistently.
    private static List<Entry> RemoveTree(CatalogDbContext db, string path)
    {
        var p = path;
        var gone = new List<Entry>();
        using (var cmd = db.Database.GetDbConnection().CreateCommand())
        {
            cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = "SELECT Path, Name, IsDir, DeviceId, Blob, Size, Modified FROM entries WHERE (path=@p OR substr(path,1,length(@p)+1) = (@p || '/') COLLATE NOCASE)";
            var param = cmd.CreateParameter();
            param.ParameterName = "@p";
            param.Value = p;
            cmd.Parameters.Add(param);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                gone.Add(new Entry(
                    r.GetString(0),
                    r.GetString(1),
                    r.GetInt64(2) != 0,
                    r.IsDBNull(3) ? null : r.GetString(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.GetInt64(5),
                    new DateTime(r.GetInt64(6), DateTimeKind.Utc)));
            }
        }
        db.Database.ExecuteSqlInterpolated(
            $"DELETE FROM entries WHERE (path={p} OR substr(path,1,length({p})+1) = ({p} || '/') COLLATE NOCASE)");
        BumpRevision(db);
        return gone;
    }

    // ---- devices ----

    public List<Device> Devices()
    {
        using var db = Open();
        return db.Devices.AsNoTracking().OrderBy(d => d.Seq).ToList().Select(ToDevice).ToList();
    }

    public void SaveDevice(Device d)
    {
        var devId = d.Id;
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var row = db.Devices.FirstOrDefault(x => x.Id == devId);
        if (row == null)
        {
            row = new DeviceEntity
            {
                Id = d.Id,
                Seq = NextDeviceSeq(db)
            };
            db.Devices.Add(row);
        }
        row.Label = d.Label;
        row.SizeBytes = d.SizeBytes;
        row.Class = d.ClassOverride;
        row.LastPath = d.LastPath;
        row.State = d.State;
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
        _logger.LogInformation("Saved device {Label} ({Id}) state={State} at {Path}",
            d.Label, d.Id[..8], d.State, d.LastPath);
    }

    /// <summary>
    /// Round robin: the first eligible device after the one used last, wrapping around.
    /// The cursor is stored, so the rotation survives restarts, and is updated atomically.
    /// </summary>
    public Device? TakeTurn(string rotation, IReadOnlyList<Device> eligible, bool advance)
    {
        if (eligible.Count == 0) return null;
        var rot = rotation;
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var cursor = db.Cursors.FirstOrDefault(c => c.Class == rot);
        var last = cursor?.Seq ?? 0;
        var next = eligible.OrderBy(d => d.Seq).FirstOrDefault(d => d.Seq > last) ?? eligible.MinBy(d => d.Seq)!;
        if (advance)
        {
            if (cursor == null) db.Cursors.Add(new CursorEntity { Class = rot, Seq = next.Seq });
            else cursor.Seq = next.Seq;
            db.SaveChanges();
        }
        tx.Commit();
        return next;
    }

    public void SetLastPath(string id, string path)
    {
        var devId = id;
        using var db = Open();
        var row = db.Devices.FirstOrDefault(x => x.Id == devId);
        if (row != null && row.LastPath != path)
        {
            row.LastPath = path;
            db.SaveChanges();
            _logger.LogInformation("Device {Id} moved to {Path}", id[..8], path);
        }
    }

    public void DeleteDevice(string id)
    {
        var devId = id;
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var row = db.Devices.FirstOrDefault(x => x.Id == devId);
        if (row != null) db.Devices.Remove(row);
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
        _logger.LogInformation("Deleted device {Id}", id[..8]);
    }

    // ---- entries ----

    public Entry? Get(string path)
    {
        if (path == "/") return Root;
        using var db = Open();
        var row = FindEntry(db, path);
        return row == null ? null : ToEntry(row);
    }

    public List<Entry> Children(string path)
    {
        var p = path;
        using var db = Open();
        return db.Entries.AsNoTracking().Where(e => e.Parent == p).OrderBy(e => e.Name)
                 .ToList().Select(ToEntry).ToList();
    }

    public List<Entry> Files(string? deviceId = null)
    {
        var devId = deviceId;
        using var db = Open();
        return db.Entries.AsNoTracking()
                 .Where(e => !e.IsDir && (devId == null || e.DeviceId == devId))
                 .OrderBy(e => e.Path).ToList().Select(ToEntry).ToList();
    }

    public long UsedBytes()
    {
        using var db = Open();
        return db.Entries.AsNoTracking().Where(e => !e.IsDir).Sum(e => e.Size);
    }

    public long Revision()
    {
        using var db = Open();
        return db.Meta.AsNoTracking().Single(m => m.Id == 1).Revision;
    }

    public void CreateDirectory(string path)
    {
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        if (FindEntry(db, path) != null) throw new PoolException(405, "Already exists");
        var parent = RequireParent(db, path);
        var name = NameOf(path);
        db.Entries.Add(new EntryEntity
        {
            Path = Canonical(parent, name),
            Parent = parent.Path,
            Name = name,
            IsDir = true,
            Modified = DateTime.UtcNow.Ticks
        });
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
        _logger.LogDebug("Created directory {Path}", Canonical(parent, name));
    }

    /// <summary>Points a path at a freshly written blob. Returns the entry it replaced, if any.</summary>
    public Entry? CommitFile(string path, string deviceId, string blob, long size)
    {
        var p = path;
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var old = db.Entries.FirstOrDefault(e => e.Path == p);
        var replaced = old == null ? null : ToEntry(old);
        if (old is { IsDir: true }) throw new PoolException(405, "A folder has that name");
        var parent = RequireParent(db, path);
        var now = DateTime.UtcNow.Ticks;
        if (old == null)
        {
            var name = NameOf(path);
            db.Entries.Add(new EntryEntity
            {
                Path = Canonical(parent, name),
                Parent = parent.Path,
                Name = name,
                DeviceId = deviceId,
                Blob = blob,
                Size = size,
                Modified = now
            });
        }
        else
        {
            old.DeviceId = deviceId;
            old.Blob = blob;
            old.Size = size;
            old.Modified = now;
        }
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
        return replaced;
    }

    public void SetModified(string path, DateTime utc)
    {
        var p = path;
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var row = db.Entries.FirstOrDefault(e => e.Path == p);
        if (row != null) row.Modified = utc.Ticks;
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
    }

    /// <summary>Used by rebalance: only succeeds if nobody changed the file in the meantime.</summary>
    public bool Relocate(string oldBlob, string newDeviceId, string newBlob)
    {
        var ob = oldBlob;
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var row = db.Entries.FirstOrDefault(e => e.Blob == ob);
        if (row == null) return false;
        row.DeviceId = newDeviceId;
        row.Blob = newBlob;
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
        return true;
    }

    public List<Entry> Delete(string path)
    {
        if (path == "/") throw new PoolException(403, "Cannot delete the root");
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        if (FindEntry(db, path) == null) throw new PoolException(404, "Not found");
        var gone = RemoveTree(db, path);
        db.SaveChanges();
        tx.Commit();
        _logger.LogDebug("Deleted {Path} ({Count} entries)", path, gone.Count);
        return gone;
    }

    /// <summary>Rename/move is a catalog-only operation: no data is copied between devices.</summary>
    public (List<Entry> Replaced, bool Existed) Move(string src, string dst, bool overwrite)
    {
        using var db = Open();
        using var tx = db.Database.BeginTransaction();
        var sourceRow = FindEntry(db, src) ?? throw new PoolException(404, "Not found");
        var source = ToEntry(sourceRow);
        if (src == "/" || dst == "/") throw new PoolException(403, "Cannot move the root");
        if (src == dst) throw new PoolException(403, "Source and destination are the same");
        var caseOnly = string.Equals(src, dst, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (dst.StartsWith(src + "/", StringComparison.OrdinalIgnoreCase) ||
                          src.StartsWith(dst + "/", StringComparison.OrdinalIgnoreCase)))
            throw new PoolException(409, "Source and destination overlap");

        var replaced = new List<Entry>();
        var existed = !caseOnly && FindEntry(db, dst) != null;
        if (existed)
        {
            if (!overwrite) throw new PoolException(412, "Destination exists");
            replaced = RemoveTree(db, dst);
        }

        var parent = RequireParent(db, dst);
        var target = Canonical(parent, NameOf(dst));
        var p = source.Path;
        var pa = parent.Path;
        var n = NameOf(dst);
        db.Database.ExecuteSqlInterpolated($"""
            UPDATE entries SET
                parent = CASE WHEN path={p} THEN {pa} ELSE {target} || substr(parent, length({p})+1) END,
                name   = CASE WHEN path={p} THEN {n} ELSE name END,
                path   = {target} || substr(path, length({p})+1)
            WHERE (path={p} OR substr(path,1,length({p})+1) = ({p} || '/') COLLATE NOCASE);
            """);
        BumpRevision(db);
        db.SaveChanges();
        tx.Commit();
        _logger.LogDebug("Moved {Src} -> {Dst}", src, target);
        return (replaced, existed);
    }

    // ---- backup ----

    public void BackupTo(string file)
    {
        var tmp = file + ".tmp";
        File.Delete(tmp);
        using var db = Open();
        using var src = (SqliteConnection)db.Database.GetDbConnection();
        if (src.State != System.Data.ConnectionState.Open) src.Open();
        using (var dst = new SqliteConnection($"Data Source={tmp};Pooling=False"))
        {
            dst.Open();
            src.BackupDatabase(dst);
        }
        File.Move(tmp, file, overwrite: true);
    }

    private static long NextDeviceSeq(CatalogDbContext db) =>
        QueryScalar(db, "SELECT COALESCE(MAX(Seq), 0) + 1 FROM devices");

    private static long QueryScalar(CatalogDbContext db, string sql)
    {
        var conn = db.Database.GetDbConnection();
        var opened = conn.State != System.Data.ConnectionState.Open;
        if (opened) conn.Open();
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }
        finally
        {
            if (opened) conn.Close();
        }
    }
}
