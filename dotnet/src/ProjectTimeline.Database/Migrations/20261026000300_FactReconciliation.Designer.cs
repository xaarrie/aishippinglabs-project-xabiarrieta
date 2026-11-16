using Microsoft.EntityFrameworkCore;

#nullable disable
namespace ProjectTimeline.Database.Migrations;

public partial class FactReconciliation
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        base.BuildTargetModel(modelBuilder);
        FactReconciliationSnapshotModel.Configure(modelBuilder);
    }
}

// Frozen additive metadata; historical targets do not depend on current runtime mapping.
internal static class FactReconciliationSnapshotModel
{
    public static void Configure(ModelBuilder model)
    {
        const string prefix = "ProjectTimeline.DataAccessLogic.";
        var fact = model.Entity(prefix + "TimelineFact");
        fact.Property<Guid>("Version").IsConcurrencyToken().HasColumnType("uuid");
        fact.Property<string>("ConflictReason").HasMaxLength(4000).HasColumnType("character varying(4000)");
        var relation = model.Entity(prefix + "TimelineFactRelation");
        relation.Property<Guid>("FactId").HasColumnType("uuid");
        relation.Property<Guid>("RelatedFactId").HasColumnType("uuid");
        relation.HasKey("FactId", "RelatedFactId");
        relation.HasIndex("RelatedFactId");
        relation.ToTable("TimelineFactRelations");
        relation.HasOne(prefix + "TimelineFact", null).WithMany().HasForeignKey("FactId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        relation.HasOne(prefix + "TimelineFact", null).WithMany().HasForeignKey("RelatedFactId").OnDelete(DeleteBehavior.Restrict).IsRequired();
    }
}
