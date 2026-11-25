using System;
using System.Collections.Generic;
using System.Text;

namespace ProjectTimeline.BusinessLogic.Agents.Models
{
    /// <summary>Carries one function-call update to an event subscriber.</summary>
    public class FunctionCallEventArgs : EventArgs
    {
        /// <summary>The call represented by the update, if any.</summary>
        public FunctionCall? Function { get; set; }
    }

    /// <summary>Tracks the arguments and execution state of a tool invocation.</summary>
    public class FunctionCall
    {
        /// <summary>Creates an invocation record with no recorded arguments or execution.</summary>
        public FunctionCall()
        {
            Args = new List<FunctionArg>();
            Executed = false;
        }

        /// <summary>The SDK call identifier, when available.</summary>
        public string? ID { get; set; }

        /// <summary>The recorded result, when available.</summary>
        public Object? Result { get; set; }

        /// <summary>The invoked function's name, when known.</summary>
        public string? Name { get; set; }

        /// <summary>The recorded argument names and values.</summary>
        public List<FunctionArg> Args { get; set; }

        /// <summary>Whether execution has been recorded, whether successful or failed.</summary>
        public bool Executed { get; set; }

        /// <summary>The recorded execution error, if any.</summary>
        public Exception? Exception { get; set; }
    }

    /// <summary>A named value recorded for a tool invocation.</summary>
    public class FunctionArg
    {
        /// <summary>The argument name, when available.</summary>
        public string? Name { get; set; }

        /// <summary>The captured value, which may be null.</summary>
        public object? Value { get; set; }
    }
}
