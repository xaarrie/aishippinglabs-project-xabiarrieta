using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.DataAccessLogic;
using ProjectTimeline.Judges.Reconciliation;

namespace ProjectTimeline.BusinessLogic.Agents;

// Domain adapter: captures the evidence and maps the judge's decision to a domain verdict.
internal sealed class TimelineFactReconciliationAgent(CustomOpenAIClient client, Func<ICustomAgent>? agentFactory = null)
{
    private readonly CustomOpenAIClient client = client ?? throw new ArgumentNullException(nameof(client));
    private const string Model = AgentModelPolicy.ChatModel;
    private const int CaptureLimit = 8 * 1024 * 1024;

    internal sealed record Fact(Guid Id, string Claim, string EntityKey, string EntityType, string SourceQuote);

    internal sealed class Judgment(ReconciliationVerdict verdict, ReconciliationRequest? input)
    {
        internal ReconciliationVerdict Verdict { get; } = verdict;
        internal ReconciliationRequest? Input { get; } = input;
    }

    internal async Task<Judgment> JudgeAsync(Fact candidate, IReadOnlyList<Fact> effectiveAccepted, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(effectiveAccepted);
        if (effectiveAccepted.Count > 4096) throw InvalidInput();
        var ids = new HashSet<Guid>();
        long rawBytes = 0, serializedBytes = 0;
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
            var reply = await judge.RunAsync(request, Model, chat, (payload, options, cancellation) =>
                AgentInputBudget.Admit([new(ChatRole.System, ReconciliationJudge.Instructions), new(ChatRole.User, payload)],
                    options, budget.Options.InputBudget, cancellation), budget.ThrowIfStopped, budget.Token);
            budget.ThrowIfStopped();
            token.ThrowIfCancellationRequested();
            var verdict = reply.State == "Accepted" ? ReconciliationVerdict.Accepted() : ReconciliationVerdict.Conflict(
                reply.Reason!, reply.RelatedIds.Select(Guid.Parse));
            budget.ThrowIfStopped();
            token.ThrowIfCancellationRequested();
            return new Judgment(verdict, request);
        }, ct);
    }

    private static TimelineFactProviderException InvalidInput() => new("InvalidResponse", "InputLimit");
    private static TimelineFactProviderException InvalidResponse() => new("InvalidResponse", "Reconciliation");
}
