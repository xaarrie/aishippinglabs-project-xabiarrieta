using System.Net;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Exercises invalid inputs, provider decisions, and search attempts at both route boundaries.</summary>
public sealed partial class IndependentIsolatedFactProbes
{
    /// <summary>Pins safe error bodies, the attempt cap, and unchanged persisted state for rejected operations.</summary>
    [Theory]
    [InlineData(false, "no-search")]
    [InlineData(true, "no-search")]
    [InlineData(false, "fifth")]
    [InlineData(true, "fifth")]
    [InlineData(false, "invalid-fifth")]
    [InlineData(true, "invalid-fifth")]
    [InlineData(false, "binding")]
    [InlineData(true, "binding")]
    [InlineData(false, "foreign")]
    [InlineData(true, "foreign")]
    [InlineData(false, "duplicate")]
    [InlineData(true, "duplicate")]
    [InlineData(true, "quote")]
    [InlineData(true, "identity")]
    [InlineData(true, "empty")]
    [InlineData(true, "oversized")]
    public async Task Rejected_public_operation_has_exact_error_and_identical_durable_hash(bool clarify, string attack)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await Seed(f);
        var options = Options(f);
        var wire = new Wire();
        await using var host = new Host(options, f.Actor.Id, wire);
        if (clarify)
            await MakeConflict(host, fact);

        // Without counting the empty first query, the fifth attempt could still fit the search budget.
        wire.Attack = attack;
        wire.Searches = attack == "no-search" ? 0 : attack.Contains("fifth") ? 5 : 1;
        if (attack == "invalid-fifth")
            wire.Queries = ["", "Alice", "Alice", "Alice", "Alice"];
        if (attack == "foreign")
            wire.Target = Guid.NewGuid();

        var before = await Hash(options);
        var calls = wire.Requests.Count;
        using var response = await host.Post(fact, clarify ? attack == "empty" ? "" : attack == "oversized" ? new string('x', 4001) : "Current request only." : null);
        var badInput = attack is "empty" or "oversized";
        Assert.Equal(badInput ? HttpStatusCode.BadRequest : HttpStatusCode.BadGateway, response.StatusCode);
        // F1 supersedes only the former generic fifth-attempt provider response; the probe's
        // original status, attempt-count and durable-hash checks remain unchanged.
        var expected = badInput ? "{\"error\":\"Invalid or oversized fact review request.\"}"
            : attack.Contains("fifth") ? "{\"code\":\"BudgetExceeded\",\"error\":\"Fact evidence budget exceeded; no facts were accepted.\"}"
            : ProviderError;
        Assert.Equal(expected, await response.Content.ReadAsStringAsync());
        Assert.Equal(before, await Hash(options));
        if (badInput)
            Assert.Equal(calls, wire.Requests.Count);
        if (attack.Contains("fifth"))
        {
            Assert.Equal(calls + (clarify ? 6 : 5), wire.Requests.Count);
            Assert.Equal(4, wire.Requests[^1]["messages"]!.AsArray().Count(x => x!["role"]!.GetValue<string>() == "tool"));
        }
    }
}
