using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.Judges.GuidedPair;

namespace ProjectTimeline.BusinessLogic.Agents;

// The domain owns membership and receipt construction; the judge sees only mapped DATA.
internal sealed class TimelineFactGuidedPairJudgmentAgent(ICustomChatClient client, string model,
    Func<ICustomAgent>? agentFactory = null)
{
    private readonly ICustomChatClient client = client ?? throw new ArgumentNullException(nameof(client));
    internal string Model { get; } = !string.IsNullOrWhiteSpace(model) && model.Length <= 100
        ? model : throw new ArgumentException("Invalid pair judgment model.");

    internal Task<Judgment> JudgeAsync(TimelineFactGuidedEffectiveState prospectiveView,
        TimelineFactGuidedSemanticPair pair, CancellationToken ct) =>
        Judgment.ExecuteAsync(client, Model, agentFactory, prospectiveView, pair, ct);

    // This receipt has no public construction and retains no live capabilities.
    internal sealed class Judgment
    {
        public TimelineFactGuidedSemanticPair Pair { get; }
        public GuidedPairRequest Input { get; }
        public string State { get; }
        public string Rationale { get; }

        private Judgment(TimelineFactGuidedSemanticPair pair, GuidedPairRequest input, string state, string rationale)
        {
            Pair = pair;
            Input = input;
            State = state;
            Rationale = rationale;
        }

        internal static async Task<Judgment> ExecuteAsync(ICustomChatClient client, string model,
            Func<ICustomAgent>? agentFactory, TimelineFactGuidedEffectiveState prospectiveView,
            TimelineFactGuidedSemanticPair pair, CancellationToken ct)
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
            var request = new GuidedPairRequest(Guid.NewGuid().ToString("D"),
                new(new(view.AnchorId, view.ViewId, view.Version),
                    new(pair.Left.SessionId, pair.Left.Value), new(pair.Right.SessionId, pair.Right.Value)),
                Map(active[left].Addition), Map(active[right].Addition));
            // Preserve the historical DATA snapshot and the established pre-provider input limit.
            _ = TimelineFactStructuredResponse.SerializeInput(request);
            return await TimelineFactProviderCall.RunAsync(async token =>
            {
                using var budget = AgentExecutionBudget.Start(new(1, 12000, TimeSpan.FromSeconds(90))
                    { InputBudget = AgentModelPolicy.InputBudget(model) }, token);
                var judge = new GuidedPairJudge(
                    () => client as ICustomAgentClient ?? new CustomOpenAIClient(client.GetChatClient(model)),
                    BusinessLogicAgentRunPolicy.Instance, Invalid, agentFactory);
                var chatOptions = CustomOpenAIClient.StrictJsonSchemaOptions(GuidedPairJudge.Schema, "guided_pair_judgment");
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

    private static GuidedPairClaim Map(TimelineFactCandidate candidate) =>
        new(candidate.Claim, candidate.EntityKey, candidate.EntityType, candidate.SourceQuote, candidate.SourceKind);

    private static TimelineFactProviderException Invalid() => new("InvalidResponse", "PairJudgment");
}
