using System.Text.Json;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Identifies a historical fact separately from any virtual output.</summary>
/// <param name="Value">The persisted fact identity.</param>
internal readonly record struct TimelineFactHistoricalId(Guid Value);

/// <summary>Identifies a virtual output scoped to its issuing guided session.</summary>
/// <param name="SessionId">The issuing session.</param>
/// <param name="Value">The server-issued output identifier.</param>
internal readonly record struct TimelineFactGuidedOutputId(Guid SessionId, Guid Value);

/// <summary>Identifies one invalidation intent within a response.</summary>
/// <param name="ResponseId">The response that issued the intent.</param>
/// <param name="LocalIndex">The invalidation index in the original response.</param>
internal readonly record struct TimelineFactGuidedIntentId(Guid ResponseId, int LocalIndex);

/// <summary>Identifies one immutable view; sibling views can share a version.</summary>
/// <param name="AnchorId">The structural baseline identity.</param>
/// <param name="ViewId">The independently assigned view identifier.</param>
/// <param name="Version">The view's version within its branch.</param>
internal readonly record struct TimelineFactGuidedViewId(Guid AnchorId, Guid ViewId, long Version);

/// <summary>A typed historical or virtual reference, not an authorization capability.</summary>
internal abstract record TimelineFactGuidedReference
{
    /// <summary>Restricts construction to the reference variants declared here.</summary>
    private TimelineFactGuidedReference() { }

    /// <summary>Refers to an original historical fact.</summary>
    /// <param name="Id">The persisted fact identity.</param>
    internal sealed record Historical(TimelineFactHistoricalId Id) : TimelineFactGuidedReference;

    /// <summary>Refers to an issued virtual output.</summary>
    /// <param name="Id">The session-scoped output identity.</param>
    internal sealed record Virtual(TimelineFactGuidedOutputId Id) : TimelineFactGuidedReference;
}

/// <summary>Origins retained for one addition in a parsed response.</summary>
/// <param name="LocalIndex">The addition index within its response.</param>
/// <param name="OriginalOrigins">The retained original-source origin identifiers.</param>
/// <param name="ImportedOrigins">The retained imported-source passages.</param>
/// <param name="GuidedOrigins">The retained literal guided answer spans.</param>
/// <param name="ExistingProvenance">Any previously recorded provenance values.</param>
internal sealed record TimelineFactGuidedOutputEvidence(
    int LocalIndex,
    IReadOnlyList<string> OriginalOrigins,
    IReadOnlyList<TimelineFactReviewPassage> ImportedOrigins,
    IReadOnlyList<TimelineFactGuidedAnswerOrigin> GuidedOrigins,
    JsonElement? ExistingProvenance)
{
    /// <summary>Gets the complete ordered native origins; omitted from legacy payloads when null.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TimelineFactGuidedWireOrigin>? NativeOrigins { get; init; }
}

/// <summary>Maps a legacy invalidation index to a typed target.</summary>
/// <param name="LocalIndex">The invalidation index in the parsed response.</param>
/// <param name="Target">The historical fact or virtual output being targeted.</param>
internal sealed record TimelineFactGuidedTargetBinding(int LocalIndex, TimelineFactGuidedReference Target);

/// <summary>An issued virtual addition and its retained structural evidence.</summary>
/// <param name="Id">The session-scoped output identity.</param>
/// <param name="ResponseId">The response that issued the addition.</param>
/// <param name="BatchId">The batch identifier of that response.</param>
/// <param name="LocalIndex">The addition index within that response.</param>
/// <param name="Addition">The proposed addition, not a persisted fact.</param>
/// <param name="Evidence">The retained origins for the addition.</param>
internal sealed record TimelineFactGuidedOutputProof(
    TimelineFactGuidedOutputId Id,
    Guid ResponseId,
    int BatchId,
    int LocalIndex,
    TimelineFactCandidate Addition,
    TimelineFactGuidedOutputEvidence Evidence);

