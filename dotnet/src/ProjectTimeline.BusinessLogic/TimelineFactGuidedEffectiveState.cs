using System.Text.Json;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;

namespace ProjectTimeline.BusinessLogic;

internal readonly record struct TimelineFactHistoricalId(Guid Value);
internal readonly record struct TimelineFactGuidedOutputId(Guid SessionId, Guid Value);
internal readonly record struct TimelineFactGuidedIntentId(Guid ResponseId, int LocalIndex);
internal readonly record struct TimelineFactGuidedViewId(Guid AnchorId, Guid ViewId, long Version);

// Closed, explicit namespaces. These inspectable values are not authorization capabilities.
internal abstract record TimelineFactGuidedReference
{
    private TimelineFactGuidedReference() { }
    internal sealed record Historical(TimelineFactHistoricalId Id) : TimelineFactGuidedReference;
    internal sealed record Virtual(TimelineFactGuidedOutputId Id) : TimelineFactGuidedReference;
}

internal sealed record TimelineFactGuidedOutputEvidence(int LocalIndex,
    IReadOnlyList<string> OriginalOrigins, IReadOnlyList<TimelineFactReviewPassage> ImportedOrigins,
    IReadOnlyList<TimelineFactGuidedAnswerOrigin> GuidedOrigins, JsonElement? ExistingProvenance)
{
    // Native proof keeps the complete typed sequence; legacy packets remain byte-compatible.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TimelineFactGuidedWireOrigin>? NativeOrigins { get; init; }
}
internal sealed record TimelineFactGuidedTargetBinding(int LocalIndex, TimelineFactGuidedReference Target);
internal sealed record TimelineFactGuidedOutputProof(TimelineFactGuidedOutputId Id, Guid ResponseId,
    int BatchId, int LocalIndex, TimelineFactCandidate Addition, TimelineFactGuidedOutputEvidence Evidence);
// Original values have closed wire-specific variants; native targets/origins never pass through legacy DTOs.
internal abstract record TimelineFactGuidedIntentOriginal
{
    private TimelineFactGuidedIntentOriginal() { }
    internal sealed record Legacy(TimelineFactRetraction Invalidation,
        TimelineFactInvalidationAssessment Assessment) : TimelineFactGuidedIntentOriginal;
    internal sealed record Native : TimelineFactGuidedIntentOriginal
    {
        public TimelineFactGuidedWireInvalidation Invalidation { get; }
        public TimelineFactGuidedWireAssessment Assessment { get; }
        public int AssessmentIndex { get; }

        internal Native(TimelineFactGuidedWireInvalidation invalidation,
            TimelineFactGuidedWireAssessment assessment, int assessmentIndex)
        {
            Invalidation = invalidation;
            Assessment = assessment with { TargetOrigins = TimelineFactGuidedValues.Copy(assessment.TargetOrigins) };
            AssessmentIndex = assessmentIndex;
        }
    }
}
internal sealed record TimelineFactGuidedIntent(TimelineFactGuidedIntentId Id, TimelineFactGuidedReference Target,
    TimelineFactGuidedOutputId Cause, TimelineFactGuidedIntentOriginal Original);

/// <summary>Owned structural baseline, not a fresh persisted read or semantic/write authority.</summary>
internal sealed class TimelineFactGuidedAnchor
{
    public Guid Id { get; } = Guid.NewGuid();
    public Guid SessionId { get; }
    public TimelineFactGuidedBaseline Baseline { get; }
    public IReadOnlyList<TimelineFactSearchHit> OriginalFacts { get; }

    internal TimelineFactGuidedAnchor(Guid sessionId, TimelineFactGuidedBaseline baseline,
        IEnumerable<TimelineFactSearchHit> originalFacts)
    {
        if (sessionId == Guid.Empty) throw new ArgumentException("Missing session identity.");
        SessionId = sessionId;
        Baseline = baseline ?? throw new ArgumentNullException(nameof(baseline));
        OriginalFacts = TimelineFactGuidedValues.Copy(originalFacts);
        TimelineFactGuidedValues.Unique(OriginalFacts.Select(x => x.Id));
        if (OriginalFacts.Any(x => x.Id == Guid.Empty)) throw new ArgumentException("Missing historical identity.");
    }
}

