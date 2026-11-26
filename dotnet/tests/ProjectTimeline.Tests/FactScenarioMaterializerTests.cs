using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;
using ProjectTimeline.FactsEvaluator;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Checks that saved fact scenarios resolve into production-compatible evidence and request objects.</summary>
public sealed class FactScenarioMaterializerTests
{
    /// <summary>Enumerates persisted extraction and validation rows for the materialization theory.</summary>
    public static IEnumerable<object[]> Seeds()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "evals"))) root = root.Parent;
        Assert.NotNull(root);
        foreach (var validation in new[] { false, true })
        {
            var rows = EvaluationScenarioCsv.ReadFile(Path.Combine(root.FullName, "evals", validation
                ? "fact_validation_evaluation_scenarios.csv" : "extraction_evaluation_scenarios.csv"));
            Assert.Equal(validation ? 53 : 30, rows.Count);
            foreach (var row in rows) yield return [row.Number, validation, row];
        }
    }

    /// <summary>Materializes the saved scenarios and checks their bound production inputs and feedback.</summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public void Every_seed_materializes_with_real_bound_inputs_and_feedback(int number, bool validation, EvaluationScenario row)
    {
        Assert.Equal(number, row.Number);
        var seed = FactScenarioJson.Parse(row, validation);
        var actual = new FactScenarioMaterializer(clock: new FixtureClock()).Materialize(seed);
        Assert.Same(seed, actual.Scenario);
        Assert.NotEqual(Guid.Empty, actual.Entry.Id);
        Assert.NotEqual(Guid.Empty, actual.Entry.TimelineId);
        Assert.NotEqual(Guid.Empty, actual.Entry.AuthorId);
        Assert.Equal(seed.Input.Source.Title, actual.Source.Title);
        Assert.Equal(seed.Input.Source.Content, actual.Source.Content);
        Assert.Equal(actual.Entry.Id, actual.Source.EntryId);
        var input = Assert.IsType<TimelineEntryExtractionInput>(actual.Source.Input);
        Assert.Equal(actual.Job.Id, input.JobId);
        Assert.Equal(TimelineFactProcessing.NewExtractionJob(actual.Entry).SourceFingerprint, input.SourceFingerprint);
        var rebound = TimelineEntryClarificationEvidence.BindToJob(actual.Job, actual.Entry, input.Answers);
        Assert.Equal(rebound.SourceFingerprint, input.SourceFingerprint);
        Assert.Equal(rebound.EffectiveFingerprint, input.EffectiveFingerprint);
        Assert.Equal(rebound.Answers, input.Answers);
        Assert.Equal(input.EffectiveFingerprint, actual.Job.EffectiveInputFingerprint);
        Assert.Equal(seed.Input.Clarifications?.Count ?? 0, input.Answers.Count);
        foreach (var answer in input.Answers)
        {
            Assert.NotEqual(actual.Job.Id, answer.GenerationId);
            Assert.Equal(FixtureClock.Instant.UtcDateTime, answer.AnsweredAtUtc);
            var specification = Assert.Single(seed.Input.Clarifications!, x => x.Key == answer.QuestionKey);
            Assert.Equal(specification.Answer, answer.Answer);
        }
        Assert.All(actual.Candidates, candidate => Assert.Equal("Entry", candidate.SourceKind));
        Assert.Equal(seed.Input.Candidates?.Count ?? 0, actual.Candidates.Count);
        var spans = TimelineFactSourceEvidence.Create(actual.Source);
        Assert.All(spans.Where(x => x.Source == "Answer"), span =>
        {
            Assert.Equal("Clarification", span.SourceKind);
            Assert.Contains(input.Answers, answer => answer.Id == span.AnswerId);
        });
        if (seed.Input.Feedback is null)
        {
            Assert.Null(actual.Predecessor);
            Assert.Null(actual.Source.ExtractionFeedback);
        }
        else
        {
            var prior = Assert.IsType<FactScenarioPredecessor>(actual.Predecessor);
            Assert.NotEqual(actual.Job.Id, prior.Job.Id);
            Assert.Equal(prior.Job.Id, prior.Source.Input!.JobId);
            TimelineExtractionFeedbackCodec.Validate(prior.Feedback, prior.Job, actual.Entry, prior.Source.Input);
            var encoded = TimelineExtractionFeedbackCodec.Encode(prior.Feedback);
            Assert.Equal(encoded, TimelineExtractionFeedbackCodec.Encode(TimelineExtractionFeedbackCodec.Decode(encoded)));
            Assert.NotNull(actual.Source.ExtractionFeedback);
            Assert.All(prior.Feedback.Findings, finding => Assert.Equal(0.0, finding.SupportScore));
            var oldIds = TimelineFactSourceEvidence.Create(prior.Source).Select(x => x.Id).ToHashSet();
            Assert.All(prior.Feedback.Findings.SelectMany(x => x.EvidenceIds), id => Assert.Contains(id, oldIds));
            Assert.DoesNotContain(spans, span => oldIds.Contains(span.Id));
        }
    }

    /// <summary>Checks that answer evidence has a separate origin and that predecessor evidence uses its own spans.</summary>
    [Fact]
    public void Answers_use_distinct_synthetic_origin_and_predecessor_has_own_spans()
    {
        var feedback = new FactScenarioFeedback(1, FactScenarioDisposition.Rejected,
            [new(0, Candidate(), false, [FactScenarioIssue.Unsupported], [new(FactScenarioEvidenceField.Answer, "Nela", "owner")])], []);
        var materialized = Make("Title", "Unknown", [new("owner", "Who owns it?", "Nela")], feedback);
        var prior = Assert.IsType<FactScenarioPredecessor>(materialized.Predecessor);
        Assert.Equal(materialized.Source.Input!.Answers, prior.Source.Input!.Answers);
        var selected = EvidenceSelectorResolver.Resolve(prior.Source, [new(FactScenarioEvidenceField.Answer, "Nela", "owner")]);
        Assert.Equal(selected.EvidenceIds, prior.Feedback.Findings[0].EvidenceIds);
        Assert.Equal("Clarification", Assert.Single(selected.Spans).SourceKind);
        Assert.Equal(materialized.Source.Input.Answers[0].Id, selected.Spans[0].AnswerId);
        Assert.NotEqual(prior.Job.Id, materialized.Source.Input.Answers[0].GenerationId);
        Assert.Throws<TimelineFactConflictException>(() => TimelineExtractionFeedbackCodec.Validate(
            prior.Feedback, materialized.Job, materialized.Entry, materialized.Source.Input));
    }

    /// <summary>Checks that selectors resolve their literals in the explicitly named source field.</summary>
    [Theory]
    [InlineData("Title", "literal title", "literal", FactScenarioEvidenceField.Title)]
    [InlineData("Title", "literal content", "content", FactScenarioEvidenceField.Content)]
    public void Literal_selectors_use_the_exact_field(string title, string content, string quote, FactScenarioEvidenceField field)
    {
        if (field == FactScenarioEvidenceField.Title) title = content;
        var source = Make(title, content).Source;
        var selected = EvidenceSelectorResolver.Resolve(source, [new(field, quote)]);
        var span = Assert.Single(selected.Spans);
        Assert.Equal(field.ToString(), span.Source);
        Assert.Equal(span.Id, selected.PrimarySpanId);
        Assert.Equal(field == FactScenarioEvidenceField.Title ? title : content, selected.Quote);
    }

    /// <summary>Rejects absent, repeated, overlapping, and empty evidence literals.</summary>
    [Theory]
    [InlineData("Missing", "missing")]
    [InlineData("word word", "word")]
    [InlineData("aaa", "aa")]
    [InlineData("word", " ")]
    public void Missing_ambiguous_overlapping_or_blank_literals_fail(string content, string quote)
    {
        var source = Make("Title", content).Source;
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(source, [new(FactScenarioEvidenceField.Content, quote)]));
    }

    /// <summary>Checks that intersecting evidence windows preserve whole code points and reconstruct a contiguous envelope.</summary>
    [Fact]
    public void Selects_all_intersecting_surrogate_safe_windows_and_reconstructs_contiguous_envelope()
    {
        var content = new string('a', 255) + "😀" + new string('b', 255) + "end";
        var source = Make("", content).Source;
        var selected = EvidenceSelectorResolver.Resolve(source, [new(FactScenarioEvidenceField.Content, "a😀b")]);
        Assert.Equal(2, selected.Spans.Count);
        Assert.Equal(255, selected.Spans[0].Length);
        Assert.StartsWith("😀", selected.Spans[1].Text);
        Assert.Equal(content[..511], selected.Quote);
        Assert.Equal(TimelineFactSourceEvidence.Create(source).Take(2), selected.Spans);
        var disjoint = EvidenceSelectorResolver.Resolve(source,
            [new(FactScenarioEvidenceField.Content, content[..255]), new(FactScenarioEvidenceField.Content, "end")]);
        Assert.Equal(content, disjoint.Quote);
    }

    /// <summary>Rejects uncertain literal placement even when the proposed spans meet the size limit.</summary>
    [Fact]
    public void Ambiguous_literal_is_rejected_even_when_proposed_windows_would_fit()
    {
        var source = Make("", new string('c', 20000), [new("a", "Which?", new string('z', 600))]).Source;
        FactScenarioEvidenceSelector content = new(FactScenarioEvidenceField.Content, source.Content);
        // A repeated literal inside a longer answer is ambiguous, even if its windows would fit.
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(source,
            [content, content, new(FactScenarioEvidenceField.Answer, new string('z', 512), "a")]));
    }

    /// <summary>Checks the production evidence budget after expansion and removal of duplicate windows.</summary>
    [Fact]
    public void Expanded_budget_boundary_and_dedup_are_production_compatible()
    {
        var source = Make("", new string('c', 20000), [new("a", "Which?", new string('z', 510) + "XY")]).Source;
        FactScenarioEvidenceSelector content = new(FactScenarioEvidenceField.Content, source.Content);
        FactScenarioEvidenceSelector answer = new(FactScenarioEvidenceField.Answer, source.Input!.Answers[0].Answer, "a");
        var selected = EvidenceSelectorResolver.Resolve(source, [content, content, answer, answer]);
        Assert.Equal(81, selected.EvidenceIds.Count);
        Assert.Equal(81, selected.EvidenceIds.Distinct().Count());
        Assert.Equal(source.Input.Answers[0].Answer, selected.Quote);
        var tooLarge = Make("", source.Content, [new("a", "Which?", new string('z', 600))]).Source;
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(tooLarge,
            [content, new(FactScenarioEvidenceField.Answer, tooLarge.Input!.Answers[0].Answer, "a")]));
    }

    /// <summary>Rejects unknown keys and fields, mixed evidence formats, and evidence drawn only from a question.</summary>
    [Fact]
    public void Rejects_invalid_keys_fields_mixed_legacy_evidence_and_question_only_text()
    {
        var fixture = Make("Title", "Content", [new("owner", "Who is Nela?", "Unknown")]);
        var source = fixture.Source;
        FactScenarioEvidenceSelector[][] invalid =
        [
            [], [new((FactScenarioEvidenceField)999, "Content")],
            [new(FactScenarioEvidenceField.Answer, "Unknown")],
            [new(FactScenarioEvidenceField.Answer, "Unknown", "OWNER")],
            [new(FactScenarioEvidenceField.Content, "Content", "owner")],
            [new(FactScenarioEvidenceField.Answer, "Nela", "owner")]
        ];
        foreach (var selectors in invalid) Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(source, selectors));
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(Make("Title", "Content").Source,
            [new(FactScenarioEvidenceField.Title, "Title"), new(FactScenarioEvidenceField.Content, "Content")]));
        var answer = source.Input!.Answers[0];
        var duplicateKeys = source.Input with { Answers = [answer, answer with { Id = Guid.NewGuid() }] };
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(new(source.Title, source.Content),
            [new(FactScenarioEvidenceField.Answer, "Unknown", "owner")]));
        Assert.Throws<TimelineFactConflictException>(() => TimelineEntryClarificationEvidence.BindToJob(
            fixture.Job, fixture.Entry, duplicateKeys.Answers));
        Assert.Throws<TimelineFactProviderException>(() => new TimelineFactExtraction(fixture.Entry, duplicateKeys));
    }

    /// <summary>Checks that recorded questions and earlier findings cannot act as new source evidence.</summary>
    [Fact]
    public void Questions_and_predecessor_findings_are_never_source_evidence()
    {
        var feedback = new FactScenarioFeedback(1, FactScenarioDisposition.NeedsClarification,
            [new(0, Candidate() with { Claim = "Historical guidance only" }, false, [FactScenarioIssue.Unsupported], [])],
            [new("gap", "Who is Nela?", FactScenarioQuestionReason.MissingInformation, [new(FactScenarioEvidenceField.Content, "Content")])]);
        var fixture = Make("Title", "Content", feedback: feedback);
        Assert.NotNull(fixture.Source.ExtractionFeedback);
        Assert.DoesNotContain(TimelineFactSourceEvidence.Create(fixture.Source), span => span.Text.Contains("Nela", StringComparison.Ordinal)
            || span.Text.Contains("Historical", StringComparison.Ordinal));
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(fixture.Source,
            [new(FactScenarioEvidenceField.Content, "Nela")]));
    }

    /// <summary>Rejects selectors that resolve to only the high or low code unit of a surrogate pair.</summary>
    [Theory]
    [InlineData(0xD83D)]
    [InlineData(0xDE00)]
    public void Selectors_cannot_cut_a_surrogate_pair(int codeUnit)
    {
        // Construct at runtime so custom-attribute UTF-8 serialization cannot replace an unpaired surrogate.
        var quote = new string((char)codeUnit, 1);
        Assert.Equal(1, quote.Length);
        Assert.Equal(codeUnit, (int)quote[0]);
        Assert.True(char.IsSurrogate(quote[0]));
        Assert.Equal(codeUnit == 0xD83D, char.IsHighSurrogate(quote[0]));
        Assert.Equal(codeUnit == 0xDE00, char.IsLowSurrogate(quote[0]));

        var source = Make("", "before😀after").Source;
        var pairStart = source.Content.IndexOf("😀", StringComparison.Ordinal);
        Assert.True(pairStart > 0);
        Assert.True(char.IsSurrogatePair(source.Content, pairStart));
        Assert.Equal(0xD83D, (int)source.Content[pairStart]);
        Assert.Equal(0xDE00, (int)source.Content[pairStart + 1]);
        Assert.Equal(-1, source.Content.IndexOf("😀", pairStart + 1, StringComparison.Ordinal));

        var start = source.Content.IndexOf(quote, StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Equal(pairStart + (char.IsLowSurrogate(quote[0]) ? 1 : 0), start);
        Assert.Equal(-1, source.Content.IndexOf(quote, start + 1, StringComparison.Ordinal));
        var splitBoundary = char.IsHighSurrogate(quote[0]) ? start + quote.Length : start;
        Assert.Equal(pairStart + 1, splitBoundary);
        Assert.True(char.IsSurrogatePair(source.Content, splitBoundary - 1));
        var span = Assert.Single(TimelineFactSourceEvidence.Create(source));
        Assert.Equal("Content", span.Source);
        Assert.Contains(quote, span.Text, StringComparison.Ordinal);

        // Source, unique literal lookup and production span are valid; only the boundary splits a pair.
        Assert.Throws<FormatException>(() => EvidenceSelectorResolver.Resolve(source, [new(FactScenarioEvidenceField.Content, quote)]));
    }

    /// <summary>Checks that a complete surrogate pair selects the same window as the production resolver.</summary>
    [Fact]
    public void Whole_surrogate_pair_literal_selects_the_actual_production_window()
    {
        var quote = char.ConvertFromUtf32(0x1F600);
        Assert.Equal(2, quote.Length);
        Assert.True(char.IsSurrogatePair(quote, 0));
        var source = Make("", "before" + quote + "after").Source;
        var start = source.Content.IndexOf(quote, StringComparison.Ordinal);
        Assert.Equal(6, start);
        Assert.Equal(-1, source.Content.IndexOf(quote, start + 1, StringComparison.Ordinal));
        var span = Assert.Single(TimelineFactSourceEvidence.Create(source));

        var selected = EvidenceSelectorResolver.Resolve(source, [new(FactScenarioEvidenceField.Content, quote)]);

        Assert.Equal(span, Assert.Single(selected.Spans));
        Assert.Equal(span.Id, Assert.Single(selected.EvidenceIds));
        Assert.Equal(span.Id, selected.PrimarySpanId);
        Assert.Equal(source.Content, selected.Quote);
    }

    /// <summary>Rejects malformed feedback and an initial candidate claiming a clarification source.</summary>
    [Fact]
    public void Invalid_feedback_and_initial_clarification_kind_are_not_normalized()
    {
        var feedback = new FactScenarioFeedback(1, FactScenarioDisposition.Approved,
            [new(0, Candidate(), false, [FactScenarioIssue.Unsupported], [])], []);
        Assert.Throws<TimelineFactConflictException>(() => Make("", "Content", feedback: feedback));
        var seed = Seed("", "Content") with { Input = new(new("", "Content"), [Candidate() with { SourceKind = FactScenarioSourceKind.Clarification }]) };
        Assert.Throws<FormatException>(() => new FactScenarioMaterializer().Materialize(seed));
        Assert.Throws<InvalidOperationException>(() => new FactScenarioMaterializer(() => Guid.Empty).Materialize(Seed("", "Content")));
    }

    /// <summary>Creates a baseline entry-grounded candidate for fixture composition.</summary>
    internal static FactScenarioCandidate Candidate() => new("Claim", "entity", "Thing", "Content", FactScenarioSourceKind.Entry);

    /// <summary>Creates a scenario with the supplied source and optional clarification data.</summary>
    internal static FactScenario Seed(string title, string content, IReadOnlyList<FactScenarioClarification>? answers = null,
        FactScenarioFeedback? feedback = null) => new(new(new(title, content), [Candidate()], answers, feedback),
            new(1, [], [], [], [], [], null, true));

    /// <summary>Materializes a synthetic scenario using the fixed fixture clock.</summary>
    internal static MaterializedFactScenario Make(string title, string content, IReadOnlyList<FactScenarioClarification>? answers = null,
        FactScenarioFeedback? feedback = null) => new FactScenarioMaterializer(clock: new FixtureClock()).Materialize(Seed(title, content, answers, feedback));

    /// <summary>Provides a deterministic UTC timestamp for scenario materialization.</summary>
    private sealed class FixtureClock : TimeProvider
    {
        internal static readonly DateTimeOffset Instant = new(2020, 1, 2, 3, 4, 5, TimeSpan.Zero);

        /// <summary>Returns the fixed materialization instant.</summary>
        public override DateTimeOffset GetUtcNow() => Instant;
    }
}