/// <summary>The original wire-specific values of a proposed invalidation.</summary>
internal abstract record TimelineFactGuidedIntentOriginal
{
    /// <summary>Restricts construction to the wire variants declared here.</summary>
    private TimelineFactGuidedIntentOriginal() { }

    /// <summary>Retains the legacy invalidation and its paired assessment.</summary>
    /// <param name="Invalidation">The parsed legacy invalidation.</param>
    /// <param name="Assessment">The matching legacy assessment.</param>
    internal sealed record Legacy(
        TimelineFactRetraction Invalidation,
        TimelineFactInvalidationAssessment Assessment) : TimelineFactGuidedIntentOriginal;

    /// <summary>Retains native typed targets and origins without converting them to legacy values.</summary>
    internal sealed record Native : TimelineFactGuidedIntentOriginal
    {
        /// <summary>Gets the original native invalidation.</summary>
        public TimelineFactGuidedWireInvalidation Invalidation { get; }

        /// <summary>Gets the paired native assessment with a copied origin list.</summary>
        public TimelineFactGuidedWireAssessment Assessment { get; }

        /// <summary>Gets the assessment's original position independently of invalidation order.</summary>
        public int AssessmentIndex { get; }

        /// <summary>Pairs the native values and snapshots the assessment's target origins.</summary>
        internal Native(
            TimelineFactGuidedWireInvalidation invalidation,
            TimelineFactGuidedWireAssessment assessment,
            int assessmentIndex)
        {
            Invalidation = invalidation;
            Assessment = assessment with { TargetOrigins = TimelineFactGuidedValues.Copy(assessment.TargetOrigins) };
            AssessmentIndex = assessmentIndex;
        }
    }
}

/// <summary>One response's proposed invalidation, which has no effect until selected in a projection.</summary>
/// <param name="Id">The issuing response and invalidation index.</param>
/// <param name="Target">The historical or virtual reference proposed for invalidation.</param>
/// <param name="Cause">The virtual addition proposed as the cause.</param>
/// <param name="Original">The unconverted invalidation and assessment values.</param>
internal sealed record TimelineFactGuidedIntent(
    TimelineFactGuidedIntentId Id,
    TimelineFactGuidedReference Target,
    TimelineFactGuidedOutputId Cause,
    TimelineFactGuidedIntentOriginal Original);

/// <summary>Owned structural baseline, not a fresh persisted read or semantic/write authority.</summary>
internal sealed class TimelineFactGuidedAnchor
{
    /// <summary>Gets the unique anchor identity, distinct from its session ID.</summary>
    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>Gets the session for which the anchor was created.</summary>
    public Guid SessionId { get; }

    /// <summary>Gets the exact original baseline associated with the anchor.</summary>
    public TimelineFactGuidedBaseline Baseline { get; }

    /// <summary>Gets the original historical facts, including facts later deactivated in a view.</summary>
    public IReadOnlyList<TimelineFactSearchHit> OriginalFacts { get; }

    /// <summary>Captures a session's structural baseline and snapshots its uniquely identified historical facts.</summary>
    internal TimelineFactGuidedAnchor(
        Guid sessionId,
        TimelineFactGuidedBaseline baseline,
        IEnumerable<TimelineFactSearchHit> originalFacts)
    {
        if (sessionId == Guid.Empty)
            throw new ArgumentException("Missing session identity.");

        SessionId = sessionId;
        Baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        OriginalFacts = TimelineFactGuidedValues.Copy(originalFacts);
        TimelineFactGuidedValues.Unique(OriginalFacts.Select(x => x.Id));
        if (OriginalFacts.Any(x => x.Id == Guid.Empty)) throw new ArgumentException("Missing historical identity.");
    }
}