internal static class TimelineFactGuidedValues
{
    internal static IReadOnlyList<T> Copy<T>(IEnumerable<T> values) => Array.AsReadOnly(values.ToArray());
    internal static void Unique<T>(IEnumerable<T> values)
    {
        var items = values.ToArray();
        if (items.Distinct().Count() != items.Length) throw new ArgumentException("Duplicate structural identity.");
    }
    internal static ArgumentException Invalid() => new("Inconsistent guided structural values.");
}

/// <summary>Server-issued once per parsed response, even when another response repeats batch/local indices.</summary>
internal sealed class TimelineFactGuidedResponse
{
    public Guid Id { get; }
    public TimelineFactGuidedAnchor Anchor { get; }
    public int BatchId { get; }
    // Parsed structured values, NOT raw provider-response text. JsonElement owns its immutable document.
    public JsonElement ParsedResponse { get; }
    public IReadOnlyList<TimelineFactGuidedCandidateId> Assignments { get; }
    public IReadOnlyList<TimelineFactGuidedOutputProof> Outputs { get; }
    public IReadOnlyList<TimelineFactGuidedIntent> Intents { get; }

    private TimelineFactGuidedResponse(TimelineFactGuidedEffectiveState previous, int batchId,
        TimelineFactReviewResult parsed, IEnumerable<TimelineFactGuidedCandidateId> assignments,
        IEnumerable<TimelineFactGuidedOutputEvidence> evidence, IEnumerable<TimelineFactGuidedTargetBinding> bindings)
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
            var matches = frozen.InvalidationAssessments.Select((value, n) => (value, n)).Where(x =>
                x.value.FactId == invalidation.FactId && x.value.InvalidatingAdditionIndex == cause).ToArray();
            if (matches.Length != 1 || !usedAssessments.Add(matches[0].n)) throw TimelineFactGuidedValues.Invalid();
            return new TimelineFactGuidedIntent(new(Id, index), target, Outputs[cause].Id,
                new TimelineFactGuidedIntentOriginal.Legacy(invalidation, matches[0].value));
        }));
    }

    private readonly TimelineFactGuidedReviewAdmission? originalAdmission;
    private sealed record NativeSourceAssociation(TimelineFactGuidedResponse Owner, TimelineFactGuidedReviewAdmission Admission);
    private readonly NativeSourceAssociation? nativeSource;

    // A separate native construction path: no legacy result conversion, RawId comparison, invented
    // persisted provenance or claim deduplication. This prepares values; the transport publishes them.
    private TimelineFactGuidedResponse(TimelineFactGuidedEffectiveState previous, TimelineFactGuidedReviewAdmission admission,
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
            var evidence = new TimelineFactGuidedOutputEvidence(index, [], [],
                TimelineFactGuidedValues.Copy(origins.Where(x => x.Namespace == "GUIDED").Select(x =>
                    new TimelineFactGuidedAnswerOrigin(x.Guided!, x.Start, x.Length, x.Quote))), null) { NativeOrigins = origins };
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

    // Admitted original source only; transport publication and installed-state authority are separate.
    internal TimelineFactGuidedReviewAdmission ResolveNativeSource(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedAnchor expectedAnchor, TimelineFactGuidedOutputProof output)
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

    // Whole-response frozen provenance, including empty responses; never current owner permission.
    internal TimelineFactGuidedReviewAdmission ResolveNativeSource(TimelineFactGuidedEffectiveState view,
        TimelineFactGuidedAnchor expectedAnchor)
    {
        if (!ReferenceEquals(Anchor, expectedAnchor) || !ReferenceEquals(view.Anchor, expectedAnchor))
            throw TimelineFactGuidedValues.Invalid();
        RequireNativeSourceIn(view);
        return originalAdmission!; // Exact stored association, independent of the retired producer's lifetime.
    }

    // Validate every native response, including empty ones; structural Issue remains DATA-only.
    internal void RequireNativeSourceIn(TimelineFactGuidedEffectiveState view)
    {
        var source = nativeSource;
        if (source is null || !ReferenceEquals(source.Owner, this) || !ReferenceEquals(source.Admission, originalAdmission)
            || !source.Admission.IsNativeSourceFor(view, view.Anchor, this)
            || Assignments.Count != 1 || Assignments[0] != source.Admission.Candidate || BatchId != 0
            || ParsedResponse.GetRawText() != source.Admission.Response.GetRawText()) throw TimelineFactGuidedValues.Invalid();
        foreach (var output in Outputs) ResolveNativeSource(view, view.Anchor, output);
    }

    internal bool IsBasedOn(TimelineFactGuidedEffectiveState previous)
        => originalAdmission is null || originalAdmission.IsOriginalFor(previous) || originalAdmission.IsHistoricalFor(previous)
            || originalAdmission.IsVirtualFor(previous) || originalAdmission.IsMixedFor(previous);

    internal static TimelineFactGuidedResponse PrepareOriginal(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsOriginalFor(previous)) throw TimelineFactGuidedValues.Invalid();
        var parsed = Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText());
        if (parsed.Invalidations.Count != 0 || parsed.InvalidationAssessments.Count != 0) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, parsed);
    }

    internal static TimelineFactGuidedResponse PrepareHistorical(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsHistoricalFor(previous)) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText()));
    }

    internal static TimelineFactGuidedResponse PrepareVirtual(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsVirtualFor(previous)) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText()));
    }

    internal static TimelineFactGuidedResponse PrepareMixed(TimelineFactGuidedEffectiveState previous,
        TimelineFactGuidedReviewAdmission admission)
    {
        if (!admission.IsMixedFor(previous)) throw TimelineFactGuidedValues.Invalid();
        return new(previous, admission, Agents.TimelineFactGuidedReviewContract.Parse(admission.Response.GetRawText()));
    }

    internal static TimelineFactGuidedResponse Issue(TimelineFactGuidedEffectiveState previous, int batchId,
        TimelineFactReviewResult parsed, IEnumerable<TimelineFactGuidedCandidateId> assignments,
        IEnumerable<TimelineFactGuidedOutputEvidence> evidence, IEnumerable<TimelineFactGuidedTargetBinding> bindings)
        => new(previous, batchId, parsed, assignments, evidence, bindings);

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
    public TimelineFactGuidedAnchor Anchor { get; }
    public TimelineFactGuidedViewId Identity { get; }
    public IReadOnlyList<TimelineFactGuidedResponse> Responses { get; }
    public IReadOnlyList<TimelineFactGuidedOutputProof> Catalogue { get; }
    public IReadOnlyList<TimelineFactGuidedOutputId> ActiveOutputIds { get; }
    public IReadOnlyList<TimelineFactGuidedIntent> SelectedIntents { get; }
    public IReadOnlyList<TimelineFactSearchHit> ActiveHistory { get; }
    public IReadOnlyList<TimelineFactGuidedOutputProof> ActiveOutputs { get; }

    private TimelineFactGuidedEffectiveState(TimelineFactGuidedAnchor anchor, long version,
        IEnumerable<TimelineFactGuidedResponse> responses, IEnumerable<TimelineFactGuidedOutputId> active,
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

    // A provenance check only, not an issuer, semantic receipt or current-installed-view assertion.
    internal void RequireNativeSources()
    {
        foreach (var response in Responses) response.RequireNativeSourceIn(this);
    }

    internal static TimelineFactGuidedEffectiveState Empty(TimelineFactGuidedAnchor anchor) => new(anchor, 0, [], [], []);
    internal bool Contains(TimelineFactGuidedReference reference) => reference switch
    {
        TimelineFactGuidedReference.Historical h => Anchor.OriginalFacts.Any(x => x.Id == h.Id.Value),
        TimelineFactGuidedReference.Virtual v => v.Id.SessionId == Anchor.SessionId && Catalogue.Any(x => x.Id == v.Id),
        _ => false
    };

    // Caller supplies the complete intended membership/selection, not incremental last-wins edits.
    internal TimelineFactGuidedPreparedTransition Prepare(TimelineFactGuidedAnchor expectedAnchor,
        TimelineFactGuidedViewId predecessor, IEnumerable<TimelineFactGuidedResponse> additions,
        IEnumerable<TimelineFactGuidedOutputId> active, IEnumerable<TimelineFactGuidedIntentId> selected)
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

// The transition wrapper is ephemeral. Native admissions deliberately retain their exact immutable
// predecessor; that structural binding is not an installed-view pointer or a live execution capability.
internal sealed record TimelineFactGuidedPreparedTransition(TimelineFactGuidedEffectiveState Previous,
    TimelineFactGuidedEffectiveState Next);
