using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace ProjectTimeline.BusinessLogic.Agents.Framework;

/// <summary>
/// Explicit in-memory operation scope shared across agents/turns through ExecutionContext.
/// Await all work before disposing, in LIFO order and in the creating logical flow. Disposal
/// freezes accounting: in-flight calls remain incomplete and late results are ignored, never
/// redirected to another session. No response, message, exception or usage object is retained.
/// </summary>
public sealed class AgentCostSession : IDisposable
{
    private static readonly AsyncLocal<AgentCostSession?> Ambient = new();
    private readonly AgentCostSession? previous;
    private readonly Activity? activity;
    private readonly object gate = new();
    private readonly Dictionary<string, AgentTokenPricing> prices;
    private readonly Dictionary<string, Accumulator> models = new(StringComparer.Ordinal);
    private readonly Accumulator total = new();
    private volatile bool disposed;

    /// <summary>Identifier shared by snapshots and session telemetry.</summary>
    public Guid SessionId { get; }

    /// <summary>Three-letter currency code used for all estimates in the session.</summary>
    public string Currency { get; }

    /// <summary>The active session, or null if absent or disposed; a stale scope never falls through to its parent.</summary>
    public static AgentCostSession? Current => Ambient.Value is { disposed: false } scope ? scope : null;

    /// <summary>Copies the price catalog and captures the previous scope before activation.</summary>
    private AgentCostSession(IReadOnlyDictionary<string, AgentTokenPricing>? prices, Guid? sessionId, string currency)
    {
        if (currency is null || currency.Length != 3 || currency.Any(c => c is < 'A' or > 'Z'))
            throw new ArgumentException("Use one three-letter uppercase currency code.", nameof(currency));

        this.prices = new(StringComparer.Ordinal);
        prices ??= currency == "USD" ? AgentModelPricing.Usd : null;
        if (prices is not null)
            foreach (var pair in prices)
            {
                if (string.IsNullOrEmpty(pair.Key) || pair.Value is null)
                    throw new ArgumentException("Prices require exact nonempty model names and nonnull rates.", nameof(prices));
                this.prices.Add(pair.Key, pair.Value); // Values are immutable; copy the caller-owned catalog.
            }

        SessionId = sessionId ?? Guid.NewGuid();
        Currency = currency;
        previous = Ambient.Value;
        activity = AgentTelemetry.StartSession(SessionId, Currency);
    }

    /// <summary>Starts a session in the current logical flow, using the default catalog for USD if none is supplied.</summary>
    public static AgentCostSession Start(
        IReadOnlyDictionary<string, AgentTokenPricing>? prices = null,
        Guid? sessionId = null,
        string currency = "USD")
    {
        var session = new AgentCostSession(prices, sessionId, currency);
        Ambient.Value = session;
        return session;
    }

