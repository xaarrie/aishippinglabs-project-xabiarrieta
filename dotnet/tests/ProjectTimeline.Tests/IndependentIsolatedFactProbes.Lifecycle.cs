using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Follows one draft through initial conflict, clarification, and acceptance.</summary>
public sealed partial class IndependentIsolatedFactProbes
{
    /// <summary>Checks request isolation, audit-only repeats, and acceptance without replacing the fact identity.</summary>
    [Fact]
    public async Task Fresh_operations_preserve_identity_audit_and_accepted_effects()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await Seed(f);
        var options = Options(f);
        var wire = new Wire();
        await using var host = new Host(options, f.Actor.Id, wire);
        await MakeConflict(host, fact);

        // Distinct markers make leakage of an earlier explanation into a new request detectable.
        const string first = "  PRIVATE_PREVIOUS_ATTEMPT 🧭\r\nAlice owns delivery in 2020.  ";
        const string current = "  CURRENT_ONLY_EXPLANATION\r\nThe same scope remains uncertain.  ";
        wire.Kind = "Clarification";
        wire.Quote = "Alice owns delivery in 2020.";
        var changed = await Ok(await host.Post(fact, first));
        var boundary = wire.Requests.Count;
        var noop = await Ok(await host.Post(fact, current));
        Assert.True(changed.GetProperty("changed").GetBoolean());
        Assert.False(noop.GetProperty("changed").GetBoolean());
        foreach (var field in new[] { "factId", "factVersion", "revisionId", "timelineRevision" })
            Assert.Equal(changed.GetProperty(field).ToString(), noop.GetProperty(field).ToString());

        Assert.Equal(fact.Id, noop.GetProperty("factId").GetGuid());

        var fresh = wire.Requests.Skip(boundary).ToArray();
        Assert.Equal(3, fresh.Length);
        Assert.DoesNotContain("PRIVATE_PREVIOUS_ATTEMPT", string.Join("\n", fresh.Select(x => x.ToJsonString())));
        Assert.DoesNotContain("priorExplanations", string.Join("\n", fresh.Select(x => x.ToJsonString())));
        var regeneration = JsonNode.Parse(fresh[0]["messages"]![1]!["content"]!.GetValue<string>())!;
        Assert.Equal(current, regeneration["explanation"]!.GetValue<string>());
        Assert.Equal(f.Entry.Content, regeneration["source"]!["content"]!.GetValue<string>());
        var reconciliation = JsonNode.Parse(fresh[1]["messages"]![1]!["content"]!.GetValue<string>())!;
        Assert.Null(reconciliation["explanation"]);
        Assert.Null(reconciliation["effectiveAccepted"]);
        Assert.Equal(wire.Claim, reconciliation["candidate"]!["claim"]!.GetValue<string>());

        wire.State = "Accepted";
        wire.Invalidate = true;
        var accepted = await Ok(await host.Post(fact, "Resolve this exact current fact."));
        Assert.Equal("Accepted", accepted.GetProperty("status").GetString());
        Assert.Equal(fact.Id, accepted.GetProperty("factId").GetGuid());
        await AssertAccepted(options, fact, first, current, host);
    }
}
