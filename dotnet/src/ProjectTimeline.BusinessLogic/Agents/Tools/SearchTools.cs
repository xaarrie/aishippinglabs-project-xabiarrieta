using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using ProjectTimeline.DataAccessLogic;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace ProjectTimeline.BusinessLogic.Agents.Tools
{
    /// <summary>Adapts public instance methods into SDK tool declarations.</summary>
    public class GetAITools
    {
        /// <summary>Creates tools bound to the supplied instance, excluding special methods such as property accessors.</summary>
        public List<AITool> GetTools<T>(T instance) where T : class
        {
            var toolsInstance = instance;

            List<AITool> tools =
                toolsInstance.GetType()
                    .GetMethods(BindingFlags.Public | BindingFlags.Instance)
                    .Where(m => !m.IsSpecialName)
                    .Select(m =>
                    {
                        // SDK registration takes a delegate; build its signature from parameters followed by the return type.
                        var delegateType = Expression.GetDelegateType(
                            m.GetParameters()
                                .Select(p => p.ParameterType)
                                .Concat(new[] { m.ReturnType })
                                .ToArray());

                        var del = m.CreateDelegate(delegateType, toolsInstance);
                        return (AITool)AIFunctionFactory.Create(del);
                    })
                    .ToList();
            return tools;
        }
    }

    /// <summary>Compatibility search tool whose authorization scope is captured exclusively by the server constructor.</summary>
    public sealed class SearchEntries(
        ProjectTimelineDbContext db,
        TimelineFactInformationScope scope,
        Guid actorId,
        bool administrator)
    {
        /// <summary>Searches effective accepted facts within the captured caller scope, not original entries.</summary>
        [Description("Search latest valid accepted timeline facts by bounded lexical/entity terms. Never searches original entries.")]
        public Task<TimelineFactInformationEvidence> search_entries(
            [Description("Search text, at most 300 characters")] string text) =>
            new TimelineFactInformationSearch(db, scope, actorId, administrator).SearchAsync(text);
    }

    /// <summary>Declares placeholder snapshot tool methods; neither performs retrieval.</summary>
    public class SearchTools()
    {
        /// <summary>Placeholder for searching snapshots; currently does nothing.</summary>
        [Description("Method that searches in the snapshots about related text")]
        public void search_snapshots()
        {
        }

        /// <summary>Placeholder for fetching snapshot content; currently does nothing.</summary>
        [Description("Method that returns snapshot content")]
        public void fetch_snapshot()
        {
        }
    }
}
