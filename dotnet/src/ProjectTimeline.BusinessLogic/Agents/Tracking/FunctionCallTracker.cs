using ProjectTimeline.BusinessLogic.Agents.Models;
using System;
using System.Collections.Generic;
using System.Text;

namespace ProjectTimeline.BusinessLogic.Agents.Tracking
{
    /// <summary>Receives invocation updates and exposes the recorded calls.</summary>
    public interface IFunctionCallTracker
    {
        /// <summary>The live list of tracked calls.</summary>
        List<FunctionCall> Tools { get; }

        /// <summary>Receives an invocation update from an event publisher.</summary>
        void FunctionCallReceiver(object? sender, FunctionCallEventArgs functionCall);
    }

    /// <summary>Merges invocation updates by call identity without conflating unnamed or unrelated calls.</summary>
    public class FunctionCallTracker : IFunctionCallTracker
    {
        private readonly object sync = new();

        /// <summary>Initializes an empty tracker.</summary>
        public FunctionCallTracker()
        {
            Tools = new List<FunctionCall>();
        }

        /// <inheritdoc />
        public List<FunctionCall> Tools { get; private set; }

        /// <inheritdoc />
        public void FunctionCallReceiver(object? sender, FunctionCallEventArgs functionCall)
        {
            if (functionCall?.Function is not { } incoming)
                return;

            lock (sync)
            {
                // A direct invocation has no SDK ID: merge its own progress object only,
                // never two unidentified calls or unrelated calls with the same function name.
                var existingFunction = Tools.FirstOrDefault(d =>
                    ReferenceEquals(d, incoming)
                    || (!string.IsNullOrEmpty(incoming.ID) && d.ID == incoming.ID));
                if (existingFunction is null)
                    Tools.Add(incoming);
                // A later SDK terminal-result event must not erase immediate failed-call evidence.
                else if (incoming.Executed && (existingFunction.Exception is null || incoming.Exception is not null))
                {
                    existingFunction.Executed = true;
                    existingFunction.Exception = incoming.Exception;
                    existingFunction.Result = incoming.Result;
                }
            }
        }
    }
}
