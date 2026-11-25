using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.BusinessLogic;

/// <summary>Gives an original addition a selectable, operation-local identifier.</summary>
/// <param name="Id">The selection ID for the original addition.</param>
/// <param name="Original">The original addition and its evidence binding.</param>
internal sealed record TimelineFactReviewSelectionAlternative(string Id, TimelineFactReviewOriginalAddition Original);

/// <summary>Gives an original invalidation intent a selectable ID and binds it to its cause.</summary>
/// <param name="Id">The selection ID for the original intent.</param>
/// <param name="AlternativeId">The original replacement alternative required by the intent.</param>
/// <param name="CanonicalIndex">The corresponding index in the assembled invalidations.</param>
/// <param name="Original">The original invalidation and its assessment.</param>
internal sealed record TimelineFactReviewSelectionIntent(string Id, string AlternativeId, int CanonicalIndex, TimelineFactReviewOriginalInvalidation Original);

/// <summary>Collects the alternatives and intents that can be chosen within one conflict component.</summary>
/// <param name="Id">The component's operation-local ID.</param>
/// <param name="Component">The linked targets and assembled indices.</param>
/// <param name="Alternatives">The selectable original replacements.</param>
/// <param name="Intents">The selectable original invalidations.</param>
internal sealed record TimelineFactReviewSelectionComponent(string Id, TimelineFactReviewConflictComponent Component,
    IReadOnlyList<TimelineFactReviewSelectionAlternative> Alternatives, IReadOnlyList<TimelineFactReviewSelectionIntent> Intents)
{
    /// <summary>The exact ID sets a response must cover for this component.</summary>
    internal TimelineFactReviewExpectedSelection Expected => new(Id, Alternatives.Select(x => x.Id).ToArray(), Intents.Select(x => x.Id).ToArray());

    /// <summary>Creates an unresolved choice that defers every alternative and intent.</summary>
    internal TimelineFactReviewComponentSelection Deferred() => new(Id, TimelineFactReviewSelectionOutcome.Unresolved,
        Alternatives.Select(x => new TimelineFactReviewAlternativeSelection(x.Id, TimelineFactReviewAlternativeDecision.Defer)).ToArray(),
        Intents.Select(x => new TimelineFactReviewIntentSelection(x.Id, TimelineFactReviewIntentDecision.Defer)).ToArray());
}

/// <summary>Holds consistent selections translated from original IDs to assembled indices.</summary>
/// <param name="Additions">Alternative decisions by assembled addition index.</param>
/// <param name="Intents">Intent decisions by assembled invalidation index.</param>
/// <param name="Unresolved">Components still requiring clarification.</param>
internal sealed record TimelineFactReviewValidatedSelection(IReadOnlyDictionary<int, TimelineFactReviewAlternativeDecision> Additions,
    IReadOnlyDictionary<int, TimelineFactReviewIntentDecision> Intents, IReadOnlyList<TimelineFactReviewConflictComponent> Unresolved);

/// <summary>IDs refer to every immutable ORIGINAL, including coalesced duplicates. No durable semantic-identity inference.</summary>
internal sealed class TimelineFactReviewSelectionCatalogue
{
    private readonly TimelineFactReviewAssembly assembly;

    /// <summary>The competing components with their selectable originals.</summary>
    public IReadOnlyList<TimelineFactReviewSelectionComponent> Components { get; }

    /// <summary>The exact-set response contract derived from these components.</summary>
    public TimelineFactReviewSelectionContract Contract => new(Components.Select(x => x.Expected).ToArray());

