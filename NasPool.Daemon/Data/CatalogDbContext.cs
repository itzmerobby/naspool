using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace NasPool.Data;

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
