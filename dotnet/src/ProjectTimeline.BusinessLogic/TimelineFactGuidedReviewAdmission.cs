using System.Text.Json;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.BusinessLogic;

/// <summary>
/// Original provenance only, NOT semantic approval, resolution, latest installed state or permission
/// to write. Questions remain unpublished values. Empty additions establish no completion claim.
/// Historical and virtual invalidations have separate bounded provenance-only paths.
/// </summary>
internal sealed class TimelineFactGuidedReviewAdmission
{
    /// <summary>Gets the frozen structured response checked at admission.</summary>
    public JsonElement Response { get; }

    /// <summary>Gets the frozen original-source evidence and any target evidence included by the admission route.</summary>
    public JsonElement OriginalEvidence { get; }

    /// <summary>Gets the frozen tool evidence retained by the originating execution.</summary>
    public JsonElement RetainedEvidence { get; }

    /// <summary>Gets the session to which the provenance proof is bound.</summary>
    public Guid SessionId { get; }

    /// <summary>Gets the issuing operation version.</summary>
    public long OperationVersion { get; }

    /// <summary>Gets the durable candidate reviewed by the issuing operation.</summary>
    public TimelineFactGuidedCandidateId Candidate { get; }

    private readonly TimelineFactGuidedEffectiveState predecessor;

    /// <summary>Identifies which target namespaces were validated by the provenance check.</summary>
    private enum ProvenanceRoute
    {
        /// <summary>No invalidation targets were admitted.</summary>
        Original,

        /// <summary>Only historical invalidation targets are supported.</summary>
        Historical,

        /// <summary>Only virtual invalidation targets are supported.</summary>
        Virtual,

        /// <summary>Both historical and virtual invalidation targets are required.</summary>
        Mixed
    }

    private readonly ProvenanceRoute route;

    /// <summary>Checks the original-source-only route and exact predecessor instance.</summary>
    internal bool IsOriginalFor(TimelineFactGuidedEffectiveState previous)
        => route == ProvenanceRoute.Original && ReferenceEquals(predecessor, previous);

    /// <summary>Checks the historical route and exact predecessor instance.</summary>
    internal bool IsHistoricalFor(TimelineFactGuidedEffectiveState previous)
        => route == ProvenanceRoute.Historical && ReferenceEquals(predecessor, previous);

    /// <summary>Checks the virtual route and exact predecessor instance.</summary>
    internal bool IsVirtualFor(TimelineFactGuidedEffectiveState previous)
        => route == ProvenanceRoute.Virtual && ReferenceEquals(predecessor, previous);

    // The retained execution is frozen data, not the conversation or a live capability.
    private readonly TimelineFactGuidedExecution? mixedExecution;

    /// <summary>Checks the mixed route and exact predecessor instance.</summary>
    internal bool IsMixedFor(TimelineFactGuidedEffectiveState previous)
        => route == ProvenanceRoute.Mixed && ReferenceEquals(predecessor, previous);

    /// <summary>Also requires the exact execution that supplied the mixed response.</summary>
    internal bool IsMixedFor(TimelineFactGuidedEffectiveState previous, TimelineFactGuidedExecution execution)
        => IsMixedFor(previous) && ReferenceEquals(mixedExecution, execution);

    /// <summary>Checks that a view retains the exact original response prefix and source at its original append position.</summary>
    /// <remarks>Equal IDs or counts do not bind a source across structural branches.</remarks>
    internal bool IsNativeSourceFor(
        TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedAnchor expectedAnchor,
        TimelineFactGuidedResponse source)
        => ReferenceEquals(predecessor.Anchor, expectedAnchor) && ReferenceEquals(previous.Anchor, expectedAnchor)
            && ReferenceEquals(predecessor.Anchor.Baseline, previous.Anchor.Baseline)
            && predecessor.Identity.AnchorId == expectedAnchor.Id && previous.Identity.AnchorId == expectedAnchor.Id
            && SessionId == expectedAnchor.SessionId && expectedAnchor.Baseline.CandidateIds.Contains(Candidate)
            && previous.Responses.Count > predecessor.Responses.Count
            && ReferenceEquals(previous.Responses[predecessor.Responses.Count], source)
            && predecessor.Responses.Select((response, index) => ReferenceEquals(response, previous.Responses[index])).All(x => x);

    /// <summary>Associates frozen evidence with its session, candidate, predecessor and provenance route.</summary>
    private TimelineFactGuidedReviewAdmission(
        JsonElement response,
        JsonElement original,
        JsonElement retained,
        Guid sessionId,
        long version,
        TimelineFactGuidedCandidateId candidate,
        TimelineFactGuidedEffectiveState predecessor,
        ProvenanceRoute route,
        TimelineFactGuidedExecution? mixedExecution = null)
    {
        Response = response;
        OriginalEvidence = original;
        RetainedEvidence = retained;
        SessionId = sessionId;
        OperationVersion = version;
        Candidate = candidate;
        this.predecessor = predecessor;
        this.route = route;
        this.mixedExecution = mixedExecution;
    }

    /// <summary>Checks an issued response's original addition provenance without admitting invalidations.</summary>
    internal static async Task<TimelineFactGuidedReviewAdmission> AdmitOriginalAsync(
        TimelineFactGuidedToolConversation conversation,
        TimelineFactGuidedExecution execution,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedEffectiveState predecessor,
        TimelineFactGuidedCaller expectedTrustedCaller,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedAnswerCatalogue catalogue,
        CancellationToken ct = default)
    {
        // Require the conversation's issued completion and the store's catalogue before reading claims.
        await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        RequireCatalogue(store, handle, input, operation, catalogue);
        var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
        if (parsed.Invalidations.Count != 0 || parsed.InvalidationAssessments.Count != 0)
            throw Unsupported();

        var selection = input.Select(operation.Candidate);
        ValidateAdditions(parsed, execution, input, handle, operation, store, catalogue, ct);

        // Freeze VALUES before the last freshness gate. No parsed-list alias or runtime capability
        // survives in the proof, and no serialization/enumeration is deferred until after that gate.
        var response = execution.UnadmittedResult.Clone();
        var original = JsonSerializer.SerializeToElement(new { input.Baseline.Identity, selection.Id,
            selection.Candidate, selection.Passages, input.Original.Source, input.Original.Questions });
        var retained = JsonSerializer.SerializeToElement(execution.RetainedEvidence);
        var sessionId = handle.Id;
        var version = operation.Version;
        var candidate = operation.Candidate;
        var proof = new TimelineFactGuidedReviewAdmission(response, original, retained, sessionId, version, candidate,
            predecessor, ProvenanceRoute.Original);
        RequireCatalogue(store, handle, input, operation, catalogue);
        await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        return proof;
    }