    /// <summary>Binds each competing original to its assembled addition or invalidation.</summary>
    private TimelineFactReviewSelectionCatalogue(TimelineFactReviewAssembly assembly)
    {
        this.assembly = assembly;
        Components = Array.AsReadOnly(TimelineFactReviewConflictResolver.FindComponents(assembly).Select((component, c) =>
        {
            var alternatives = assembly.Bindings.Additions.Select((original, i) => new TimelineFactReviewSelectionAlternative("a" + i, original))
                .Where(x => component.ReplacementIndices.Contains(x.Original.GlobalIndex)).ToArray();
            var intents = assembly.Bindings.Invalidations.Select((original, i) => (original, i))
                .Where(x => component.ReplacementIndices.Contains(x.original.GlobalAdditionIndex)).Select(x =>
                {
                    // Resolve the original cause before locating the coalesced intent-and-assessment pair.
                    var cause = alternatives.Single(a => a.Original.BatchId == x.original.BatchId
                        && a.Original.LocalIndex == x.original.Invalidation.InvalidatingAdditionIndex);
                    var canonical = Enumerable.Range(0, assembly.Draft.Invalidations.Count).Single(i =>
                        assembly.Draft.Invalidations[i] == x.original.Invalidation with { InvalidatingAdditionIndex = x.original.GlobalAdditionIndex }
                        && assembly.Assessments[i] == x.original.Assessment with { InvalidatingAdditionIndex = x.original.GlobalAdditionIndex });
                    // Ordinal uniqueness does not assume (BatchId, FactId) uniqueness in the original intent list.
                    return new TimelineFactReviewSelectionIntent("i" + x.i, cause.Id, canonical, x.original);
                }).ToArray();
            return new TimelineFactReviewSelectionComponent("c" + c, component, Array.AsReadOnly(alternatives), Array.AsReadOnly(intents));
        }).ToArray());
    }

    /// <summary>Builds the selection catalogue from the original-to-draft bindings.</summary>
    internal static TimelineFactReviewSelectionCatalogue Create(TimelineFactReviewAssembly assembly) => new(assembly);

    /// <summary>Validates a response for the entire catalogue and translates its IDs.</summary>
    internal TimelineFactReviewValidatedSelection Validate(TimelineFactReviewSelectionResponse response) => ValidateCore(response, Components);

    /// <summary>Validates one component's exact choices before another request is attempted.</summary>
    internal void ValidateComponent(TimelineFactReviewSelectionComponent component, TimelineFactReviewSelectionResponse response)
        => _ = ValidateCore(response, [component]);

    /// <summary>Checks coverage and consistency across duplicate originals, replacement causes, and historical targets.</summary>
    private TimelineFactReviewValidatedSelection ValidateCore(TimelineFactReviewSelectionResponse response,
        IReadOnlyList<TimelineFactReviewSelectionComponent> components)
    {
        if (components.Count == 0)
        {
            if (response.Components is null || response.Components.Count != 0) throw TimelineFactReviewSelectionContract.Invalid();
            return new(new Dictionary<int, TimelineFactReviewAlternativeDecision>(), new Dictionary<int, TimelineFactReviewIntentDecision>(), []);
        }

        // Even typed or injected responses must pass the same exact-set parser as provider JSON.
        response = new TimelineFactReviewSelectionContract(components.Select(x => x.Expected).ToArray())
            .Parse(JsonSerializer.Serialize(response, TimelineFactReviewSelectionContract.Json));
        var additions = new Dictionary<int, TimelineFactReviewAlternativeDecision>();
        var intents = new Dictionary<int, TimelineFactReviewIntentDecision>();
        var unresolved = new List<TimelineFactReviewConflictComponent>();
        foreach (var component in components)
        {
            var choice = response.Components.Single(x => x.Id == component.Id);
            var deferred = choice.Outcome == TimelineFactReviewSelectionOutcome.Unresolved;
            if (deferred) unresolved.Add(component.Component);
            foreach (var alternative in component.Alternatives)
            {
                var decision = choice.Alternatives.Single(x => x.Id == alternative.Id).Decision;
                if ((decision == TimelineFactReviewAlternativeDecision.Defer) != deferred
                    || additions.TryGetValue(alternative.Original.GlobalIndex, out var prior) && prior != decision) throw TimelineFactReviewSelectionContract.Invalid();
                additions[alternative.Original.GlobalIndex] = decision;
            }

            // An applied invalidation requires its replacement to be kept; coalesced originals must agree.
            foreach (var intent in component.Intents)
            {
                var decision = choice.Intents.Single(x => x.Id == intent.Id).Decision;
                if ((decision == TimelineFactReviewIntentDecision.Defer) != deferred
                    || intents.TryGetValue(intent.CanonicalIndex, out var prior) && prior != decision
                    || decision == TimelineFactReviewIntentDecision.Apply && additions[intent.Original.GlobalAdditionIndex] != TimelineFactReviewAlternativeDecision.Keep)
                    throw TimelineFactReviewSelectionContract.Invalid();
                intents[intent.CanonicalIndex] = decision;
            }
        }
        if (intents.Where(x => x.Value == TimelineFactReviewIntentDecision.Apply).GroupBy(x => assembly.Draft.Invalidations[x.Key].FactId).Any(x => x.Count() > 1))
            throw TimelineFactReviewSelectionContract.Invalid();
        return new(new System.Collections.ObjectModel.ReadOnlyDictionary<int, TimelineFactReviewAlternativeDecision>(additions),
            new System.Collections.ObjectModel.ReadOnlyDictionary<int, TimelineFactReviewIntentDecision>(intents), unresolved.AsReadOnly());
    }
}