/// <summary>Shared snapshot and structural identity checks for guided values.</summary>
internal static class TimelineFactGuidedValues
{
    /// <summary>Materializes the sequence in order and exposes a read-only list.</summary>
    internal static IReadOnlyList<T> Copy<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());

    /// <summary>Rejects duplicate values using the sequence element type's default equality.</summary>
    internal static void Unique<T>(IEnumerable<T> values)
    {
        var items = values.ToArray();
        if (items.Distinct().Count() != items.Length)
            throw new ArgumentException("Duplicate structural identity.");
    }

    /// <summary>Creates the error for inconsistent guided structural values.</summary>
    internal static ArgumentException Invalid() => new("Inconsistent guided structural values.");
}

/// <summary>Server-issued once per parsed response, even when another response repeats batch/local indices.</summary>
internal sealed class TimelineFactGuidedResponse
{
    /// <summary>Gets the server-issued identity of this response.</summary>
    public Guid Id { get; }

    /// <summary>Gets the exact anchor of the response's predecessor view.</summary>
    public TimelineFactGuidedAnchor Anchor { get; }

    /// <summary>Gets the legacy batch identifier, or zero on the native route.</summary>
    public int BatchId { get; }

    /// <summary>Gets the retained parsed response values, not raw provider-response text.</summary>
    public JsonElement ParsedResponse { get; }

    /// <summary>Gets the durable candidates assigned to the response.</summary>
    public IReadOnlyList<TimelineFactGuidedCandidateId> Assignments { get; }

    /// <summary>Gets every virtual addition issued for the response in addition order.</summary>
    public IReadOnlyList<TimelineFactGuidedOutputProof> Outputs { get; }

    /// <summary>Gets the proposed invalidations in invalidation order, whether selected later or not.</summary>
    public IReadOnlyList<TimelineFactGuidedIntent> Intents { get; }