    /// <summary>Checks original addition provenance and retained evidence for virtual targets only.</summary>
    /// <remarks>This route does not issue virtual outputs or decide whether they may take effect.</remarks>
    internal static async Task<TimelineFactGuidedReviewAdmission> AdmitVirtualAsync(
        TimelineFactGuidedToolConversation conversation,
        TimelineFactGuidedExecution execution,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedEffectiveState predecessor,
        TimelineFactGuidedCaller expectedTrustedCaller,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedAnswerCatalogue catalogue,
        CancellationToken ct = default)
    {
        await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        RequireCatalogue(store, handle, input, operation, catalogue);
        var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
        if (parsed.Invalidations.Count == 0 || parsed.InvalidationAssessments.Count == 0
            || parsed.Invalidations.Any(x => x.Target.Namespace != "Virtual")
            || parsed.InvalidationAssessments.Any(x => x.Target.Namespace != "Virtual"))
            throw Unsupported();
        ValidateAdditions(parsed, execution, input, handle, operation, store, catalogue, ct);
        var originals = new List<object>();
        // Parse paired EVERY original alternative before any selection, deduplication or remapping.
        foreach (var assessment in parsed.InvalidationAssessments)
        {
            ct.ThrowIfCancellationRequested();
            var target = assessment.Target;
            // Resolve the issued output in the predecessor catalogue, not just the currently active subset.
            var output = predecessor.Catalogue.SingleOrDefault(x => x.Id.SessionId == target.SessionId
                && x.Id.Value == target.OutputId) ?? throw Invalid();
            var owner = predecessor.Responses.SingleOrDefault(x => x.Id == output.ResponseId) ?? throw Invalid();
            var source = owner.ResolveNativeSource(predecessor, predecessor.Anchor, output);
            RequireVirtualOriginal(source.OriginalEvidence, source.Candidate, source.SessionId, operation.Candidate,
                handle.Id, input.Original.Source, input.Original.Questions);
            RequireVirtualTarget(assessment, output.Addition);
            RequireVirtualTargetOrigins(assessment, source);
            // ResolveNativeSource binds the entire ordered native origins to the private admission.
            // That admission validated ALL original source/GUIDED literals at issuance. Never recapture
            // them with this later requester's selection, operation or answer catalogue. Fresh current
            // input reauthenticates the shared exact baseline, including persisted imported answers.
            RequireVirtualCoverage(predecessor, output, execution.RetainedEvidence);
            originals.Add(new { output.Id, output.ResponseId, output.LocalIndex, source.Candidate,
                source.Response, source.OriginalEvidence, source.RetainedEvidence });
        }
        var selection = input.Select(operation.Candidate);
        var response = execution.UnadmittedResult.Clone();
        var original = JsonSerializer.SerializeToElement(new { input.Baseline.Identity, selection.Id,
            selection.Candidate, selection.Passages, input.Original.Source, input.Original.Questions, Virtual = originals });
        var retained = JsonSerializer.SerializeToElement(execution.RetainedEvidence);
        var proof = new TimelineFactGuidedReviewAdmission(response, original, retained, handle.Id, operation.Version,
            operation.Candidate, predecessor, ProvenanceRoute.Virtual);
        RequireCatalogue(store, handle, input, operation, catalogue);
        await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        return proof;
    }