    /// <summary>Captures totals and model breakdowns at the same point in time.</summary>
    public AgentCostSnapshot GetSnapshot()
    {
        lock (gate)
            return new(
                SessionId,
                Currency,
                disposed,
                total.Snapshot(),
                Array.AsReadOnly(models
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => new AgentModelCostSnapshot(pair.Key.Length == 0 ? null : pair.Key, pair.Value.Snapshot()))
                    .ToArray()));
    }

    /// <summary>Freezes accounting, restores the previous scope, and publishes the final totals.</summary>
    public void Dispose()
    {
        AgentCostTotals final;
        lock (gate)
        {
            if (disposed)
                return;
            if (!ReferenceEquals(Ambient.Value, this))
                throw new InvalidOperationException("Dispose cost sessions in LIFO order in the owning logical flow.");
            disposed = true;
            Ambient.Value = previous;
            final = total.Snapshot(); // Freeze in-flight incompleteness before stopping the span.
        }
        AgentTelemetry.CompleteSession(activity, final);
    }

    /// <summary>Registers a pending call unless accounting has already been frozen.</summary>
    internal bool BeginCall(string? requestedModel)
    {
        lock (gate)
        {
            if (disposed)
                return false;

            total.Begin();
            Model(requestedModel).Begin();
            return true;
        }
    }

    /// <summary>Records chat usage and resolves a pending call, even if no response arrived.</summary>
    internal void CompleteCall(string? requestedModel, ChatResponse? response) =>
        CompleteCall(requestedModel, response?.ModelId, Counts.Read(response?.Usage), CacheWriteUsage.Read(response));

    /// <summary>Maps provider embedding usage to the same accounting used for chat calls.</summary>
    internal void CompleteEmbeddingCall(string requestedModel, OpenAI.Embeddings.OpenAIEmbeddingCollection? response) =>
        CompleteCall(requestedModel, response?.Model, Counts.Read(response?.Usage is { } usage ? new UsageDetails
        {
            InputTokenCount = usage.InputTokenCount,
            TotalTokenCount = usage.TotalTokenCount,
            OutputTokenCount = 0 // Embedding vectors are not generated text tokens.
        } : null));

    /// <summary>Replaces the pending entry with observed usage and cost attributed to the resolved model.</summary>
    private void CompleteCall(string? requestedModel, string? responseModel, Counts counts, CacheWriteUsage cacheWrite = default)
    {
        lock (gate)
        {
            if (disposed)
                return;

            var model = string.IsNullOrEmpty(responseModel) ? requestedModel : responseModel;
            prices.TryGetValue(model ?? "", out var price); // Exact response ID wins; no alias/fuzzy fallback.
            if (cacheWrite.Invalid || (cacheWrite.Tokens is { } written && counts.Input is { } totalInput
                && (decimal)written + (counts.Cached ?? 0) > totalInput))
                counts = counts with { Complete = false };

            // A catalog with long-context tiers cannot price a call without known input size and a standard service tier.
            if (price?.LongContextThresholdTokens is { } threshold)
                price = counts.Input is not { } input || !cacheWrite.StandardTier ? null
                    : input > threshold ? price.LongContextPricing : price;

            decimal? inputCost = null, outputCost = null;
            if (price is not null)
            {
                inputCost = PriceInput(counts, price, cacheWrite.Tokens);
                outputCost = Multiply(counts.Output, price.OutputPerMillionTokens);
            }
            var knownCost = Add(inputCost ?? 0m, outputCost ?? 0m);
            var fullCost = Add(inputCost, outputCost);

            // Remove the pending attribution before recording against the response model.
            var pending = Model(requestedModel);
            pending.Withdraw();
            if (pending.Calls == 0)
                models.Remove(requestedModel ?? "");

            Model(model).Observe(counts, knownCost, fullCost);
            total.Withdraw();
            total.Observe(counts, knownCost, fullCost);
        }
    }

    /// <summary>Gets or creates the accumulator for an exact model label or the unknown-model bucket.</summary>
    private Accumulator Model(string? model)
    {
        var key = model ?? "";
        if (!models.TryGetValue(key, out var value))
            models.Add(key, value = new());

        return value;
    }

    /// <summary>Prices input using the cache breakdown required by the configured rates.</summary>
    private static decimal? PriceInput(Counts counts, AgentTokenPricing price, long? writes)
    {
        if (price.CacheWritePerMillionTokens is { } writeRate)
        {
            if (counts.Input is not { } all || counts.Cached is not { } cachedRead || writes is not { } written
                || written < 0 || cachedRead < 0 || (decimal)written + cachedRead > all)
                return null;

            return Add(
                Add(Multiply(all - cachedRead - written, price.InputPerMillionTokens),
                    Multiply(cachedRead, price.CachedInputPerMillionTokens ?? price.InputPerMillionTokens)),
                Multiply(written, writeRate));
        }
        if (price.CachedInputPerMillionTokens is not { } cachedRate || cachedRate == price.InputPerMillionTokens)
            return Multiply(counts.Input, price.InputPerMillionTokens);
        // Missing/invalid discount-sensitive cache counts are unknown, NOT assumed zero.
        if (counts.Input is not { } input || counts.Cached is not { } cached)
            return null;

        return Add(Multiply(input - cached, price.InputPerMillionTokens), Multiply(cached, cachedRate));
    }

    /// <summary>Converts a token count to cost, returning null for unknown counts or overflow.</summary>
    private static decimal? Multiply(long? tokens, decimal rate)
    {
        if (tokens is null)
            return null;

        try
        {
            return tokens.Value / 1_000_000m * rate;
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Adds costs, propagating unknown values and treating overflow as unknown.</summary>
    private static decimal? Add(decimal? a, decimal? b)
    {
        try
        {
            return checked(a + b);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Adds token counts, propagating unknown values and treating overflow as unknown.</summary>
    private static long? Add(long? a, long? b)
    {
        try
        {
            return checked(a + b);
        }
        catch (OverflowException)
        {
            return null;
        }
    }

    /// <summary>Billing metadata not necessarily present in the SDK's projected usage details.</summary>
    /// <param name="Tokens">Number of cache-write tokens, when known.</param>
    /// <param name="StandardTier">Whether the response identifies the default service tier or omits it.</param>
    /// <param name="Invalid">Whether the reported billing data could not be interpreted.</param>
    private readonly record struct CacheWriteUsage(long? Tokens, bool StandardTier, bool Invalid = false)
    {
        /// <summary>Reads primitive billing counters without retaining messages or provider payloads.</summary>
        public static CacheWriteUsage Read(ChatResponse? response)
        {
            // SDK versions can preserve new usage fields in the raw typed response before projecting them.
            if (response?.RawRepresentation is not OpenAI.Chat.ChatCompletion raw)
                return default;

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(System.ClientModel.Primitives.ModelReaderWriter.Write(raw).ToMemory());
                var root = doc.RootElement;
                var standard = !root.TryGetProperty("service_tier", out var tier) || tier.ValueKind == System.Text.Json.JsonValueKind.Null
                    || tier.GetString() == "default";
                if (!root.TryGetProperty("usage", out var usage) || usage.ValueKind != System.Text.Json.JsonValueKind.Object)
                    return new(null, standard);
                long? writes = 0; // Chat Completions documents an omitted cache_write_tokens as zero.
                if (usage.TryGetProperty("prompt_tokens_details", out var details) && details.ValueKind == System.Text.Json.JsonValueKind.Object
                    && details.TryGetProperty("cache_write_tokens", out var value))
                    writes = value.TryGetInt64(out var tokens) && tokens >= 0 ? tokens : null;
                return new(writes, standard, writes is null);
            }
            catch
            {
                // Invalid reported billing; never expose or retain provider data.
                return new(null, false, true);
            }
        }
    }

    /// <summary>Usage counters normalized for accounting; null means unknown or invalid.</summary>
    /// <param name="Input">Input token count.</param>
    /// <param name="Output">Output token count.</param>
    /// <param name="Total">Total token count.</param>
    /// <param name="Cached">Cached subset of input tokens.</param>
    /// <param name="Reasoning">Reasoning subset of output tokens.</param>
    /// <param name="Complete">Whether the base counts are known and the reported subsets are valid.</param>
    private readonly record struct Counts(long? Input, long? Output, long? Total, long? Cached, long? Reasoning, bool Complete)
    {
        /// <summary>Checks reported counts for negative values and inconsistent totals or subsets.</summary>
        public static Counts Read(UsageDetails? usage)
        {
            // Absence and negative counts both become unknown rather than zero.
            static long? Nonnegative(long? value) => value >= 0 ? value : null;

            var input = Nonnegative(usage?.InputTokenCount);
            var output = Nonnegative(usage?.OutputTokenCount);
            var total = Nonnegative(usage?.TotalTokenCount);
            // A contradictory reported total casts doubt on the base counts, including the price estimate.
            if (usage?.TotalTokenCount < 0 || input > total || output > total ||
                (input.HasValue && output.HasValue && total.HasValue &&
                 (decimal)input.Value + output.Value != total.Value))
                input = output = total = null;

            var cached = Nonnegative(usage?.CachedInputTokenCount);
            var reasoning = Nonnegative(usage?.ReasoningTokenCount);
            var invalidSubset = usage?.CachedInputTokenCount < 0 || usage?.ReasoningTokenCount < 0 ||
                cached > input || reasoning > output;
            if (input is null || cached > input)
                cached = null;
            if (output is null || reasoning > output)
                reasoning = null;

            return new(input, output, total, cached, reasoning,
                input.HasValue && output.HasValue && total.HasValue && !invalidSubset);
        }
    }

    /// <summary>Mutable totals updated under the session lock.</summary>
    private sealed class Accumulator
    {
        public long Calls;
        private long inFlight, unknownUsage, unknownCost;
        private long? input = 0, output = 0, tokens = 0, cached = 0, reasoning = 0;
        private decimal? knownCost = 0m, fullCost = 0m;

        /// <summary>Adds one pending call.</summary>
        public void Begin()
        {
            Calls++;
            inFlight++;
        }

        /// <summary>Removes a pending entry before its completion is recorded.</summary>
        public void Withdraw()
        {
            Calls--;
            inFlight--;
        }

        /// <summary>Aggregates a completed call, keeping separate known and complete cost totals.</summary>
        public void Observe(Counts counts, decimal? known, decimal? full)
        {
            Calls++;
            if (!counts.Complete)
                unknownUsage++;
            if (full is null)
                unknownCost++;

            input = Add(input, counts.Input);
            output = Add(output, counts.Output);
            tokens = Add(tokens, counts.Total);
            cached = Add(cached, counts.Cached);
            reasoning = Add(reasoning, counts.Reasoning);
            knownCost = Add(knownCost, known);
            fullCost = Add(fullCost, full);
        }

        /// <summary>Copies the totals, withholding final token counts and full cost while calls are pending.</summary>
        public AgentCostTotals Snapshot() => new(Calls, inFlight, unknownUsage, unknownCost,
            inFlight == 0 ? input : null, inFlight == 0 ? output : null, inFlight == 0 ? tokens : null,
            inFlight == 0 ? cached : null, inFlight == 0 ? reasoning : null,
            knownCost, inFlight == 0 ? fullCost : null);
    }
}