    /// <summary>Freezes and validates a legacy response before issuing its output and intent identities.</summary>
    private TimelineFactGuidedResponse(
        TimelineFactGuidedEffectiveState previous,
        int batchId,
        TimelineFactReviewResult parsed,
        IEnumerable<TimelineFactGuidedCandidateId> assignments,
        IEnumerable<TimelineFactGuidedOutputEvidence> evidence,
        IEnumerable<TimelineFactGuidedTargetBinding> bindings)
    {
        Id = Guid.NewGuid();
        Anchor = previous.Anchor;
        BatchId = batchId;
        Assignments = TimelineFactGuidedValues.Copy(assignments);
        TimelineFactGuidedValues.Unique(Assignments);
        if (Assignments.Any(x => !Anchor.Baseline.CandidateIds.Contains(x))) throw TimelineFactGuidedValues.Invalid();
        // Freeze before inspecting. No caller-owned mutable parsed list survives this boundary.
        ParsedResponse = JsonSerializer.SerializeToElement(parsed);
        var frozen = ParsedResponse.Deserialize<TimelineFactReviewResult>() ?? throw TimelineFactGuidedValues.Invalid();
        if (frozen.Additions is null || frozen.Invalidations is null || frozen.Questions is null
            || frozen.InvalidationAssessments is null) throw TimelineFactGuidedValues.Invalid();

        // Require exactly one evidence record for every addition index before issuing outputs.
        var sources = evidence.ToArray();
        TimelineFactGuidedValues.Unique(sources.Select(x => x.LocalIndex));
        if (!sources.Select(x => x.LocalIndex).Order().SequenceEqual(Enumerable.Range(0, frozen.Additions.Count)))
            throw TimelineFactGuidedValues.Invalid();
        Outputs = TimelineFactGuidedValues.Copy(frozen.Additions.Select((addition, index) =>
        {
            var source = sources.Single(x => x.LocalIndex == index);
            foreach (var origin in source.GuidedOrigins)
                if (origin.Reference.Namespace != TimelineFactGuidedAnswerReference.GuidedNamespace
                    || origin.Reference.SessionId != Anchor.SessionId
                    || origin.Reference.OwnerId != Anchor.Baseline.Identity.OwnerId
                    || !Anchor.Baseline.CandidateIds.Contains(origin.Reference.Candidate))
                    throw TimelineFactGuidedValues.Invalid();
            var owned = source with
            {
                OriginalOrigins = TimelineFactGuidedValues.Copy(source.OriginalOrigins),
                ImportedOrigins = TimelineFactGuidedValues.Copy(source.ImportedOrigins),
                GuidedOrigins = TimelineFactGuidedValues.Copy(source.GuidedOrigins),
                ExistingProvenance = source.ExistingProvenance?.Clone()
            };
            return new TimelineFactGuidedOutputProof(new(Anchor.SessionId, Guid.NewGuid()), Id,
                batchId, index, addition, owned);
        }));

        // Legacy responses require unique target bindings and a one-to-one assessment match.
        var targets = bindings.ToArray();
        TimelineFactGuidedValues.Unique(targets.Select(x => x.LocalIndex));
        TimelineFactGuidedValues.Unique(targets.Select(x => x.Target));
        if (!targets.Select(x => x.LocalIndex).Order().SequenceEqual(Enumerable.Range(0, frozen.Invalidations.Count))
            || frozen.InvalidationAssessments.Count != frozen.Invalidations.Count)
            throw TimelineFactGuidedValues.Invalid();
        var usedAssessments = new HashSet<int>();
        Intents = TimelineFactGuidedValues.Copy(frozen.Invalidations.Select((invalidation, index) =>
        {
            var target = targets.Single(x => x.LocalIndex == index).Target;
            if (!previous.Contains(target) || invalidation.FactId != RawId(target)
                || invalidation.InvalidatingAdditionIndex is not int cause || cause < 0 || cause >= Outputs.Count)
                throw TimelineFactGuidedValues.Invalid();
            var matches = frozen.InvalidationAssessments
                .Select((value, n) => (value, n))
                .Where(x => x.value.FactId == invalidation.FactId && x.value.InvalidatingAdditionIndex == cause)
                .ToArray();
            if (matches.Length != 1 || !usedAssessments.Add(matches[0].n)) throw TimelineFactGuidedValues.Invalid();
            return new TimelineFactGuidedIntent(new(Id, index), target, Outputs[cause].Id,
                new TimelineFactGuidedIntentOriginal.Legacy(invalidation, matches[0].value));
        }));
    }

    private readonly TimelineFactGuidedReviewAdmission? originalAdmission;

    /// <summary>Associates a native response instance with the provenance proof used to construct it.</summary>
    /// <param name="Owner">The exact issued response instance.</param>
    /// <param name="Admission">The exact original admission for that response.</param>
    private sealed record NativeSourceAssociation(TimelineFactGuidedResponse Owner, TimelineFactGuidedReviewAdmission Admission);

    private readonly NativeSourceAssociation? nativeSource;

