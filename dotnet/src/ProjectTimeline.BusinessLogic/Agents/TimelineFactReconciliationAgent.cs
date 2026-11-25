using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Judges.Reconciliation;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Captures effective accepted facts for the reconciliation judge and maps its reply to a domain verdict.</summary>
internal sealed class TimelineFactReconciliationAgent(CustomOpenAIClient client, Func<ICustomAgent>? agentFactory = null)
{
    private readonly CustomOpenAIClient client = client ?? throw new ArgumentNullException(nameof(client));

    /// <summary>The policy model used by the reconciliation judge.</summary>
    private const string Model = AgentModelPolicy.ChatModel;

    /// <summary>The byte ceiling applied separately to captured raw text and serialized fact copies.</summary>
    private const int CaptureLimit = 8 * 1024 * 1024;

    /// <summary>A candidate or accepted fact supplied to reconciliation.</summary>
    /// <param name="Id">The fact identity, expected to be unique in the captured input.</param>
    /// <param name="Claim">The supplied claim text.</param>
    /// <param name="EntityKey">The supplied entity identifier.</param>
    /// <param name="EntityType">The supplied entity category.</param>
    /// <param name="SourceQuote">The quote supplied as support.</param>
    internal sealed record Fact(Guid Id, string Claim, string EntityKey, string EntityType, string SourceQuote);

    /// <summary>Pairs a domain verdict with the judge input, when retained.</summary>
    internal sealed class Judgment(ReconciliationVerdict verdict, ReconciliationRequest? input)
    {
        /// <summary>The application's mapped reconciliation verdict.</summary>
        internal ReconciliationVerdict Verdict { get; } = verdict;

        /// <summary>The captured data-only request used to reach the verdict.</summary>
        internal ReconciliationRequest? Input { get; } = input;
    }

    /// <summary>Bounds and copies the candidate and accepted facts, then requests a single reconciliation judgment.</summary>
    internal async Task<Judgment> JudgeAsync(
        Fact candidate,
        IReadOnlyList<Fact> effectiveAccepted,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(effectiveAccepted);
        if (effectiveAccepted.Count > 4096) throw InvalidInput();
        var ids = new HashSet<Guid>();
        long rawBytes = 0, serializedBytes = 0;

        // Validate a unique fact and add its raw and serialized sizes to the shared capture totals.
        ReconciliationFact Freeze(Fact fact)
        {
            ct.ThrowIfCancellationRequested();
            if (fact is null || fact.Id == Guid.Empty || !ids.Add(fact.Id)
                || string.IsNullOrWhiteSpace(fact.Claim) || fact.EntityKey is null || fact.EntityType is null || fact.SourceQuote is null)
                throw InvalidInput();
            foreach (var text in new[] { fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote })
            {
                rawBytes += Encoding.UTF8.GetByteCount(text);
                if (rawBytes > CaptureLimit) throw InvalidInput();
            }
            var copy = new ReconciliationFact(fact.Id, fact.Claim, fact.EntityKey, fact.EntityType, fact.SourceQuote);
            serializedBytes += JsonSerializer.SerializeToUtf8Bytes(copy, TimelineFactStructuredResponse.Json).Length + 1;
            if (serializedBytes > CaptureLimit) throw InvalidInput();
            return copy;
        }

        // Use the same identity and size checks for the candidate and its entire comparison set.
        var fixedCandidate = Freeze(candidate);
        var facts = new List<ReconciliationFact>();
        foreach (var fact in effectiveAccepted)
        {
            if (facts.Count >= 4096) throw InvalidInput();
            facts.Add(Freeze(fact));
        }
        var request = new ReconciliationRequest(Guid.NewGuid().ToString("D"), fixedCandidate, facts.AsReadOnly());
        _ = TimelineFactStructuredResponse.SerializeInput(request);
        return await TimelineFactProviderCall.RunAsync(async token =>
        {
            using var budget = AgentExecutionBudget.Start(new(1, TimelineFactReviewOptions.OutputTokens, TimeSpan.FromSeconds(90))
                { InputBudget = AgentModelPolicy.InputBudget() }, token);
            var chat = CustomOpenAIClient.StrictJsonSchemaOptions<ReconciliationResponse>("timeline_fact_reconciliation");
            chat.MaxOutputTokens = TimelineFactReviewOptions.OutputTokens;
            var judge = new ReconciliationJudge(() => client, BusinessLogicAgentRunPolicy.Instance, InvalidResponse, agentFactory);
            // Admit the judge's exact message pair before allowing provider work.
            var reply = await judge.RunAsync(
                request,
                Model,
                chat,
                (payload, options, cancellation) => AgentInputBudget.Admit(
                    [new(ChatRole.System, ReconciliationJudge.Instructions), new(ChatRole.User, payload)],
                    options,
                    budget.Options.InputBudget,
                    cancellation),
                budget.ThrowIfStopped,
                budget.Token);
            budget.ThrowIfStopped();
            token.ThrowIfCancellationRequested();
            var verdict = reply.State == "Accepted" ? ReconciliationVerdict.Accepted() : ReconciliationVerdict.Conflict(
                reply.Reason!, reply.RelatedIds.Select(Guid.Parse));
            budget.ThrowIfStopped();
            token.ThrowIfCancellationRequested();
            return new Judgment(verdict, request);
        }, ct);
    }

    /// <summary>Creates the diagnostic used when the captured input fails the local admission rules.</summary>
    private static TimelineFactProviderException InvalidInput() => new("InvalidResponse", "InputLimit");

    /// <summary>Creates the diagnostic used when the judge reply is invalid.</summary>
    private static TimelineFactProviderException InvalidResponse() => new("InvalidResponse", "Reconciliation");
}
