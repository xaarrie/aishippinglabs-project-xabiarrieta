using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;
using System.ClientModel;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Independently verifies nonempty, question-free extractions and reconstructs quotes from the source.</summary>
public sealed class TimelineFactOpenAIProvider(TimelineFactExtractionAgent extraction,
    TimelineFactSemanticVerifierAgent verifier, ICustomEmbeddingClient embeddings) : ITimelineFactProvider
{
    /// <summary>Model identifier reported by the extraction agent.</summary>
    public string ExtractionModel => extraction.Model;

    /// <summary>Returns approved candidates through the legacy list-only interface.</summary>
    public async Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct)
    {
        var outcome = await ExtractOutcomeAsync(source, ct);
        if (outcome.Feedback is not null) throw new TimelineFactProviderException("InvalidResponse", "SemanticUnsupported");
        if (outcome.Questions.Count > 0) throw new TimelineFactClarificationRequiredException(outcome);
        return outcome.Candidates;
    }

    /// <summary>Returns grounded candidates or a non-completion outcome with questions or verifier feedback.</summary>
    public async Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct)
    {
        source = source.Freeze();
        var extracted = await extraction.ExtractOutcomeAsync(source, ct);
        var candidates = extracted.Candidates;
        ct.ThrowIfCancellationRequested();
        if (extracted.Questions.Count > 0) return new([], extracted.Questions, []);
        if (candidates.Count == 0) return extracted;

        // The independent verifier sees the same frozen input as the extraction agent.
        var verification = await verifier.VerifyOutcomeAsync(source, candidates, ct);
        var assessment = verification.Result;
        if (verification.Disposition != TimelineFactVerificationDisposition.Approved)
        {
            var findings = assessment.Assessments.OrderBy(x => x.CandidateIndex).Select(x =>
            {
                var candidate = candidates[x.CandidateIndex];
                return new TimelineExtractionFinding(x.CandidateIndex, candidate.Claim, candidate.EntityKey, candidate.EntityType,
                    candidate.SourceQuote, x.Supported, x.SupportScore, x.Issues.Select(issue => issue.ToString()).ToArray(), x.EvidenceIds.ToArray());
            }).ToArray();
            var feedback = new TimelineExtractionFeedback(1, source.Input?.JobId ?? Guid.Empty, source.EntryId,
                source.Input?.SourceFingerprint ?? "", source.Input?.EffectiveFingerprint ?? "", verification.Disposition.ToString(), findings,
                assessment.Questions.Select(x => new TimelineExtractionFeedbackQuestion(x.Key, x.Text, x.Reason, x.EvidenceIds.ToArray())).ToArray());
            return new([], assessment.Questions.Select(x => new TimelineEntryQuestion(x.Key, x.Text)).ToArray(), [], feedback);
        }

        // Resolve verified span IDs against the frozen source, not text supplied by the verifier.
        var spans = TimelineFactSourceEvidence.Create(source);
        var byIndex = assessment.Assessments.ToDictionary(x => x.CandidateIndex);
        var evidence = candidates.Select((_, index) =>
        {
            var selected = byIndex[index].EvidenceIds.Select(id => spans.Single(x => x.Id == id)).ToArray();
            return new TimelineFactCandidateEvidence(index, TimelineFactSourceEvidence.Primary(selected).Id,
                Array.AsReadOnly(selected.OrderBy(x => x.Id, StringComparer.Ordinal).ToArray()));
        }).ToArray();
        var grounded = candidates.Select((candidate, index) => candidate with
        {
            SourceQuote = TimelineFactSourceEvidence.Reconstruct(source, spans, byIndex[index].EvidenceIds),
            SourceKind = spans.Single(x => x.Id == evidence[index].PrimarySpanId).SourceKind
        }).ToArray();
        // Keep legacy direct-entry validation untouched; answer candidates travel through reviewed C2b integration.
        TimelineFactProcessing.ValidateCandidateShape(grounded.Select(x => x with { SourceKind = "Entry" }).ToArray());
        if (source.Input?.Answers.Count is not > 0) TimelineFactProcessing.ValidateCandidates(grounded, source);
        ct.ThrowIfCancellationRequested();
        return new(Array.AsReadOnly(grounded), extracted.Questions, Array.AsReadOnly(evidence));
    }

    /// <summary>Requests an embedding for the claim using the configured embedding client.</summary>
    public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => embeddings.EmbedAsync(claim, ct);
}

/// <summary>Applies a common timeout and failure contract to provider requests.</summary>
internal static class TimelineFactProviderCall
{
    /// <summary>Runs a request with a linked deadline, preserving caller cancellation and normalizing provider failures.</summary>
    internal static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));

        try
        {
            return await call(timeout.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimelineFactProviderException("Timeout");
        }
        catch (TimelineFactProviderException)
        {
            throw;
        }
        catch (System.Text.Json.JsonException)
        {
            throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
        }
        catch (InvalidOperationException)
        {
            throw new TimelineFactProviderException("InvalidResponse", "ResponseEnvelope");
        }
        catch (ClientResultException ex)
        {
            throw new TimelineFactProviderException(ex.Status == 429 ? "RateLimited" : "Unavailable");
        }
        catch
        {
            throw new TimelineFactProviderException("Unavailable");
        }
    }
}
