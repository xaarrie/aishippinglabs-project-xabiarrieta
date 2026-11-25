using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.GuidedPair;

namespace ProjectTimeline.BusinessLogic.Agents;

/// <summary>Checks domain pair membership before sending data-only claims to a semantic judge.</summary>
internal sealed class TimelineFactGuidedPairJudgmentAgent(
    ICustomChatClient client,
    string model,
    Func<ICustomAgent>? agentFactory = null)
{
    private readonly ICustomChatClient client = client ?? throw new ArgumentNullException(nameof(client));

    /// <summary>The validated model name for judging guided pairs.</summary>
    internal string Model { get; } = !string.IsNullOrWhiteSpace(model) && model.Length <= 100
        ? model
        : throw new ArgumentException("Invalid pair judgment model.");

    /// <summary>Requests a judgment bound to a pair in the supplied prospective view.</summary>
    internal Task<Judgment> JudgeAsync(
        TimelineFactGuidedEffectiveState prospectiveView,
        TimelineFactGuidedSemanticPair pair,
        CancellationToken ct) =>
        Judgment.ExecuteAsync(client, Model, agentFactory, prospectiveView, pair, ct);

    /// <summary>A privately constructed judgment receipt containing data, not live capabilities.</summary>
    internal sealed class Judgment
    {
        /// <summary>The domain pair bound to the judgment.</summary>
        public TimelineFactGuidedSemanticPair Pair { get; }

        /// <summary>The exact mapped request sent to the judge.</summary>
        public GuidedPairRequest Input { get; }

        /// <summary>The state returned by the judge.</summary>
        public string State { get; }

        /// <summary>The explanation returned by the judge.</summary>
        public string Rationale { get; }

        /// <summary>Captures the bound pair, request, and admitted reply together.</summary>
        private Judgment(TimelineFactGuidedSemanticPair pair, GuidedPairRequest input, string state, string rationale)
        {
            Pair = pair;
            Input = input;
            State = state;
            Rationale = rationale;
        }

        /// <summary>Checks view identity and pair order before running the bounded judge and capturing its reply.</summary>
        internal static async Task<Judgment> ExecuteAsync(
            ICustomChatClient client,
            string model,
            Func<ICustomAgent>? agentFactory,
            TimelineFactGuidedEffectiveState prospectiveView,
            TimelineFactGuidedSemanticPair pair,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(prospectiveView);
            var active = prospectiveView.ActiveOutputs.ToArray(); // Catalogue order, not membership-list order.
            var left = Array.FindIndex(active, x => x.Id == pair.Left);
            var right = Array.FindIndex(active, x => x.Id == pair.Right);
            if (pair.SourceView != prospectiveView.Identity || left < 0 || right <= left)
            {
                throw TimelineFactGuidedValues.Invalid();
            }

            var view = pair.SourceView;
            var request = new GuidedPairRequest(
                Guid.NewGuid().ToString("D"),
                new(
                    new(view.AnchorId, view.ViewId, view.Version),
                    new(pair.Left.SessionId, pair.Left.Value),
                    new(pair.Right.SessionId, pair.Right.Value)),
                Map(active[left].Addition),
                Map(active[right].Addition));
            // Preserve the historical DATA snapshot and the established pre-provider input limit.
            _ = TimelineFactStructuredResponse.SerializeInput(request);
            return await TimelineFactProviderCall.RunAsync(async token =>
            {
                using var budget = AgentExecutionBudget.Start(new(1, 12000, TimeSpan.FromSeconds(90))
                    { InputBudget = AgentModelPolicy.InputBudget(model) }, token);
                var judge = new GuidedPairJudge(
                    () => client as ICustomAgentClient ?? new CustomOpenAIClient(client.GetChatClient(model)),
                    BusinessLogicAgentRunPolicy.Instance, Invalid, agentFactory);
                var chatOptions = CustomOpenAIClient.StrictJsonSchemaOptions<GuidedPairResponse>("guided_pair_judgment");
                chatOptions.MaxOutputTokens = 12000;
                var reply = await judge.RunAsync(request, model, chatOptions, (text, chat, cancellation) =>
                {
                    // Admit before injected factories as well as at the native transport boundary.
                    AgentInputBudget.Admit([new(ChatRole.System, GuidedPairJudge.Instructions), new(ChatRole.User, text)],
                        chat, budget.Options.InputBudget, cancellation);
                }, budget.Token);
                budget.ThrowIfStopped();
                token.ThrowIfCancellationRequested();
                return new Judgment(pair, request, reply.State, reply.Rationale);
            }, ct);
        }
    }

    /// <summary>Maps an addition to the judge's claim fields without passing domain state.</summary>
    private static GuidedPairClaim Map(TimelineFactCandidate candidate) =>
        new(candidate.Claim, candidate.EntityKey, candidate.EntityType, candidate.SourceQuote, candidate.SourceKind);

    /// <summary>Creates the diagnostic for an invalid pair judgment reply.</summary>
    private static TimelineFactProviderException Invalid() => new("InvalidResponse", "PairJudgment");
}
