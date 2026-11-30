using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents.Models;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

namespace ProjectTimeline.BusinessLogic.Agents.Framework
{
    /// <summary>Evaluates a previous agent run against supplied criteria.</summary>
    public interface IJudgeAgent
    {
        /// <summary>Configures the judge's identity, model, and instructions.</summary>
        void Init(string agentName, string model, string instructions);

        /// <summary>Requests structured feedback on the previous output and tool calls.</summary>
        Task<AgentResponse<JudgeFeedback>> RunAsync(string prevAgentOutput, string criteria, List<FunctionCall> functions);
    }

    /// <summary>Builds the judge's prompt from the criteria, prior answer, and tool-call evidence.</summary>
    public class JudgeAgent : IJudgeAgent
    {
        /// <summary>Instructions supplied when configuring the underlying judge.</summary>
        public string JudgeInstructions { get; set; } = null!;

        /// <summary>Stores the factory and initializes the prompt evidence to empty values.</summary>
        public JudgeAgent(ICustomAgentClient _provider)
        {
            Criteria = "";
            AgentOutput = "";
            ToollCalls = new List<string>();
            this.provider = _provider;
        }

        ICustomAgentClient provider;
        AIAgent? agent;

        /// <summary>Requirements the judge should evaluate for the current run.</summary>
        public string Criteria { get; set; }

        /// <summary>Final output from the agent being evaluated.</summary>
        public string AgentOutput { get; set; }

        /// <summary>Formatted tool-call evidence included in the current prompt.</summary>
        public List<string> ToollCalls { get; set; }

        /// <summary>Composes the judge's input from the current criteria and evidence.</summary>
        public string JudgeUserPrompt
        {
            get { return $@"
            Evaluate the agent's performance based on the following criteria:
            <CRITERIA>
            {this.Criteria}
            </CRITERIA>

            The agent's final output was:
            <AGENT_OUTPUT>
            {this.AgentOutput}
            </AGENT_OUTPUT>

            Tool calls:
            <TOOL_CALLS>
            {string.Join(Environment.NewLine, ToollCalls)}
            </TOOL_CALLS>
        "; }
        }

        /// <inheritdoc/>
        public void Init(string agentName, string model, string instructions)
        {
            this.JudgeInstructions = instructions;
            // The judge reviews tool-call evidence; it does not receive tools of its own here.
            agent = provider.CreateAgent(model, agentName, this.JudgeInstructions, new List<AITool> { });
        }

        /// <inheritdoc/>
        public async Task<AgentResponse<JudgeFeedback>> RunAsync(
            string prevAgentOutput,
            string criteria,
            List<FunctionCall> functions)
        {
            this.Criteria = criteria;
            this.AgentOutput = prevAgentOutput;
            this.ToollCalls = new List<string>();

            // Render only the call name and arguments as evidence, not the tool implementation.
            if (functions != null)
            {
                foreach (var f in functions)
                {
                    StringBuilder fs = new StringBuilder($"{f.Name}(");
                    fs.Append(string.Join(",", (f.Args ?? new List<FunctionArg>())
                        .Select(a => $"{a.Name}={a.Value?.ToString() ?? "null"}")));
                    fs.Append(")");
                    ToollCalls.Add(fs.ToString());
                }
            }

            if (agent == null)
            {
                throw new Exception("agent cannot be null");
            }

            var response = await agent.RunAsync<JudgeFeedback>(JudgeUserPrompt);
            return response;
        }
    }

    /// <summary>Outcome and supporting evidence for one evaluation requirement.</summary>
    [Description("Evaluation of a single test requirement or behavioral rule.")]
    public class JudgeCriterion
    {
        /// <summary>Requirement evaluated by the judge.</summary>
        [Description("The specific requirement or rule that the agent is being evaluated against.")]
        public string CriterionDescription { get; set; } = null!;

        /// <summary>Whether the response and actions satisfied the requirement.</summary>
        [Description("Indicates whether the agent's response and actions successfully satisfied this requirement.")]
        public bool Passed { get; set; }

        /// <summary>Evidence-based explanation of the outcome.</summary>
        [Description("A clear explanation of why the agent passed or failed, referencing specific evidence from the agent's output or tool calls.")]
        public string Judgement { get; set; } = null!;
    }

    /// <summary>Structured evaluation report returned by the judge.</summary>
    [Description("The complete evaluation report from the judge agent, summarizing performance across all criteria.")]
    public class JudgeFeedback
    {
        /// <summary>Individual findings for the requested criteria.</summary>
        [Description("A collection of individual evaluations for each performance requirement provided in the test.")]
        public List<JudgeCriterion> Criteria { get; set; } = new List<JudgeCriterion>();

        /// <summary>Overall assessment across the criteria.</summary>
        [Description("A holistic summary of the agent's performance, providing overall context and identifying key strengths or failures.")]
        public string Feedback { get; set; } = null!;
    }
}
