using ProjectTimeline.BusinessLogic;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

/// <summary>Synthetic predecessor generation used to bind authored feedback.</summary>
/// <param name="Job">Synthetic job that owns the feedback.</param>
/// <param name="Source">Input bound to the predecessor job.</param>
/// <param name="Feedback">Validated feedback from the authored specification.</param>
public sealed record FactScenarioPredecessor(TimelineFactJob Job, TimelineFactExtraction Source,
    TimelineExtractionFeedback Feedback);

/// <summary>In-memory production inputs derived from an authored fact scenario.</summary>
/// <param name="Scenario">Original scenario definition.</param>
/// <param name="Entry">Synthetic entry backing the source.</param>
/// <param name="Job">Current synthetic extraction job.</param>
/// <param name="Source">Bound input passed to the production agent.</param>
/// <param name="Candidates">Ordered seed candidates for verification.</param>
/// <param name="Predecessor">Optional synthetic generation that supplied feedback.</param>
public sealed record MaterializedFactScenario(FactScenario Scenario, TimelineEntry Entry, TimelineFactJob Job,
    TimelineFactExtraction Source, IReadOnlyList<TimelineFactCandidate> Candidates, FactScenarioPredecessor? Predecessor);

/// <summary>Builds production-shaped inputs from scenarios without writing database history.</summary>
/// <param name="newId">Optional fixture identity source.</param>
/// <param name="clock">Optional clock for synthetic answer timestamps.</param>
public sealed class FactScenarioMaterializer(Func<Guid>? newId = null, TimeProvider? clock = null)
{
    private readonly Func<Guid> identity = newId ?? Guid.NewGuid;
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>Creates untracked fixture objects, not persisted history or authorization.</summary>
    public MaterializedFactScenario Materialize(FactScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var used = new HashSet<Guid>();

        // Validate injected IDs across the entire fixture, not just within each object type.
        Guid NextId()
        {
            var value = identity();
            if (value == Guid.Empty || !used.Add(value))
                throw new InvalidOperationException("Fixture identities must be nonempty and distinct.");
            return value;
        }

        var entry = new TimelineEntry
        {
            Id = NextId(),
            TimelineId = NextId(),
            AuthorId = NextId(),
            EntryNumber = 1,
            Title = scenario.Input.Source.Title,
            Content = scenario.Input.Source.Content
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

            // Resolve literal feedback against the predecessor's source windows.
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

            // Use the production validator before attaching feedback to the current input.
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

        // Reuse production job construction while assigning an identity from this fixture.
        TimelineFactJob NewJob()
        {
            var created = TimelineFactProcessing.NewExtractionJob(entry);
            created.Id = NextId();
            return created;
        }

        // Keep the job fingerprint aligned with the bound answer snapshot.
        TimelineEntryExtractionInput Bind(TimelineFactJob target)
        {
            var bound = TimelineEntryClarificationEvidence.BindToJob(target, entry, answers);
            target.EffectiveInputFingerprint = bound.EffectiveFingerprint;
            return bound;
        }
    }
}
