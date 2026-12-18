namespace Bob1.Modules.Media.Infrastructure;

internal sealed class MediaDbContext(DbContextOptions<MediaDbContext> options) : DbContext(options)
{
    public DbSet<MediaFile> Files => Set<MediaFile>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<MediaFile>(e =>
        {
            e.ToTable("media_files");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.Data).HasColumnType("bytea");
            e.HasIndex(x => x.OwnerUserId);
        });
    }
}