/// <summary>Obtains constrained semantic choices over competing intents. Before publication, callers must revalidate the frozen snapshot, evidence, and permissions.</summary>
internal static class TimelineFactReviewConflictAdjudicator
{
    /// <summary>Uses the active review budget to choose among competing originals or defer unresolved components.</summary>
    internal static async Task<TimelineFactReviewDeferral> AdjudicateAsync(TimelineFactReviewAssembly assembly,
        TimelineFactReviewSnapshot snapshot, TimelineFactReviewEvidence evidence, TimelineFactOptimizationAgent optimizer,
        TimelineFactReviewRequestCounter counter, AgentExecutionBudget budget, IReadOnlyList<TimelineFactQuestion> trustedPriorQuestions, CancellationToken ct)
    {
        var input = budget.Options.InputBudget;
        if (input is null || !ReferenceEquals(AgentExecutionBudget.Current, budget) || !ReferenceEquals(input.Counter, counter)
            || budget.Options.MaxProviderCalls != TimelineFactReviewOptions.MaximumProviderRequests || budget.Options.MaxOutputTokens != TimelineFactReviewOptions.OutputTokens
            || budget.Options.Timeout != TimeSpan.FromMinutes(5) || input.ContextWindowTokens != TimelineFactReviewOptions.ContextTokens
            || input.SafetyMarginTokens != TimelineFactReviewOptions.SafetyTokens
            || input.MaximumInputTokens != AgentModelPolicy.MaximumInputTokens)
            throw new InvalidOperationException("Adjudication requires the active shared review budget and counter.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);

        // A component may proceed only while the caller, shared budget, and evidence all permit it.
        void Stop()
        {
            ct.ThrowIfCancellationRequested();
            budget.ThrowIfStopped();
            evidence.ThrowIfFailed();
        }

        Stop();
        var catalogue = TimelineFactReviewSelectionCatalogue.Create(assembly);
        // The assembler already validated original delivered contexts. Check frozen proof identities even with ZERO headroom.
        foreach (var original in assembly.Bindings.Invalidations)
        {
            var fact = snapshot.Facts.SingleOrDefault(x => x.Id == original.Invalidation.FactId);
            var proof = original.Assessment;
            if (fact is null || proof.HistoricalClaim != fact.Claim || proof.HistoricalSourceFingerprint != fact.SourceFingerprint
                || string.IsNullOrWhiteSpace(proof.HistoricalQuote) || string.IsNullOrWhiteSpace(proof.SharedScope) || string.IsNullOrWhiteSpace(proof.Explanation)
                || !proof.SameScope || proof.Relationship is not ("Contradiction" or "ExplicitSupersession")) throw TimelineFactReviewSelectionContract.Invalid();
        }

        var choices = new List<TimelineFactReviewComponentSelection>();
        foreach (var component in catalogue.Components)
        {
            Stop();
            var conversation = evidence.CreateConversation();
            var originals = component.Alternatives.Select(x => x.Original).ToArray();
            var current = conversation.PrepareAdjudicationCurrentSource(snapshot, originals);
            if (originals.Any(x => !x.Origins.All(origin => conversation.CurrentOrigins(x.Addition).Contains(origin, StringComparer.Ordinal))))
                throw TimelineFactReviewSelectionContract.Invalid();
            Stop();
            if (budget.Options.MaxProviderCalls - budget.ProviderCallCount == 0)
            {
                choices.Add(component.Deferred());
                continue;
            }

            // Once an attempt begins, a technical failure propagates rather than becoming a semantic question.
            var targets = component.Component.TargetIds.Select(id => snapshot.Facts.Single(x => x.Id == id)).ToArray();
            var contexts = await conversation.PrepareSeedContextsAsync(targets);
            foreach (var intent in component.Intents)
            {
                var original = intent.Original;
                if (!conversation.DeliveredContexts.TryGetValue(original.Invalidation.FactId, out var context) || context.Scope != "Complete"
                    || context.Fact != targets.Single(x => x.Id == original.Invalidation.FactId))
                    throw TimelineFactReviewSelectionContract.Invalid();
                var quote = original.Assessment.HistoricalQuote;
                if (!Agents.Tools.TimelineFactReviewTools.HistoricalQuoteSupported(context, quote))
                    throw TimelineFactReviewSelectionContract.Invalid();
            }

            // Send the original alternatives and proof, not canonicalized replacement quotes.
            var request = TimelineFactOptimizationAgent.PrepareAdjudication(new
            {
                component_id = component.Id, allowed_target_ids = component.Component.TargetIds,
                alternatives = component.Alternatives.Select(x => new { x.Id, x.Original.BatchId, x.Original.LocalIndex, x.Original.GlobalIndex, x.Original.Addition, x.Original.Origins }).ToArray(),
                intents = component.Intents.Select(x => new { x.Id, x.AlternativeId, x.Original.Invalidation, x.Original.Assessment }).ToArray(),
                current_source = current, seed_contexts = contexts
            }, new([component.Expected]));
            var measured = await TimelineFactOptimizationAgent.MeasureAdjudicationAsync(request, counter, cancellation.Token);
            if (!TimelineFactReviewBatchPlanner.Fits(measured)) throw new TimelineFactConflictException("Adjudication and required context exceed the bounded request.");
            Stop();

            // Activate delivery and route continuation accounting to this conversation for its run.
            await conversation.ActivateSeedsAsync();
            var previous = counter.Conversation;
            counter.Conversation = conversation;
            try
            {
                conversation.SetContinuationAllowance(measured);
                var response = await optimizer.RunPreparedAdjudicationAsync(request, cancellation.Token);
                conversation.ThrowIfFailed();
                Stop();
                catalogue.ValidateComponent(component, response); // Reject invalid attempted choices BEFORE any later component/zero-headroom branch.
                choices.Add(response.Components.Single());
            }
            finally
            {
                counter.Conversation = previous;
            }
        }
        Stop();
        return TimelineFactReviewConflictResolver.ApplySelections(assembly, new(choices.AsReadOnly()), trustedPriorQuestions);
    }
}

/// <summary>Indicates whether a conflict component was decided or deferred as a whole.</summary>
internal enum TimelineFactReviewSelectionOutcome
{
    /// <summary>The component has explicit choices rather than deferrals.</summary>
    Resolved,
    /// <summary>All choices in the component are deferred.</summary>
    Unresolved
}

/// <summary>Specifies how to handle an original replacement addition.</summary>
internal enum TimelineFactReviewAlternativeDecision
{
    /// <summary>Retain the proposed addition.</summary>
    Keep,
    /// <summary>Omit the proposed addition.</summary>
    Reject,
    /// <summary>Leave the addition unresolved.</summary>
    Defer
}

/// <summary>Specifies how to handle an original invalidation intent.</summary>
internal enum TimelineFactReviewIntentDecision
{
    /// <summary>Retain the intent with its selected replacement.</summary>
    Apply,
    /// <summary>Omit the intent.</summary>
    Reject,
    /// <summary>Leave the intent unresolved.</summary>
    Defer
}

/// <summary>A choice about an existing replacement, not a newly authored addition.</summary>
/// <param name="Id">The original alternative's selection ID.</param>
/// <param name="Decision">The choice for that alternative.</param>
internal sealed record TimelineFactReviewAlternativeSelection(string Id, TimelineFactReviewAlternativeDecision Decision);

/// <summary>A choice about an existing invalidation intent.</summary>
/// <param name="Id">The original intent's selection ID.</param>
/// <param name="Decision">The choice for that intent.</param>
internal sealed record TimelineFactReviewIntentSelection(string Id, TimelineFactReviewIntentDecision Decision);

/// <summary>The outcome and exact choices for a single conflict component.</summary>
/// <param name="Id">The conflict component's selection ID.</param>
/// <param name="Outcome">Whether the whole component was resolved or deferred.</param>
/// <param name="Alternatives">One choice per original alternative.</param>
/// <param name="Intents">One choice per original intent.</param>
internal sealed record TimelineFactReviewComponentSelection(string Id, TimelineFactReviewSelectionOutcome Outcome,
    IReadOnlyList<TimelineFactReviewAlternativeSelection> Alternatives, IReadOnlyList<TimelineFactReviewIntentSelection> Intents);

/// <summary>Contains only choices about supplied IDs, not new facts, evidence, or answers.</summary>
/// <param name="Components">The choices for the requested conflict components.</param>
internal sealed record TimelineFactReviewSelectionResponse(IReadOnlyList<TimelineFactReviewComponentSelection> Components);

/// <summary>Defines the exact set of IDs expected in a component's response.</summary>
/// <param name="Id">The component ID.</param>
/// <param name="AlternativeIds">The required alternative IDs.</param>
/// <param name="IntentIds">The required intent IDs.</param>
internal sealed record TimelineFactReviewExpectedSelection(string Id, IReadOnlyList<string> AlternativeIds, IReadOnlyList<string> IntentIds);

/// <summary>Checks response shape and exact ID coverage; the catalogue checks relationships between choices.</summary>
internal sealed class TimelineFactReviewSelectionContract
{
    private readonly Dictionary<string, (HashSet<string> Alternatives, HashSet<string> Intents)> expected = new(StringComparer.Ordinal);