    /// <summary>Prepares native response values without converting to legacy DTOs or publishing effects.</summary>
    private TimelineFactGuidedResponse(
        TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission,
        TimelineFactGuidedReviewResult parsed)
    {
        if (!(admission.IsOriginalFor(previous) || admission.IsHistoricalFor(previous) || admission.IsVirtualFor(previous)
            || admission.IsMixedFor(previous))
            || admission.SessionId != previous.Anchor.SessionId
            || !previous.Anchor.Baseline.CandidateIds.Contains(admission.Candidate)) throw TimelineFactGuidedValues.Invalid();
        originalAdmission = admission;
        Id = Guid.NewGuid();
        Anchor = previous.Anchor;
        BatchId = 0; // Native singleton responses do not participate in legacy batching.
        ParsedResponse = admission.Response.Clone();
        Assignments = TimelineFactGuidedValues.Copy(new[] { admission.Candidate });
        Outputs = TimelineFactGuidedValues.Copy(parsed.Additions.Select((addition, index) =>
        {
            var origins = TimelineFactGuidedValues.Copy(addition.Origins);
            var evidence = new TimelineFactGuidedOutputEvidence(
                index,
                [],
                [],
                TimelineFactGuidedValues.Copy(origins.Where(x => x.Namespace == "GUIDED").Select(x =>
                    new TimelineFactGuidedAnswerOrigin(x.Guided!, x.Start, x.Length, x.Quote))),
                null)
            {
                NativeOrigins = origins
            };
            // This inspectable MODEL claim is not an Entry/Clarification persisted-source attribution.
            var claim = new TimelineFactCandidate(addition.Text, addition.EntityKey, addition.EntityType, addition.SourceQuote, "NativeModel");
            return new TimelineFactGuidedOutputProof(new(Anchor.SessionId, Guid.NewGuid()), Id, BatchId, index, claim, evidence);
        }));
        Intents = TimelineFactGuidedValues.Copy(parsed.Invalidations.Select((invalidation, index) =>
        {
            var target = invalidation.Target;
            TimelineFactGuidedReference reference;
            if ((admission.IsHistoricalFor(previous) || admission.IsMixedFor(previous))
                && target.Namespace == "Historical" && target.FactId is { } factId
                && Anchor.OriginalFacts.Any(x => x.Id == factId && x.SourceFingerprint == target.SourceFingerprint))
                reference = new TimelineFactGuidedReference.Historical(new(factId));
            else if ((admission.IsVirtualFor(previous) || admission.IsMixedFor(previous))
                && target is { Namespace: "Virtual", FactId: null,
                SourceFingerprint: null, SessionId: { } sessionId, OutputId: { } outputId }
                && previous.Contains(new TimelineFactGuidedReference.Virtual(new(sessionId, outputId))))
                reference = new TimelineFactGuidedReference.Virtual(new(sessionId, outputId));
            else throw TimelineFactGuidedValues.Invalid();
            // Assessment order is independent. Keep each original target/cause alternative, including
            // multiple causes for one target; uniqueness belongs to projection selection.
            var match = parsed.InvalidationAssessments.Select((value, n) => (value, n)).Single(x =>
                x.value.Target == target && x.value.InvalidatingAdditionIndex == invalidation.InvalidatingAdditionIndex);
            return new TimelineFactGuidedIntent(new(Id, index), reference,
                Outputs[invalidation.InvalidatingAdditionIndex].Id,
                new TimelineFactGuidedIntentOriginal.Native(invalidation, match.value, match.n));
        }));
        nativeSource = new(this, admission);
    }

    /// <summary>Resolves an exact output and its ordered origins back to the producing response's original admission.</summary>
    /// <remarks>This checks frozen provenance, not transport publication or installed-state authority.</remarks>
    internal TimelineFactGuidedReviewAdmission ResolveNativeSource(
        TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedAnchor expectedAnchor,
        TimelineFactGuidedOutputProof output)
    {
        var source = nativeSource;
        if (source is null || !ReferenceEquals(source.Owner, this) || !ReferenceEquals(source.Admission, originalAdmission)
            || !ReferenceEquals(Anchor, expectedAnchor) || !previous.Responses.Any(x => ReferenceEquals(x, this))
            || !source.Admission.IsNativeSourceFor(previous, expectedAnchor, this)
            || Assignments.Count != 1 || Assignments[0] != source.Admission.Candidate || BatchId != 0
            || output.Id.SessionId != source.Admission.SessionId || output.ResponseId != Id || output.BatchId != BatchId
            || output.LocalIndex < 0 || output.LocalIndex >= Outputs.Count || output.Evidence.LocalIndex != output.LocalIndex
            || !ReferenceEquals(Outputs[output.LocalIndex], output) || !previous.Catalogue.Any(x => ReferenceEquals(x, output)))
            throw TimelineFactGuidedValues.Invalid();
        // Compare projected values with the parsed original after the exact branch and output checks.
        var admitted = source.Admission.Response;
        var parsed = Agents.TimelineFactGuidedReviewContract.Parse(admitted.GetRawText());
        if (ParsedResponse.GetRawText() != admitted.GetRawText() || output.LocalIndex >= parsed.Additions.Count)
            throw TimelineFactGuidedValues.Invalid();
        var original = parsed.Additions[output.LocalIndex];
        if (output.Addition.Claim != original.Text || output.Addition.EntityKey != original.EntityKey
            || output.Addition.EntityType != original.EntityType || output.Addition.SourceQuote != original.SourceQuote
            || output.Addition.SourceKind != "NativeModel" || output.Evidence.NativeOrigins is not { } origins
            || !origins.SequenceEqual(original.Origins)) throw TimelineFactGuidedValues.Invalid();
        // Return the already frozen original values, never recapture a later requester's context.
        return source.Admission;
    }

