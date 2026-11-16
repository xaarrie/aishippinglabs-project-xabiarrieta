using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;

namespace ProjectTimeline.BusinessLogic;

internal sealed record TimelineFactReviewSelectionAlternative(string Id, TimelineFactReviewOriginalAddition Original);
internal sealed record TimelineFactReviewSelectionIntent(string Id, string AlternativeId, int CanonicalIndex, TimelineFactReviewOriginalInvalidation Original);
internal sealed record TimelineFactReviewSelectionComponent(string Id, TimelineFactReviewConflictComponent Component,
    IReadOnlyList<TimelineFactReviewSelectionAlternative> Alternatives, IReadOnlyList<TimelineFactReviewSelectionIntent> Intents)
{
    internal TimelineFactReviewExpectedSelection Expected => new(Id, Alternatives.Select(x => x.Id).ToArray(), Intents.Select(x => x.Id).ToArray());
    internal TimelineFactReviewComponentSelection Deferred() => new(Id, TimelineFactReviewSelectionOutcome.Unresolved,
        Alternatives.Select(x => new TimelineFactReviewAlternativeSelection(x.Id, TimelineFactReviewAlternativeDecision.Defer)).ToArray(),
        Intents.Select(x => new TimelineFactReviewIntentSelection(x.Id, TimelineFactReviewIntentDecision.Defer)).ToArray());
}
internal sealed record TimelineFactReviewValidatedSelection(IReadOnlyDictionary<int, TimelineFactReviewAlternativeDecision> Additions,
    IReadOnlyDictionary<int, TimelineFactReviewIntentDecision> Intents, IReadOnlyList<TimelineFactReviewConflictComponent> Unresolved);

