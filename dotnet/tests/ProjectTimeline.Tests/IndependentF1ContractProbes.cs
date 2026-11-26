using System.Text.Json;
using Microsoft.Extensions.AI;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Compares repeated fact-context delivery at the direct and native tool boundaries.</summary>
public sealed class IndependentF1ContractProbes
{
    /// <summary>Checks that direct repeats keep passage IDs but omit previously delivered text.</summary>
    [Fact]
    public async Task Repeated_direct_context_preserves_passage_references_without_repeating_text()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);

        var first = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));
        var repeated = Assert.Single(await tools.fetch_fact_contexts([fact.Id]));

        Assert.Equal("Complete", first.Scope);
        Assert.NotNull(first.Passages);
        Assert.NotEmpty(first.Passages);
        Assert.Equal("Complete", repeated.Scope);
        Assert.Equal("AlreadyDelivered", repeated.Delivery);
        Assert.NotNull(repeated.Passages);
        Assert.Equal(first.Passages.Select(x => x.Id), repeated.Passages.Select(x => x.Id));
        Assert.All(repeated.Passages, passage => Assert.Null(passage.Text));
    }

    /// <summary>Checks that the native tool's repeat payload omits the passages while retaining delivery status.</summary>
    [Fact]
    public async Task Native_review_repeated_context_keeps_bounded_compact_delivery()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var tools = new TimelineFactReviewTools(f.Search, db: f.Db);
        var request = TimelineFactOptimizationAgent.Prepare(new { }, tools);
        var function = Assert.IsAssignableFrom<AIFunction>(request.Tools.Single(x => x.Name == "fetch_fact_contexts"));
        var arguments = new AIFunctionArguments { ["ids"] = new[] { fact.Id } };

        var first = JsonSerializer.SerializeToElement(await function.InvokeAsync(arguments))[0];
        var repeated = JsonSerializer.SerializeToElement(await function.InvokeAsync(arguments))[0];

        Assert.NotEmpty(first.GetProperty("passages").EnumerateArray());
        Assert.Equal("Complete", repeated.GetProperty("scope").GetString());
        Assert.Equal("AlreadyDelivered", repeated.GetProperty("delivery").GetString());
        Assert.Empty(repeated.GetProperty("passages").EnumerateArray());
    }
}