    /// <summary>The strict JSON options shared by typed parsing and validation round trips.</summary>
    internal static JsonSerializerOptions Json { get; } = CreateJson();

    /// <summary>The bounded, closed JSON schema for a selection response.</summary>
    internal static JsonElement Schema { get; } = CreateSchema();

    /// <summary>A deterministic projection of the required component, alternative, and intent IDs.</summary>
    internal JsonElement ExpectedSelection => JsonSerializer.SerializeToElement(expected.OrderBy(x => x.Key, StringComparer.Ordinal)
        .Select(x => new TimelineFactReviewExpectedSelection(x.Key, x.Value.Alternatives.Order(StringComparer.Ordinal).ToArray(),
            x.Value.Intents.Order(StringComparer.Ordinal).ToArray())));

    /// <summary>Validates and copies the expected IDs so the caller cannot mutate the contract later.</summary>
    public TimelineFactReviewSelectionContract(IReadOnlyList<TimelineFactReviewExpectedSelection> components)
    {
        if (components is null || components.Count is < 1 or > 50) throw Invalid();
        foreach (var component in components)
        {
            if (component is null || !Identifier(component.Id) || expected.ContainsKey(component.Id)) throw Invalid();
            expected.Add(component.Id, (Own(component.AlternativeIds, 200), Own(component.IntentIds, 50)));
        }
    }