/// <summary>IDs refer to every immutable ORIGINAL, including coalesced duplicates. No durable semantic-identity inference.</summary>
internal sealed class TimelineFactReviewSelectionCatalogue
{
    private readonly TimelineFactReviewAssembly assembly;
    public IReadOnlyList<TimelineFactReviewSelectionComponent> Components { get; }
    public TimelineFactReviewSelectionContract Contract => new(Components.Select(x => x.Expected).ToArray());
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
    internal static TimelineFactReviewSelectionCatalogue Create(TimelineFactReviewAssembly assembly) => new(assembly);
    internal TimelineFactReviewValidatedSelection Validate(TimelineFactReviewSelectionResponse response) => ValidateCore(response, Components);
    internal void ValidateComponent(TimelineFactReviewSelectionComponent component, TimelineFactReviewSelectionResponse response)
        => _ = ValidateCore(response, [component]);
    private TimelineFactReviewValidatedSelection ValidateCore(TimelineFactReviewSelectionResponse response,
        IReadOnlyList<TimelineFactReviewSelectionComponent> components)
    {
        if (components.Count == 0)
        {
            if (response.Components is null || response.Components.Count != 0) throw TimelineFactReviewSelectionContract.Invalid();
            return new(new Dictionary<int, TimelineFactReviewAlternativeDecision>(), new Dictionary<int, TimelineFactReviewIntentDecision>(), []);
        }
        // Recheck typed/injected responses through the SAME strict exact-set boundary before reading any decisions.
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

/// <summary>Unwired semantic judgment, not truth proof or human answers. C must revalidate snapshot/evidence/permissions before publication.</summary>
internal static class TimelineFactReviewConflictAdjudicator
{
    internal static async Task<TimelineFactReviewDeferral> AdjudicateAsync(TimelineFactReviewAssembly assembly,
        TimelineFactReviewSnapshot snapshot, TimelineFactReviewEvidence evidence, TimelineFactOptimizationAgent optimizer,
        TimelineFactReviewRequestCounter counter, AgentExecutionBudget budget, IReadOnlyList<TimelineFactQuestion> trustedPriorQuestions, CancellationToken ct)
    {
        var input = budget.Options.InputBudget;
        if (input is null || !ReferenceEquals(AgentExecutionBudget.Current, budget) || !ReferenceEquals(input.Counter, counter)
            || budget.Options.MaxProviderCalls != TimelineFactReviewOptions.MaximumProviderRequests || budget.Options.MaxOutputTokens != TimelineFactReviewOptions.OutputTokens
            || budget.Options.Timeout != TimeSpan.FromMinutes(5) || input.ContextWindowTokens != TimelineFactReviewOptions.ContextTokens
            || input.SafetyMarginTokens != TimelineFactReviewOptions.SafetyTokens)
            throw new InvalidOperationException("Adjudication requires the active shared review budget and counter.");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
        void Stop() { ct.ThrowIfCancellationRequested(); budget.ThrowIfStopped(); evidence.ThrowIfFailed(); }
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
            if (budget.Options.MaxProviderCalls - budget.ProviderCallCount == 0) { choices.Add(component.Deferred()); continue; }
            // Attempt starts here: NEVER catch a technical failure and manufacture semantic questions.
            var targets = component.Component.TargetIds.Select(id => snapshot.Facts.Single(x => x.Id == id)).ToArray();
            var contexts = await conversation.PrepareSeedContextsAsync(targets);
            foreach (var intent in component.Intents)
            {
                var original = intent.Original;
                if (!conversation.DeliveredContexts.TryGetValue(original.Invalidation.FactId, out var context) || context.Scope != "Complete"
                    || context.Fact != targets.Single(x => x.Id == original.Invalidation.FactId))
                    throw TimelineFactReviewSelectionContract.Invalid();
                var quote = original.Assessment.HistoricalQuote;
                var supported = context.Fact.SourceKind == "Entry" ? context.Title.Contains(quote, StringComparison.Ordinal) || context.Content.Contains(quote, StringComparison.Ordinal)
                    : context.Fact.SourceKind == "Clarification" && JsonSerializer.Deserialize<TimelineFactQuestion[]>(context.Fact.ClarificationEvidence)?
                        .Any(x => x.Answer?.Contains(quote, StringComparison.Ordinal) == true) == true;
                if (string.IsNullOrWhiteSpace(quote) || !supported) throw TimelineFactReviewSelectionContract.Invalid();
            }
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
            await conversation.ActivateSeedsAsync();
            var previous = counter.Conversation;
            counter.Conversation = conversation;
            try
            {
                conversation.SetContinuationAllowance(measured);
                var response = await optimizer.RunPreparedAdjudicationAsync(request, cancellation.Token);
                conversation.ThrowIfFailed(); Stop();
                catalogue.ValidateComponent(component, response); // Reject invalid attempted choices BEFORE any later component/zero-headroom branch.
                choices.Add(response.Components.Single());
            }
            finally { counter.Conversation = previous; }
        }
        Stop();
        return TimelineFactReviewConflictResolver.ApplySelections(assembly, new(choices.AsReadOnly()), trustedPriorQuestions);
    }
}

// Selection only. No facts, quotes, reasons, answers, assessments or provenance can be authored here.
internal enum TimelineFactReviewSelectionOutcome { Resolved, Unresolved }
internal enum TimelineFactReviewAlternativeDecision { Keep, Reject, Defer }
internal enum TimelineFactReviewIntentDecision { Apply, Reject, Defer }
internal sealed record TimelineFactReviewAlternativeSelection(string Id, TimelineFactReviewAlternativeDecision Decision);
internal sealed record TimelineFactReviewIntentSelection(string Id, TimelineFactReviewIntentDecision Decision);
internal sealed record TimelineFactReviewComponentSelection(string Id, TimelineFactReviewSelectionOutcome Outcome,
    IReadOnlyList<TimelineFactReviewAlternativeSelection> Alternatives, IReadOnlyList<TimelineFactReviewIntentSelection> Intents);
internal sealed record TimelineFactReviewSelectionResponse(IReadOnlyList<TimelineFactReviewComponentSelection> Components);
internal sealed record TimelineFactReviewExpectedSelection(string Id, IReadOnlyList<string> AlternativeIds, IReadOnlyList<string> IntentIds);

/// <summary>Unwired exact-set boundary. B2 owns ID derivation and relational cause/target/duplicate consistency.</summary>
internal sealed class TimelineFactReviewSelectionContract
{
    private readonly Dictionary<string, (HashSet<string> Alternatives, HashSet<string> Intents)> expected = new(StringComparer.Ordinal);
    internal static JsonSerializerOptions Json { get; } = CreateJson();
    internal static JsonElement Schema { get; } = CreateSchema();
    internal JsonElement ExpectedSelection => JsonSerializer.SerializeToElement(expected.OrderBy(x => x.Key, StringComparer.Ordinal)
        .Select(x => new TimelineFactReviewExpectedSelection(x.Key, x.Value.Alternatives.Order(StringComparer.Ordinal).ToArray(),
            x.Value.Intents.Order(StringComparer.Ordinal).ToArray())));