    /// <summary>Resolves frozen provenance for the entire response, even when it contains no outputs.</summary>
    internal TimelineFactGuidedReviewAdmission ResolveNativeSource(
        TimelineFactGuidedEffectiveState view,
        TimelineFactGuidedAnchor expectedAnchor)
    {
        if (!ReferenceEquals(Anchor, expectedAnchor) || !ReferenceEquals(view.Anchor, expectedAnchor))
            throw TimelineFactGuidedValues.Invalid();
        RequireNativeSourceIn(view);
        return originalAdmission!; // Exact stored association, independent of the retired producer's lifetime.
    }

    /// <summary>Requires the response and each issued output to retain their original native admission in this view.</summary>
    internal void RequireNativeSourceIn(TimelineFactGuidedEffectiveState view)
    {
        var source = nativeSource;
        if (source is null || !ReferenceEquals(source.Owner, this) || !ReferenceEquals(source.Admission, originalAdmission)
            || !source.Admission.IsNativeSourceFor(view, view.Anchor, this)
            || Assignments.Count != 1 || Assignments[0] != source.Admission.Candidate || BatchId != 0
            || ParsedResponse.GetRawText() != source.Admission.Response.GetRawText()) throw TimelineFactGuidedValues.Invalid();
        foreach (var output in Outputs) ResolveNativeSource(view, view.Anchor, output);
    }

    /// <summary>Checks the exact predecessor for native responses; legacy responses have no admission binding.</summary>
    internal bool IsBasedOn(TimelineFactGuidedEffectiveState previous)
        => originalAdmission is null || originalAdmission.IsOriginalFor(previous) || originalAdmission.IsHistoricalFor(previous)
            || originalAdmission.IsVirtualFor(previous) || originalAdmission.IsMixedFor(previous);

    /// <summary>Prepares a native response admitted on the original-source-only route, rejecting invalidations.</summary>
    internal static TimelineFactGuidedResponse PrepareOriginal(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsOriginalFor(previous)) throw TimelineFactGuidedValues.Invalid();
        var parsed = Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText());
        if (parsed.Invalidations.Count != 0 || parsed.InvalidationAssessments.Count != 0) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, parsed);
    }

    /// <summary>Prepares a native response admitted on the historical-target route for this predecessor.</summary>
    internal static TimelineFactGuidedResponse PrepareHistorical(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsHistoricalFor(previous)) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText()));
    }

    /// <summary>Prepares a native response admitted on the virtual-target route for this predecessor.</summary>
    internal static TimelineFactGuidedResponse PrepareVirtual(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsVirtualFor(previous)) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText()));
    }

    /// <summary>Prepares a native response admitted on the mixed-target route for this predecessor.</summary>
    internal static TimelineFactGuidedResponse PrepareMixed(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsMixedFor(previous)) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText()));
    }

    /// <summary>Issues structurally checked legacy values without admitting a native response.</summary>
    internal static TimelineFactGuidedResponse Issue(
        TimelineFactGuidedEffectiveState previous,
        int batchId,
        TimelineFactReviewResult parsed,
        IEnumerable<TimelineFactGuidedCandidateId> assignments,
        IEnumerable<TimelineFactGuidedOutputEvidence> evidence,
        IEnumerable<TimelineFactGuidedTargetBinding> bindings)
        => new(previous, batchId, parsed, assignments, evidence, bindings);

    /// <summary>Extracts the identifier used only to check a typed binding against a legacy invalidation.</summary>
    private static Guid RawId(TimelineFactGuidedReference reference) => reference switch
    {
        TimelineFactGuidedReference.Historical h => h.Id.Value,
        TimelineFactGuidedReference.Virtual v => v.Id.Value,
        _ => throw TimelineFactGuidedValues.Invalid()
    };
}

