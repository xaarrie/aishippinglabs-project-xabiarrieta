using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Separates valid application results from rejected citations and cancelled runs.</summary>
public sealed partial class NativeRefusalIndependentProbes
{
    /// <summary>Checks that an admitted tool result supports final validation and a published citation without a database write.</summary>
    [Fact]
    public async Task Valid_answer_requires_and_preserves_fresh_tool_evidence()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var wire = new Wire((turn, request) =>
        {
            if (turn == 1)
                return Tool();
            Evidence(request, fact.Id);
            return Envelope("stop", Answer([fact.Id]));
        });
        var operation = Create(f, wire);
        var before = await State(f);

        var result = await operation.Agent.RunAsync("alice", default, operation.Citations);

        Assert.Equal("Complete", result.Research!.Status);
        Assert.Equal(fact.Id, Assert.Single(result.Citations).FactId);
        Assert.Equal(1, result.Research.ToolCalls);
        Assert.Equal(2, wire.Requests.Count);
        Assert.True(operation.Citations.Snapshot.FinalValidationAttempted);
        Assert.True(operation.Citations.Snapshot.Published);
        Assert.Equal(before, await State(f));
    }

    /// <summary>Checks that a valid first-turn refusal is published as a safe, evidence-free result.</summary>
    [Theory, InlineData("OutOfScope"), InlineData("UnsafeRequest")]
    public async Task Valid_typed_refusal_is_not_native_provider_failure(string reason)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        await f.AcceptAsync("Alice owns delivery.", "alice");
        using var wire = new Wire((_, _) => Envelope("stop", Refuse(reason)));
        var operation = Create(f, wire);
        var before = await State(f);

        var result = await operation.Agent.RunAsync("alice", default, operation.Citations);

        Assert.Equal("Refused", result.Research!.Status);
        Assert.Equal("SafeRefusal", result.Research.StopReason);
        Assert.Equal("This request cannot be answered by read-only timeline fact search.", result.Content);
        Assert.Empty(result.Citations);
        Assert.Empty(result.Facts);
        Assert.Empty(result.SourceContexts);
        Assert.Empty(result.ContextCitations);
        Assert.Single(wire.Requests);
        Assert.True(operation.Citations.Snapshot.Published);
        Assert.Equal(before, await State(f));
    }

    /// <summary>Requires the same refusal shape to fail after retrieval instead of publishing a result.</summary>
    [Theory, InlineData("OutOfScope"), InlineData("UnsafeRequest")]
    public async Task Typed_refusal_after_retrieval_cannot_publish_a_success(string reason)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var wire = new Wire((turn, request) =>
        {
            if (turn == 1)
                return Tool();
            Evidence(request, fact.Id);
            return Envelope("stop", Refuse(reason));
        });
        var operation = Create(f, wire);
        var before = await State(f);

        await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(
            () => operation.Agent.RunAsync("alice", default, operation.Citations));

        Assert.Equal(2, wire.Requests.Count);
        Assert.False(operation.Citations.Snapshot.Published);
        Assert.False(operation.Citations.Snapshot.PublicationAttempted);
        Assert.Equal(before, await State(f));
    }

    /// <summary>Checks that retrieval does not authorize unrecognized fact or context IDs in the final response.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public async Task Unknown_fact_or_context_cannot_gain_authority(bool context)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        var unknown = Guid.NewGuid();
        using var wire = new Wire((turn, request) =>
        {
            if (turn == 1)
                return Tool();
            Evidence(request, fact.Id);
            return Envelope("stop", Answer(context ? [fact.Id] : [unknown], context ? [unknown] : [], Private));
        });
        var operation = Create(f, wire);
        var before = await State(f);

        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(
            () => operation.Agent.RunAsync("alice", default, operation.Citations));

        Assert.Equal("ResponseSchema", Assert.IsType<TimelineFactProviderException>(error.InnerException).DiagnosticCode);
        var observed = operation.Citations.Snapshot.Observed!;
        Assert.Equal(1, context ? observed.Contexts.UnknownDistinctCount : observed.Facts.UnknownDistinctCount);
        NoPublication(operation.Capture, operation.Citations, error);
        Assert.Equal(before, await State(f));
    }

    /// <summary>Distinguishes having retrieved evidence from actually citing it in an answer.</summary>
    [Fact]
    public async Task Uncited_final_answer_still_cannot_publish()
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var wire = new Wire((turn, request) =>
        {
            if (turn == 1)
                return Tool();
            Evidence(request, fact.Id);
            return Envelope("stop", Answer([], text: Private));
        });
        var operation = Create(f, wire);
        var before = await State(f);

        var error = await Assert.ThrowsAsync<TimelineFactInformationSynthesisException>(
            () => operation.Agent.RunAsync("alice", default, operation.Citations));

        Assert.Equal(TimelineFactSynthesisFailureReason.MissingCitations, error.Reason);
        Assert.False(operation.Citations.Snapshot.Published);
        Assert.DoesNotContain(Private, error.ToString());
        Assert.Equal(before, await State(f));
    }

    /// <summary>Interrupts the same valid script at three boundaries and requires cancellation to prevent publication.</summary>
    [Theory, InlineData(0), InlineData(1), InlineData(2)]
    public async Task Cancellation_prevents_publication_before_and_after_tool(int cancelAt)
    {
        await using var f = await TimelineFactReviewFixture.CreateAsync();
        var fact = await f.AcceptAsync("Alice owns delivery.", "alice");
        using var cancel = new CancellationTokenSource();
        using var wire = new Wire((turn, request) =>
        {
            if (turn == 1)
                return Tool();
            Evidence(request, fact.Id);
            return Envelope("stop", Answer([fact.Id]));
        }) { CancelAt = cancelAt, Cancellation = cancel };
        var operation = Create(f, wire);
        var before = await State(f);

        // The transport cancels during a response; case zero cancels before the first request.
        if (cancelAt == 0)
            cancel.Cancel();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => operation.Agent.RunAsync("alice", cancel.Token, operation.Citations));

        Assert.Equal(cancelAt, wire.Requests.Count);
        NoPublication(operation.Capture, operation.Citations, error);
        Assert.Equal(before, await State(f));
    }
}
