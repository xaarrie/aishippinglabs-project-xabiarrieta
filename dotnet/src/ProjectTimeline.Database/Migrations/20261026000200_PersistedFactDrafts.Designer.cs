using Microsoft.EntityFrameworkCore;

#nullable disable
namespace ProjectTimeline.Database.Migrations;

public partial class PersistedFactDrafts
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        base.BuildTargetModel(modelBuilder);
        PersistedFactDraftsSnapshotModel.Configure(modelBuilder);
    }
}

// Frozen additive metadata; historical migration targets stay unchanged.
internal static class PersistedFactDraftsSnapshotModel
{
    public static void Configure(ModelBuilder model)
    {
        var fact = model.Entity("ProjectTimeline.DataAccessLogic.TimelineFact");
        fact.Property<string>("Status").IsRequired().HasMaxLength(30).IsConcurrencyToken().HasColumnType("character varying(30)");
        fact.ToTable("TimelineEntryFacts", t => t.HasCheckConstraint("CK_TimelineEntryFacts_Status",
            "\"Status\" IN ('Draft', 'Accepted', 'Conflict', 'Invalidated') AND ((\"Status\" = 'Invalidated') = NOT \"Valid\")"));
    }
}
