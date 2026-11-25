using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ProjectTimeline.DataAccessLogic;

/// <summary>Defines mappings for facts, their evidence and related processing jobs.</summary>
public static class TimelineFactModel
{
    /// <summary>Configures fact storage, relationships and concurrency, enabling vector mapping for PostgreSQL.</summary>
    public static void Configure(ModelBuilder b, bool postgres)
    {
        b.Entity<Timeline>().Property(x => x.FactRevision).IsConcurrencyToken();
        // Existing columns are compare-and-swap tokens; this needs no schema migration.
        foreach (var name in new[] { "Title", "Content", "TimelineId", "EntryNumber", "AuthorId", "Status", "CreatedAtUtc" })
            b.Entity<TimelineEntry>().Property(name).IsConcurrencyToken();

        // Keep the persisted validity flag consistent with the fact status.
        var fact = b.Entity<TimelineFact>();
        fact.ToTable("TimelineEntryFacts", t => t.HasCheckConstraint("CK_TimelineEntryFacts_Status",
            "\"Status\" IN ('Draft', 'Accepted', 'Conflict', 'Invalidated') AND ((\"Status\" = 'Invalidated') = NOT \"Valid\")"));
        fact.Property(x => x.Status).IsRequired().HasMaxLength(30).IsConcurrencyToken();
        fact.Property(x => x.Version).IsConcurrencyToken();
        fact.Property(x => x.ConflictReason).HasMaxLength(4000);

        var relation = b.Entity<TimelineFactRelation>();
        relation.ToTable("TimelineFactRelations");
        relation.HasKey(x => new { x.FactId, x.RelatedFactId });
        relation.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.FactId).OnDelete(DeleteBehavior.Restrict);
        relation.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.RelatedFactId).OnDelete(DeleteBehavior.Restrict);

        // Enforce one provenance shape and, where present, one causal invalidation path per fact.
        fact.ToTable("TimelineEntryFacts", t => t.HasCheckConstraint("CK_TimelineEntryFacts_Origin",
            "(\"ExtractionJobId\" IS NULL AND \"CandidateKey\" IS NULL AND \"CreationReviewId\" IS NOT NULL AND \"AdditionId\" IS NOT NULL) OR (\"ExtractionJobId\" IS NOT NULL AND \"CandidateKey\" IS NOT NULL AND \"CreationReviewId\" IS NULL AND \"AdditionId\" IS NULL AND \"SourceKind\" = 'Entry' AND \"ClarificationEvidence\" = '')"));
        fact.ToTable("TimelineEntryFacts", t => t.HasCheckConstraint("CK_TimelineEntryFacts_InvalidationCause",
            "\"InvalidatedByFactId\" IS NULL OR (\"InvalidatedByFactId\" <> \"Id\" AND NOT \"Valid\" AND \"InvalidatedAtUtc\" IS NOT NULL AND ((\"InvalidationReviewId\" IS NOT NULL AND \"InvalidationClarificationRevisionId\" IS NULL) OR (\"InvalidationReviewId\" IS NULL AND \"InvalidationClarificationRevisionId\" IS NOT NULL)))"));
        fact.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.InvalidatedByFactId).OnDelete(DeleteBehavior.Restrict);
        fact.HasOne<TimelineFactJob>().WithMany().HasForeignKey(x => x.ExtractionJobId).OnDelete(DeleteBehavior.Restrict);
        fact.Property(x => x.CandidateKey).HasMaxLength(64);
        fact.HasIndex(x => new { x.ExtractionJobId, x.CandidateKey }).IsUnique();
        fact.HasOne<TimelineEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        fact.HasOne<TimelineFactProposal>().WithMany().HasForeignKey(x => x.CreationReviewId).OnDelete(DeleteBehavior.Restrict);
        fact.HasOne<TimelineFactProposal>().WithMany().HasForeignKey(x => x.InvalidationReviewId).OnDelete(DeleteBehavior.Restrict);
        fact.HasOne<TimelineFactClarificationRevision>().WithMany().HasForeignKey(x => x.InvalidationClarificationRevisionId).OnDelete(DeleteBehavior.Restrict);
        fact.HasOne<TimelineFactAddition>().WithMany().HasForeignKey(x => x.AdditionId).OnDelete(DeleteBehavior.Restrict);
        fact.HasIndex(x => x.AdditionId).IsUnique();
        fact.HasIndex(x => new { x.EntryId, x.Valid });
        Text(fact.Property(x => x.Claim), 4000);
        Text(fact.Property(x => x.EntityKey), 300);
        Text(fact.Property(x => x.EntityType), 100);
        Text(fact.Property(x => x.SourceQuote), 20000);
        Text(fact.Property(x => x.SourceKind), 30);
        Text(fact.Property(x => x.SourceFingerprint), 64);
        Text(fact.Property(x => x.ClarificationEvidence), 20000);
        Text(fact.Property(x => x.EmbeddingModel), 100);

        if (postgres)
        {
            fact.Property(x => x.Embedding).HasColumnType("vector(1536)");
            fact.HasIndex(x => new { x.Claim, x.EntityKey, x.EntityType }).HasDatabaseName("IX_TimelineEntryFacts_FullText")
                .HasMethod("gin").IsTsVectorExpressionIndex("simple");
        }
        else
            fact.Ignore(x => x.Embedding); // Explicitly no vector support on SQLite/InMemory.

        var revision = b.Entity<TimelineFactClarificationRevision>();
        revision.ToTable("TimelineFactClarificationRevisions");
        revision.HasKey(x => x.Id);
        revision.HasIndex(x => new { x.FactId, x.Version }).IsUnique();
        revision.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.FactId).OnDelete(DeleteBehavior.Restrict);
        revision.HasOne<TimelineFactProposal>().WithMany().HasForeignKey(x => x.GenerationId).OnDelete(DeleteBehavior.Restrict);
        revision.HasOne<TimelineFactAddition>().WithMany().HasForeignKey(x => x.AdditionId).OnDelete(DeleteBehavior.Restrict);
        revision.HasOne<TimelineFactClarificationRevision>().WithMany().HasForeignKey(x => x.PriorRevisionId).OnDelete(DeleteBehavior.Restrict);
        Text(revision.Property(x => x.Claim), 4000);
        Text(revision.Property(x => x.EntityKey), 300);
        Text(revision.Property(x => x.EntityType), 100);
        Text(revision.Property(x => x.SourceQuote), 20000);
        Text(revision.Property(x => x.SourceKind), 30);
        Text(revision.Property(x => x.Status), 30);
        revision.Property(x => x.Reason).HasMaxLength(4000);
        revision.Property(x => x.RelatedJson).HasColumnType("text").IsRequired();
        revision.Property(x => x.InvalidationsJson).HasColumnType("text").IsRequired();

        var attempt = b.Entity<TimelineFactClarificationAttempt>();
        attempt.ToTable("TimelineFactClarificationAttempts");
        attempt.HasKey(x => x.Id);
        attempt.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.FactId).OnDelete(DeleteBehavior.Restrict);
        attempt.HasOne<User>().WithMany().HasForeignKey(x => x.ActorId).OnDelete(DeleteBehavior.Restrict);
        attempt.HasOne<TimelineFactClarificationRevision>().WithMany().HasForeignKey(x => x.RevisionId).OnDelete(DeleteBehavior.Restrict);
        Text(attempt.Property(x => x.Explanation), 4000);
        Text(attempt.Property(x => x.Outcome), 30);

        var proposal = b.Entity<TimelineFactProposal>();
        proposal.ToTable("TimelineFactProposals");
        proposal.HasOne<TimelineEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        proposal.HasOne<User>().WithMany().HasForeignKey(x => x.AcceptedById).OnDelete(DeleteBehavior.Restrict);
        proposal.Property(x => x.Status).IsConcurrencyToken();
        Text(proposal.Property(x => x.Status), 30);
        Text(proposal.Property(x => x.SourceFingerprint), 64);
        Text(proposal.Property(x => x.QuestionsJson), 20000);
        Text(proposal.Property(x => x.ClarificationEvidence), 20000);
        proposal.HasMany(x => x.Additions).WithOne().HasForeignKey(x => x.ProposalId).OnDelete(DeleteBehavior.Restrict);
        proposal.HasMany(x => x.Invalidations).WithOne().HasForeignKey(x => x.ProposalId).OnDelete(DeleteBehavior.Restrict);

        var addition = b.Entity<TimelineFactAddition>();
        addition.ToTable("TimelineFactAdditions");
        Text(addition.Property(x => x.Claim), 4000);
        Text(addition.Property(x => x.EntityKey), 300);
        Text(addition.Property(x => x.EntityType), 100);
        Text(addition.Property(x => x.SourceQuote), 20000);
        Text(addition.Property(x => x.SourceKind), 30);

        var invalidation = b.Entity<TimelineFactInvalidation>();
        invalidation.ToTable("TimelineFactInvalidations");
        invalidation.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.FactId).OnDelete(DeleteBehavior.Restrict);
        invalidation.HasOne<TimelineFactAddition>().WithMany().HasForeignKey(x => x.InvalidatingAdditionId).OnDelete(DeleteBehavior.Restrict);
        invalidation.HasIndex(x => new { x.ProposalId, x.FactId }).IsUnique();
        Text(invalidation.Property(x => x.Reason), 4000);

        var job = b.Entity<TimelineFactJob>();
        job.ToTable("TimelineFactJobs");
        job.HasOne<TimelineEntry>().WithMany().HasForeignKey(x => x.EntryId).OnDelete(DeleteBehavior.Restrict);
        job.HasOne<TimelineFact>().WithMany().HasForeignKey(x => x.FactId).OnDelete(DeleteBehavior.Restrict);
        // Work identity is unique; the second index supports scheduling by state and time.
        job.HasIndex(x => x.WorkKey).IsUnique();
        job.HasIndex(x => new { x.State, x.NextAttemptAtUtc, x.LeaseExpiresAtUtc });
        job.Property(x => x.Version).IsConcurrencyToken();
        job.Property(x => x.ExtractionResultHash).HasMaxLength(64);
        job.Property(x => x.EffectiveInputFingerprint).HasMaxLength(64);
        job.Property(x => x.ExtractionInputJson).HasColumnType("text");
        job.Property(x => x.ExtractionSupportJson).HasColumnType("text");
        job.Property(x => x.ExtractionFeedbackJson).HasColumnType("text");
        Text(job.Property(x => x.WorkKey), 300);
        Text(job.Property(x => x.Kind), 30);
        Text(job.Property(x => x.SourceFingerprint), 64);
        Text(job.Property(x => x.State), 30);
        Text(job.Property(x => x.Model), 100);
        job.Property(x => x.LeaseOwner).HasMaxLength(200);
        job.Property(x => x.LastErrorCode).HasMaxLength(100);
    }

    /// <summary>Applies the shared required-text mapping and the given maximum length.</summary>
    private static void Text(PropertyBuilder<string> property, int maxLength) =>
        property.IsRequired().HasMaxLength(maxLength);
}