    /// <summary>Copies a nonempty, bounded list of unique valid IDs into an ordinal set.</summary>
    private static HashSet<string> Own(IReadOnlyList<string> values, int maximum)
    {
        if (values is null || values.Count < 1 || values.Count > maximum) throw Invalid();
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values) if (!Identifier(value) || !owned.Add(value)) throw Invalid();
        return owned;
    }

    /// <summary>Checks the length and ASCII alphabet permitted for selection IDs.</summary>
    private static bool Identifier(string? id) => id is { Length: >= 1 and <= 64 }
        && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    /// <summary>Requires a completed provider response without refusal or tool traffic, then checks its text.</summary>
    internal void ValidateResponse(ChatResponse response)
    {
        if (response.RawRepresentation is not OpenAI.Chat.ChatCompletion raw
            || raw.FinishReason != OpenAI.Chat.ChatFinishReason.Stop || raw.Refusal is not null
            || response.Messages.SelectMany(x => x.Contents).Any(x => x is FunctionCallContent or FunctionResultContent)) throw Invalid();
        ValidateText(response.Text); // Shape, including duplicate properties, is checked BEFORE typed deserialization.
    }

    /// <summary>Checks raw JSON before deserializing a typed selection response.</summary>
    internal TimelineFactReviewSelectionResponse Parse(string text)
    {
        ValidateText(text);
        try
        {
            return JsonSerializer.Deserialize<TimelineFactReviewSelectionResponse>(text, Json) ?? throw Invalid();
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    /// <summary>Enforces the response size, closed object shapes, and exact ID sets without normalizing the input.</summary>
    private void ValidateText(string text)
    {
        if (text is null || Encoding.UTF8.GetByteCount(text) > 512 * 1024) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            Shape(root, "components");

            // Check each object and ID before set equality so duplicates cannot disappear into the set.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var component in Array(root.GetProperty("components"), 50))
            {
                Shape(component, "id", "outcome", "alternatives", "intents");
                var id = Id(component);
                if (!seen.Add(id) || !expected.TryGetValue(id, out var contract)) throw Invalid();
                Choice(component.GetProperty("outcome"), "Resolved", "Unresolved");
                Selections(component.GetProperty("alternatives"), contract.Alternatives, 200, "Keep", "Reject", "Defer");
                Selections(component.GetProperty("intents"), contract.Intents, 50, "Apply", "Reject", "Defer");
            }
            if (!seen.SetEquals(expected.Keys)) throw Invalid();
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    /// <summary>Requires exactly one allowed decision for each expected ID.</summary>
    private static void Selections(JsonElement array, HashSet<string> expectedIds, int maximum, params string[] choices)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var selection in Array(array, maximum))
        {
            Shape(selection, "id", "decision");
            if (!seen.Add(Id(selection))) throw Invalid();
            Choice(selection.GetProperty("decision"), choices);
        }
        if (!seen.SetEquals(expectedIds)) throw Invalid();
    }

    /// <summary>Enumerates an array only if it is nonempty and within the supplied limit.</summary>
    private static JsonElement.ArrayEnumerator Array(JsonElement element, int maximum)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() < 1 || element.GetArrayLength() > maximum) throw Invalid();
        return element.EnumerateArray();
    }

    /// <summary>Requires an object with each named property exactly once and no extra properties.</summary>
    private static void Shape(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) throw Invalid();
        if (seen.Count != names.Length) throw Invalid();
    }

    /// <summary>Reads and validates the string ID of a selection object.</summary>
    private static string Id(JsonElement element)
    {
        var value = element.GetProperty("id");
        if (value.ValueKind != JsonValueKind.String || !Identifier(value.GetString())) throw Invalid();
        return value.GetString()!;
    }

    /// <summary>Requires an exact ordinal match against the permitted choice strings.</summary>
    private static void Choice(JsonElement element, params string[] choices)
    {
        if (element.ValueKind != JsonValueKind.String || !choices.Contains(element.GetString(), StringComparer.Ordinal)) throw Invalid();
    }

    /// <summary>Creates the conflict reported for an invalid structured selection.</summary>
    internal static TimelineFactConflictException Invalid() => new("Invalid structured fact adjudication selection.");

    /// <summary>Creates immutable, case-sensitive options that reject unknown members and numeric decisions.</summary>
    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false, MaxDepth = 8,
            RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        options.Converters.Add(new JsonStringEnumConverter<TimelineFactReviewSelectionOutcome>(allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<TimelineFactReviewAlternativeDecision>(allowIntegerValues: false));
        options.Converters.Add(new JsonStringEnumConverter<TimelineFactReviewIntentDecision>(allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>Builds the provider-facing schema for bounded component and decision lists.</summary>
    private static JsonElement CreateSchema()
    {
        // Common builders keep nested objects closed and their lists bounded by the same rules.
        object Closed(Dictionary<string, object> properties) => new { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false };
        object Bounded(object items, int maximum) => new { type = "array", minItems = 1, maxItems = maximum, items };
        object Enum(params string[] values) => new Dictionary<string, object> { ["type"] = "string", ["enum"] = values };
        var id = new { type = "string", minLength = 1, maxLength = 64, pattern = "^[A-Za-z0-9_-]{1,64}$" };

        // Both kinds of choices use the same ID shape but allow different decisions.
        object Selection(params string[] choices) => Closed(new() { ["id"] = id, ["decision"] = Enum(choices) });
        return JsonSerializer.SerializeToElement(Closed(new() { ["components"] = Bounded(Closed(new()
        {
            ["id"] = id, ["outcome"] = Enum("Resolved", "Unresolved"),
            ["alternatives"] = Bounded(Selection("Keep", "Reject", "Defer"), 200),
            ["intents"] = Bounded(Selection("Apply", "Reject", "Defer"), 50)
        }), 50) }));
    }
}
