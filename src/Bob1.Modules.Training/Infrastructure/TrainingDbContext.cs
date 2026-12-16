namespace Bob1.Modules.Training.Infrastructure;

internal sealed class TrainingDbContext(DbContextOptions<TrainingDbContext> options) : DbContext(options)
{
    public DbSet<TrainingSeries> Series => Set<TrainingSeries>();
    public DbSet<TrainingSession> Sessions => Set<TrainingSession>();
    public DbSet<TrainingRegistration> Registrations => Set<TrainingRegistration>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<TrainingSeries>(e =>
        {
            e.ToTable("training_series");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Title).HasMaxLength(100);
            e.Property(x => x.Location).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.Property(x => x.Days).HasConversion<int>();
            e.HasIndex(x => x.TeamId);
        });

        b.Entity<TrainingSession>(e =>
        {
            e.ToTable("training_sessions");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Title).HasMaxLength(100);
            e.Property(x => x.Location).HasMaxLength(200);
            e.Property(x => x.Notes).HasMaxLength(1000);
            e.Property(x => x.CancelReason).HasMaxLength(300);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Ignore(x => x.ConfirmedCount);
            e.Ignore(x => x.PendingCount);
            // Optimistic concurrency token, bumped on every update (same approach as Participation's slots).
            e.Property<int>("Version").IsConcurrencyToken();
            e.HasMany(x => x.Registrations).WithOne().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Registrations).UsePropertyAccessMode(PropertyAccessMode.Field);
            e.HasIndex(x => new { x.TeamId, x.StartsAtUtc });
            e.HasIndex(x => x.SeriesId);
        });

        b.Entity<TrainingRegistration>(e =>
        {
            e.ToTable("training_registrations");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.SessionId, x.UserId }).IsUnique();
            e.HasIndex(x => x.UserId);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        BumpConcurrencyTokens();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        BumpConcurrencyTokens();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void BumpConcurrencyTokens()
    {
        // A registration changing is a change of its session (capacity race): bump the session's token too.
        var sessionIds = ChangeTracker.Entries<TrainingRegistration>()
            .Where(e => e.State is EntityState.Added or EntityState.Modified).Select(e => e.Entity.SessionId).ToHashSet();
        foreach (var entry in ChangeTracker.Entries<TrainingSession>()
                     .Where(e => e.State == EntityState.Unchanged && sessionIds.Contains(e.Entity.Id)).ToList())
            entry.State = EntityState.Modified;

        foreach (var entry in ChangeTracker.Entries<TrainingSession>().Where(e => e.State == EntityState.Modified))
        {
            var version = entry.Property("Version");
            version.CurrentValue = (int)(version.CurrentValue ?? 0) + 1;
        }
    }
}