/// <summary>Inactive immutable projection only. Structural consistency does not establish contradiction freedom.</summary>
internal sealed class TimelineFactGuidedEffectiveState
{
    /// <summary>Gets the original structural baseline of the view.</summary>
    public TimelineFactGuidedAnchor Anchor { get; }

    /// <summary>Gets the anchor, view and version identity of this projection.</summary>
    public TimelineFactGuidedViewId Identity { get; }

    /// <summary>Gets the retained responses in append order.</summary>
    public IReadOnlyList<TimelineFactGuidedResponse> Responses { get; }

    /// <summary>Gets all issued output proofs, including currently inactive outputs.</summary>
    public IReadOnlyList<TimelineFactGuidedOutputProof> Catalogue { get; }

    /// <summary>Gets the supplied identities of active virtual outputs.</summary>
    public IReadOnlyList<TimelineFactGuidedOutputId> ActiveOutputIds { get; }

    /// <summary>Gets the invalidation intents selected for this view.</summary>
    public IReadOnlyList<TimelineFactGuidedIntent> SelectedIntents { get; }

    /// <summary>Gets original historical facts that are not targeted by a selected intent.</summary>
    public IReadOnlyList<TimelineFactSearchHit> ActiveHistory { get; }

    /// <summary>Gets active virtual output proofs in catalogue order.</summary>
    public IReadOnlyList<TimelineFactGuidedOutputProof> ActiveOutputs { get; }

    /// <summary>Snapshots supplied values and derives the active subsets without writing effects.</summary>
    private TimelineFactGuidedEffectiveState(
        TimelineFactGuidedAnchor anchor,
        long version,
        IEnumerable<TimelineFactGuidedResponse> responses,
        IEnumerable<TimelineFactGuidedOutputId> active,
        IEnumerable<TimelineFactGuidedIntent> selected)
    {
        Anchor = anchor;
        Identity = new(anchor.Id, Guid.NewGuid(), version);
        Responses = TimelineFactGuidedValues.Copy(responses);
        Catalogue = TimelineFactGuidedValues.Copy(Responses.SelectMany(x => x.Outputs));
        ActiveOutputIds = TimelineFactGuidedValues.Copy(active);
        SelectedIntents = TimelineFactGuidedValues.Copy(selected);
        var removed = SelectedIntents.Select(x => x.Target).OfType<TimelineFactGuidedReference.Historical>()
            .Select(x => x.Id.Value).ToHashSet();
        ActiveHistory = TimelineFactGuidedValues.Copy(anchor.OriginalFacts.Where(x => !removed.Contains(x.Id)));
        ActiveOutputs = TimelineFactGuidedValues.Copy(Catalogue.Where(x => ActiveOutputIds.Contains(x.Id)));
    }

    /// <summary>Checks original native provenance for every retained response, without asserting installed-view freshness.</summary>
    internal void RequireNativeSources()
    {
        foreach (var response in Responses)
            response.RequireNativeSourceIn(this);
    }

    /// <summary>Creates version zero with no responses or selections and all original history active.</summary>
    internal static TimelineFactGuidedEffectiveState Empty(TimelineFactGuidedAnchor anchor)
        => new(anchor, 0, [], [], []);