    public TimelineFactReviewSelectionContract(IReadOnlyList<TimelineFactReviewExpectedSelection> components)
    {
        if (components is null || components.Count is < 1 or > 50) throw Invalid();
        foreach (var component in components)
        {
            if (component is null || !Identifier(component.Id) || expected.ContainsKey(component.Id)) throw Invalid();
            expected.Add(component.Id, (Own(component.AlternativeIds, 200), Own(component.IntentIds, 50)));
        }
    }

    private static HashSet<string> Own(IReadOnlyList<string> values, int maximum)
    {
        if (values is null || values.Count < 1 || values.Count > maximum) throw Invalid();
        var owned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in values) if (!Identifier(value) || !owned.Add(value)) throw Invalid();
        return owned;
    }
    private static bool Identifier(string? id) => id is { Length: >= 1 and <= 64 }
        && id.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-');

    internal void ValidateResponse(ChatResponse response)
    {
        if (response.RawRepresentation is not OpenAI.Chat.ChatCompletion raw
            || raw.FinishReason != OpenAI.Chat.ChatFinishReason.Stop || raw.Refusal is not null
            || response.Messages.SelectMany(x => x.Contents).Any(x => x is FunctionCallContent or FunctionResultContent)) throw Invalid();
        ValidateText(response.Text); // Shape, including duplicate properties, is checked BEFORE typed deserialization.
    }

    internal TimelineFactReviewSelectionResponse Parse(string text)
    {
        ValidateText(text);
        try { return JsonSerializer.Deserialize<TimelineFactReviewSelectionResponse>(text, Json) ?? throw Invalid(); }
        catch (JsonException) { throw Invalid(); }
    }

    private void ValidateText(string text)
    {
        if (text is null || Encoding.UTF8.GetByteCount(text) > 512 * 1024) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            var root = document.RootElement;
            Shape(root, "components");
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
        catch (JsonException) { throw Invalid(); }
    }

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
    private static JsonElement.ArrayEnumerator Array(JsonElement element, int maximum)
    {
        if (element.ValueKind != JsonValueKind.Array || element.GetArrayLength() < 1 || element.GetArrayLength() > maximum) throw Invalid();
        return element.EnumerateArray();
    }
    private static void Shape(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object) throw Invalid();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
            if (!names.Contains(property.Name, StringComparer.Ordinal) || !seen.Add(property.Name)) throw Invalid();
        if (seen.Count != names.Length) throw Invalid();
    }
    private static string Id(JsonElement element)
    {
        var value = element.GetProperty("id");
        if (value.ValueKind != JsonValueKind.String || !Identifier(value.GetString())) throw Invalid();
        return value.GetString()!;
    }
    private static void Choice(JsonElement element, params string[] choices)
    {
        if (element.ValueKind != JsonValueKind.String || !choices.Contains(element.GetString(), StringComparer.Ordinal)) throw Invalid();
    }
    internal static TimelineFactConflictException Invalid() => new("Invalid structured fact adjudication selection.");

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
    private static JsonElement CreateSchema()
    {
        object Closed(Dictionary<string, object> properties) => new { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false };
        object Bounded(object items, int maximum) => new { type = "array", minItems = 1, maxItems = maximum, items };
        object Enum(params string[] values) => new Dictionary<string, object> { ["type"] = "string", ["enum"] = values };
        var id = new { type = "string", minLength = 1, maxLength = 64, pattern = "^[A-Za-z0-9_-]{1,64}$" };
        object Selection(params string[] choices) => Closed(new() { ["id"] = id, ["decision"] = Enum(choices) });
        return JsonSerializer.SerializeToElement(Closed(new() { ["components"] = Bounded(Closed(new()
        {
            ["id"] = id, ["outcome"] = Enum("Resolved", "Unresolved"),
            ["alternatives"] = Bounded(Selection("Keep", "Reject", "Defer"), 200),
            ["intents"] = Bounded(Selection("Apply", "Reject", "Defer"), 50)
        }), 50) }));
    }
}