    /// <summary>Checks provenance for both target namespaces in the issued completion's unadmitted result without issuing or publishing a response.</summary>
    internal static async Task<TimelineFactGuidedReviewAdmission> AdmitMixedAsync(
        TimelineFactGuidedToolConversation conversation,
        TimelineFactGuidedExecution execution,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedEffectiveState predecessor,
        TimelineFactGuidedCaller expectedTrustedCaller,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedAnswerCatalogue catalogue,
        Func<ProjectTimelineDbContext> freshContext,
        CancellationToken ct = default)
    {
        await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        RequireCatalogue(store, handle, input, operation, catalogue);
        var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
        if (!parsed.Invalidations.Any(x => x.Target.Namespace == "Historical")
            || !parsed.Invalidations.Any(x => x.Target.Namespace == "Virtual")
            || parsed.Invalidations.Any(x => x.Target.Namespace is not ("Historical" or "Virtual"))
            || parsed.InvalidationAssessments.Any(x => x.Target.Namespace is not ("Historical" or "Virtual"))) throw Unsupported();
        ValidateAdditions(parsed, execution, input, handle, operation, store, catalogue, ct);
        var delivery = new TimelineFactGuidedHistoricalSourceDelivery(input, store, handle, predecessor.Anchor, input.Original.Options);
        var historical = new List<object>();
        var virtuals = new List<object>();
        // The parser paired ALL original causes. Keep every alternative in original assessment order;
        // neither single-namespace admission nor a filtered/synthetic execution can own this response.
        foreach (var assessment in parsed.InvalidationAssessments)
        {
            ct.ThrowIfCancellationRequested();
            if (assessment.Target.Namespace == "Historical")
            {
                var fact = input.Original.Facts.SingleOrDefault(x => x.Id == assessment.Target.FactId) ?? throw Invalid();
                var expected = new List<TimelineFactGuidedHistoricalPassage>();
                int? total = null;
                do
                {
                    await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
                    RequireCatalogue(store, handle, input, operation, catalogue);
                    TimelineFactGuidedHistoricalPayload page;
                    // Rebuild each comparison page with fresh authorization and dispose the context before the next check.
                    await using (var db = freshContext())
                        page = (await delivery.PrepareReturnAsync(
                            db,
                            expectedTrustedCaller.Scope,
                            expectedTrustedCaller.ActorId,
                            expectedTrustedCaller.Administrator,
                            operation,
                            catalogue,
                            predecessor,
                            new TimelineFactGuidedReference.Historical(new(fact.Id)),
                            fact,
                            expected.Count,
                            input.Original.Options.MaximumExpansionPassages,
                            ct)).Payload;
                    await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
                    if (page.TotalPassages <= 0 || page.TotalPassages > input.Original.Options.MaximumCatalogueBytes
                        || total is not null && total != page.TotalPassages || page.Passages.Count == 0
                        || page.Passages.Count != Math.Min(input.Original.Options.MaximumExpansionPassages, page.TotalPassages - expected.Count)) throw Invalid();
                    total = page.TotalPassages;
                    expected.AddRange(page.Passages);
                } while (expected.Count < total);
                var passages = Array.AsReadOnly(expected.ToArray());
                _ = RequireHistoricalTarget(assessment, input.Original.Facts);
                RequireHistoricalOriginal(assessment, fact, passages, operation.Candidate, execution.RetainedEvidence,
                    input.Original.Options.MaximumExpansionPassages);
                // Compare EVERY original Historical origin after authenticated full coverage.
                if (assessment.TargetOrigins.Count != 0)
                    RequireHistoricalOriginData(assessment.Target, fact, operation.Candidate, passages,
                        execution.RetainedEvidence, assessment.TargetOrigins);
                historical.Add(new { Fact = fact, Passages = passages });
            }
            else
            {
                var target = assessment.Target;
                var output = predecessor.Catalogue.SingleOrDefault(x => x.Id.SessionId == target.SessionId
                    && x.Id.Value == target.OutputId) ?? throw Invalid();
                var owner = predecessor.Responses.SingleOrDefault(x => x.Id == output.ResponseId) ?? throw Invalid();
                var source = owner.ResolveNativeSource(predecessor, predecessor.Anchor, output);
                RequireVirtualOriginal(source.OriginalEvidence, source.Candidate, source.SessionId, operation.Candidate,
                    handle.Id, input.Original.Source, input.Original.Questions);
                RequireVirtualCoverage(predecessor, output, execution.RetainedEvidence);
                RequireVirtualTarget(assessment, output.Addition);
                RequireVirtualTargetOrigins(assessment, source);
                // Preserve originating GUIDED values; this requester's answers cannot recapture them.
                virtuals.Add(new { output.Id, output.ResponseId, output.LocalIndex, source.Candidate,
                    source.Response, source.OriginalEvidence, source.RetainedEvidence });
            }
        }
        var selection = input.Select(operation.Candidate);
        var response = execution.UnadmittedResult.Clone();
        var original = JsonSerializer.SerializeToElement(new { input.Baseline.Identity, selection.Id,
            selection.Candidate, selection.Passages, input.Original.Source, input.Original.Questions,
            Historical = historical, Virtual = virtuals });
        var retained = JsonSerializer.SerializeToElement(execution.RetainedEvidence);
        var proof = new TimelineFactGuidedReviewAdmission(response, original, retained, handle.Id, operation.Version,
            operation.Candidate, predecessor, ProvenanceRoute.Mixed, execution);
        RequireCatalogue(store, handle, input, operation, catalogue);
        await conversation.RequireIssuedMixedCompletionAsync(execution, input, handle, operation, predecessor,
            expectedTrustedCaller, store, catalogue, proof, ct);
        return proof;
    }

    /// <summary>Checks frozen source and question values for a different candidate in the same session.</summary>
    private static void RequireVirtualOriginal(
        JsonElement original,
        TimelineFactGuidedCandidateId sourceCandidate,
        Guid sourceSessionId,
        TimelineFactGuidedCandidateId candidate,
        Guid sessionId,
        TimelineExtractionSource source,
        IReadOnlyList<TimelineFactQuestion> questions)
    {
        if (sourceCandidate == candidate || sourceSessionId != sessionId
            || !JsonElement.DeepEquals(original.GetProperty("Source"), JsonSerializer.SerializeToElement(source))
            || !JsonElement.DeepEquals(original.GetProperty("Questions"), JsonSerializer.SerializeToElement(questions))) throw Invalid();
    }

    /// <summary>Checks a virtual target's exact claim and quote and the assessment's declared scope and relationship.</summary>
    private static void RequireVirtualTarget(TimelineFactGuidedWireAssessment assessment, TimelineFactCandidate addition)
    {
        if (assessment.TargetClaim != addition.Claim || assessment.TargetQuote != addition.SourceQuote
            || !assessment.SameScope || assessment.Relationship is not ("Contradiction" or "ExplicitSupersession")) throw Invalid();
    }