    /// <summary>Checks original membership, including inactive historical facts and virtual outputs.</summary>
    internal bool Contains(TimelineFactGuidedReference reference) => reference switch
    {
        TimelineFactGuidedReference.Historical h => Anchor.OriginalFacts.Any(x => x.Id == h.Id.Value),
        TimelineFactGuidedReference.Virtual v => v.Id.SessionId == Anchor.SessionId && Catalogue.Any(x => x.Id == v.Id),
        _ => false
    };

    /// <summary>Prepares a successor from appended responses and the complete desired active and selected memberships.</summary>
    internal TimelineFactGuidedPreparedTransition Prepare(
        TimelineFactGuidedAnchor expectedAnchor,
        TimelineFactGuidedViewId predecessor,
        IEnumerable<TimelineFactGuidedResponse> additions,
        IEnumerable<TimelineFactGuidedOutputId> active,
        IEnumerable<TimelineFactGuidedIntentId> selected)
    {
        // Local consistency only: another branch can exist. Installation must later fence the exact
        // installed predecessor and lease together; this pure function has no global store knowledge.
        if (!ReferenceEquals(expectedAnchor, Anchor) || predecessor != Identity) throw TimelineFactGuidedValues.Invalid();
        var incoming = additions.ToArray();
        if (incoming.Any(x => !x.IsBasedOn(this))) throw TimelineFactGuidedValues.Invalid();
        var responses = Responses.Concat(incoming).ToArray();
        TimelineFactGuidedValues.Unique(responses.Select(x => x.Id));
        if (responses.Any(x => !ReferenceEquals(x.Anchor, Anchor))) throw TimelineFactGuidedValues.Invalid();
        var catalogue = responses.SelectMany(x => x.Outputs).ToArray();
        TimelineFactGuidedValues.Unique(catalogue.Select(x => x.Id));
        var activeIds = active.ToArray();
        var selectedIds = selected.ToArray();
        TimelineFactGuidedValues.Unique(activeIds);
        TimelineFactGuidedValues.Unique(selectedIds);
        if (activeIds.Any(x => x.SessionId != Anchor.SessionId || !catalogue.Any(p => p.Id == x)))
            throw TimelineFactGuidedValues.Invalid();
        var intents = responses.SelectMany(x => x.Intents).ToArray();
        if (selectedIds.Any(x => !intents.Any(p => p.Id == x))) throw TimelineFactGuidedValues.Invalid();

        // Alternatives remain in retained responses; the projected selection has at most one cause per target.
        var choices = selectedIds.Select(x => intents.Single(p => p.Id == x)).ToArray();
        TimelineFactGuidedValues.Unique(choices.Select(x => x.Target));
        foreach (var choice in choices)
        {
            if (!activeIds.Contains(choice.Cause)) throw TimelineFactGuidedValues.Invalid();
            switch (choice.Target)
            {
                case TimelineFactGuidedReference.Historical h when Anchor.OriginalFacts.Any(x => x.Id == h.Id.Value):
                    break;
                case TimelineFactGuidedReference.Virtual v when v.Id.SessionId == Anchor.SessionId
                    && catalogue.Any(x => x.Id == v.Id) && !activeIds.Contains(v.Id):
                    break;
                default:
                    throw TimelineFactGuidedValues.Invalid();
            }
        }
        var next = new TimelineFactGuidedEffectiveState(Anchor, checked(Identity.Version + 1), responses, activeIds, choices);
        return new(this, next);
    }
}

/// <summary>An ephemeral transition between immutable views, not authority to install a view.</summary>
/// <param name="Previous">The exact structural predecessor used during preparation.</param>
/// <param name="Next">The proposed successor projection.</param>
internal sealed record TimelineFactGuidedPreparedTransition(
    TimelineFactGuidedEffectiveState Previous,
    TimelineFactGuidedEffectiveState Next);
