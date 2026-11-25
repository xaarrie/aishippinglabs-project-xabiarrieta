using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Maps project timeline data and guards changes to fact evidence before saving.</summary>
/// <param name="options">The Entity Framework Core options for this context.</param>
public sealed partial class ProjectTimelineDbContext(DbContextOptions<ProjectTimelineDbContext> options)
    : DbContext(options)
{
    /// <summary>Gets the account set.</summary>
    public DbSet<User> Users => Set<User>();

    /// <summary>Gets the global account role set.</summary>
    public DbSet<UserRole> UserRoles => Set<UserRole>();

    /// <summary>Gets the project set.</summary>
    public DbSet<Project> Projects => Set<Project>();

    /// <summary>Gets the project membership set.</summary>
    public DbSet<ProjectParticipant> ProjectParticipants => Set<ProjectParticipant>();

    /// <summary>Gets the project role set.</summary>
    public DbSet<ProjectRole> ProjectRoles => Set<ProjectRole>();

    /// <summary>Gets the timeline set.</summary>
    public DbSet<Timeline> Timelines => Set<Timeline>();

    /// <summary>Gets the authored timeline entry set.</summary>
    public DbSet<TimelineEntry> TimelineEntries => Set<TimelineEntry>();

    /// <summary>Gets the entry attachment metadata set.</summary>
    public DbSet<TimelineArtifact> TimelineArtifacts => Set<TimelineArtifact>();

    /// <summary>Gets the timeline snapshot set.</summary>
    public DbSet<TimelineSnapshot> TimelineSnapshots => Set<TimelineSnapshot>();

    /// <summary>Gets the links between snapshots and timeline entries.</summary>
    public DbSet<TimelineSnapshotEntry> TimelineSnapshotEntries => Set<TimelineSnapshotEntry>();

    /// <summary>Gets the merge request set.</summary>
    public DbSet<MergeRequest> MergeRequests => Set<MergeRequest>();

    /// <summary>Gets the password recovery state set.</summary>
    public DbSet<PasswordRecoveryState> PasswordRecoveryStates => Set<PasswordRecoveryState>();

    /// <summary>Registers pgvector support when the context already uses Npgsql.</summary>
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        // Keep other database providers on their existing configuration path.
        if (optionsBuilder.Options.Extensions.Any(x => x.GetType().Name == "NpgsqlOptionsExtension"))
            optionsBuilder.UseNpgsql(o => o.UseVector());
    }

    /// <summary>Configures the entity mappings, indexes and relationships used by this context.</summary>
    protected override void OnModelCreating(ModelBuilder b)
    {
        // Fact mappings depend on the provider; entry clarification mappings do not.
        TimelineFactModel.Configure(b, Database.IsNpgsql());
        TimelineEntryClarificationModel.Configure(b);
        if (Database.IsNpgsql())
            b.HasPostgresExtension("vector");

        foreach (var type in new[]
        {
            typeof(User), typeof(UserRole), typeof(Project), typeof(ProjectParticipant), typeof(ProjectRole),
            typeof(Timeline), typeof(TimelineEntry), typeof(TimelineArtifact), typeof(TimelineSnapshot),
            typeof(TimelineSnapshotEntry), typeof(MergeRequest), typeof(PasswordRecoveryState)
        })
            b.Entity(type).Property<DateTime>(nameof(AuditedEntity.CreatedAtUtc)).IsRequired();

        b.Entity<User>().Property(x => x.Email).HasMaxLength(320).IsRequired();
        b.Entity<User>().HasIndex(x => x.Email).IsUnique();
        b.Entity<User>().Property(x => x.DisplayName).HasMaxLength(160).IsRequired();
        b.Entity<User>().Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
        b.Entity<User>().Property(x => x.IDUserRole).IsRequired();

        b.Entity<UserRole>().Property(x => x.RoleName).HasMaxLength(40).IsRequired();
        b.Entity<UserRole>().HasIndex(x => x.RoleName).IsUnique();
        b.Entity<User>().HasOne(x => x.UserRole).WithMany(x => x.Users)
            .HasForeignKey(x => x.IDUserRole).OnDelete(DeleteBehavior.Restrict);

        b.Entity<Project>().Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Entity<Project>().HasIndex(x => x.Code).IsUnique();
        b.Entity<Project>().Property(x => x.Name).HasMaxLength(160).IsRequired();
        b.Entity<Project>().Property(x => x.Description).HasMaxLength(2000);

        // Composite indexes scope memberships, role names and timeline codes to a project.
        b.Entity<ProjectParticipant>().Property(x => x.ProjectRoleName).HasMaxLength(40).IsRequired();
        b.Entity<ProjectParticipant>().HasIndex(x => new { x.ProjectId, x.UserId }).IsUnique();

        b.Entity<ProjectRole>().Property(x => x.Name).HasMaxLength(40).IsRequired();
        b.Entity<ProjectRole>().HasIndex(x => new { x.ProjectId, x.Name }).IsUnique();

        b.Entity<Timeline>().Property(x => x.Code).HasMaxLength(32).IsRequired();
        b.Entity<Timeline>().HasIndex(x => new { x.ProjectId, x.Code }).IsUnique();
        b.Entity<Timeline>().Property(x => x.Name).HasMaxLength(160).IsRequired();

        b.Entity<TimelineEntry>().Property(x => x.Title).HasMaxLength(200).IsRequired();
        b.Entity<TimelineEntry>().Property(x => x.Content).HasMaxLength(20000).IsRequired();
        b.Entity<TimelineEntry>().Property(x => x.Status).HasMaxLength(30).IsRequired();
        b.Entity<TimelineEntry>().HasIndex(x => new { x.TimelineId, x.EntryNumber }).IsUnique();

        b.Entity<TimelineSnapshot>().Property(x => x.SummaryContent).HasMaxLength(20000).IsRequired();
        b.Entity<TimelineSnapshot>().HasIndex(x => new { x.TimelineId, x.SnapshotNumber }).IsUnique();
        b.Entity<TimelineSnapshot>().Property(x => x.CapturedAtUtc).IsRequired();

        // Deleting a snapshot removes its links, but a linked entry cannot be deleted first.
        b.Entity<TimelineSnapshotEntry>().HasIndex(x => new { x.SnapshotId, x.EntryId }).IsUnique();
        b.Entity<TimelineSnapshotEntry>().HasOne(x => x.Snapshot).WithMany(x => x.Entries)
            .HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<TimelineSnapshotEntry>().HasOne(x => x.Entry).WithMany(x => x.SnapshotEntries)
            .HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);

        b.Entity<TimelineArtifact>().Property(x => x.FileName).HasMaxLength(255).IsRequired();
        b.Entity<TimelineArtifact>().Property(x => x.RelativePath).HasMaxLength(1024).IsRequired();

        b.Entity<MergeRequest>().Property(x => x.Summary).HasMaxLength(4000).IsRequired();
        b.Entity<MergeRequest>().Property(x => x.Status).HasMaxLength(30).IsRequired();

        b.Entity<PasswordRecoveryState>().Property(x => x.TokenHash).HasMaxLength(128).IsRequired();
        b.Entity<PasswordRecoveryState>().HasIndex(x => x.TokenHash).IsUnique();
        b.Entity<PasswordRecoveryState>().Property(x => x.ExpiresAtUtc).IsRequired();

        // Preserve required owner and author references; the primary timeline is optional.
        b.Entity<Project>().HasOne(x => x.Owner).WithMany()
            .HasForeignKey(x => x.OwnerId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<Project>().HasOne(x => x.PrimaryTimeline).WithMany()
            .HasForeignKey(x => x.PrimaryTimelineId).OnDelete(DeleteBehavior.SetNull);
        b.Entity<Project>().HasIndex(x => x.PrimaryTimelineId);
        b.Entity<TimelineEntry>().HasOne(x => x.Author).WithMany()
            .HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
        b.Entity<MergeRequest>().HasOne(x => x.Author).WithMany()
            .HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Restrict);
    }

    /// <summary>Saves validated changes synchronously and accepts tracked changes on success.</summary>
    public override int SaveChanges() => SaveChanges(true);

    /// <summary>Validates fact evidence and applies audit timestamps before saving synchronously.</summary>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        // Use the same evidence guard for both save entry points.
        ValidateFactsAsync(default).GetAwaiter().GetResult();
        Stamp();
        var count = base.SaveChanges(acceptAllChangesOnSuccess);
        stagedClarification = null;
        return count;
    }

    /// <summary>Saves validated changes asynchronously and accepts tracked changes on success.</summary>
    public override Task<int> SaveChangesAsync(CancellationToken ct = default) => SaveChangesAsync(true, ct);

    /// <summary>Validates fact evidence and applies audit timestamps before saving asynchronously.</summary>
    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        await ValidateFactsAsync(ct);
        Stamp();
        var count = await base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);

        // Clear the clarification stage only after the underlying save succeeds.
        stagedClarification = null;
        return count;
    }

    /// <summary>Assigns a shared UTC timestamp to newly created and modified audited entities.</summary>
    private void Stamp()
    {
        var now = DateTime.UtcNow;
        foreach (var e in ChangeTracker.Entries<AuditedEntity>())
        {
            if (e.State == EntityState.Added)
                e.Entity.CreatedAtUtc = now;

            if (e.State is EntityState.Added or EntityState.Modified)
                e.Entity.UpdatedAtUtc = now;
        }
    }
}
