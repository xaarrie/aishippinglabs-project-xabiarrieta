using Microsoft.EntityFrameworkCore;

#nullable disable
namespace ProjectTimeline.Database.Migrations;

public partial class FactClarificationAudit
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        base.BuildTargetModel(modelBuilder);
        FactClarificationAuditSnapshotModel.Configure(modelBuilder);
    }
}

// Frozen migration metadata; never call the mutable runtime model here.
internal static class FactClarificationAuditSnapshotModel
{
    internal static void Configure(ModelBuilder model)
    {
        const string p = "ProjectTimeline.DataAccessLogic.";
        var fact = model.Entity(p + "TimelineFact");
        fact.Property<Guid?>("InvalidationClarificationRevisionId").HasColumnType("uuid");
        fact.HasIndex("InvalidationClarificationRevisionId");
        fact.HasOne(p + "TimelineFactClarificationRevision", null).WithMany().HasForeignKey("InvalidationClarificationRevisionId").OnDelete(DeleteBehavior.Restrict);
        fact.ToTable("TimelineEntryFacts", t => t.HasCheckConstraint("CK_TimelineEntryFacts_InvalidationCause",
            "\"InvalidatedByFactId\" IS NULL OR (\"InvalidatedByFactId\" <> \"Id\" AND NOT \"Valid\" AND \"InvalidatedAtUtc\" IS NOT NULL AND ((\"InvalidationReviewId\" IS NOT NULL AND \"InvalidationClarificationRevisionId\" IS NULL) OR (\"InvalidationReviewId\" IS NULL AND \"InvalidationClarificationRevisionId\" IS NOT NULL)))"));
        var revision = model.Entity(p + "TimelineFactClarificationRevision");
        revision.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
        foreach (var name in new[] { "FactId", "GenerationId", "AdditionId", "PriorVersion", "Version" }) revision.Property<Guid>(name).HasColumnType("uuid");
        revision.Property<Guid?>("PriorRevisionId").HasColumnType("uuid");
        Required(revision, "Claim", 4000); Required(revision, "EntityKey", 300); Required(revision, "EntityType", 100);
        Required(revision, "SourceQuote", 20000); Required(revision, "SourceKind", 30); Required(revision, "Status", 30);
        revision.Property<string>("Reason").HasMaxLength(4000).HasColumnType("character varying(4000)");
        revision.Property<string>("RelatedJson").IsRequired().HasColumnType("text");
        revision.Property<string>("InvalidationsJson").IsRequired().HasColumnType("text");
        revision.HasKey("Id"); revision.HasIndex("FactId", "Version").IsUnique();
        revision.HasIndex("GenerationId"); revision.HasIndex("AdditionId"); revision.HasIndex("PriorRevisionId");
        revision.ToTable("TimelineFactClarificationRevisions");
        revision.HasOne(p + "TimelineFact", null).WithMany().HasForeignKey("FactId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        revision.HasOne(p + "TimelineFactProposal", null).WithMany().HasForeignKey("GenerationId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        revision.HasOne(p + "TimelineFactAddition", null).WithMany().HasForeignKey("AdditionId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        revision.HasOne(p + "TimelineFactClarificationRevision", null).WithMany().HasForeignKey("PriorRevisionId").OnDelete(DeleteBehavior.Restrict);
        var attempt = model.Entity(p + "TimelineFactClarificationAttempt");
        attempt.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("uuid");
        foreach (var name in new[] { "FactId", "ActorId", "InputVersion", "OutputVersion" }) attempt.Property<Guid>(name).HasColumnType("uuid");
        attempt.Property<Guid?>("RevisionId").HasColumnType("uuid");
        attempt.Property<DateTime>("AtUtc").HasColumnType("timestamp with time zone");
        attempt.Property<bool>("Changed").HasColumnType("boolean");
        Required(attempt, "Explanation", 4000); Required(attempt, "Outcome", 30);
        attempt.HasKey("Id"); attempt.HasIndex("FactId"); attempt.HasIndex("ActorId"); attempt.HasIndex("RevisionId");
        attempt.ToTable("TimelineFactClarificationAttempts");
        attempt.HasOne(p + "TimelineFact", null).WithMany().HasForeignKey("FactId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        attempt.HasOne(p + "User", null).WithMany().HasForeignKey("ActorId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        attempt.HasOne(p + "TimelineFactClarificationRevision", null).WithMany().HasForeignKey("RevisionId").OnDelete(DeleteBehavior.Restrict);
    }
    private static void Required(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder entity, string name, int max) =>
        entity.Property<string>(name).IsRequired().HasMaxLength(max).HasColumnType($"character varying({max})");
}