    /// <summary>Checks virtual target origins against the producer's original admission and retained evidence.</summary>
    private static void RequireVirtualTargetOrigins(
        TimelineFactGuidedWireAssessment assessment,
        TimelineFactGuidedReviewAdmission source)
    {
        if (assessment.TargetOrigins.Count == 0) return;
        var original = source.OriginalEvidence;
        // Use the producer's selection, not the later requester's catalogue or source packet.
        var selection = new TimelineFactGuidedReviewSelection(
            original.GetProperty("Id").Deserialize<TimelineFactGuidedCandidateId>(),
            original.GetProperty(nameof(Candidate)).Deserialize<TimelineFactCandidate>() ?? throw Invalid(),
            original.GetProperty("Passages").Deserialize<TimelineFactReviewPassage[]>() ?? throw Invalid());
        var fingerprint = original.GetProperty("Identity").GetProperty("SourceFingerprint").GetString();
        var entry = original.GetProperty("Source").Deserialize<TimelineExtractionSource>() ?? throw Invalid();
        var retained = source.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>() ?? throw Invalid();
        if (selection.Id != source.Candidate) throw Invalid();
        if (assessment.TargetOrigins.Any(x => x.Namespace != "GUIDED") && !retained.Where(x => x.Tool == "read_current_source")
            .Select(x => x.Payload.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web) ?? throw Invalid())
            .Any(x => x.Kind == "SelectedOriginalPassages" && x.CandidateId == selection.Id
                && x.SourceFingerprint == fingerprint && x.Candidate == selection.Candidate
                && x.Passages.SequenceEqual(selection.Passages))) throw Invalid();
        foreach (var origin in assessment.TargetOrigins)
        {
            if (origin.Namespace == "GUIDED")
            {
                RequireVirtualGuidedOrigin(origin, source, retained);
                continue;
            }
            if (origin.Namespace is not ("Current" or "Original" or "Imported")
                || origin.Namespace == "Imported" && !selection.Passages.Any(x => x.Field == "Answer")) throw Unsupported();
            var reference = origin.Source ?? throw Invalid();
            if (reference.CandidateId != selection.Id || reference.SourceFingerprint != fingerprint) throw Invalid();
            var passage = selection.Passages.SingleOrDefault(x => x.Id == reference.PassageId);
            if (passage is null || passage.Field != reference.Field || passage.AnswerReference != reference.AnswerReference) throw Invalid();
            string text;
            if (origin.Namespace == "Imported")
            {
                // G2e6e2: exact opaque lookup in the ORIGINAL ordered questions. Never infer the
                // input generation from the carrying candidate or accept the rendered question.
                if (reference.Field != "Answer" || reference.AnswerReference is null) throw Invalid();
                var questions = original.GetProperty("Questions").Deserialize<TimelineFactQuestion[]>() ?? throw Invalid();
                var index = Enumerable.Range(0, questions.Length).SingleOrDefault(i =>
                    $"current:{entry.Id:N}:{fingerprint}:question:{i}:generation:{questions[i].ExtractionGenerationId:N}:answer:{questions[i].ExtractionAnswerId:N}"
                        == reference.AnswerReference, -1);
                if (index < 0 || questions[index].ExtractionGenerationId is not { } generation || generation == Guid.Empty
                    || questions[index].ExtractionAnswerId is not { } answer || answer == Guid.Empty
                    || questions[index].Answer is not { } literal) throw Invalid();
                text = literal;
            }
            else
            {
                if (reference.AnswerReference is not null) throw Invalid();
                text = reference.Field switch
                {
                    "Title" => entry.Title,
                    "Content" => entry.Content,
                    _ => throw Invalid()
                };
            }
            if (!Literal(text, passage.Start, passage.Length, passage.Text)
                || !Literal(text, origin.Start, origin.Length, origin.Quote)) throw Invalid();
            if (!Covers(passage.Start, passage.Length, origin.Start, origin.Length)) throw Unsupported();
        }
    }

    /// <summary>Checks a virtual target's guided origin against the original execution's retained full answer.</summary>
    /// <remarks>The candidate that requested the answer evidence need not be the one that originated it.</remarks>
    private static void RequireVirtualGuidedOrigin(
        TimelineFactGuidedWireOrigin origin,
        TimelineFactGuidedReviewAdmission source,
        IReadOnlyList<TimelineFactGuidedRetainedTool> retained)
    {
        var reference = origin.Guided ?? throw Invalid();
        var baseline = source.predecessor.Anchor.Baseline;
        if (reference.Namespace != TimelineFactGuidedAnswerReference.GuidedNamespace
            || reference.OwnerId == Guid.Empty || reference.OwnerId != baseline.Identity.OwnerId
            || reference.SessionId == Guid.Empty || reference.SessionId != source.SessionId
            || reference.Round <= 0 || reference.QuestionId == Guid.Empty || reference.AnswerId == Guid.Empty
            || !baseline.CandidateIds.Contains(reference.Candidate)) throw Invalid();
        TimelineFactGuidedAnswerPassage? full = null;
        foreach (var tool in retained.Where(x => x.Tool == "read_guided_answers"))
        {
            var packet = tool.Payload.Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web) ?? throw Invalid();
            foreach (var passage in packet.Passages.Where(x => x.Reference == reference))
            {
                if (packet.Kind != "SelectedGUIDEDAnswerPassages" || packet.ReturnId == Guid.Empty
                    || packet.RequestingCandidate != source.Candidate
                    || passage.Start != 0 || passage.Text is null || passage.Question is null
                    || passage.Length <= 0 || passage.Length != passage.Text.Length
                    || full is not null && (passage.Question != full.Question || passage.Text != full.Text)) throw Invalid();
                full = passage;
            }
        }
        if (full is null || !Literal(full.Text, origin.Start, origin.Length, origin.Quote)
            || !Covers(full.Start, full.Length, origin.Start, origin.Length)) throw Invalid();
    }

    /// <summary>Requires a retained full proof for the virtual target and consistent references to earlier proofs.</summary>
    /// <remarks>Compares supplied values without creating native completion or admission authority.</remarks>
    internal static void RequireVirtualCoverage(
        TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedOutputProof target,
        IReadOnlyList<TimelineFactGuidedRetainedTool> retained)
    {
        var returnIds = new HashSet<Guid>();
        var full = new Dictionary<TimelineFactGuidedOutputId, Guid>();
        foreach (var tool in retained.Where(x => x.Tool == TimelineFactGuidedToolConversation.ToolName))
        {
            RequireProperties(tool.Arguments, "sessionId", "outputId");
            RequireProperties(tool.Payload, "kind", "returnId", "outputId", "responseId", "batchId", "localIndex",
                "previousSuccessfulReturnId", "proof");
            var payload = tool.Payload.Deserialize<TimelineFactGuidedContextPayload>(JsonSerializerOptions.Web) ?? throw Invalid();
            if (!tool.Arguments.TryGetProperty("sessionId", out var session) || !session.TryGetGuid(out var sessionId)
                || !tool.Arguments.TryGetProperty("outputId", out var id) || !id.TryGetGuid(out var outputId)
                || payload.OutputId != new TimelineFactGuidedOutputId(sessionId, outputId)
                || payload.ReturnId == Guid.Empty || !returnIds.Add(payload.ReturnId)) throw Invalid();
            // A fresh preparation supplies comparison values only; its new return ID was not retained.
            var expected = new TimelineFactGuidedContextDelivery(previous.Anchor).PrepareReturn(
                previous,
                new TimelineFactGuidedReference.Virtual(payload.OutputId)) as TimelineFactGuidedContextReturn.Prepared
                ?? throw Invalid();
            if (payload.ResponseId != expected.Payload.ResponseId || payload.BatchId != expected.Payload.BatchId
                || payload.LocalIndex != expected.Payload.LocalIndex
                || !JsonElement.DeepEquals(tool.Payload.GetProperty("outputId"), JsonSerializer.SerializeToElement(expected.Payload.OutputId, JsonSerializerOptions.Web)))
                throw Invalid();
            if (payload.Kind == "RetainedVirtualModelProof")
            {
                if (payload.PreviousSuccessfulReturnId is not null || !full.TryAdd(payload.OutputId, payload.ReturnId)
                    || !JsonElement.DeepEquals(tool.Payload.GetProperty("proof"), JsonSerializer.SerializeToElement(expected.Payload.Proof, JsonSerializerOptions.Web)))
                    throw Invalid();
            }
            else if (payload.Kind != "PreviousSuccessfulVirtualProofReturn" || payload.Proof is not null
                || !full.TryGetValue(payload.OutputId, out var original) || payload.PreviousSuccessfulReturnId != original)
                throw Invalid();
        }
        if (!full.ContainsKey(target.Id)) throw Invalid();
    }

    /// <summary>Requires exactly the named JSON properties, with no duplicates or unexpected members.</summary>
    private static void RequireProperties(JsonElement value, params string[] names)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Invalid();
        var properties = value.EnumerateObject().Select(x => x.Name).ToArray();
        if (properties.Length != names.Length || properties.Distinct(StringComparer.Ordinal).Count() != names.Length
            || names.Any(x => !value.TryGetProperty(x, out _))) throw Invalid();
    }

    /// <summary>Checks original addition provenance and retained evidence for the historical-target route.</summary>
    /// <remarks>Omitted target origins assert no position; they do not claim that the prior fact had no origins.</remarks>
    internal static async Task<TimelineFactGuidedReviewAdmission> AdmitHistoricalAsync(
        TimelineFactGuidedToolConversation conversation,
        TimelineFactGuidedExecution execution,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedEffectiveState predecessor,
        TimelineFactGuidedCaller expectedTrustedCaller,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedAnswerCatalogue catalogue,
        Func<ProjectTimelineDbContext> freshContext,
        CancellationToken ct = default)
    {
        await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        RequireCatalogue(store, handle, input, operation, catalogue);
        var parsed = TimelineFactGuidedReviewContract.Parse(execution.UnadmittedResult.GetRawText());
        ValidateAdditions(parsed, execution, input, handle, operation, store, catalogue, ct);
        var delivery = new TimelineFactGuidedHistoricalSourceDelivery(input, store, handle, predecessor.Anchor, input.Original.Options);
        var originals = new List<object>();
        foreach (var assessment in parsed.InvalidationAssessments)
        {
            var fact = RequireHistoricalTarget(assessment, input.Original.Facts);
            var expected = new List<TimelineFactGuidedHistoricalPassage>();
            int? total = null;
            do
            {
                await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
                RequireCatalogue(store, handle, input, operation, catalogue);
                TimelineFactGuidedHistoricalPayload page;
                // Reconstruct contiguous original pages using a separate scoped read for each page.
                await using (var db = freshContext())
                    page = (await delivery.PrepareReturnAsync(
                        db,
                        expectedTrustedCaller.Scope,
                        expectedTrustedCaller.ActorId,
                        expectedTrustedCaller.Administrator,
                        operation,
                        catalogue,
                        predecessor,
                        new TimelineFactGuidedReference.Historical(new(fact.Id)),
                        fact,
                        expected.Count,
                        input.Original.Options.MaximumExpansionPassages,
                        ct)).Payload;
                await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
                if (page.TotalPassages <= 0 || page.TotalPassages > input.Original.Options.MaximumCatalogueBytes
                    || total is not null && total != page.TotalPassages || page.Passages.Count == 0
                    || page.Passages.Count != Math.Min(input.Original.Options.MaximumExpansionPassages, page.TotalPassages - expected.Count)) throw Invalid();
                total = page.TotalPassages;
                expected.AddRange(page.Passages);
            } while (expected.Count < total);
            var passages = Array.AsReadOnly(expected.ToArray());
            RequireHistoricalOriginal(assessment, fact, passages, operation.Candidate, execution.RetainedEvidence,
                input.Original.Options.MaximumExpansionPassages);
            // Compare every ORIGINAL origin only after issued ownership and complete retained coverage.
            if (assessment.TargetOrigins.Count != 0)
                RequireHistoricalOriginData(assessment.Target, fact, operation.Candidate, passages,
                    execution.RetainedEvidence, assessment.TargetOrigins);
            originals.Add(new { Fact = fact, Passages = passages });
        }
        var selection = input.Select(operation.Candidate);
        var response = execution.UnadmittedResult.Clone();
        var original = JsonSerializer.SerializeToElement(new { input.Baseline.Identity, selection.Id,
            selection.Candidate, selection.Passages, input.Original.Source, input.Original.Questions, Historical = originals });
        var retained = JsonSerializer.SerializeToElement(execution.RetainedEvidence);
        var sessionId = handle.Id;
        var version = operation.Version;
        var candidate = operation.Candidate;
        var proof = new TimelineFactGuidedReviewAdmission(response, original, retained, sessionId, version, candidate,
            predecessor, ProvenanceRoute.Historical);
        // Recheck the helper's accumulated ORIGINAL catalogues after materializing the values.
        // Native ownership alone revalidates current input, not historical source/actual answers.
        foreach (var assessment in parsed.InvalidationAssessments)
        {
            var fact = input.Original.Facts.Single(x => x.Id == assessment.Target.FactId);
            await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
            RequireCatalogue(store, handle, input, operation, catalogue);
            await using (var db = freshContext())
                _ = await delivery.PrepareReturnAsync(db, expectedTrustedCaller.Scope, expectedTrustedCaller.ActorId,
                    expectedTrustedCaller.Administrator, operation, catalogue, predecessor,
                    new TimelineFactGuidedReference.Historical(new(fact.Id)), fact, 0, 1, ct);
            await conversation.RequireIssuedCompletionAsync(execution, input, handle, operation, predecessor, expectedTrustedCaller, ct);
        }
        RequireCatalogue(store, handle, input, operation, catalogue);
        await conversation.RequireIssuedHistoricalCompletionAsync(execution, input, handle, operation, predecessor,
            expectedTrustedCaller, proof, ct);
        return proof;
    }

    /// <summary>Matches historical target metadata against the original facts without authenticating the source.</summary>
    private static TimelineFactSearchHit RequireHistoricalTarget(
        TimelineFactGuidedWireAssessment assessment,
        IReadOnlyList<TimelineFactSearchHit> facts)
    {
        var target = assessment.Target;
        if (target.Namespace != "Historical" || assessment.TargetOrigins.Any(x => x.Namespace != "Historical")) throw Unsupported();
        var fact = facts.SingleOrDefault(x => x.Id == target.FactId) ?? throw Invalid();
        if (assessment.TargetOrigins.Count != 0 && fact.SourceKind is not ("Entry" or "Clarification")) throw Unsupported();
        if (fact.SourceFingerprint != target.SourceFingerprint || fact.Claim != assessment.TargetClaim
            || !assessment.SameScope || assessment.Relationship is not ("Contradiction" or "ExplicitSupersession")) throw Invalid();
        return fact;
    }

    /// <summary>Checks complete retained coverage and a target quote in one applicable original passage.</summary>
    private static void RequireHistoricalOriginal(
        TimelineFactGuidedWireAssessment assessment,
        TimelineFactSearchHit fact,
        IReadOnlyList<TimelineFactGuidedHistoricalPassage> passages,
        TimelineFactGuidedCandidateId candidate,
        IReadOnlyList<TimelineFactGuidedRetainedTool> retained,
        int maximumPage)
    {
        RequireHistoricalCoverage(fact, candidate, passages, retained, maximumPage);
        // The authenticated helper's Answer passages are codec slices of actual original
        // Question.Answer, NEVER rendered question-prefix text (AnswerOrigin has no answer).
        var fieldMatches = fact.SourceKind switch
        {
            "Entry" => passages.Where(x => x.Field is "Title" or "Content"
                && x.AnswerReference is null && x.AnswerOrigin is null && x.ClarificationOrigin is null),
            "Clarification" => passages.Where(x => x.Field == "Answer" && x.AnswerReference is not null
                && (x.AnswerOrigin is not null || x.ClarificationOrigin is not null)),
            _ => throw Invalid()
        };
        if (!fieldMatches.Any(x => x.Text.Contains(assessment.TargetQuote, StringComparison.Ordinal))) throw Invalid();
    }

    /// <summary>Rechecks current input and historical source provenance in the final transport-owned context.</summary>
    /// <remarks>The check retains no context or reader and does not change this proof.</remarks>
    internal async Task RequireHistoricalSourcesAsync(
        ProjectTimelineDbContext db,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedCaller trusted,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedAnswerCatalogue catalogue,
        CancellationToken ct)
    {
        if (!(IsHistoricalFor(previous) || IsMixedFor(previous)) || SessionId != handle.Id || OperationVersion != operation.Version
            || Candidate != operation.Candidate) throw Invalid();
        RequireCatalogue(store, handle, input, operation, catalogue);
        var delivery = new TimelineFactGuidedHistoricalSourceDelivery(input, store, handle, previous.Anchor, input.Original.Options);
        foreach (var assessment in TimelineFactGuidedReviewContract.Parse(Response.GetRawText()).InvalidationAssessments
            .Where(x => x.Target.Namespace == "Historical"))
        {
            var fact = input.Original.Facts.Single(x => x.Id == assessment.Target.FactId);
            // Even a one-passage request revalidates the original source and answer provenance.
            _ = await delivery.PrepareReturnAsync(db, trusted.Scope, trusted.ActorId, trusted.Administrator,
                operation, catalogue, previous, new TimelineFactGuidedReference.Historical(new(fact.Id)), fact, 0, 1, ct);
        }
        RequireCatalogue(store, handle, input, operation, catalogue);
        ct.ThrowIfCancellationRequested();
    }

    /// <summary>Requires retained pages to cover every expected passage in its exact catalogue position.</summary>
    /// <remarks>Preparation flags and counts are not substitutes for matching original values.</remarks>
    internal static void RequireHistoricalCoverage(
        TimelineFactSearchHit fact,
        TimelineFactGuidedCandidateId candidate,
        IReadOnlyList<TimelineFactGuidedHistoricalPassage> expected,
        IReadOnlyList<TimelineFactGuidedRetainedTool> retained,
        int maximumPage)
    {
        if (expected.Count == 0 || expected.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != expected.Count)
            throw Invalid();

        // Overlapping pages are allowed; mark coverage only after exact passage equality.
        var covered = new bool[expected.Count];
        foreach (var tool in retained.Where(x => x.Tool == "read_historical_source"))
        {
            var payload = tool.Payload.Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web) ?? throw Invalid();
            var id = tool.Arguments.GetProperty("factId").GetGuid();
            if (id != fact.Id && payload.FactId.Value != fact.Id) continue;
            var start = tool.Arguments.GetProperty("passageStart").GetInt32();
            var count = tool.Arguments.GetProperty("passageCount").GetInt32();
            if (id != fact.Id || payload.Kind != "OriginalHistoricalPassages" || payload.FactId.Value != fact.Id
                || payload.SourceId != fact.EntryId || payload.SourceFingerprint != fact.SourceFingerprint
                || payload.RequestingCandidate != candidate || payload.TotalPassages != expected.Count
                || start < 0 || start >= expected.Count || count < 1 || count > maximumPage
                || payload.Passages.Count != Math.Min(count, expected.Count - start)) throw Invalid();
            for (var j = 0; j < payload.Passages.Count; j++)
            {
                if (payload.Passages[j] != expected[start + j]) throw Invalid();
                covered[start + j] = true;
            }
        }
        if (covered.Any(x => !x)) throw Invalid();
    }

    /// <summary>Checks all original addition origins and requires each source quote to match a validated origin.</summary>
    private static void ValidateAdditions(
        TimelineFactGuidedReviewResult parsed,
        TimelineFactGuidedExecution execution,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedAnswerCatalogue catalogue,
        CancellationToken ct)
    {
        var selection = input.Select(operation.Candidate);
        var current = execution.RetainedEvidence.Where(x => x.Tool == "read_current_source")
            .Select(x => x.Payload.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web) ?? throw Invalid()).ToArray();
        var guided = execution.RetainedEvidence.Where(x => x.Tool == "read_guided_answers")
            .Select(x => x.Payload.Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web) ?? throw Invalid()).ToArray();
        foreach (var addition in parsed.Additions)
        {
            if (addition.Origins.Count == 0) throw Unsupported();
            // Validate EVERY original, including duplicates, before selecting a supporting quote.
            foreach (var origin in addition.Origins)
            {
                ct.ThrowIfCancellationRequested();
                if (origin.Namespace == "GUIDED")
                    ValidateGuided(origin, guided, store, handle, input, operation, catalogue);
                else ValidateSource(origin, current, input, selection);
            }
            if (!addition.Origins.Any(x => string.Equals(x.Quote, addition.SourceQuote, StringComparison.Ordinal))) throw Invalid();
        }
    }

    /// <summary>Requires the exact answer catalogue issued for this original input and live operation.</summary>
    private static void RequireCatalogue(
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedAnswerCatalogue catalogue)
    {
        var issued = store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation);
        if (issued is null || !ReferenceEquals(issued, catalogue) || !ReferenceEquals(catalogue.Baseline, input.Baseline)
            || !ReferenceEquals(catalogue.Operation, operation) || catalogue.SessionId != handle.Id
            || catalogue.Version != operation.Version || catalogue.RequestingCandidate != operation.Candidate) throw Invalid();
    }

    /// <summary>Checks an original or imported literal against both the captured selection and retained source packet.</summary>
    private static void ValidateSource(
        TimelineFactGuidedWireOrigin origin,
        IReadOnlyList<TimelineFactGuidedCurrentSourcePayload> retained,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedReviewSelection selection)
    {
        var source = origin.Source ?? throw Invalid();
        if (source.CandidateId != selection.Id || source.SourceFingerprint != input.Original.SourceFingerprint) throw Invalid();
        var passage = selection.Passages.SingleOrDefault(x => x.Id == source.PassageId);
        if (passage is null || passage.Field != source.Field || passage.AnswerReference != source.AnswerReference) throw Invalid();
        string original;
        if (origin.Namespace == "Imported")
        {
            // Imported extraction answers keep their ORIGINAL generation/question/actual answer.
            // The carrying candidate's generation is not a substitute for this attribution.
            if (source.Field != "Answer" || source.AnswerReference is null) throw Invalid();
            var questions = input.Original.Questions;
            var index = Enumerable.Range(0, questions.Count).SingleOrDefault(i =>
                TimelineFactReviewCurrentSource.AnswerReference(input.Original, i) == source.AnswerReference, -1);
            if (index < 0 || questions[index].ExtractionGenerationId is not { } generation || generation == Guid.Empty
                || questions[index].ExtractionAnswerId is not { } answer || answer == Guid.Empty
                || questions[index].Answer is not { } text) throw Invalid();
            original = text;
        }
        else
        {
            // Current/Original refer to this retained source's own fields, not imported answers
            // or historical identities inferred from the carrying extraction candidate.
            if (origin.Namespace is not ("Current" or "Original") || source.AnswerReference is not null) throw Invalid();
            original = source.Field switch
            {
                "Title" => input.Original.Source.Title,
                "Content" => input.Original.Source.Content,
                _ => throw Invalid()
            };
        }
        if (!TimelineFactReviewCurrentSource.Catalogue(input.Original).Contains(passage)
            || !Literal(original, passage.Start, passage.Length, passage.Text)
            || !Literal(original, origin.Start, origin.Length, origin.Quote)) throw Invalid();
        if (!Covers(passage.Start, passage.Length, origin.Start, origin.Length)) throw Unsupported();
        // Availability, metadata and the selected quote alone are not actual native delivery.
        if (!retained.Any(x => x.Kind == "SelectedOriginalPassages" && x.CandidateId == selection.Id
            && x.SourceFingerprint == input.Original.SourceFingerprint && x.Candidate == selection.Candidate
            && x.Passages.SequenceEqual(selection.Passages))) throw Invalid();
    }

    /// <summary>Checks a guided origin against store-owned answer text and a covering retained passage.</summary>
    private static void ValidateGuided(
        TimelineFactGuidedWireOrigin origin,
        IReadOnlyList<TimelineFactGuidedAnswerPayload> retained,
        TimelineFactGuidedSessionStore store,
        TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedReviewInput input,
        TimelineFactGuidedOperation operation,
        TimelineFactGuidedAnswerCatalogue catalogue)
    {
        var reference = origin.Guided ?? throw Invalid();
        // Store resolution proves the slice exists; the retained packet must then show it was included.
        if (store.ResolveAnswerEvidence(
            handle,
            input.Baseline,
            operation.Version,
            operation.Candidate,
            operation,
            catalogue,
            reference,
            origin.Start,
            origin.Length,
            origin.Quote) is null)
            throw Invalid();

        var entry = catalogue.Entries.Single(x => x.Reference == reference);
        if (!retained.Any(x => x.Kind == "SelectedGUIDEDAnswerPassages" && x.RequestingCandidate == operation.Candidate
            && x.Passages.Any(p => p.Reference == reference && p.Question == entry.Question
                && Literal(entry.Text, p.Start, p.Length, p.Text) && Covers(p.Start, p.Length, origin.Start, origin.Length)))) throw Invalid();
    }

    /// <summary>Checks each historical origin against its named retained page and the supplied original catalogue.</summary>
    /// <remarks>This positional comparison cannot prove issuer ownership or native admission.</remarks>
    internal static void RequireHistoricalOriginData(
        TimelineFactGuidedWireTarget target,
        TimelineFactSearchHit fact,
        TimelineFactGuidedCandidateId requester,
        IReadOnlyList<TimelineFactGuidedHistoricalPassage> expected,
        IReadOnlyList<TimelineFactGuidedRetainedTool> retained,
        IReadOnlyList<TimelineFactGuidedWireOrigin> origins)
    {
        if (target.Namespace != "Historical") throw Unsupported();
        if (target.FactId != fact.Id || target.SourceFingerprint != fact.SourceFingerprint
            || target.SessionId is not null || target.OutputId is not null || fact.Id == Guid.Empty
            || fact.EntryId == Guid.Empty || string.IsNullOrEmpty(fact.SourceFingerprint)
            || expected.Count == 0 || expected.Any(x => string.IsNullOrEmpty(x.Id))
            || expected.Select(x => x.Id).Distinct(StringComparer.Ordinal).Count() != expected.Count) throw Invalid();
        // Complete positional coverage remains a separate prerequisite. Resolve each original in its
        // referenced FULL page, not in a newly prepared return or a count/reference-only projection.
        foreach (var origin in origins)
        {
            if (origin.Namespace != "Historical") throw Unsupported();
            var reference = origin.HistoricalSource ?? throw Invalid();
            if (origin.Source is not null || origin.Guided is not null || reference.ReturnId == Guid.Empty
                || string.IsNullOrEmpty(reference.PassageId)) throw Invalid();
            TimelineFactGuidedRetainedTool? first = null;
            foreach (var tool in retained.Where(x => x.Tool == "read_historical_source"))
            {
                if (!tool.Payload.TryGetProperty("returnId", out var id) || !id.TryGetGuid(out var returnId)
                    || returnId != reference.ReturnId) continue;
                RequireProperties(tool.Arguments, "factId", "passageStart", "passageCount");
                RequireProperties(tool.Payload, "kind", "returnId", "requestingCandidate", "factId", "sourceId",
                    "sourceFingerprint", "scope", "totalPassages", "preparedPassages", "nextUnpreparedPassage", "passages");
                var packet = tool.Payload.Deserialize<TimelineFactGuidedHistoricalPayload>(JsonSerializerOptions.Web) ?? throw Invalid();
                if (!tool.Arguments.GetProperty("factId").TryGetGuid(out var argumentFact) || argumentFact != fact.Id
                    || !tool.Arguments.GetProperty("passageStart").TryGetInt32(out var start)
                    || !tool.Arguments.GetProperty("passageCount").TryGetInt32(out var count)
                    || packet.Kind != "OriginalHistoricalPassages" || packet.RequestingCandidate != requester
                    || packet.FactId.Value != fact.Id || packet.SourceId != fact.EntryId
                    || packet.SourceFingerprint != fact.SourceFingerprint || packet.TotalPassages != expected.Count
                    || start < 0 || start >= expected.Count || count <= 0 || packet.Passages is null
                    || packet.Passages.Count != Math.Min(count, expected.Count - start)) throw Invalid();
                for (var i = 0; i < packet.Passages.Count; i++)
                    if (packet.Passages[i] != expected[start + i]) throw Invalid();
                // Identical argument/payload VALUE repeats are consistent; call IDs are immaterial.
                // Reusing a ReturnId with any conflicting root/page/metadata is ambiguous and fails.
                if (first is not null && (!JsonElement.DeepEquals(first.Arguments, tool.Arguments)
                    || !JsonElement.DeepEquals(first.Payload, tool.Payload))) throw Invalid();
                first = tool;
                var matches = packet.Passages.Where(x => string.Equals(x.Id, reference.PassageId, StringComparison.Ordinal)).ToArray();
                if (matches.Length != 1) throw Invalid();
                var passage = matches[0];
                if (passage.Field == "Answer" && passage.ClarificationOrigin is { } clarification)
                {
                    // Exact retained-page equality above binds the origin and literal to a freshly
                    // authenticated audit-chain record; a bare client-supplied ID is not authority.
                    if (passage.AnswerOrigin is not null || string.IsNullOrWhiteSpace(passage.AnswerReference)
                        || clarification.Namespace != "Clarification" || clarification.EntryId != fact.EntryId
                        || clarification.FactId != fact.Id || clarification.AdditionId != fact.Id
                        || fact.AdditionId != fact.Id || fact.ExtractionJobId is not null || fact.CandidateKey is not null
                        || fact.CreationReviewId is not Guid generation || generation == Guid.Empty
                        || clarification.GenerationId != generation || clarification.AttemptId == Guid.Empty
                        || clarification.RevisionId == Guid.Empty) throw Invalid();
                }
                else if (passage.Field == "Answer")
                {
                    var answer = passage.AnswerOrigin ?? throw Invalid();
                    // Complete retained-page equality above binds this record to the freshly
                    // authenticated producer, not to a caller's assertion that it is generated.
                    // Accepted reviews retain their review ID; generated facts instead bind the
                    // original fact/addition and extraction generation without inventing a review.
                    var acceptedReview = answer.ReviewId is Guid review && review != Guid.Empty
                        && review == fact.CreationReviewId && !string.IsNullOrEmpty(fact.ClarificationEvidence);
                    var generatedExtraction = answer.Namespace == "ImportedExtraction" && answer.ReviewId is null
                        && fact.ExtractionJobId is null && fact.CandidateKey is null && fact.AdditionId == fact.Id
                        && string.IsNullOrEmpty(fact.ClarificationEvidence)
                        && fact.CreationReviewId is Guid generation && generation != Guid.Empty
                        && answer.ExtractionGenerationId == generation
                        && answer.ExtractionAnswerId is Guid actualAnswer && actualAnswer != Guid.Empty;
                    if (string.IsNullOrWhiteSpace(passage.AnswerReference) || answer.EntryId != fact.EntryId
                        || answer.QuestionIndex < 0 || !(acceptedReview || generatedExtraction)) throw Invalid();
                    if (answer.Namespace switch
                    {
                        "Review" => answer.ExtractionGenerationId is not null || answer.ExtractionAnswerId is not null,
                        "ImportedExtraction" => answer.ExtractionGenerationId is null || answer.ExtractionAnswerId is null,
                        _ => true
                    }) throw Invalid();
                }
                else if (passage.Field is not ("Title" or "Content") || passage.AnswerReference is not null
                    || passage.AnswerOrigin is not null || passage.ClarificationOrigin is not null) throw Invalid();
                if (passage.Text is null || passage.Start < 0 || passage.Length > int.MaxValue - passage.Start
                    || !Literal(passage.Text, 0, passage.Length, passage.Text)) throw Invalid();
                if (!Covers(passage.Start, passage.Length, origin.Start, origin.Length)
                    || !Literal(passage.Text, origin.Start - passage.Start, origin.Length, origin.Quote)) throw Invalid();
            }
            if (first is null) throw Invalid();
        }
    }

    /// <summary>Checks containment for validated ranges without adding their start and length values.</summary>
    private static bool Covers(int start, int length, int quoteStart, int quoteLength)
        => quoteStart >= start && quoteStart - start <= length && quoteLength <= length - (quoteStart - start);

    /// <summary>Checks exact ordinal text at a nonempty, valid UTF-16 span.</summary>
    private static bool Literal(string text, int start, int length, string? quote)
    {
        if (start < 0 || length <= 0 || start > text.Length || length > text.Length - start
            || quote is null || quote.Length != length)
            return false;

        // Check bounds before computing the end, then rule out splitting either surrogate pair.
        var end = checked(start + length);
        return !SplitsSurrogate(text, start) && !SplitsSurrogate(text, end)
            && string.CompareOrdinal(text, start, quote, 0, length) == 0;
    }

    /// <summary>Checks whether an offset lies between the code units of a UTF-16 surrogate pair.</summary>
    private static bool SplitsSurrogate(string text, int boundary)
        => boundary > 0 && boundary < text.Length
            && char.IsHighSurrogate(text[boundary - 1]) && char.IsLowSurrogate(text[boundary]);

    /// <summary>Creates the conflict for mismatched or unverified provenance data.</summary>
    private static TimelineFactConflictException Invalid()
        => new("Invalid original guided provenance or retained evidence.");

    /// <summary>Creates the conflict for a provenance shape outside the supported subset.</summary>
    private static TimelineFactConflictException Unsupported()
        => new("Unsupported original provenance subset: no invalidations, assessments, empty origins or multi-passage intervals.");
}
