using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks coverage, provenance, and representability of the saved fact evaluation scenarios.</summary>
public sealed class FactEvaluationDatasetTests
{
    /// <summary>Gets the repository root from the test's output directory.</summary>
    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "evals"))) directory = directory.Parent;
            return directory?.FullName ?? throw new InvalidOperationException("Repository fixture root was not found.");
        }
    }

    /// <summary>Reads scenarios from the extraction or validation dataset, as requested.</summary>
    private static IReadOnlyList<EvaluationScenario> Read(bool validation) => EvaluationScenarioCsv.ReadFile(
        Path.Combine(Root, "evals", validation ? "fact_validation_evaluation_scenarios.csv" : "extraction_evaluation_scenarios.csv"));

    /// <summary>Parses every row through the production CSV and typed fact scenario readers.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryConventionalRowParsesIntoTypedInputAndVersionedRubric(bool validation)
    {
        var rows = Read(validation);
        Assert.NotEmpty(rows);
        Assert.Equal(rows.Count, rows.Select(x => x.Number).Distinct().Count());
        foreach (var row in rows)
        {
            var scenario = FactScenarioJson.Parse(row, validation);
            Assert.Equal(1, scenario.Expected.Version);
            Assert.True(scenario.Expected.AllowAdditionalGroundedClaims);
            Assert.StartsWith("¿", row.Question);
            Assert.NotNull(row.SourceReferences);
            var references = row.SourceReferences.Value.EnumerateArray().ToArray();
            Assert.NotEmpty(references);
            Assert.DoesNotContain(references, reference => reference.GetProperty("path").GetString()!.Contains("README", StringComparison.OrdinalIgnoreCase));
            var contentHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scenario.Input.Source.Content))).ToLowerInvariant();
            Assert.Equal(contentHash, row.Assertions!.Value.GetProperty("inputContentSha256").GetString());
            Assert.True(row.Assertions.Value.GetProperty("seedOnly").GetBoolean());
            Assert.Equal(validation ? "verifier.assessments/questions" : "extractor.claims/questions", row.Assertions.Value.GetProperty("contract").GetString());
        }
    }

    /// <summary>Checks separate scenario coverage for every supplied specification without mixing source texts.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllSuppliedSpecsAreCoveredIndependentlyWithoutSourceMerging(bool validation)
    {
        var rows = Read(validation);
        foreach (var number in Enumerable.Range(1, 14)) Assert.Contains(rows, row => row.Number == number);
        foreach (var number in Enumerable.Range(101, 8))
        {
            var row = Assert.Single(rows, row => row.Number == number);
            var reference = Assert.Single(row.SourceReferences!.Value.EnumerateArray());
            Assert.StartsWith("SpecificationsWithContradictions/", reference.GetProperty("path").GetString());
        }
        Assert.Empty(FactScenarioJson.Parse(rows.Single(row => row.Number == 6), validation).Input.Source.Content);
        if (validation)
            Assert.Equal(FactScenarioDisposition.Approved, FactScenarioJson.Parse(rows.Single(row => row.Number == 6), true).Expected.Disposition);
    }

    /// <summary>Checks grounded positives and wrong-alternative negatives against the same source.</summary>
    [Fact]
    public void BothSidesOfEveryAlternativeHaveOwnPositiveAndSwappedNegativeWithSameSource()
    {
        var rows = Read(true).ToDictionary(row => row.Number);
        for (var index = 0; index < 8; index++)
        {
            var own = FactScenarioJson.Parse(rows[101 + index], true);
            var peer = FactScenarioJson.Parse(rows[101 + (index ^ 1)], true);
            var negative = FactScenarioJson.Parse(rows[151 + index], true);
            Assert.Equal(own.Input.Source, negative.Input.Source);
            Assert.True(Assert.Single(own.Expected.Candidates).Supported);
            Assert.False(Assert.Single(negative.Expected.Candidates).Supported);
            Assert.NotEmpty(negative.Expected.Candidates[0].ExpectedIssues);
            Assert.Equal(peer.Input.Candidates![0].Claim, negative.Input.Candidates![0].Claim);
            Assert.Equal(own.Input.Candidates![0].SourceQuote, negative.Input.Candidates[0].SourceQuote);
            Assert.NotEqual(own.Input.Candidates[0].Claim, negative.Input.Candidates[0].Claim);
        }
    }

    /// <summary>Requires negative cases that actually mutate claim or evidence content rather than only relabeling it.</summary>
    [Fact]
    public void QuantitiesDatesActorsNegationMetadataAndQuotesAreRealMutantsNotAllPassLabels()
    {
        var rows = Read(true).ToDictionary(row => row.Number);
        var observed = new HashSet<FactScenarioIssue>();
        foreach (var number in Enumerable.Range(201, 11))
        {
            var row = rows[number];
            var scenario = FactScenarioJson.Parse(row, true);
            var expected = Assert.Single(scenario.Expected.Candidates);
            Assert.False(expected.Supported);
            Assert.Equal(FactScenarioDisposition.Rejected, scenario.Expected.Disposition);
            observed.UnionWith(expected.ExpectedIssues);
            var control = row.Assertions!.Value.GetProperty("controlCandidate");
            var candidate = Assert.Single(scenario.Input.Candidates!);
            var controlQuote = control.GetProperty("sourceQuote").GetString()!;
            Assert.Contains(controlQuote, scenario.Input.Source.Content, StringComparison.Ordinal);
            Assert.True(candidate.Claim != control.GetProperty("claim").GetString()
                || candidate.EntityKey != control.GetProperty("entityKey").GetString()
                || candidate.EntityType != control.GetProperty("entityType").GetString()
                || candidate.SourceQuote != controlQuote);
        }
        Assert.Equal(Enum.GetValues<FactScenarioIssue>().Order(), observed.Order());
        var numeric = FactScenarioJson.Parse(rows[201], true);
        Assert.Contains("30 minutes", numeric.Input.Source.Content);
        Assert.DoesNotContain("60 minutes", numeric.Input.Source.Content);
        Assert.Contains("60 minutes", numeric.Input.Candidates![0].Claim);
        var multi = FactScenarioJson.Parse(rows[206], true);
        Assert.Equal(new[] { FactScenarioIssue.Date, FactScenarioIssue.Numeric }, multi.Expected.Candidates[0].ExpectedIssues);
        var mixed = FactScenarioJson.Parse(rows[212], true);
        Assert.True(mixed.Expected.Candidates[0].Supported);
        Assert.False(mixed.Expected.Candidates[1].Supported);
        Assert.Equal(new[] { 0, 1 }, mixed.Expected.Candidates.Select(x => x.CandidateIndex));
    }

    /// <summary>Checks that the rubric allows multiple grounded claims without imposing an unsupported minimum.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SourceOneMultiplicityIsPermissionNotAnInventedMinimum(bool validation)
    {
        // Pin the manually source-reviewed seed, not exact prose for model output.
        const string quote = "A Project can have multiple timelines but only one main timeline.";
        const string permitted = "A project may have multiple timelines, but no more than one may be its main timeline.";
        const string oneTimelineAllowed = "A project with one timeline is allowed; multiple timelines are permitted, not required.";
        const string unsupportedMinimum = "A project must have at least two timelines.";
        var row = Read(validation).Single(row => row.Number == 1);
        var seed = FactScenarioJson.Parse(row, validation);
        Assert.Contains(quote, seed.Input.Source.Content, StringComparison.Ordinal);
        Assert.Contains(permitted, seed.Expected.RequiredAnchors);
        Assert.Contains(oneTimelineAllowed, seed.Expected.PreservedSemantics);
        Assert.Contains(unsupportedMinimum, seed.Expected.ForbiddenAnchors);
        Assert.DoesNotContain(unsupportedMinimum, seed.Expected.RequiredAnchors);
        Assert.DoesNotContain("A project has multiple timelines but exactly one main timeline.", seed.Expected.RequiredAnchors);
        if (validation)
        {
            var candidate = Assert.Single(seed.Input.Candidates!);
            Assert.Equal(permitted, candidate.Claim);
            Assert.Equal(quote, candidate.SourceQuote);
            Assert.True(Assert.Single(seed.Expected.Candidates).Supported);
        }
    }

    /// <summary>Checks sanitized coordinates and exclusion records against the curated seed manifest.</summary>
    [Fact]
    public void SourceOneRecordsExclusionsAndSanitizedCoordinatesWithoutReadingExcludedMaterial()
    {
        var row = Read(false).Single(row => row.Number == 1);
        var scenario = FactScenarioJson.Parse(row, false);
        var reference = Assert.Single(row.SourceReferences!.Value.EnumerateArray());
        var exclusions = reference.GetProperty("excludedRanges").EnumerateArray().ToArray();
        Assert.Equal(new[] { 10, 15 }, exclusions[0].GetProperty("originalRange").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(new[] { 30, 33 }, exclusions[1].GetProperty("originalRange").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(new[] { 1, 9 }, reference.GetProperty("originalRanges")[0].EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(16, reference.GetProperty("originalRanges")[1][0].GetInt32());
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scenario.Input.Source.Content))).ToLowerInvariant();
        Assert.Equal(hash, reference.GetProperty("sanitizedSha256").GetString());
        Assert.Contains("Tables:", scenario.Input.Source.Content);
        Assert.Contains("IDTimeLineArtifact:int Nullable", scenario.Input.Source.Content);
    }

    /// <summary>Compares the seed's labels and evidence windows with production enum and span handling.</summary>
    [Fact]
    public void ProductionEnumsAndEvidenceWindowsAgreeWithSeedContractWithoutCoreDependencies()
    {
        Assert.Equal(Enum.GetNames<TimelineFactSemanticIssue>(), Enum.GetNames<FactScenarioIssue>());
        Assert.Equal(Enum.GetNames<TimelineFactVerificationDisposition>(), Enum.GetNames<FactScenarioDisposition>());
        var scenario = FactScenarioJson.Parse(Read(true).Single(row => row.Number == 306), true);
        var source = new TimelineFactExtraction(scenario.Input.Source.Title, scenario.Input.Source.Content);
        var spans = TimelineFactSourceEvidence.Create(source).Where(span => span.Source == "Content").ToArray();
        Assert.True(spans.Length > 1);
        Assert.Equal(source.Content, string.Concat(spans.Select(span => span.Text)));
        Assert.All(spans, span => Assert.InRange(span.Length, 1, 256));
        Assert.Contains(scenario.Input.Candidates![0].SourceQuote, string.Concat(spans.Select(span => span.Text)));
        Assert.DoesNotContain(typeof(FactScenarioInput).Assembly.GetReferencedAssemblies(), assembly =>
            assembly.Name!.Contains("BusinessLogic") || assembly.Name.Contains("DataAccessLogic"));
    }

    /// <summary>Checks that saved answers bind to evidence windows but their questions do not.</summary>
    [Fact]
    public void SavedAnswersBindUsingActualConstructorsAndQuestionsAreNotEvidenceSpans()
    {
        var scenario = FactScenarioJson.Parse(Read(true).Single(row => row.Number == 303), true);
        var answer = Assert.Single(scenario.Input.Clarifications!);
        var entry = new TimelineEntry
        {
            Id = Guid.Parse("10000000-0000-0000-0000-000000000001"),
            TimelineId = Guid.Parse("10000000-0000-0000-0000-000000000002"),
            AuthorId = Guid.Parse("10000000-0000-0000-0000-000000000003"), EntryNumber = 1,
            Title = scenario.Input.Source.Title, Content = scenario.Input.Source.Content
        };
        var job = new TimelineFactJob
        {
            Id = Guid.Parse("10000000-0000-0000-0000-000000000004"), EntryId = entry.Id, Kind = "Extraction",
            SourceFingerprint = TimelineFactEvidence.Fingerprint(entry)
        };
        var actual = new TimelineEntryAnswer(Guid.Parse("10000000-0000-0000-0000-000000000005"), entry.Id,
            Guid.Parse("10000000-0000-0000-0000-000000000006"), job.SourceFingerprint, answer.Key, answer.Question,
            answer.Answer, entry.AuthorId, new DateTime(2030, 3, 15, 10, 0, 0, DateTimeKind.Utc));
        var bound = TimelineEntryClarificationEvidence.BindToJob(job, entry, [actual]);
        var source = new TimelineFactExtraction(entry, bound);
        var spans = TimelineFactSourceEvidence.Create(source);
        var selected = Assert.Single(spans, span => span.Source == "Answer");
        Assert.Equal("Clarification", selected.SourceKind);
        Assert.Equal(actual.Id, selected.AnswerId);
        Assert.Equal(answer.Answer, selected.Text);
        Assert.DoesNotContain(spans, span => span.Text == answer.Question);
        var foreign = bound with { EffectiveFingerprint = "not-a-production-fingerprint" };
        Assert.Throws<TimelineFactProviderException>(() => new TimelineFactExtraction(entry, foreign));
        foreach (var number in new[] { 301, 302, 304 })
        {
            var negative = FactScenarioJson.Parse(Read(true).Single(row => row.Number == number), true);
            Assert.False(Assert.Single(negative.Expected.Candidates).Supported);
            Assert.Equal(FactScenarioQuestionReason.MissingInformation, Assert.Single(negative.Expected.Questions).Reason);
        }
    }

    /// <summary>Checks that source titles can ground claims even when there is no body text.</summary>
    [Fact]
    public void DescriptiveTitleCanSupportFactsAndEmptyBodyDoesNotForceEmptyExtraction()
    {
        var generic = FactScenarioJson.Parse(Read(false).Single(row => row.Number == 15), false);
        var descriptive = FactScenarioJson.Parse(Read(false).Single(row => row.Number == 16), false);
        Assert.Empty(generic.Input.Source.Content);
        Assert.Empty(generic.Expected.RequiredAnchors);
        Assert.Empty(descriptive.Input.Source.Content);
        Assert.NotEmpty(descriptive.Expected.RequiredAnchors);
        var titleSpan = Assert.Single(TimelineFactSourceEvidence.Create(new TimelineFactExtraction(descriptive.Input.Source.Title, "")));
        Assert.Equal("Title", titleSpan.Source);
        Assert.Equal(descriptive.Input.Source.Title, titleSpan.Text);
    }
}
