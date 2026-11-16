using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

public sealed record FactScenarioPredecessor(TimelineFactJob Job, TimelineFactExtraction Source,
    TimelineExtractionFeedback Feedback);

public sealed record MaterializedFactScenario(FactScenario Scenario, TimelineEntry Entry, TimelineFactJob Job,
    TimelineFactExtraction Source, IReadOnlyList<TimelineFactCandidate> Candidates, FactScenarioPredecessor? Predecessor);

public sealed class FactScenarioMaterializer(Func<Guid>? newId = null, TimeProvider? clock = null)
{
    private readonly Func<Guid> identity = newId ?? Guid.NewGuid;
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>Creates untracked fixture objects, not persisted history or authorization.</summary>
    public MaterializedFactScenario Materialize(FactScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var used = new HashSet<Guid>();
        Guid NextId()
        {
            var value = identity();
            if (value == Guid.Empty || !used.Add(value))
                throw new InvalidOperationException("Fixture identities must be nonempty and distinct.");
            return value;
        }

        var entry = new TimelineEntry
        {
            Id = NextId(), TimelineId = NextId(), AuthorId = NextId(), EntryNumber = 1,
            Title = scenario.Input.Source.Title, Content = scenario.Input.Source.Content
        };
        var job = NewJob();
        // Saved answers have a synthetic origin distinct from both consuming generations.
        // Binding proves fixture consistency only; no database lineage/authority is claimed.
        var specifications = scenario.Input.Clarifications ?? [];
        var origin = specifications.Count > 0 ? NextId() : Guid.Empty;
        var answeredAt = time.GetUtcNow().UtcDateTime;
        var answers = specifications.Select(answer => new TimelineEntryAnswer(NextId(), entry.Id, origin,
            job.SourceFingerprint, answer.Key, answer.Question, answer.Answer, entry.AuthorId, answeredAt)).ToArray();
        var input = Bind(job);
        FactScenarioPredecessor? predecessor = null;
        if (scenario.Input.Feedback is { } specification)
        {
            var priorJob = NewJob();
            var priorSource = new TimelineFactExtraction(entry, Bind(priorJob));
            IReadOnlyList<string> Resolve(IReadOnlyList<FactScenarioEvidenceSelector> selectors) => selectors.Count == 0
                ? [] : EvidenceSelectorResolver.Resolve(priorSource, selectors).EvidenceIds;
            var feedback = new TimelineExtractionFeedback(specification.Version, priorJob.Id, entry.Id,
                priorJob.SourceFingerprint, priorSource.Input!.EffectiveFingerprint, specification.Disposition.ToString(),
                specification.Findings.Select(finding => new TimelineExtractionFinding(finding.CandidateIndex,
                    finding.Candidate.Claim, finding.Candidate.EntityKey, finding.Candidate.EntityType,
                    finding.Candidate.SourceQuote, finding.Supported,
                    // Fixture-only required score, never confidence or an acceptance threshold.
                    0.0, finding.Issues.Select(issue => issue.ToString()).ToArray(), Resolve(finding.Evidence))).ToArray(),
                specification.Questions.Select(question => new TimelineExtractionFeedbackQuestion(question.Key,
                    question.Text, question.Reason.ToString(), Resolve(question.Evidence))).ToArray());
            TimelineExtractionFeedbackCodec.Validate(feedback, priorJob, entry, priorSource.Input);
            predecessor = new(priorJob, priorSource, feedback);
        }
        var candidates = (scenario.Input.Candidates ?? []).Select(candidate =>
        {
            // Answer-backed inputs still enter production's verifier as Entry candidates.
            // Do not silently repair a seed that asks for an unsupported initial kind.
            if (candidate.SourceKind != FactScenarioSourceKind.Entry)
                throw new FormatException("Initial verification candidates must use Entry provenance.");
            return new TimelineFactCandidate(candidate.Claim, candidate.EntityKey, candidate.EntityType, candidate.SourceQuote);
        }).ToArray();
        var source = new TimelineFactExtraction(entry, input, predecessor?.Feedback);
        return new(scenario, entry, job, source, Array.AsReadOnly(candidates), predecessor);

        TimelineFactJob NewJob()
        {
            var created = TimelineFactProcessing.NewExtractionJob(entry);
            created.Id = NextId();
            return created;
        }
        TimelineEntryExtractionInput Bind(TimelineFactJob target)
        {
            var bound = TimelineEntryClarificationEvidence.BindToJob(target, entry, answers);
            target.EffectiveInputFingerprint = bound.EffectiveFingerprint;
            return bound;
        }
    }
}
