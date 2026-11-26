using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProspectiveReceipt = ProjectTimeline.BusinessLogic.Agents.TimelineFactGuidedToolConversation.ProspectiveTransitionReceipt;
using CoverageReceipt = ProjectTimeline.BusinessLogic.Agents.TimelineFactGuidedToolConversation.ActivePairCoverageReceipt;
using CandidateFrame = ProjectTimeline.BusinessLogic.Agents.TimelineFactGuidedToolConversation.CandidateEvidenceFrame;
using OutcomeReceipt = ProjectTimeline.BusinessLogic.Agents.TimelineFactGuidedToolConversation.CandidateOutcomeReceipt;
using ProjectTimeline.DataAccessLogic;
using Xunit;

namespace ProjectTimeline.Tests;

/// <summary>Tests guided review authority from original capture through native proof, decision, and publication.</summary>
public sealed class TimelineFactGuidedOwnedInputTests
{
    /// <summary>Checks that ownership handoff retains the original capture and registered baseline across metadata variants.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Handoff_retains_original_and_registered_baseline_references(int metadata)
    {
        await using var f = await Fixture.CreateAsync(metadata);
        var before = f.Progress();
        var input = await f.CreateOwnedAsync();
        Assert.Same(f.Original, input.Original);
        Assert.Same(f.Pin.View.Anchor.Baseline, input.Baseline);
        Assert.Same(f.Pin, input.OwnedPin);
        Assert.Equal(f.Caller, input.OwnedCaller);
        Assert.Equal(f.Original.Generation!.Candidates.Select(x => x.Id), input.Baseline.AdditionIds);
        Assert.Equal(metadata == 0, input.Baseline.Identity.InputJson is null);
        Assert.Equal(metadata != 2, input.Baseline.Identity.SupportJson is null);
        Assert.Equal(metadata == 0, input.Baseline.Identity.EffectiveInputFingerprint is null);
        foreach (var id in input.Baseline.CandidateIds)
        {
            var candidate = f.Original.Generation.Candidates.Single(x => x.Id == id.AdditionId);
            Assert.Equal(candidate.Candidate, input.Select(id).Candidate);
            Assert.Equal(TimelineFactReviewCurrentSource.Select(f.Original, [candidate]), input.Select(id).Passages);
        }
        var allowed = new[] { typeof(TimelineFactReviewSnapshot), typeof(TimelineFactGuidedBaseline),
            typeof(TimelineFactGuidedSessionStore.CurrentViewPin), typeof(TimelineFactGuidedCaller) };
        Assert.All(typeof(TimelineFactGuidedReviewInput).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
            field => Assert.Contains(field.FieldType, allowed));
        f.AssertUnchanged(before);
    }

    /// <summary>Rejects owned input creation from foreign bindings or operations.</summary>
    [Theory]
    [InlineData("store")]
    [InlineData("owner")]
    [InlineData("scope")]
    [InlineData("constructed")]
    [InlineData("replaced")]
    [InlineData("legacy")]
    [InlineData("caller-owner")]
    [InlineData("caller-scope")]
    public async Task Foreign_ownership_or_operation_cannot_mint_input(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var foreign = new TimelineFactGuidedSessionStore(4, TimeSpan.FromHours(1));
        using var forged = new TimelineFactGuidedOperation(f.Handle.Id, f.Operation.Version, f.Operation.Candidate, default, default);
        var baseline = change switch
        {
            "owner" => new TimelineFactGuidedBaseline(f.Baseline.Identity with { OwnerId = Guid.NewGuid() }, f.Baseline.AdditionIds),
            "scope" => new TimelineFactGuidedBaseline(f.Baseline.Identity with { Scope = f.Seed.Scope with { EntryId = Guid.NewGuid() } }, f.Baseline.AdditionIds),
            _ => f.Baseline
        };
        if (change == "replaced") f.Operation.Dispose();
        var handle = change == "legacy" ? f.Store.Register(f.Baseline) : f.Handle;
        using var alternate = change is "replaced" or "legacy"
            ? f.Store.ReserveOperation(handle, f.Baseline, f.Operation.Version, f.Operation.Candidate) : null;
        if (change == "caller-owner") f.Caller = f.Caller with { ActorId = Guid.NewGuid() };
        if (change == "caller-scope") f.Caller = f.Caller with { Scope = f.Seed.Scope with { EntryId = Guid.NewGuid() } };
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => TimelineFactGuidedReviewInput.CreateOwnedAsync(
            change == "store" ? foreign : f.Store, handle, baseline,
            change == "constructed" ? forged : alternate ?? f.Operation, f.Pin, () => f.Caller, f.Fresh));
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString());
        Assert.Empty(f.Opened);
        f.AssertUnchanged(before);
    }

    /// <summary>Checks that an equal-value recapture does not replace the exact root retained by the store.</summary>
    [Fact]
    public async Task Equal_valued_genuine_recapture_cannot_replace_the_registered_root()
    {
        await using var f = await Fixture.CreateAsync();
        await using var db = f.Open();
        var recaptured = await TimelineFactReviewSnapshot.CaptureAsync(db, new(db, f.Seed.Scope, f.Caller.ActorId, false));
        Assert.NotSame(f.Original, recaptured);
        var other = f.Store.RegisterCaptured(recaptured, f.Caller.ActorId);
        using var operation = f.Store.ReserveOperation(other, f.Baseline, 0, f.Operation.Candidate)!;
        var pin = f.Store.AcquireCurrentView(other, f.Baseline, operation)!;
        Assert.True(f.Baseline.Matches(pin.View.Anchor.Baseline));
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => TimelineFactGuidedReviewInput.CreateOwnedAsync(
            f.Store, f.Handle, f.Baseline, f.Operation, pin, () => f.Caller, f.Fresh));
        var input = await TimelineFactGuidedReviewInput.CreateOwnedAsync(f.Store, other, f.Baseline, operation, pin, () => f.Caller, f.Fresh);
        Assert.Same(recaptured, input.Original);
        Assert.Same(pin.View.Anchor.Baseline, input.Baseline);
        Assert.NotSame(f.Baseline, input.Baseline);
        await db.DisposeAsync();
        f.AssertUnchanged(before);
    }

    /// <summary>Retires authority during asynchronous context acquisition and requires the acquired context to be disposed.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("cancel")]
    [InlineData("replace")]
    [InlineData("caller-cancel")]
    public async Task Retirement_across_real_context_acquisition_await_disposes_context(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var caller = new CancellationTokenSource();
        var acquired = new TaskCompletionSource<ProjectTimelineDbContext>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = f.CreateOwnedAsync(_ => acquired.Task, caller.Token);
        Assert.False(pending.IsCompleted);
        if (change == "cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        else if (change == "caller-cancel") caller.Cancel();
        else f.Operation.Dispose();
        using var replacement = change == "replace"
            ? f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate) : null;
        if (change == "replace") Assert.NotNull(replacement);
        var before = f.Progress();
        acquired.SetResult(f.Open());
        var error = await Record.ExceptionAsync(async () => await pending);
        Assert.True(error is OperationCanceledException or TimelineFactConflictException, error?.ToString());
        f.AssertUnchanged(before);
    }

    /// <summary>Introduces late pin or caller drift at real original materialization and checks that ownership is not issued.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("actor")]
    [InlineData("scope")]
    [InlineData("admin")]
    public async Task Actual_original_revalidation_hook_rejects_late_pin_or_caller_drift(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var fired = 0;
        var expected = f.Progress();
        f.Hook.Once = () =>
        {
            fired++;
            if (change == "retire") Assert.True(f.Operation.TryComplete()); // Does not cancel its lifetime.
            else f.Caller = change switch
            {
                "actor" => f.Caller with { ActorId = Guid.NewGuid() },
                "scope" => f.Caller with { Scope = f.Seed.Scope with { EntryId = Guid.NewGuid() } },
                _ => f.Caller with { Administrator = true }
            };
            expected = f.Progress();
        };
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => f.CreateOwnedAsync());
        Assert.Equal(1, fired);
        f.AssertUnchanged(expected);
    }

    /// <summary>Rejects changed stored source or caller permission when handing off the original input.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Original_source_or_current_permission_changes_fail(bool permission)
    {
        await using var f = await Fixture.CreateAsync();
        await using var mutation = f.Seed.Unguarded();
        if (permission) (await mutation.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
        else (await mutation.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
        await mutation.SaveChangesAsync(); // Explicit fixture mutation, not handoff execution.
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => f.CreateOwnedAsync());
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException, error?.ToString());
        f.AssertUnchanged(before);
    }

    /// <summary>Checks repeatable, read-only access to both owned and legacy native completions.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Native_owned_and_legacy_completions_support_pure_repeated_readback(bool owned)
    {
        await using var f = await Fixture.CreateAsync();
        TimelineFactGuidedReviewInput input;
        await using (var db = f.Open())
            input = owned ? await f.CreateOwnedAsync() : await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Caller.Scope, f.Caller.ActorId, false);
        var handle = owned ? f.Handle : f.Store.Register(input.Baseline);
        using var legacyOperation = owned ? null : f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0]);
        using var native = new Native(f, input, handle: handle, operation: legacyOperation);
        native.Provider.WithTool = true;
        var before = f.Progress();
        var otherBefore = JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline));
        var completion = await native.RunAsync();
        Assert.Equal("read_current_source", Assert.Single(completion.RetainedEvidence).Tool);
        for (var repeat = 0; repeat < 2; repeat++) Assert.Same(completion, await native.ReadAsync(completion));
        Assert.Equal(1, native.Factories);
        Assert.Equal(2, native.Provider.Requests);
        Assert.Null(native.Conversation.Failure);
        Assert.Equal(otherBefore, JsonSerializer.Serialize(f.Store.GetProgress(handle, input.Baseline)));
        f.AssertUnchanged(before);
    }

    /// <summary>Requires a valid owned binding before constructing the native provider.</summary>
    [Theory]
    [InlineData("prepared")]
    [InlineData("equal-data")]
    [InlineData("sibling")]
    [InlineData("operation")]
    [InlineData("admin")]
    public async Task Native_owned_mismatch_is_rejected_before_provider_construction(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        var view = f.Pin.View;
        var predecessor = change switch
        {
            "prepared" => view.Prepare(view.Anchor, view.Identity, [], [], []).Next,
            "equal-data" => TimelineFactGuidedEffectiveState.Empty(view.Anchor),
            "sibling" => TimelineFactGuidedEffectiveState.Empty(new(f.Handle.Id, input.Baseline, input.Original.Facts)),
            _ => view
        };
        // These share the old baseline/session/facts checks; only exact owned view binding rejects them.
        Assert.Same(input.Baseline, predecessor.Anchor.Baseline);
        Assert.Equal(input.Original.Facts, predecessor.Anchor.OriginalFacts);
        if (change == "operation") f.Operation.Dispose();
        using var replacement = change == "operation"
            ? f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate) : null;
        if (change == "operation") Assert.NotNull(replacement);
        if (change == "admin") f.Caller = f.Caller with { Administrator = true };
        using var native = new Native(f, input, predecessor, replacement);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.RunAsync());
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(0, native.Factories);
        Assert.Equal(0, native.Provider.Requests);
        Assert.Same(error, await Record.ExceptionAsync(() => native.RunAsync()));
        f.AssertUnchanged(before);
    }

    /// <summary>Changes authority while native HTTP is suspended and checks that the late result and subsequent reuse fail.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("cancel")]
    [InlineData("replace")]
    [InlineData("admin")]
    [InlineData("actor")]
    [InlineData("scope")]
    public async Task Native_suspended_HTTP_retirement_blocks_completion_and_stays_poisoned(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        native.Provider.Pause = true;
        var pending = native.RunAsync();
        string? expected = null;
        TimelineFactGuidedOperation? replacement = null;
        try
        {
            await native.Provider.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
            if (change == "cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
            else if (change == "retire") Assert.True(f.Operation.TryComplete());
            else if (change == "replace")
            {
                f.Operation.Dispose();
                replacement = f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate);
                Assert.NotNull(replacement);
            }
            else f.Caller = change switch
            {
                "actor" => f.Caller with { ActorId = Guid.NewGuid() },
                "scope" => f.Caller with { Scope = f.Caller.Scope with { EntryId = Guid.NewGuid() } },
                _ => f.Caller with { Administrator = true }
            };
            expected = f.Progress();
        }
        finally { native.Provider.Release.TrySetResult(); }
        try
        {
            var error = await Record.ExceptionAsync(async () => await pending);
            Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
            Assert.Same(error, native.Conversation.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => native.ReadAsync(null!)));
            Assert.Same(error, await Record.ExceptionAsync(() => native.RunAsync()));
            Assert.Equal(1, native.Factories);
            Assert.Equal(1, native.Provider.Requests);
            f.AssertUnchanged(expected!);
        }
        finally { replacement?.Dispose(); }
    }

    /// <summary>Revokes readback when revalidation detects original authority drift after completion.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("admin")]
    public async Task Native_issued_completion_revalidation_hook_revokes_readback(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var completion = await native.RunAsync();
        Assert.Same(completion, await native.ReadAsync(completion));
        var fired = 0;
        var expected = f.Progress();
        f.Hook.Once = () =>
        {
            fired++;
            if (change == "retire") Assert.True(f.Operation.TryComplete()); // Lifetime token remains uncancelled.
            else f.Caller = f.Caller with { Administrator = true };
            expected = f.Progress();
        };
        var error = await Record.ExceptionAsync(() => native.ReadAsync(completion));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(1, fired);
        Assert.Same(error, await Record.ExceptionAsync(() => native.ReadAsync(completion)));
        Assert.Same(error, await Record.ExceptionAsync(() => native.RunAsync()));
        Assert.Equal(1, native.Factories);
        Assert.Equal(1, native.Provider.Requests);
        f.AssertUnchanged(expected);
    }

    /// <summary>Requires the exact owned input and completion issued by the native execution for readback.</summary>
    [Theory]
    [InlineData("clone")]
    [InlineData("input")]
    [InlineData("execution")]
    public async Task Native_readback_requires_exact_owned_input_and_actual_execution(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var native = new Native(f, input);
        using var other = new Native(f, input);
        var before = f.Progress();
        var completion = await native.RunAsync();
        var supplied = change == "clone" ? completion with { } : change == "execution" ? await other.RunAsync() : completion;
        var suppliedInput = change == "input" ? await f.CreateOwnedAsync() : input;
        var error = await Record.ExceptionAsync(() => native.ReadAsync(supplied, suppliedInput));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Same(error, await Record.ExceptionAsync(() => native.ReadAsync(completion)));
        Assert.Equal(1, native.Factories);
        Assert.Equal(1, native.Provider.Requests);
        Assert.Equal(change == "execution" ? 1 : 0, other.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Checks exact provenance and active membership when projecting a nonempty issued response.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Prospective_nonempty_native_response_retains_exact_provenance_and_membership(bool active)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var native = new Native(f, input);
        native.Provider.WithTool = native.Provider.Nonempty = true;
        var before = f.Progress();
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        var output = Assert.Single(response.Outputs);
        var ids = active ? new[] { output.Id } : [];
        var receipt = await native.Conversation.PrepareProspectiveAsync(execution, ids, []);
        Assert.Same(input, receipt.Input);
        Assert.Same(f.Pin.View, receipt.Previous);
        Assert.Same(response, Assert.Single(receipt.Next.Responses));
        Assert.Same(output, Assert.Single(receipt.Next.Catalogue));
        Assert.Equal(ids, receipt.Next.ActiveOutputIds);
        Assert.Empty(receipt.Next.SelectedIntents);
        Assert.Equal(f.Operation.Id, receipt.OperationId);
        Assert.Equal(f.Operation.Version, receipt.OperationVersion);
        Assert.Equal(f.Operation.Candidate, receipt.Candidate);
        Assert.Equal("Prospective native claim.", output.Addition.Claim);
        Assert.Equal("Current", Assert.Single(output.Evidence.NativeOrigins!).Namespace);
        var admission = response.ResolveNativeSource(receipt.Next, receipt.Next.Anchor, output);
        Assert.Equal(execution.UnadmittedResult.GetRawText(), admission.Response.GetRawText());
        Assert.Same(receipt, await native.Conversation.PrepareProspectiveAsync(execution, ids, []));
        Assert.Same(receipt, await native.Conversation.RequireIssuedProspectiveAsync(receipt));
        Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, f.Operation)!.View);
        Assert.Empty(receipt.Previous.Responses);
        Assert.Equal(1, native.Factories);
        Assert.Equal(2, native.Provider.Requests);
        Assert.All(typeof(ProspectiveReceipt).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), c => Assert.True(c.IsPrivate));
        var allowed = new[] { typeof(TimelineFactGuidedReviewInput), typeof(TimelineFactGuidedEffectiveState),
            typeof(Guid), typeof(long), typeof(TimelineFactGuidedCandidateId) };
        Assert.All(typeof(ProspectiveReceipt).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), x => Assert.Contains(x.FieldType, allowed));
        Assert.DoesNotContain(typeof(TimelineFactGuidedToolConversation).GetMethod("PrepareProspectiveAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.GetParameters(),
            p => p.ParameterType == typeof(TimelineFactGuidedPreparedTransition) || p.ParameterType == typeof(TimelineFactGuidedResponse));
        f.AssertUnchanged(before);
    }

    /// <summary>Does not admit structural-only or mixed prefixes as proof of an authentic native response source.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prospective_native_source_gate_rejects_structural_and_mixed_DATA_prefixes(bool mixed)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var execution = await native.RunAsync();
        var genuine = await native.IssueAsync(execution);
        var view = f.Pin.View;
        var structural = TimelineFactGuidedResponse.Issue(view, 4, new() { Additions = [], Invalidations = [], Questions = [], InvalidationAssessments = [] }, [], [], []);
        var before = f.Progress();
        var prepared = view.Prepare(view.Anchor, view.Identity, mixed ? [genuine, structural] : [structural], [], []);
        var clone = prepared with { }; // Deliberate legacy DATA contract remains supported, not a receipt.
        Assert.Same(prepared.Next, clone.Next);
        Assert.Throws<ArgumentException>(() => clone.Next.RequireNativeSources());
        f.AssertUnchanged(before);
    }

    /// <summary>Requires the matching execution and its issued response before creating prospective proof.</summary>
    [Theory]
    [InlineData("unissued")]
    [InlineData("clone")]
    [InlineData("foreign")]
    public async Task Prospective_mintage_requires_this_actual_execution_and_issued_response(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var native = new Native(f, input);
        using var other = new Native(f, input);
        var execution = await native.RunAsync();
        if (change != "unissued") await native.IssueAsync(execution);
        var supplied = change == "clone" ? execution with { } : change == "foreign" ? await other.RunAsync() : execution;
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.PrepareProspectiveAsync(supplied, [], []));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Same(error, await Record.ExceptionAsync(() => native.ReadAsync(execution)));
        Assert.Equal(1, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Requires the prospective result's owner, source, and caller to remain current through issuance.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("replace")]
    [InlineData("cancel")]
    [InlineData("admin")]
    [InlineData("source")]
    [InlineData("permission")]
    public async Task Prospective_stale_owner_source_or_caller_cannot_mint(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var execution = await native.RunAsync();
        await native.IssueAsync(execution);
        if (change is "source" or "permission")
        {
            await using var db = f.Seed.Unguarded();
            if (change == "source") (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
            else (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
            await db.SaveChangesAsync(); // Explicit fixture mutation, outside guarded execution.
        }
        else if (change == "cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        else if (change == "admin") f.Caller = f.Caller with { Administrator = true };
        else f.Operation.Dispose();
        using var replacement = change == "replace" ? f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate) : null;
        if (change == "replace") Assert.NotNull(replacement);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.PrepareProspectiveAsync(execution, [], []));
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
        Assert.Equal(1, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Locates and exercises the final freshness check on both prospective issuance and repeat readback.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prospective_final_mintage_and_readback_revalidation_retirements_are_measured(bool readback)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var execution = await native.RunAsync();
        await native.IssueAsync(execution);
        ProspectiveReceipt? receipt = readback ? await native.Conversation.PrepareProspectiveAsync(execution, [], []) : null;
        var fired = 0;
        var expected = f.Progress();
        void Arm() => f.Hook.Once = () =>
        {
            fired++;
            Assert.True(f.Operation.TryComplete());
            expected = f.Progress();
        };
        IEnumerable<TimelineFactGuidedOutputId> ArmAfterInitialFreshness() { Arm(); yield break; }
        if (readback) Arm();
        var error = await Record.ExceptionAsync(() => readback
            ? native.Conversation.RequireIssuedProspectiveAsync(receipt!)
            : native.Conversation.PrepareProspectiveAsync(execution, ArmAfterInitialFreshness(), []));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(1, fired);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.PrepareProspectiveAsync(execution, [], [])));
        Assert.Equal(1, native.Provider.Requests);
        f.AssertUnchanged(expected);
    }

    /// <summary>Rejects foreign receipts or changed membership instead of rebinding prospective authority.</summary>
    [Fact]
    public async Task Prospective_foreign_receipt_and_changed_membership_do_not_rebind_authority()
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var first = new Native(f, input);
        using var second = new Native(f, input);
        first.Provider.WithTool = first.Provider.Nonempty = true;
        var execution = await first.RunAsync();
        var response = await first.IssueAsync(execution);
        var receipt = await first.Conversation.PrepareProspectiveAsync(execution, response.Outputs.Select(x => x.Id), []);
        var otherExecution = await second.RunAsync();
        await second.IssueAsync(otherExecution);
        await second.Conversation.PrepareProspectiveAsync(otherExecution, [], []);
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => second.Conversation.RequireIssuedProspectiveAsync(receipt));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => first.Conversation.PrepareProspectiveAsync(execution, [], []));
        Assert.Equal(2, first.Provider.Requests);
        Assert.Equal(1, second.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Distinguishes invalid membership data from a failure of the underlying authority.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Prospective_invalid_complete_membership_is_DATA_failure_not_authority(bool selection)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        native.Provider.WithTool = native.Provider.Nonempty = true;
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        var before = f.Progress();
        var active = selection ? response.Outputs.Select(x => x.Id).ToArray() : new[] { new TimelineFactGuidedOutputId(f.Handle.Id, Guid.NewGuid()) };
        var selected = selection ? new[] { new TimelineFactGuidedIntentId(response.Id, 0) } : [];
        var error = await Record.ExceptionAsync(() => native.Conversation.PrepareProspectiveAsync(execution, active, selected));
        Assert.IsType<ArgumentException>(error);
        Assert.Same(error, await Record.ExceptionAsync(() => native.ReadAsync(execution)));
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Distinguishes a legitimate legacy native response from an owned-pin receipt.</summary>
    [Fact]
    public async Task Prospective_genuine_legacy_native_response_is_not_an_owned_pin_receipt()
    {
        await using var f = await Fixture.CreateAsync();
        TimelineFactGuidedReviewInput input;
        await using (var db = f.Open())
            input = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Caller.Scope, f.Caller.ActorId, false);
        var handle = f.Store.Register(input.Baseline);
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, 0, input.Baseline.CandidateIds[0])!;
        using var native = new Native(f, input, operation: operation, handle: handle);
        var execution = await native.RunAsync();
        await native.IssueAsync(execution);
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => native.Conversation.PrepareProspectiveAsync(execution, [], []));
        Assert.Equal(1, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Compares all three output pairs once and reuses the coverage without implying approval.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Coverage_exhausts_real_three_output_pairs_and_caches_without_approval(bool compatible)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider { PauseAt = 1 };
        if (compatible) pair.States = ["Compatible"];
        using var http = new HttpClient(pair);
        var judge = PairJudge(http);
        var before = f.Progress();
        var pending = native.Conversation.CompleteActivePairsAsync(prospective, judge);
        Assert.False(pending.IsCompleted);
        await pair.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var repeated = native.Conversation.CompleteActivePairsAsync(prospective, judge);
        pair.Release.TrySetResult();
        var coverage = await pending;
        Assert.Same(coverage, await repeated);
        Assert.Same(coverage, await native.Conversation.CompleteActivePairsAsync(prospective, judge));
        Assert.Same(coverage, await native.Conversation.RequireIssuedCoverageAsync(coverage));
        Assert.Same(prospective, coverage.Prospective);
        Assert.Equal(prospective.Next.Identity, coverage.SourceView);
        Assert.Equal(new TimelineFactGuidedSemanticWorklist(prospective.Next).Pairs(), pair.Inputs.Select(x =>
            x.GetProperty("pair").Deserialize<TimelineFactGuidedSemanticPair>(JsonSerializerOptions.Web)));
        Assert.Equal(3, pair.Inputs.Count);
        Assert.Equal(compatible ? [] : new[] { "Conflict", "Unresolved" }, coverage.Findings.Select(x => x.State));
        Assert.All(coverage.Findings, x => Assert.Equal(coverage.SourceView, x.Pair.SourceView));
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedPairJudgmentAgent.Judgment>)coverage.Findings).Clear());
        Assert.Equal(new[] { typeof(ProspectiveReceipt), typeof(TimelineFactGuidedPairJudgmentAgent), typeof(CancellationToken) },
            typeof(TimelineFactGuidedToolConversation).GetMethod("CompleteActivePairsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.GetParameters().Select(x => x.ParameterType));
        Assert.All(pair.Inputs, x => Assert.Equal(x.GetProperty("left").GetProperty("claim").GetString(), x.GetProperty("right").GetProperty("claim").GetString()));
        Assert.Equal(3, prospective.Next.Catalogue.Select(x => x.Id).Distinct().Count());
        Assert.Empty(Assert.Single(prospective.Next.Responses).Intents); // No shared Historical target.
        Assert.Equal(1, native.Factories);
        Assert.Equal(2, native.Provider.Requests);
        Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, f.Operation)!.View);
        Assert.All(typeof(CoverageReceipt).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), x => Assert.True(x.IsPrivate));
        var fields = new[] { typeof(ProspectiveReceipt), typeof(IReadOnlyList<TimelineFactGuidedPairJudgmentAgent.Judgment>) };
        Assert.All(typeof(CoverageReceipt).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), x => Assert.Contains(x.FieldType, fields));
        f.AssertUnchanged(before);
    }

    /// <summary>Checks that coverage includes only active identities from genuine native outputs.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Coverage_uses_only_active_membership_of_genuine_native_outputs(int active)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, active);
        var pair = new PairProvider();
        using var http = new HttpClient(pair);
        var before = f.Progress();
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        Assert.Equal(3, prospective.Next.Catalogue.Count);
        Assert.Equal(active, prospective.Next.ActiveOutputs.Count);
        Assert.Equal(active == 2 ? 1 : 0, pair.Inputs.Count);
        Assert.All(coverage.Findings, x =>
        {
            Assert.Contains(x.Pair.Left, prospective.Next.ActiveOutputIds);
            Assert.Contains(x.Pair.Right, prospective.Next.ActiveOutputIds);
        });
        Assert.Same(coverage, await native.Conversation.RequireIssuedCoverageAsync(coverage));
        f.AssertUnchanged(before);
    }

    /// <summary>Abandons pair coverage when a later pair fails or authority drifts while awaiting it.</summary>
    [Theory]
    [InlineData("provider")]
    [InlineData("malformed")]
    [InlineData("cancel")]
    [InlineData("retire")]
    [InlineData("admin")]
    [InlineData("source")]
    [InlineData("permission")]
    public async Task Coverage_second_real_pair_failure_or_await_drift_never_mints_partial_coverage(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider { PauseAt = 2, FailAt = change == "provider" ? 2 : 0, MalformedAt = change == "malformed" ? 2 : 0 };
        using var http = new HttpClient(pair);
        using var caller = new CancellationTokenSource();
        var judge = PairJudge(http);
        var pending = native.Conversation.CompleteActivePairsAsync(prospective, judge, caller.Token);
        Assert.False(pending.IsCompleted);
        string? expected = null;
        try
        {
            await pair.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            if (change == "cancel") caller.Cancel();
            if (change == "retire") Assert.True(f.Operation.TryComplete()); // Non-cancelling retirement.
            if (change == "admin") f.Caller = f.Caller with { Administrator = true };
            if (change is "source" or "permission")
            {
                await using var db = f.Seed.Unguarded();
                if (change == "source") (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
                else (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
                await db.SaveChangesAsync(); // Explicit fixture mutation, not coverage execution.
            }
            expected = f.Progress();
        }
        finally { pair.Release.TrySetResult(); }
        var error = await Record.ExceptionAsync(async () => await pending);
        Assert.True(error is TimelineFactProviderException or TimelineFactConflictException or OperationCanceledException or UnauthorizedAccessException, error?.ToString());
        Assert.Same(error, native.Conversation.Failure);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.CompleteActivePairsAsync(prospective, judge)));
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCoverageAsync(null!)));
        Assert.Equal(2, pair.Inputs.Count); // First Conflict did not short-circuit the batch.
        Assert.Equal(1, native.Factories);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(expected!);
    }

    /// <summary>Checks the final freshness fence after every pair succeeds but before coverage is issued.</summary>
    [Fact]
    public async Task Coverage_final_batch_materialization_fence_blocks_mintage_after_all_pairs()
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider();
        using var http = new HttpClient(pair);
        var fired = 0;
        var opens = 0;
        var expected = f.Progress();
        pair.BeforeReply = number =>
        {
            if (number != 3) return;
            f.OnOpen = _ =>
            {
                // Cached Original issuance opens two post-pair scopes, then the final batch scope.
                if (++opens != 3) return;
                f.Hook.Once = () =>
                {
                    fired++;
                    Assert.True(f.Operation.TryComplete());
                    expected = f.Progress();
                };
            };
        };
        var error = await Record.ExceptionAsync(() => native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http)));
        f.OnOpen = null;
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(1, fired);
        Assert.Equal(3, opens);
        Assert.Equal(3, pair.Inputs.Count);
        f.AssertUnchanged(expected);
    }

    /// <summary>Revalidates the original on readback and revokes cached coverage when it is stale.</summary>
    [Fact]
    public async Task Coverage_readback_revalidates_actual_original_and_revokes_cached_coverage()
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider();
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        var fired = 0;
        var expected = f.Progress();
        f.Hook.Once = () =>
        {
            fired++;
            Assert.True(f.Operation.TryComplete());
            expected = f.Progress();
        };
        var error = await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCoverageAsync(coverage));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(1, fired);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCoverageAsync(coverage)));
        Assert.Equal(3, pair.Inputs.Count);
        f.AssertUnchanged(expected);
    }

    /// <summary>Rejects missing or foreign private receipts as authority to rebind a view.</summary>
    [Theory]
    [InlineData("missing")]
    [InlineData("prospective")]
    [InlineData("coverage")]
    public async Task Coverage_missing_or_foreign_private_receipts_never_rebind_views(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var first = new Native(f, input);
        using var other = new Native(f, input);
        var prospective = change == "missing" ? null : await CoverageViewAsync(first, 3);
        var foreign = await CoverageViewAsync(other, 3);
        var pair = new PairProvider();
        using var http = new HttpClient(pair);
        var judge = PairJudge(http);
        var before = f.Progress();
        if (change == "coverage")
        {
            await first.Conversation.CompleteActivePairsAsync(prospective!, judge);
            var coverage = await other.Conversation.CompleteActivePairsAsync(foreign, judge);
            Assert.NotEqual(prospective!.Next.Identity, foreign.Next.Identity);
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => first.Conversation.RequireIssuedCoverageAsync(coverage));
        }
        else await Assert.ThrowsAsync<TimelineFactConflictException>(() => first.Conversation.CompleteActivePairsAsync(change == "missing" ? null! : foreign, judge));
        Assert.Equal(change == "coverage" ? 6 : 0, pair.Inputs.Count);
        f.AssertUnchanged(before);
    }

    // B1 frame tests: real native/coverage setup, but no candidate-decision execution.
    /// <summary>Freezes literals and the complete structural plan without treating the frame as semantic approval.</summary>
    [Theory]
    [InlineData(3, true)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    public async Task Candidate_frame_freezes_owned_literals_and_full_plan_without_semantic_authority(int outputs, bool compatible)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var native = new Native(f, input);
        native.Provider.WithTool = native.Provider.Nonempty = true;
        native.Provider.OutputCount = outputs;
        native.Provider.Questions = [new("  Duplicate?\r\n🧭", " first reason "), new("  Duplicate?\r\n🧭", "second reason")];
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        var prospective = await native.Conversation.PrepareProspectiveAsync(execution, response.Outputs.Select(x => x.Id), []);
        var pair = new PairProvider();
        if (compatible) pair.States = ["Compatible"];
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        var before = f.Progress();
        var frame = await native.Conversation.PrepareCandidateFrameAsync(coverage);
        Assert.Same(coverage, frame.Coverage);
        Assert.Equal(response.Id, frame.ResponseId);
        Assert.Equal(f.Operation.Candidate, frame.Candidate);
        Assert.Equal(prospective.Next.Identity, frame.View);
        var evidence = TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence);
        Assert.Equal(f.Original.Source.Title, evidence.GetProperty("original").GetProperty("source").GetProperty("title").GetString());
        Assert.Equal(f.Original.Source.Content, evidence.GetProperty("original").GetProperty("source").GetProperty("content").GetString());
        if (outputs > 0)
        {
            var source = TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(response, prospective.Next);
            Assert.True(JsonElement.DeepEquals(source.OriginalEvidence, evidence.GetProperty("nativeResponses")[0].GetProperty("originalEvidence")));
            Assert.True(JsonElement.DeepEquals(source.RetainedEvidence, evidence.GetProperty("nativeResponses")[0].GetProperty("retainedEvidence")));
        }
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(input.Select(f.Operation.Candidate), JsonSerializerOptions.Web), evidence.GetProperty("selection")));
        Assert.True(JsonElement.DeepEquals(execution.UnadmittedResult, evidence.GetProperty("nativeResponses")[0].GetProperty("parsedResponse")));
        Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(execution.RetainedEvidence, JsonSerializerOptions.Web), evidence.GetProperty("executionEvidence")));
        Assert.Equal(outputs, evidence.GetProperty("nativeResponses")[0].GetProperty("outputs").GetArrayLength());
        Assert.Equal(compatible ? 0 : 2, evidence.GetProperty("findings").GetArrayLength());
        Assert.NotEmpty(evidence.GetProperty("historicalClaims").GetProperty("original").EnumerateArray());
        Assert.Equal(JsonValueKind.Array, evidence.GetProperty("guidedAnswers").ValueKind);
        Assert.DoesNotContain(f.Handle.Capability, evidence.GetRawText());
        Assert.False(evidence.TryGetProperty("operation", out _));
        Assert.Equal(native.Provider.Questions, frame.NativeQuestions);
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedWireQuestion>)frame.NativeQuestions).Clear());
        Assert.Same(frame, await native.Conversation.PrepareCandidateFrameAsync(coverage));
        Assert.Same(frame, await native.Conversation.RequireIssuedCandidateFrameAsync(frame));
        if (outputs == 0)
            Assert.Same(response.ResolveNativeSource(prospective.Next, prospective.Next.Anchor),
                TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(response, prospective.Next));
        Assert.All(frame.GetType().GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), c => Assert.True(c.IsPrivate));
        var allowed = new[] { typeof(CoverageReceipt), typeof(Guid), typeof(JsonElement), typeof(Lazy<JsonElement>), typeof(IReadOnlyList<TimelineFactGuidedWireQuestion>) };
        var fields = frame.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.All(fields, x => Assert.Contains(x.FieldType, allowed));
        var historical = Assert.Single(fields, x => x.Name == "historicalEvidence");
        Assert.True(historical.IsPrivate); Assert.True(historical.IsInitOnly);
        Assert.True(JsonElement.DeepEquals(evidence, TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence)));
        Assert.Equal(outputs == 3 ? 3 : 0, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        Assert.Equal(1, native.Factories);
        Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, f.Operation)!.View);
        f.AssertUnchanged(before);
    }

    /// <summary>Distinguishes complete structural plan data from decision or publication authority.</summary>
    [Theory]
    [InlineData("complete")]
    [InlineData("inactive")]
    [InlineData("old-drop")]
    [InlineData("old-selection")]
    [InlineData("unapplied")]
    [InlineData("foreign-selected")]
    [InlineData("target-active")]
    [InlineData("foreign-output")]
    public void Candidate_frame_full_plan_predicate_is_DATA_only(string change)
    {
        // Typed Virtual DATA, not a forged native receipt or Historical ID/fingerprint conversion.
        var session = Guid.NewGuid();
        var keep = new TimelineFactGuidedOutputId(session, Guid.NewGuid());
        var target = new TimelineFactGuidedOutputId(session, Guid.NewGuid());
        var added = new TimelineFactGuidedOutputId(session, Guid.NewGuid());
        var oldSelection = new TimelineFactGuidedIntentId(Guid.NewGuid(), 0);
        var wire = new TimelineFactGuidedWireTarget("Virtual", null, null, session, target.Value);
        var original = new TimelineFactGuidedIntentOriginal.Native(new(wire, "reason", 0),
            new(wire, 0, "old", "old quote", [], "new", "new quote", "Contradiction", true, "scope", "explanation"), 0);
        var intent = new TimelineFactGuidedIntent(new(Guid.NewGuid(), 0), new TimelineFactGuidedReference.Virtual(target), added, original);
        TimelineFactGuidedOutputId[] active = change switch
        {
            "inactive" => [keep], "old-drop" => [added], "target-active" => [keep, target, added],
            "foreign-output" => [keep, added, new(session, Guid.NewGuid())], _ => [keep, added]
        };
        TimelineFactGuidedIntentId[] selected = change switch
        {
            "old-selection" => [intent.Id], "unapplied" => [oldSelection],
            "foreign-selected" => [oldSelection, new(Guid.NewGuid(), 0)], _ => [oldSelection, intent.Id]
        };
        var error = Record.Exception(() => TimelineFactGuidedToolConversation.RequireFixedFullPlan(
            [keep, target], [oldSelection], [added], [intent], active, selected));
        if (change == "complete") Assert.Null(error);
        else Assert.IsType<TimelineFactConflictException>(error);
    }

    /// <summary>Refuses inactive outputs even when they belong to the owned response.</summary>
    [Fact]
    public async Task Candidate_frame_rejects_owned_inactive_current_outputs()
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 2);
        var pair = new PairProvider { States = ["Compatible"] };
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => native.Conversation.PrepareCandidateFrameAsync(coverage));
        Assert.Single(pair.Inputs);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Checks that frame preparation cannot resume after an ownership boundary fails.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("replace")]
    [InlineData("cancel")]
    [InlineData("caller-cancel")]
    [InlineData("admin")]
    [InlineData("scope")]
    [InlineData("source")]
    [InlineData("permission")]
    public async Task Candidate_frame_owner_drift_is_sticky(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider { States = ["Compatible"] };
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        using var caller = new CancellationTokenSource();
        if (change is "source" or "permission")
        {
            await using var db = f.Seed.Unguarded();
            if (change == "source") (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
            else (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
            await db.SaveChangesAsync(); // Explicit fixture mutation, not frame execution.
        }
        else if (change == "cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        else if (change == "caller-cancel") caller.Cancel();
        else if (change == "admin") f.Caller = f.Caller with { Administrator = true };
        else if (change == "scope") f.Caller = f.Caller with { Scope = f.Caller.Scope with { EntryId = Guid.NewGuid() } };
        else f.Operation.Dispose();
        using var replacement = change == "replace" ? f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate) : null;
        if (change == "replace") Assert.NotNull(replacement);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.PrepareCandidateFrameAsync(coverage, caller.Token));
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateFrameAsync(null!)));
        Assert.Equal(3, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Locates and exercises retirement checks after frame projection and during readback.</summary>
    [Theory]
    [InlineData(false, "retire")]
    [InlineData(true, "retire")]
    [InlineData(false, "caller-cancel")]
    [InlineData(true, "caller-cancel")]
    [InlineData(false, "admin")]
    [InlineData(true, "admin")]
    public async Task Candidate_frame_post_projection_and_readback_fences_measure_retirement(bool readback, string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider { States = ["Compatible"] };
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        var frame = readback ? await native.Conversation.PrepareCandidateFrameAsync(coverage) : null;
        using var caller = new CancellationTokenSource();
        var fired = 0;
        var opens = 0;
        var expected = f.Progress();
        f.OnOpen = _ =>
        {
            if (++opens != (readback ? 2 : 3)) return;
            f.Hook.Once = () =>
            {
                fired++;
                if (change == "retire") Assert.True(f.Operation.TryComplete()); // Lifetime remains uncancelled.
                else if (change == "caller-cancel") caller.Cancel();
                else f.Caller = f.Caller with { Administrator = true };
                expected = f.Progress();
            };
        };
        var error = await Record.ExceptionAsync(() => readback
            ? native.Conversation.RequireIssuedCandidateFrameAsync(frame!, caller.Token)
            : native.Conversation.PrepareCandidateFrameAsync(coverage, caller.Token));
        f.OnOpen = null;
        Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
        Assert.Equal(1, fired);
        Assert.Equal(readback ? 2 : 3, opens);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.PrepareCandidateFrameAsync(coverage)));
        Assert.Equal(3, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(expected);
    }

    /// <summary>Rejects frames built with foreign coverage or other foreign associations.</summary>
    [Theory]
    [InlineData("coverage")]
    [InlineData("frame")]
    [InlineData("missing")]
    public async Task Candidate_frame_foreign_associations_cannot_borrow_owner(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var first = new Native(f, input);
        using var other = new Native(f, input);
        var prospective = await CoverageViewAsync(first, 3);
        var foreign = await CoverageViewAsync(other, 3);
        var pair = new PairProvider { States = ["Compatible"] };
        using var http = new HttpClient(pair);
        var coverage = await first.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        var otherCoverage = await other.Conversation.CompleteActivePairsAsync(foreign, PairJudge(http));
        await first.Conversation.PrepareCandidateFrameAsync(coverage);
        var otherFrame = await other.Conversation.PrepareCandidateFrameAsync(otherCoverage);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => change == "coverage"
            ? first.Conversation.PrepareCandidateFrameAsync(otherCoverage)
            : first.Conversation.RequireIssuedCandidateFrameAsync(change == "frame" ? otherFrame : null!));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Equal(6, pair.Inputs.Count);
        Assert.Equal(2, first.Provider.Requests);
        Assert.Equal(2, other.Provider.Requests);
        f.AssertUnchanged(before);
    }
    // P1 tests sharing as INPUT DATA, never as candidate outcome authority.
    /// <summary>Checks that actual native dispatch retains historical evidence, three outputs, and optional questions.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shared_frame_full_native_dispatch_keeps_history_three_outputs_and_questions(bool questions)
    {
        await using var f = await Fixture.CreateAsync(); // Actual populated Historical baseline, unchanged.
        using var native = new Native(f, await f.CreateOwnedAsync());
        if (questions) native.Provider.Questions = [new("  Duplicate?\r\n🧭", " first reason "), new("  Duplicate?\r\n🧭", "second reason")];
        var prospective = await CoverageViewAsync(native, 3);
        var pair = new PairProvider { States = ["Compatible"] };
        using var pairHttp = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(pairHttp));
        var frame = await native.Conversation.PrepareCandidateFrameAsync(coverage);
        var raw = ExpectedUnsharedFrame(f, coverage);
        Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence).GetRawText());
        Assert.NotEmpty(raw.GetProperty("historicalClaims").GetProperty("original").EnumerateArray());
        Assert.Equal(3, raw.GetProperty("nativeResponses")[0].GetProperty("outputs").GetArrayLength());
        Assert.Equal(3, raw.GetProperty("nativeResponses")[0].GetProperty("parsedResponse").GetProperty("additions").GetArrayLength());
        var values = frame.Evidence.GetProperty("values");
        Assert.Equal(3, values.GetArrayLength());
        Assert.True(JsonElement.DeepEquals(raw.GetProperty("historicalClaims").GetProperty("original"), values[0]));
        Assert.True(JsonElement.DeepEquals(raw.GetProperty("nativeResponses")[0].GetProperty("parsedResponse").GetProperty("additions")[0].GetProperty("origins"), values[1]));
        Assert.True(JsonElement.DeepEquals(raw.GetProperty("executionEvidence")[0].GetProperty("payload"), values[2]));
        var before = f.Progress();
        var frozen = frame.Evidence.GetRawText();
        var provider = new SharedDecisionProvider();
        using var http = new HttpClient(provider);
        var producer = new TimelineFactGuidedCandidateDecisionAgent(new CustomOpenAIClient("fake-offline-credential", http), "gpt-4o-mini");
        var result = await producer.DecideAsync(frame.Candidate, frame.View, frame.ResponseId, frame.Evidence);
        Assert.Equal(1, provider.Calls); // FULL unchanged instructions/schema/native admission reached actual HTTP.
        Assert.True(Encoding.UTF8.GetByteCount(frame.Evidence.GetRawText()) < Encoding.UTF8.GetByteCount(raw.GetRawText()));
        Assert.True(JsonElement.DeepEquals(frame.Evidence, provider.Input.GetProperty("evidence")));
        Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(provider.Input.GetProperty("evidence")).GetRawText());
        Assert.Equal(frame.Candidate, result.Candidate);
        Assert.Equal(frame.View, result.View);
        Assert.Equal(frame.ResponseId, result.ResponseId);
        Assert.Equal(questions ? "Unresolved" : "Resolved", result.Decision); // Supplied-DATA result only.
        Assert.Equal(frame.NativeQuestions.Select(x => (x.Question, x.Reason)), result.Questions.Select(x => (x.Question, x.Reason)));
        Assert.Equal(frozen, frame.Evidence.GetRawText());
        Assert.DoesNotContain(f.Handle.Capability, frozen);
        Assert.Same(frame, await native.Conversation.PrepareCandidateFrameAsync(coverage));
        Assert.Same(frame, await native.Conversation.RequireIssuedCandidateFrameAsync(frame));
        Assert.Equal(3, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, f.Operation)!.View);
        Console.WriteLine($"P1 rawBytes={Encoding.UTF8.GetByteCount(raw.GetRawText())} encodedBytes={Encoding.UTF8.GetByteCount(frozen)} references={frame.Evidence.GetProperty("references").EnumerateObject().Count()}");
        f.AssertUnchanged(before);
    }

    /// <summary>Builds the uncompressed reference frame for exact comparisons with the shared form.</summary>
    private static JsonElement ExpectedUnsharedFrame(Fixture f, CoverageReceipt coverage, TimelineFactGuidedOperation? operation = null)
    {
        var prospective = coverage.Prospective;
        var previous = prospective.Previous;
        var next = prospective.Next;
        var input = prospective.Input;
        var current = next.Responses.Last();
        var admission = current.ResolveNativeSource(next, next.Anchor);
        operation ??= f.Operation;
        var catalogue = f.Store.IssueAnswerCatalogue(f.Handle, f.Baseline, operation.Version, operation.Candidate, operation)!;
        var sources = next.Responses.Select(response =>
        {
            var source = response.ResolveNativeSource(next, next.Anchor);
            return new { response.Id, response.Assignments, response.ParsedResponse, response.Outputs,
                intents = response.Intents.Select(x => new { x.Id, x.Cause, original = (TimelineFactGuidedIntentOriginal.Native)x.Original }),
                source.OriginalEvidence, source.RetainedEvidence };
        });
        return JsonSerializer.SerializeToElement(new
        {
            original = new { input.Baseline.Identity, input.Original.Source, input.Original.Generation, input.Original.Questions, input.Original.Coverage },
            selection = input.Select(prospective.Candidate), prospective.OperationId, prospective.OperationVersion, prospective.Candidate, responseId = current.Id,
            previous = new { previous.Identity, previous.ActiveOutputIds, selectedIntents = previous.SelectedIntents.Select(x => x.Id) },
            next = new { next.Identity, next.ActiveOutputIds, selectedIntents = next.SelectedIntents.Select(x => x.Id) },
            historicalClaims = new { original = input.Original.Facts, previous = previous.ActiveHistory, next = next.ActiveHistory },
            nativeResponses = sources,
            executionEvidence = admission.RetainedEvidence.Deserialize<TimelineFactGuidedRetainedTool[]>(),
            guidedAnswers = catalogue.Entries, findings = coverage.Findings,
            nativeQuestions = TimelineFactGuidedReviewContract.Parse(current.ParsedResponse.GetRawText()).Questions
        }, JsonSerializerOptions.Web);
    }

    /// <summary>Checks lossless sharing of literal markers, pointer-like values, raw numbers, and order.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_frame_codec_preserves_marker_literals_pointers_numbers_and_order(bool repeated)
    {
        using var document = JsonDocument.Parse("""
            {"nativeQuestions":[],"a/b~c":{"origins":[{"$ref":"/values/0","references":{"/frame":0},"huge":9007199254740993,"decimal":1.2300e+04,"zero":-0,"text":"  é / é / 🧭\r\n"}]},
             "a":{"b~c":{"origins":[]}},"marker":{"format":"shared-source-v1","frame":null,"values":[null],"references":{"/":0}},"ordered":[3,null,1,1]}
            """);
        var node = JsonNode.Parse(document.RootElement.GetRawText())!;
        if (repeated) node["a"]!["b~c"]!["origins"] = node["a/b~c"]!["origins"]!.DeepClone();
        var raw = JsonSerializer.SerializeToElement(node, JsonSerializerOptions.Web);
        var encoded = TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw);
        var expanded = TimelineFactGuidedToolConversation.ExpandCandidateFrame(encoded);
        Assert.Equal(raw.GetRawText(), expanded.GetRawText()); // Includes property/array order and raw numeric spellings.
        Assert.Equal(encoded.GetRawText(), TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw).GetRawText());
        Assert.Equal(repeated ? 2 : 0, encoded.GetProperty("references").EnumerateObject().Count());
        if (repeated)
        {
            Assert.Equal(new[] { "/a~1b~0c/origins", "/a/b~0c/origins" }, encoded.GetProperty("references").EnumerateObject().Select(x => x.Name));
            Assert.Equal("/values/0", encoded.GetProperty("references").GetProperty("/a~1b~0c/origins").GetString());
        }
        Assert.Equal("/values/0", expanded.GetProperty("a/b~c").GetProperty("origins")[0].GetProperty("$ref").GetString());
    }

    /// <summary>Keeps the frame plain when shared aliases would not reduce its serialized size.</summary>
    [Fact]
    public void Shared_frame_unprofitable_aliases_keep_a_plain_readable_frame()
    {
        var value = new { origins = new[] { new { literal = new string('x', 80) } } };
        var raw = JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["nativeQuestions"] = Array.Empty<object>(),
            ["a" + new string('p', 250)] = value,
            ["b" + new string('p', 250)] = value
        });
        var encoded = TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw);
        Assert.Empty(encoded.GetProperty("references").EnumerateObject());
        Assert.Empty(encoded.GetProperty("values").EnumerateArray());
        Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(encoded).GetRawText());
    }

    /// <summary>Requires both raw and encoded byte limits to apply even when compression is effective.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shared_frame_both_raw_and_encoded_capture_limits_remain_enforced(bool compressible)
    {
        var value = JsonSerializer.SerializeToElement(new { literal = new string('x', 2000) });
        var raw = compressible ? JsonSerializer.SerializeToElement(new { nativeQuestions = Array.Empty<object>(),
            historicalClaims = new { original = new[] { value }, previous = new[] { value }, next = new[] { value } } })
            : JsonSerializer.SerializeToElement(new { nativeQuestions = Array.Empty<object>(), unique = 7 });
        var options = new TimelineFactReviewOptions();
        var encoded = TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw);
        var rawSize = options.RequireBytes(raw, options.MaximumCaptureBytes);
        var encodedSize = options.RequireBytes(encoded, options.MaximumCaptureBytes);
        Assert.True(compressible ? encodedSize < rawSize : encodedSize > rawSize);
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw,
            options with { MaximumCaptureBytes = compressible ? rawSize - 1 : rawSize }));
    }

    /// <summary>Checks that valid shared data exceeding native admission limits fails before dispatch.</summary>
    [Fact]
    public async Task Shared_frame_oversized_DATA_still_fails_real_native_admission_without_dispatch()
    {
        var raw = JsonSerializer.SerializeToElement(new { nativeQuestions = Array.Empty<object>(), literal = new string('x', 30000) });
        var encoded = TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw);
        var provider = new SharedDecisionProvider();
        using var http = new HttpClient(provider);
        var producer = new TimelineFactGuidedCandidateDecisionAgent(new CustomOpenAIClient("fake-offline-credential", http), "gpt-4o-mini");
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => producer.DecideAsync(new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()),
            new(Guid.NewGuid(), Guid.NewGuid(), 0), Guid.NewGuid(), encoded));
        Assert.Equal(0, provider.Calls);
    }

    /// <summary>Does not authorize resolution when original source delivery never reached the model.</summary>
    [Fact]
    public async Task Owned_decision_rejects_resolution_without_original_source_delivery()
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var provider = new SharedDecisionProvider { Mode = "covered", SkipEvidence = true };
        using var http = new HttpClient(provider);
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http)));
        Assert.Equal(1, provider.Calls);
        f.AssertUnchanged(before);
    }

    /// <summary>Requires the native decision to receive both the current source and any needed native response evidence.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task Owned_decision_rejects_missing_current_and_native_response_delivery(int outputs)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(native, new PairProvider(), outputs);
        var provider = new ScopedDecisionProvider { StopAfterOriginal = true };
        using var http = new HttpClient(provider);
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactProviderException>(() => native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http)));
        Assert.Equal(2, provider.Calls);
        f.AssertUnchanged(before);
    }

    /// <summary>Rejects a foreign frame and checks that the capability exposes no substitute execution delegate.</summary>
    [Fact]
    public async Task Owned_decision_capability_rejects_foreign_frame_and_has_no_delegate_seam()
    {
        await using var first = await Fixture.CreateAsync(covered: true);
        await using var other = await Fixture.CreateAsync(covered: true);
        using var firstNative = new Native(first, await first.CreateOwnedAsync());
        using var otherNative = new Native(other, await other.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(firstNative, new PairProvider(), 0);
        var before = first.Progress();
        var constructors = typeof(TimelineFactGuidedToolConversation.DecisionCapability).GetConstructors(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.True(Assert.Single(constructors).IsPrivate);
        var method = typeof(TimelineFactGuidedCandidateDecisionAgent).GetMethod("DecideOwnedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Equal(new[] { typeof(TimelineFactGuidedToolConversation.DecisionCapability), typeof(CancellationToken) },
            method.GetParameters().Select(x => x.ParameterType));
        await Assert.ThrowsAsync<TimelineFactConflictException>(() =>
            TimelineFactGuidedToolConversation.DecisionCapability.IssueAsync(otherNative.Conversation, frame, default));
        using var http = new HttpClient(new ScopedDecisionProvider());
        await Assert.ThrowsAsync<ArgumentNullException>(() => DecisionJudge(http).DecideOwnedAsync(null!));
        first.AssertUnchanged(before);
        other.AssertUnchanged(other.Progress());
    }

    /// <summary>Reads original evidence through the scoped native tool and checks literal provenance.</summary>
    [Fact]
    public async Task Owned_decision_reads_literal_original_evidence_through_scoped_native_tool()
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var provider = new ScopedDecisionProvider();
        using var http = new HttpClient(provider);
        var outcome = await native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http));
        Assert.True(provider.Offered);
        Assert.Equal(5, provider.Calls);
        Assert.Equal(f.Original.Source.Title, provider.Evidence.GetProperty("source").GetProperty("title").GetString());
        Assert.Equal(f.Original.Source.Content, provider.Evidence.GetProperty("source").GetProperty("content").GetString());
        Assert.Equal("Resolved", outcome.Result.Decision);
        f.AssertUnchanged(f.Progress());
    }

    /// <summary>Rejects malformed or unissued native tool requests rather than admitting their data.</summary>
    [Theory]
    [InlineData("malformed", 1)]
    [InlineData("extra-review", 1)]
    [InlineData("duplicate-field", 1)]
    [InlineData("unknown-section", 1)]
    [InlineData("duplicate-call", 2)]
    [InlineData("oversized-section", 1)]
    [InlineData("compact-before-current", 1)]
    [InlineData("compact-foreign-response", 2)]
    public async Task Owned_decision_rejects_unissued_or_malformed_tool_calls(string attack, int expectedCalls)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var provider = new ScopedDecisionProvider { Attack = attack };
        using var http = new HttpClient(provider);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http)));
        Assert.True(error is TimelineFactProviderException or TimelineFactConflictException, error?.ToString());
        Assert.Equal(expectedCalls, provider.Calls);
        f.AssertUnchanged(before);
    }

    /// <summary>Checks that a source tool result cannot complete a decision after cancellation or expiry.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owned_decision_rejects_tool_result_after_cancel_or_expiry(bool expiry)
    {
        var clock = new AdvanceClock();
        await using var f = await Fixture.CreateAsync(covered: true, clock: clock);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var provider = new ScopedDecisionProvider { BeforeFirstReply = () =>
        {
            if (expiry) clock.Advance();
            else Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        } };
        using var http = new HttpClient(provider);
        var error = await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http)));
        Assert.True(error is TimelineFactProviderException or TimelineFactConflictException or OperationCanceledException, error?.ToString());
        Assert.Equal(1, provider.Calls);
        Assert.Null(f.Store.GetProgress(f.Handle, f.Baseline));
        f.AssertUnchanged(f.Progress());
    }

    /// <summary>Scripts decision replies and original-evidence requests for scoped native decisions.</summary>
    private sealed class ScopedDecisionProvider : HttpMessageHandler
    {
        internal int Calls;
        internal bool Offered;
        internal string Attack = "";
        internal bool StopAfterOriginal;
        internal Action? BeforeFirstReply;
        internal JsonElement Evidence;
        private JsonElement input;
        /// <summary>Reads the actual packet and emits the next scoped evidence or decision turn.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var packet = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = packet.RootElement;
            var messages = root.GetProperty("messages");
            Calls++;
            if (Calls == 1)
            {
                BeforeFirstReply?.Invoke();
                using var payload = JsonDocument.Parse(messages[1].GetProperty("content").GetString()!);
                input = payload.RootElement.Clone();
                Offered = root.TryGetProperty("tools", out var tools) && tools.EnumerateArray().Any(x =>
                    x.GetProperty("function").GetProperty("name").GetString() == "read_decision_evidence");
                if (Offered)
                {
                    var arguments = Attack switch
                    {
                        "malformed" => "{",
                        "extra-review" => JsonSerializer.Serialize(new { section = "original", reviewId = Guid.NewGuid() }),
                        "duplicate-field" => "{\"section\":\"original\",\"section\":\"answers\"}",
                        "unknown-section" => "{\"section\":\"other-review\"}",
                        "oversized-section" => JsonSerializer.Serialize(new { section = new string('x', 130000) }),
                        "compact-before-current" => JsonSerializer.Serialize(new { section = "compact-response:" + input.GetProperty("responseId").GetString() }),
                        "compact-foreign-response" => "{\"section\":\"current\"}",
                        _ => "{\"section\":\"original\"}"
                    };
                    var call = new { id = "scoped-original", type = "function", function = new {
                        name = "read_decision_evidence", arguments } };
                    var turn = new { id = "scoped", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new {
                            role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(turn), Encoding.UTF8, "application/json") };
                }
            }
            else
            {
                var tool = messages.EnumerateArray().Last(x => x.GetProperty("role").GetString() == "tool");
                using var evidence = JsonDocument.Parse(tool.GetProperty("content").GetString()!);
                if (Calls == 2) Evidence = evidence.RootElement.Clone();
                if (Attack == "compact-foreign-response")
                {
                    var call = new { id = "foreign-compact", type = "function", function = new {
                        name = "read_decision_evidence", arguments = JsonSerializer.Serialize(new { section = $"compact-response:{Guid.NewGuid():D}" }) } };
                    var turn = new { id = "foreign", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new {
                            role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(turn), Encoding.UTF8, "application/json") };
                }
                if (Attack == "duplicate-call")
                {
                    var call = new { id = "scoped-original", type = "function", function = new {
                        name = "read_decision_evidence", arguments = "{\"section\":\"original\"}" } };
                    var turn = new { id = "duplicate", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new {
                            role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(turn), Encoding.UTF8, "application/json") };
                }
            }
            var decisionEvidence = input.GetProperty("evidence");
            var supports = decisionEvidence.GetProperty("supportReferences").EnumerateArray().ToArray();
            if (Calls > 1 && !StopAfterOriginal)
            {
                var section = Calls switch
                {
                    2 => "current",
                    3 => "response:" + input.GetProperty("responseId").GetString(),
                    4 when decisionEvidence.GetProperty("zeroEffect").GetBoolean() => supports[0].GetProperty("section").GetString(),
                    _ => null
                };
                if (section is not null)
                {
                    var call = new { id = "scoped-" + Calls, type = "function", function = new {
                        name = "read_decision_evidence", arguments = JsonSerializer.Serialize(new { section }) } };
                    var turn = new { id = "scoped-next", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new {
                            role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(turn), Encoding.UTF8, "application/json") };
                }
            }
            var refs = decisionEvidence.GetProperty("zeroEffect").GetBoolean()
                ? new[] { supports[0].GetProperty("reference").GetString() } : Array.Empty<string?>();
            var reply = JsonSerializer.Serialize(new { inputId = input.GetProperty("inputId").GetString(),
                candidateId = input.GetProperty("candidateId").GetString(), viewId = input.GetProperty("viewId").GetString(),
                responseId = input.GetProperty("responseId").GetString(), decision = "Resolved", supportingRefs = refs,
                rationale = "The candidate is already covered by the original active fact.", questions = Array.Empty<object>() });
            var final = new { id = "scoped", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = reply } } } };
            return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(final), Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Captures native requests and scripts decision traffic for a shared frame.</summary>
    private sealed class SharedDecisionProvider : HttpMessageHandler
    {
        internal int Calls;
        internal int FinalCalls;
        internal int RequestBytes;
        internal int? ReservedCalls;
        internal JsonElement Input;
        internal string Instructions = "";
        internal string Mode = "";
        internal bool Pause;
        internal bool SkipEvidence;
        internal bool CompactResponses;
        internal bool ReplayedNativeCalls;
        internal JsonElement OriginalEvidence;
        internal JsonElement CurrentEvidence;
        internal JsonElement AnswerEvidence;
        internal JsonElement ResponseEvidence;
        internal readonly List<int> ActualRequestBytes = [];
        internal readonly List<long> ActualInputCosts = [];
        internal readonly List<int> ActualReservations = [];
        internal readonly List<string> RequestedSections = [];
        internal readonly Dictionary<string, int> ActualToolReplyBytes = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> ActualToolReplyTexts = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, long> RequestCostsByCall = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> ReplyTextsByCall = new(StringComparer.Ordinal);
        internal Action? BeforeReply;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Captures the emitted request to check sharing and scripts the configured response.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var wire = await request.Content!.ReadAsStringAsync(ct);
            ReplayedNativeCalls |= wire.Contains("owned-current", StringComparison.Ordinal)
                || wire.Contains("owned-discover", StringComparison.Ordinal) || wire.Contains("owned-answers", StringComparison.Ordinal);
            RequestBytes = Encoding.UTF8.GetByteCount(wire);
            ReservedCalls = AgentExecutionBudget.Current?.ProviderCallCount;
            ActualRequestBytes.Add(RequestBytes);
            if (AgentExecutionBudget.Current?.Options.InputBudget?.Counter is TimelineFactReviewRequestCounter counter)
                ActualInputCosts.Add(counter.LastInputCost);
            if (ReservedCalls is { } reserved) ActualReservations.Add(reserved);
            using var packet = JsonDocument.Parse(wire);
            using var payload = JsonDocument.Parse(packet.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            Input = payload.RootElement.Clone();
            Instructions = packet.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            Calls++;
            if (Mode == "provider") { FinalCalls++; return new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") }; }
            var messages = packet.RootElement.GetProperty("messages");
            var hasTool = packet.RootElement.TryGetProperty("tools", out var declarations) && declarations.EnumerateArray().Any(x =>
                x.GetProperty("function").GetProperty("name").GetString() == "read_decision_evidence");
            var evidence = Input.GetProperty("evidence");
            var literals = evidence.GetProperty("nativeQuestions").Deserialize<List<TimelineFactGuidedWireQuestion>>(JsonSerializerOptions.Web)!;
            var unresolved = Mode == "" ? literals.Count != 0 : Mode is "unresolved-extra" or "omit" or "reorder" or "reason" or "dedup";
            var support = Array.Empty<string>();
            if (hasTool && !SkipEvidence)
            {
                var calls = new Dictionary<string, string>(StringComparer.Ordinal);
                var delivered = new List<(string Section, JsonElement Payload)>();
                foreach (var message in messages.EnumerateArray())
                {
                    if (message.GetProperty("role").GetString() == "assistant" && message.TryGetProperty("tool_calls", out var toolCalls))
                        foreach (var call in toolCalls.EnumerateArray())
                        {
                            using var args = JsonDocument.Parse(call.GetProperty("function").GetProperty("arguments").GetString()!);
                            calls.Add(call.GetProperty("id").GetString()!, args.RootElement.GetProperty("section").GetString()!);
                        }
                    if (message.GetProperty("role").GetString() == "tool")
                    {
                        var content = message.GetProperty("content").GetString()!;
                        using var result = JsonDocument.Parse(content);
                        var callId = message.GetProperty("tool_call_id").GetString()!;
                        var returnedSection = calls[callId];
                        if (ReplyTextsByCall.TryGetValue(callId, out var previous)) Assert.Equal(previous, content);
                        else ReplyTextsByCall.Add(callId, content);
                        delivered.Add((returnedSection, result.RootElement.Clone()));
                        ActualToolReplyTexts[returnedSection] = content;
                        ActualToolReplyBytes[returnedSection] = Encoding.UTF8.GetByteCount(content);
                    }
                }
                var source = delivered.FirstOrDefault(x => x.Section == "original");
                if (source.Payload.ValueKind != JsonValueKind.Undefined) OriginalEvidence = source.Payload;
                var current = delivered.FirstOrDefault(x => x.Section == "current");
                if (current.Payload.ValueKind != JsonValueKind.Undefined) CurrentEvidence = current.Payload;
                var combined = delivered.FirstOrDefault(x => x.Section == "base");
                if (combined.Payload.ValueKind != JsonValueKind.Undefined)
                {
                    OriginalEvidence = combined.Payload.GetProperty("original").Clone();
                    CurrentEvidence = TimelineFactGuidedToolConversation.DecisionCapability.ExpandBaseCurrent(combined.Payload, evidence);
                }
                var answers = delivered.FirstOrDefault(x => x.Section == "answers");
                if (answers.Payload.ValueKind != JsonValueKind.Undefined) AnswerEvidence = answers.Payload;
                var responseId = Input.GetProperty("responseId").GetString();
                var response = delivered.FirstOrDefault(x => x.Section == $"response:{responseId}" || x.Section == $"compact-response:{responseId}");
                if (response.Payload.ValueKind != JsonValueKind.Undefined) ResponseEvidence = response.Payload;
                var supportList = evidence.GetProperty("supportReferences").EnumerateArray().ToArray();
                if (!unresolved && evidence.GetProperty("zeroEffect").GetBoolean() && supportList.Length != 0)
                    support = [supportList[0].GetProperty("reference").GetString()!];
                var required = evidence.GetProperty("requiredSections").EnumerateArray().Select(x => x.GetString()!);
                if (CompactResponses) required = required.OrderBy(x => x == "current" ? 0 : x == "answers" ? 1 : x.StartsWith("response:", StringComparison.Ordinal) ? 2 : 3);
                var section = CompactResponses && !delivered.Any(x => x.Section == "base") ? "base"
                    : required.FirstOrDefault(x => !delivered.Any(y => y.Section == x || y.Section == "compact-" + x
                        || y.Section == "base" && x is "original" or "current"));
                if (CompactResponses && section?.StartsWith("response:", StringComparison.Ordinal) == true) section = "compact-" + section;
                var history = evidence.GetProperty("requiredHistory").EnumerateArray().Select(x => x.GetGuid())
                    .Concat(support.Where(x => x.StartsWith("history:", StringComparison.Ordinal)).Select(x => Guid.Parse(x[8..])))
                    .Distinct();
                foreach (var factId in history)
                {
                    if (section is not null) break;
                    var prefix = $"history:{factId:D}:";
                    var pages = delivered.Where(x => x.Section.StartsWith(prefix, StringComparison.Ordinal)).Select(x => x.Payload).ToArray();
                    var count = pages.SelectMany(x => x.GetProperty("passages").EnumerateArray())
                        .Select(x => x.GetProperty("id").GetString()).Distinct(StringComparer.Ordinal).Count();
                    if (pages.Length == 0 || count < pages[0].GetProperty("totalPassages").GetInt32()) section = prefix + count;
                }
                if (section is not null)
                {
                    RequestedSections.Add(section);
                    var callId = "decision-" + Calls;
                    RequestCostsByCall.Add(callId, ActualInputCosts[^1]);
                    var call = new { id = callId, type = "function", function = new {
                        name = "read_decision_evidence", arguments = JsonSerializer.Serialize(new { section }) } };
                    var turn = new { id = "decision-tool", model = "gpt-4o-mini", created = 0,
                        choices = new[] { new { index = 0, finish_reason = "tool_calls", message = new {
                            role = "assistant", content = (string?)null, tool_calls = new[] { call } } } } };
                    return new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(turn), Encoding.UTF8, "application/json") };
                }
            }
            FinalCalls++;
            if (Pause) { Entered.TrySetResult(); await Release.Task; } // Deliberately allow a late native reply.
            BeforeReply?.Invoke();
            if (!unresolved) literals.Clear();
            if (Mode == "omit") literals.RemoveAt(0);
            if (Mode == "reorder") literals.Reverse();
            if (Mode == "reason") literals[0] = literals[0] with { Reason = "rewritten" };
            if (Mode == "dedup") literals = literals.DistinctBy(x => x.Question).ToList();
            if (Mode != "" && unresolved) literals.Add(new("Which scope applies?", "Actual semantic ambiguity."));
            var questions = JsonSerializer.SerializeToElement(literals, JsonSerializerOptions.Web);
            var reply = JsonSerializer.SerializeToNode(new { inputId = Mode == "nonce" ? "wrong" : Input.GetProperty("inputId").GetString(),
                candidateId = Input.GetProperty("candidateId").GetString(), viewId = Input.GetProperty("viewId").GetString(),
                responseId = Input.GetProperty("responseId").GetString(), decision = unresolved ? "Unresolved" : "Resolved",
                rationale = Mode == "covered"
                    ? "The selected Alice delivery claim is already covered by the active original Alice delivery fact; no change is needed."
                    : Mode == "answered" ? "The delivered GUIDED answers explicitly settle the delivery scope; the fixed plan preserves that scope."
                    : "Offline supplied-DATA judgment, not owner permission.", questions })!.AsObject();
            if (hasTool) reply["supportingRefs"] = JsonSerializer.SerializeToNode(support);
            var body = JsonSerializer.Serialize(new { id = "offline-sharing", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = Mode == "malformed" ? "{}" : reply.ToJsonString() } } } });
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
    /// <summary>Checks the retained request sequence and actual decision dispatch count.</summary>
    private static void AssertScopedDecisionProtocol(SharedDecisionProvider provider, int finalCalls)
    {
        Assert.Equal(finalCalls, provider.FinalCalls);
        Assert.Equal(provider.RequestedSections.Count + finalCalls, provider.Calls);
        Assert.Equal(provider.Calls, provider.ActualRequestBytes.Count);
        Assert.Equal(provider.Calls, provider.ActualInputCosts.Count);
        Assert.Equal(provider.Calls, provider.ActualReservations.Count);
        Assert.All(provider.ActualRequestBytes, bytes => Assert.True(bytes > 0));
        Assert.All(provider.ActualInputCosts, cost => Assert.InRange(cost, 0, 121856));
        if (finalCalls > 0 && provider.Mode != "provider")
        {
            foreach (var section in provider.Input.GetProperty("evidence").GetProperty("requiredSections").EnumerateArray().Select(x => x.GetString()!))
                Assert.Contains(provider.RequestedSections, x => x == section || x == "compact-" + section
                    || x == "base" && section is "original" or "current");
            Assert.NotEqual(JsonValueKind.Undefined, provider.OriginalEvidence.ValueKind);
            Assert.NotEqual(JsonValueKind.Undefined, provider.CurrentEvidence.ValueKind);
            Assert.Equal(provider.RequestedSections.Count, provider.RequestCostsByCall.Count);
            Assert.Equal(provider.RequestCostsByCall.Count, provider.ReplyTextsByCall.Count);
            foreach (var (callId, cost) in provider.RequestCostsByCall)
            {
                Assert.True(provider.ReplyTextsByCall.TryGetValue(callId, out var text));
                var available = AgentModelPolicy.InputBudget("gpt-4o-mini").AvailableTokens(TimelineFactReviewOptions.OutputTokens)
                    - TimelineFactReviewOptions.ContinuationReserveUnits - cost;
                Assert.InRange(Encoding.UTF8.GetByteCount(text), 1,
                    Math.Min(new TimelineFactReviewOptions().MaximumToolReplyBytes, Math.Max(0, available / 6)));
            }
        }
        var last = 0;
        foreach (var reservation in provider.ActualReservations)
        {
            Assert.True(reservation == 1 || reservation == last + 1);
            last = reservation;
        }
    }

    // End P1 sharing tests.

    // End B1 frame tests.

    // B2 integrates the encoded P1 frame with actual sealed native execution.
    /// <summary>Checks one native decision per owned operation, exact private bindings, and ordered question prefixes.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    public async Task Owned_decision_executes_once_and_preserves_private_binding_and_question_prefix(bool unresolved, int outputs = 3)
    {
        await using var f = await Fixture.CreateAsync(covered: outputs == 0);
        using var native = new Native(f, await f.CreateOwnedAsync());
        if (unresolved && outputs != 0) native.Provider.Questions = DecisionQuestions();
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair, outputs);
        var provider = new SharedDecisionProvider { Pause = true, CompactResponses = outputs == 3, Mode = unresolved ? "unresolved-extra" : outputs == 0 ? "covered" : "" };
        using var http = new HttpClient(provider);
        var judge = DecisionJudge(http);
        var before = f.Progress();
        var pending = native.Conversation.DecideCandidateAsync(frame, judge);
        Task<OutcomeReceipt>? repeated = null;
        try
        {
            await DecisionEnteredAsync(provider, pending);
            repeated = native.Conversation.DecideCandidateAsync(frame, judge);
            Assert.False(repeated.IsCompleted);
        }
        finally { provider.Release.TrySetResult(); }
        var outcome = await pending;
        Assert.Same(outcome, await repeated!);
        Assert.Same(outcome, await native.Conversation.DecideCandidateAsync(frame, judge));
        Assert.Same(outcome, await native.Conversation.RequireIssuedCandidateOutcomeAsync(outcome));
        Assert.Same(frame, outcome.Frame);
        Assert.Equal(unresolved ? "Unresolved" : "Resolved", outcome.Result.Decision);
        Assert.Equal(frame.Candidate, outcome.Result.Candidate);
        Assert.Equal(frame.View, outcome.Result.View);
        Assert.Equal(frame.ResponseId, outcome.Result.ResponseId);
        var rawFrame = TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence);
        var manifest = outcome.Result.Input.GetProperty("evidence");
        Assert.True(JsonElement.DeepEquals(rawFrame.GetProperty("findings"), manifest.GetProperty("findings")));
        Assert.Equal(frame.NativeQuestions, manifest.GetProperty("nativeQuestions").Deserialize<TimelineFactGuidedWireQuestion[]>(JsonSerializerOptions.Web));
        Assert.Equal(f.Original.Source.Title, provider.OriginalEvidence.GetProperty("source").GetProperty("title").GetString());
        Assert.Equal(f.Original.Source.Content, provider.OriginalEvidence.GetProperty("source").GetProperty("content").GetString());
        var deliveredCurrent = provider.CurrentEvidence.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
        Assert.Equal(frame.Candidate, deliveredCurrent.CandidateId);
        Assert.Equal(frame.Coverage.Prospective.Input.Select(frame.Candidate).Passages, deliveredCurrent.Passages);
        Assert.Contains(frame.ResponseId, manifest.GetProperty("responseIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.True(JsonElement.DeepEquals(provider.Input, outcome.Result.Input));
        Assert.Equal(unresolved ? outputs == 0 ? 1 : 3 : 0, outcome.Result.Questions.Count);
        if (outputs == 0)
        {
            var prospective = frame.Coverage.Prospective;
            var response = Assert.Single(prospective.Next.Responses);
            var source = response.ResolveNativeSource(prospective.Next, prospective.Next.Anchor);
            var raw = rawFrame;
            Assert.Empty(response.Outputs);
            Assert.Empty(response.Intents);
            Assert.Empty(frame.NativeQuestions);
            Assert.Empty(frame.Coverage.Findings); // Still required actual semantic HTTP above.
            Assert.Equal("Alice owns delivery.", prospective.Input.Select(frame.Candidate).Candidate.Claim);
            Assert.Contains(prospective.Next.ActiveHistory, x => x.Claim == "Alice owns delivery.");
            Assert.Equal(f.Original.Source.Content, raw.GetProperty("original").GetProperty("source").GetProperty("content").GetString());
            Assert.True(JsonElement.DeepEquals(source.OriginalEvidence, raw.GetProperty("nativeResponses")[0].GetProperty("originalEvidence")));
            Assert.True(JsonElement.DeepEquals(source.Response, raw.GetProperty("nativeResponses")[0].GetProperty("parsedResponse")));
            Assert.Equal("read_current_source", Assert.Single(source.RetainedEvidence.EnumerateArray()).GetProperty("Tool").GetString());
            Assert.Contains("already covered", provider.Instructions);
            if (!unresolved) Assert.Contains("already covered", outcome.Result.Rationale);
        }
        Assert.Throws<NotSupportedException>(() => ((IList<TimelineFactGuidedCandidateDecisionAgent.Clarification>)outcome.Result.Questions).Clear());
        Assert.Equal(frame.NativeQuestions.Select(x => (x.Question, x.Reason)), outcome.Result.Questions.Take(frame.NativeQuestions.Count).Select(x => (x.Question, x.Reason)));
        if (unresolved) Assert.Equal("Which scope applies?", outcome.Result.Questions[^1].Question);
        Assert.All(typeof(OutcomeReceipt).GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), x => Assert.True(x.IsPrivate));
        Assert.All(typeof(OutcomeReceipt).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), x =>
            Assert.Contains(x.FieldType, new[] { typeof(CandidateFrame), typeof(TimelineFactGuidedCandidateDecisionAgent.Result) }));
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(outputs == 0 ? 0 : 3, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, f.Operation)!.View);
        f.AssertUnchanged(before);
    }

    /// <summary>Rejects invalid verdict or protocol details rather than falling back to clarification.</summary>
    [Theory]
    [InlineData("findings")]
    [InlineData("findings-input-limit")]
    [InlineData("native-questions")]
    [InlineData("omit")]
    [InlineData("reorder")]
    [InlineData("reason")]
    [InlineData("dedup")]
    [InlineData("provider", 0)]
    [InlineData("malformed", 0)]
    [InlineData("nonce", 0)]
    [InlineData("provider")]
    [InlineData("malformed")]
    [InlineData("nonce")]
    public async Task Owned_decision_rejects_bad_verdict_or_protocol_without_clarification_fallback(string change, int outputs = 3)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        if (change is "native-questions" or "omit" or "reorder" or "reason" or "dedup") native.Provider.Questions = DecisionQuestions();
        var finding = change is "findings" or "findings-input-limit";
        var pair = new PairProvider { States = finding ? ["Conflict", "Compatible", "Compatible"] : ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair, change == "findings" ? 2 : outputs);
        if (finding) Assert.Equal("Conflict", Assert.Single(frame.Coverage.Findings).State);
        var provider = new SharedDecisionProvider { Mode = change, CompactResponses = outputs == 3 && change != "findings-input-limit" };
        using var http = new HttpClient(provider);
        var judge = DecisionJudge(http);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, judge));
        Assert.True(error is TimelineFactConflictException or TimelineFactProviderException, error?.ToString());
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, judge)));
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateOutcomeAsync(null!)));
        AssertScopedDecisionProtocol(provider, change == "findings-input-limit" ? 0 : 1);
        if (change != "provider")
        {
            Assert.Contains(provider.RequestedSections, section => section is "original" or "base");
            if (provider.FinalCalls > 0) Assert.Equal(f.Original.Source.Content, provider.OriginalEvidence.GetProperty("source").GetProperty("content").GetString());
        }
        Assert.Equal(outputs == 0 ? 0 : change == "findings" ? 1 : 3, pair.Inputs.Count);
        f.AssertUnchanged(before);
    }

    /// <summary>Checks admission for a valid metadata frame that exceeds the explicit legacy model limit.</summary>
    [Fact]
    public async Task Owned_decision_valid_metadata_frame_exceeds_explicit_legacy_model_admission_without_dispatch()
    {
        await using var f = await Fixture.CreateAsync(metadata: 1);
        using var native = new Native(f, await f.CreateOwnedAsync());
        native.Provider.Questions = DecisionQuestions();
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair);
        var raw = TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence);
        var metadata = raw.GetProperty("original").GetProperty("generation").GetProperty("inputJson").GetString();
        Assert.NotNull(metadata);
        Assert.Equal(metadata, raw.GetProperty("original").GetProperty("identity").GetProperty("inputJson").GetString());
        Assert.Equal(metadata, raw.GetProperty("nativeResponses")[0].GetProperty("originalEvidence").GetProperty("Identity").GetProperty("InputJson").GetString());
        var payload = TimelineFactStructuredResponse.SerializeInput(new { inputId = Guid.NewGuid().ToString("D"),
            candidateId = $"{frame.Candidate.EntryId:D}:{frame.Candidate.GenerationId:D}:{frame.Candidate.AdditionId:D}",
            viewId = frame.View.ViewId.ToString("D"), responseId = frame.ResponseId.ToString("D"),
            candidate = frame.Candidate, view = frame.View, evidence = frame.Evidence });
        var lowerBound = new AgentRequestTokenCounter().CountTokens([new(Microsoft.Extensions.AI.ChatRole.User, payload)],
            new() { MaxOutputTokens = TimelineFactReviewOptions.OutputTokens }, default);
        // DecisionJudge deliberately selects the legacy model; it must not inherit Luna's capacity.
        var available = AgentModelPolicy.InputBudget("gpt-4o-mini").AvailableTokens(TimelineFactReviewOptions.OutputTokens);
        Console.WriteLine($"B2 owned metadata frame-only lowerBound={lowerBound} available={available}");
        Assert.True(lowerBound > available); // Even before the real instructions and schema.
        var provider = new SharedDecisionProvider();
        using var http = new HttpClient(provider);
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http)));
        Assert.IsType<TimelineFactProviderException>(error);
        AssertScopedDecisionProtocol(provider, 0);
        Assert.Contains("original", provider.RequestedSections);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateOutcomeAsync(null!)));
        Assert.Equal(3, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Exercises owner drift and waiter cancellation while actual HTTP is suspended and checks that failure persists.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("caller-cancel")]
    [InlineData("operation-cancel")]
    [InlineData("admin")]
    [InlineData("scope")]
    [InlineData("source")]
    [InlineData("permission")]
    [InlineData("wait-cancel")]
    public async Task Owned_decision_actual_HTTP_await_drift_and_waiter_cancellation_are_sticky(string change)
    {
        await using var f = await Fixture.CreateAsync();
        using var native = new Native(f, await f.CreateOwnedAsync());
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair);
        var provider = new SharedDecisionProvider { Pause = true, CompactResponses = true };
        using var http = new HttpClient(provider);
        using var caller = new CancellationTokenSource();
        var judge = DecisionJudge(http);
        var pending = native.Conversation.DecideCandidateAsync(frame, judge, change == "wait-cancel" ? default : caller.Token);
        Exception? waiterError = null;
        string? expected = null;
        try
        {
            await DecisionEnteredAsync(provider, pending);
            if (change == "wait-cancel")
            {
                var waiting = native.Conversation.DecideCandidateAsync(frame, judge, caller.Token);
                Assert.False(waiting.IsCompleted);
                caller.Cancel();
                waiterError = await Record.ExceptionAsync(async () => await waiting);
                Assert.IsAssignableFrom<OperationCanceledException>(waiterError);
            }
            else if (change == "caller-cancel") caller.Cancel();
            else if (change == "operation-cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
            else if (change == "retire")
            {
                Assert.True(f.Operation.TryComplete());
                Assert.False(f.Operation.Lifetime.IsCancellationRequested);
            }
            else if (change == "admin") f.Caller = f.Caller with { Administrator = true };
            else if (change == "scope") f.Caller = f.Caller with { Scope = f.Caller.Scope with { EntryId = Guid.NewGuid() } };
            else
            {
                await using var db = f.Seed.Unguarded();
                if (change == "source") (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
                else (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
                await db.SaveChangesAsync(); // Explicit fixture mutation across the actual decision HTTP await.
            }
            expected = f.Progress();
        }
        finally { provider.Release.TrySetResult(); }
        var error = await Record.ExceptionAsync(async () => await pending);
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
        if (waiterError is not null) Assert.Same(waiterError, error);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, judge)));
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateOutcomeAsync(null!)));
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(3, pair.Inputs.Count);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(expected!);
    }

    /// <summary>Locates the final decision read boundary and proves it revalidates ownership on issuance and readback.</summary>
    [Theory]
    [InlineData(false, "retire")]
    [InlineData(true, "retire")]
    [InlineData(false, "admin")]
    [InlineData(true, "admin")]
    [InlineData(false, "cancel")]
    [InlineData(true, "cancel")]
    [InlineData(false, "retire", 0)]
    [InlineData(true, "retire", 0)]
    [InlineData(false, "admin", 0)]
    [InlineData(true, "admin", 0)]
    [InlineData(false, "cancel", 0)]
    [InlineData(true, "cancel", 0)]
    public async Task Owned_decision_final_materialization_and_readback_fences_are_fired(bool readback, string change, int outputs = 3)
    {
        await using var f = await Fixture.CreateAsync(covered: outputs == 0);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair, outputs);
        var provider = new SharedDecisionProvider { Mode = outputs == 0 ? "covered" : "", CompactResponses = outputs == 3 };
        using var http = new HttpClient(provider);
        using var caller = new CancellationTokenSource();
        var judge = DecisionJudge(http);
        var fired = 0;
        var opens = 0;
        var expected = f.Progress();
        void Arm() => f.OnOpen = _ =>
        {
            if (++opens != (readback ? 2 : 3)) return;
            f.Hook.Once = () =>
            {
                fired++;
                if (change == "retire") Assert.True(f.Operation.TryComplete());
                else if (change == "cancel") caller.Cancel();
                else f.Caller = f.Caller with { Administrator = true };
                expected = f.Progress();
            };
        };
        if (!readback) provider.BeforeReply = Arm;
        var outcome = readback ? await native.Conversation.DecideCandidateAsync(frame, judge) : null;
        if (readback) Arm();
        var error = await Record.ExceptionAsync(() => readback
            ? native.Conversation.RequireIssuedCandidateOutcomeAsync(outcome!, caller.Token)
            : native.Conversation.DecideCandidateAsync(frame, judge, caller.Token));
        f.OnOpen = null;
        Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
        Assert.Equal(1, fired);
        Assert.Equal(readback ? 2 : 3, opens);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, judge)));
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(outputs == 0 ? 0 : 3, pair.Inputs.Count);
        f.AssertUnchanged(expected);
    }

    /// <summary>Revalidates source, permissions, version, and liveness even when reading a no-effect outcome.</summary>
    [Theory]
    [InlineData("source")]
    [InlineData("permission")]
    [InlineData("version")]
    [InlineData("retire")]
    [InlineData("replace")]
    [InlineData("cancel")]
    public async Task Owned_no_effect_outcome_readback_rechecks_current_source_permission_version_and_liveness(string change)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair, 0);
        var provider = new SharedDecisionProvider { Mode = "covered" };
        using var http = new HttpClient(provider);
        var judge = DecisionJudge(http);
        var outcome = await native.Conversation.DecideCandidateAsync(frame, judge);
        if (change is "source" or "permission" or "version")
        {
            await using var db = f.Seed.Unguarded();
            if (change == "source") (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
            else if (change == "permission") (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
            else (await db.Set<Timeline>().SingleAsync()).FactRevision++;
            await db.SaveChangesAsync(); // Explicit fixture mutation AFTER the actual semantic decision.
        }
        else if (change == "cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        else if (change == "retire") Assert.True(f.Operation.TryComplete());
        else f.Operation.Dispose();
        using var replacement = change == "replace"
            ? f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate) : null;
        if (change == "replace") Assert.NotNull(replacement);
        var before = f.Progress();
        // Frozen source DATA survives retirement; it does not authorize a current outcome read.
        var prospective = frame.Coverage.Prospective;
        Assert.NotNull(Assert.Single(prospective.Next.Responses).ResolveNativeSource(prospective.Next, prospective.Next.Anchor));
        var error = await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateOutcomeAsync(outcome));
        Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
        Assert.Same(error, native.Conversation.Failure);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.DecideCandidateAsync(frame, judge)));
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateOutcomeAsync(outcome)));
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(2, native.Provider.Requests);
        Assert.Empty(pair.Inputs);
        f.AssertUnchanged(before);
    }

    /// <summary>Rejects foreign or unexecuted proof rather than borrowing the current frame's authority.</summary>
    [Theory]
    [InlineData("frame")]
    [InlineData("missing-frame")]
    [InlineData("outcome")]
    [InlineData("missing-outcome")]
    public async Task Owned_decision_foreign_or_unexecuted_proofs_do_not_borrow_authority(string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var first = new Native(f, input);
        using var other = new Native(f, input);
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(first, pair);
        var foreign = await DecisionFrameAsync(other, pair);
        var provider = new SharedDecisionProvider { CompactResponses = true };
        using var http = new HttpClient(provider);
        var judge = DecisionJudge(http);
        OutcomeReceipt? foreignOutcome = null;
        if (change == "outcome")
        {
            await first.Conversation.DecideCandidateAsync(frame, judge);
            foreignOutcome = await other.Conversation.DecideCandidateAsync(foreign, judge);
        }
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => change is "frame" or "missing-frame"
            ? first.Conversation.DecideCandidateAsync(change == "frame" ? foreign : null!, judge)
            : first.Conversation.RequireIssuedCandidateOutcomeAsync(foreignOutcome!));
        Assert.IsType<TimelineFactConflictException>(error);
        AssertScopedDecisionProtocol(provider, change == "outcome" ? 2 : 0);
        Assert.Equal(6, pair.Inputs.Count);
        f.AssertUnchanged(before);
    }

    /// <summary>Publishes one bound question per conflict and preserves only validated in-memory effects.</summary>
    [Fact]
    public async Task Two_conflicts_publish_one_bound_question_each_and_preserve_only_validated_ram_effects()
    {
        await using var f = await Fixture.CreateAsync(covered: true, single: true);
        using var first = new Native(f, await f.CreateOwnedAsync());
        first.Provider.ClaimTexts = ["Alice owns delivery.", "Bob owns delivery.", "Carol owns delivery."];
        first.Provider.Questions = [new("Does Alice own delivery?", "Resolve Alice versus Bob.")];
        var firstFrame = await DecisionFrameAsync(first, new PairProvider(), 3);
        Assert.Equal(new[] { "Conflict", "Unresolved" }, firstFrame.Coverage.Findings.Select(x => x.State));
        // The provider preserves the single native question without inventing an extra question.
        var firstProvider = new SharedDecisionProvider { CompactResponses = true };
        using var firstHttp = new HttpClient(firstProvider);
        var capability = await TimelineFactGuidedToolConversation.DecisionCapability.IssueAsync(first.Conversation, firstFrame, default);
        var projectedResponse = await capability.ReadAsync($"response:{firstFrame.ResponseId:D}", default);
        var projectedOriginal = await capability.ReadAsync("original", default);
        var responseBytes = Encoding.UTF8.GetByteCount(projectedResponse.GetRawText());
        var originalBytes = Encoding.UTF8.GetByteCount(projectedOriginal.GetRawText());
        // Characterize exact duplication only. This local proposal is never used as model evidence.
        var active = capability.Evidence.GetProperty("activeOutputs").EnumerateArray().ToArray();
        var fullOutputs = projectedResponse.GetProperty("outputs").EnumerateArray().ToArray();
        var proposal = JsonNode.Parse(projectedResponse.GetRawText())!;
        for (var i = 0; i < fullOutputs.Length; i++)
        {
            var output = fullOutputs[i];
            var matches = active.Select((item, index) => (item, index)).Where(x =>
                JsonElement.DeepEquals(x.item.GetProperty("id"), output.GetProperty("id"))
                && JsonElement.DeepEquals(x.item.GetProperty("responseId"), output.GetProperty("responseId"))
                && JsonElement.DeepEquals(x.item.GetProperty("addition"), output.GetProperty("addition"))).ToArray();
            var index = Assert.Single(matches).index;
            var compact = proposal["outputs"]![i]!.AsObject();
            Assert.True(compact.Remove("id")); Assert.True(compact.Remove("responseId")); Assert.True(compact.Remove("addition"));
            compact["activeOutputIndex"] = index;
        }
        var hypotheticalBytes = Encoding.UTF8.GetByteCount(proposal.ToJsonString(JsonSerializerOptions.Web));
        OutcomeReceipt firstOutcome = null!;
        var firstError = await Record.ExceptionAsync(async () => firstOutcome = await first.Conversation.DecideCandidateAsync(firstFrame, DecisionJudge(firstHttp)));
        if (firstProvider.Calls > 0)
            Assert.True(JsonElement.DeepEquals(capability.Evidence, firstProvider.Input.GetProperty("evidence")));
        var responseRequest = firstProvider.RequestedSections.FindIndex(x => x == $"compact-response:{firstFrame.ResponseId:D}");
        var allowance = responseRequest < 0 ? -1 : Math.Max(0,
            (AgentModelPolicy.InputBudget("gpt-4o-mini").AvailableTokens(TimelineFactReviewOptions.OutputTokens)
                - TimelineFactReviewOptions.ContinuationReserveUnits - firstProvider.ActualInputCosts[responseRequest]) / 6);
        var originalRequest = firstProvider.RequestedSections.FindIndex(x => x == "original");
        var originalAllowance = originalRequest < 0 ? -1 : Math.Max(0,
            (AgentModelPolicy.InputBudget("gpt-4o-mini").AvailableTokens(TimelineFactReviewOptions.OutputTokens)
                - TimelineFactReviewOptions.ContinuationReserveUnits - firstProvider.ActualInputCosts[originalRequest]) / 6);
        var baseText = firstProvider.ActualToolReplyTexts.GetValueOrDefault("base");
        var baseStringBytes = baseText is null ? -1 : JsonSerializer.SerializeToUtf8Bytes(baseText).Length;
        var baseElementBytes = baseText is null ? -1 : JsonSerializer.SerializeToUtf8Bytes(JsonSerializer.Deserialize<JsonElement>(baseText)).Length;
        Assert.True(firstError is null, $"First actual decision failed: {firstError}; diagnostic={(firstError as TimelineFactProviderException)?.DiagnosticCode}; " +
            $"calls={firstProvider.Calls}; final={firstProvider.FinalCalls}; sections=[{string.Join(',', firstProvider.RequestedSections)}]; " +
            $"admittedCosts=[{string.Join(',', firstProvider.ActualInputCosts)}]; requestBytes=[{string.Join(',', firstProvider.ActualRequestBytes)}]; " +
            $"baseWireBytes={(baseText is null ? -1 : Encoding.UTF8.GetByteCount(baseText))}; baseStringProjectionBytes={baseStringBytes}; baseElementProjectionBytes={baseElementBytes}; " +
            $"responseBytes={responseBytes}; replyAllowance={allowance}; originalBytes={originalBytes}; originalAllowance={originalAllowance}; " +
            $"exactActiveMatches={fullOutputs.Length}; hypotheticalResponseBytes={hypotheticalBytes} (not sent).");
        Assert.Equal("Does Alice own delivery?", Assert.Single(firstOutcome.Result.Questions).Question);
        Assert.Equal("base", firstProvider.RequestedSections[0]);
        Assert.Equal($"compact-response:{firstFrame.ResponseId:D}", firstProvider.RequestedSections[1]);
        var actualResponseBytes = Encoding.UTF8.GetByteCount(firstProvider.ResponseEvidence.GetRawText());
        var producedResponse = await capability.ReadCompactResponseAsync($"compact-response:{firstFrame.ResponseId:D}", firstProvider.CurrentEvidence, default);
        var producedBytes = Encoding.UTF8.GetByteCount(producedResponse.GetRawText());
        var reserializedBytes = JsonSerializer.SerializeToUtf8Bytes(producedResponse, JsonSerializerOptions.Web).Length;
        Assert.True(JsonElement.DeepEquals(producedResponse, firstProvider.ResponseEvidence));
        Assert.Equal(producedResponse.GetRawText(), firstProvider.ResponseEvidence.GetRawText());
        Assert.True(actualResponseBytes <= allowance,
            $"compact response: requestIndex={responseRequest}; sections=[{string.Join(',', firstProvider.RequestedSections)}]; " +
            $"costs=[{string.Join(',', firstProvider.ActualInputCosts)}]; context={TimelineFactReviewOptions.ContextTokens}; " +
            $"output={TimelineFactReviewOptions.OutputTokens}; safety={TimelineFactReviewOptions.SafetyTokens}; " +
            $"reserve={TimelineFactReviewOptions.ContinuationReserveUnits}; allowance={allowance}; " +
            $"producedRawBytes={producedBytes}; reserializedBytes={reserializedBytes}; actualWireBytes={actualResponseBytes}");
        Assert.InRange(actualResponseBytes, 1, allowance);
        Assert.True(actualResponseBytes < responseBytes);
        var initialEvidence = firstProvider.Input.GetProperty("evidence");
        Assert.True(JsonElement.DeepEquals(projectedResponse,
            TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(firstProvider.ResponseEvidence, initialEvidence, firstProvider.CurrentEvidence)));
        var actualCurrent = firstProvider.CurrentEvidence.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
        Assert.Equal(firstFrame.Candidate, actualCurrent.CandidateId);
        Assert.Equal(firstFrame.Coverage.Prospective.Input.Select(firstFrame.Candidate).Passages, actualCurrent.Passages);
        Assert.Equal(f.Original.Source.Title, firstProvider.OriginalEvidence.GetProperty("source").GetProperty("title").GetString());
        Assert.Equal(f.Original.Source.Content, firstProvider.OriginalEvidence.GetProperty("source").GetProperty("content").GetString());
        var foreignCurrent = JsonNode.Parse(firstProvider.CurrentEvidence.GetRawText())!;
        foreignCurrent["candidateId"]!["entryId"] = Guid.NewGuid();
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            firstProvider.ResponseEvidence, initialEvidence, JsonSerializer.SerializeToElement(foreignCurrent)));
        var foreignReturn = JsonNode.Parse(firstProvider.CurrentEvidence.GetRawText())!;
        foreignReturn["returnId"] = Guid.NewGuid();
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            firstProvider.ResponseEvidence, initialEvidence, JsonSerializer.SerializeToElement(foreignReturn)));
        var foreignSource = JsonNode.Parse(firstProvider.ResponseEvidence.GetRawText())!;
        Assert.Equal("current", foreignSource["response"]!["sourceRef"]!.GetValue<string>());
        foreignSource["response"]!["sourceRef"] = "foreign";
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            JsonSerializer.SerializeToElement(foreignSource), initialEvidence, firstProvider.CurrentEvidence));
        var foreignOutput = JsonNode.Parse(firstProvider.ResponseEvidence.GetRawText())!;
        foreignOutput["response"]!["outputs"]![0]!["activeOutputIndex"] = int.MaxValue;
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            JsonSerializer.SerializeToElement(foreignOutput), initialEvidence, firstProvider.CurrentEvidence));
        Console.WriteLine($"owned first rawBytes={responseBytes} actualWireBytes={actualResponseBytes} savedBytes={responseBytes - actualResponseBytes} requests={firstProvider.Calls} costs=[{string.Join(',', firstProvider.ActualInputCosts)}] replies=[{string.Join(',', firstProvider.ActualToolReplyBytes.Select(x => $"{x.Key}={x.Value}"))}]");
        AssertScopedDecisionProtocol(firstProvider, 1);
        await first.Conversation.AdvanceCandidateAsync(firstOutcome);
        var firstQuestions = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        var firstRound = Assert.IsType<TimelineFactGuidedQuestionRound>(firstQuestions.UnansweredRound);
        var firstQuestion = Assert.Single(firstRound.Questions);
        Assert.Equal(firstOutcome.Result.Questions[0].Question, firstQuestion.Text);
        Assert.Empty(f.Store.GetProgress(f.Handle, f.Baseline)!.ConfirmedCandidates);
        Assert.Null(f.Store.ReserveOperation(f.Handle, f.Baseline, firstQuestions.Version, firstRound.Candidate));
        Assert.False(f.Store.SubmitAnswers(f.Handle, f.Baseline, firstQuestions.Version, firstRound.Candidate,
            [new(Guid.NewGuid(), "Alice owns delivery.")]));
        Assert.True(f.Store.SubmitAnswers(f.Handle, f.Baseline, firstQuestions.Version, firstRound.Candidate,
            [new(firstQuestion.Id, "Alice owns delivery.")]));
        var answeredFirst = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        using var secondOperation = f.Store.ReserveOperation(f.Handle, f.Baseline, answeredFirst.Version, firstRound.Candidate)!;
        Assert.NotNull(secondOperation);
        var secondPin = f.Store.AcquireCurrentView(f.Handle, f.Baseline, secondOperation)!;
        Assert.Same(f.Pin.View, secondPin.View); // An unresolved candidate never installs its prospective effects.
        Assert.Equal(f.Pin.View.ActiveHistory, secondPin.View.ActiveHistory);
        var secondInput = await TimelineFactGuidedReviewInput.CreateOwnedAsync(f.Store, f.Handle, f.Baseline,
            secondOperation, secondPin, () => f.Caller, f.Fresh);
        using var second = new Native(f, secondInput, operation: secondOperation);
        second.Provider.WithAnswers = true;
        second.Provider.ClaimTexts = ["Alice owns delivery.", "Carol owns delivery."];
        second.Provider.Questions = [new("Does Carol own delivery?", "Resolve the remaining ownership conflict.")];
        var secondFrame = await DecisionFrameAsync(second, new PairProvider { States = ["Conflict"] }, 2, secondPin.View);
        var secondProvider = new SharedDecisionProvider { CompactResponses = true };
        using var secondHttp = new HttpClient(secondProvider);
        OutcomeReceipt secondOutcome = null!;
        var secondError = await Record.ExceptionAsync(async () => secondOutcome = await second.Conversation.DecideCandidateAsync(secondFrame, DecisionJudge(secondHttp)));
        Assert.True(secondError is null, $"Second decision failed: {secondError}; calls={secondProvider.Calls}; final={secondProvider.FinalCalls}; " +
            $"sections=[{string.Join(',', secondProvider.RequestedSections)}]; costs=[{string.Join(',', secondProvider.ActualInputCosts)}]; " +
            $"wire=[{string.Join(',', secondProvider.ActualToolReplyBytes.Select(x => $"{x.Key}={x.Value}"))}]");
        Assert.Equal("Does Carol own delivery?", Assert.Single(secondOutcome.Result.Questions).Question);
        Assert.Equal("base", secondProvider.RequestedSections[0]);
        Assert.Contains(secondProvider.RequestedSections, x => x.StartsWith("compact-response:", StringComparison.Ordinal));
        AssertScopedDecisionProtocol(secondProvider, 1);
        Assert.Equal(answeredFirst.Answers.Select(x => x.Id), secondProvider.AnswerEvidence.EnumerateArray().Select(x => x.GetProperty("reference").GetProperty("answerId").GetGuid()));
        Assert.Equal(answeredFirst.Answers.Select(x => x.Text), secondProvider.AnswerEvidence.EnumerateArray().Select(x => x.GetProperty("text").GetString()));
        var secondCapability = await TimelineFactGuidedToolConversation.DecisionCapability.IssueAsync(second.Conversation, secondFrame, default);
        var secondRaw = await secondCapability.ReadAsync($"response:{secondFrame.ResponseId:D}", default);
        var secondEvidence = secondProvider.Input.GetProperty("evidence");
        Assert.True(JsonElement.DeepEquals(secondRaw, TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            secondProvider.ResponseEvidence, secondEvidence, secondProvider.CurrentEvidence, secondProvider.AnswerEvidence)));
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            secondProvider.ResponseEvidence, secondEvidence, secondProvider.CurrentEvidence));
        var foreignAnswers = JsonNode.Parse(secondProvider.AnswerEvidence.GetRawText())!;
        foreignAnswers[0]!["reference"]!["answerId"] = Guid.NewGuid();
        Assert.Throws<TimelineFactConflictException>(() => TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
            secondProvider.ResponseEvidence, secondEvidence, secondProvider.CurrentEvidence, JsonSerializer.SerializeToElement(foreignAnswers)));
        Console.WriteLine($"owned second requests={secondProvider.Calls} costs=[{string.Join(',', secondProvider.ActualInputCosts)}] replies=[{string.Join(',', secondProvider.ActualToolReplyBytes.Select(x => $"{x.Key}={x.Value}"))}]");
        Assert.False(secondProvider.ReplayedNativeCalls);
        await second.Conversation.AdvanceCandidateAsync(secondOutcome);
        var secondQuestions = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        var secondRound = Assert.IsType<TimelineFactGuidedQuestionRound>(secondQuestions.UnansweredRound);
        var secondQuestion = Assert.Single(secondRound.Questions);
        Assert.NotEqual(firstQuestion.Id, secondQuestion.Id);
        Assert.Equal("Does Carol own delivery?", secondQuestion.Text);
        Assert.Empty(f.Store.GetProgress(f.Handle, f.Baseline)!.ConfirmedCandidates);
        Assert.False(f.Store.SubmitAnswers(f.Handle, f.Baseline, secondQuestions.Version, secondRound.Candidate,
            [new(firstQuestion.Id, "No.")]));
        Assert.True(f.Store.SubmitAnswers(f.Handle, f.Baseline, secondQuestions.Version, secondRound.Candidate,
            [new(secondQuestion.Id, "Alice owns delivery; Carol does not.")]));
        var answeredSecond = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        Assert.Equal(new[] { firstQuestion.Id, secondQuestion.Id }, answeredSecond.Answers.Select(x => x.QuestionId));
        using var thirdOperation = f.Store.ReserveOperation(f.Handle, f.Baseline, answeredSecond.Version, secondRound.Candidate)!;
        Assert.NotNull(thirdOperation);
        var thirdPin = f.Store.AcquireCurrentView(f.Handle, f.Baseline, thirdOperation)!;
        Assert.Same(secondPin.View, thirdPin.View); // A second unresolved outcome also preserves the exact prior view.
        Assert.Equal(f.Pin.View.ActiveHistory, thirdPin.View.ActiveHistory);
        Assert.Empty(thirdPin.View.ActiveOutputs); // Neither unresolved plan has semantic authority to install effects.
        Assert.DoesNotContain(thirdPin.View.ActiveOutputs, x => x.Addition.Claim is "Bob owns delivery." or "Carol owns delivery.");
        var thirdInput = await TimelineFactGuidedReviewInput.CreateOwnedAsync(f.Store, f.Handle, f.Baseline,
            thirdOperation, thirdPin, () => f.Caller, f.Fresh);
        using var third = new Native(f, thirdInput, operation: thirdOperation);
        third.Provider.WithAnswers = true;
        third.Provider.AnswerIndex = 1;
        var thirdFrame = await DecisionFrameAsync(third, new PairProvider { States = ["Compatible"] }, 1, thirdPin.View);
        var thirdProvider = new SharedDecisionProvider { Mode = "answered", CompactResponses = true };
        using var thirdHttp = new HttpClient(thirdProvider);
        OutcomeReceipt final = null!;
        var thirdError = await Record.ExceptionAsync(async () => final = await third.Conversation.DecideCandidateAsync(thirdFrame, DecisionJudge(thirdHttp)));
        Assert.True(thirdError is null, $"Third decision failed: {thirdError}; calls={thirdProvider.Calls}; final={thirdProvider.FinalCalls}; " +
            $"sections=[{string.Join(',', thirdProvider.RequestedSections)}]; costs=[{string.Join(',', thirdProvider.ActualInputCosts)}]; " +
            $"wire=[{string.Join(',', thirdProvider.ActualToolReplyBytes.Select(x => $"{x.Key}={x.Value}"))}]");
        Assert.Equal("Resolved", final.Result.Decision);
        Assert.Same(thirdPin.View, final.Frame.Coverage.Prospective.Previous);
        var validatedOutput = Assert.Single(final.Frame.Coverage.Prospective.Next.ActiveOutputs);
        Assert.Equal("Alice owns delivery; Carol does not.", validatedOutput.Addition.Claim);
        var validatedOrigin = Assert.Single(validatedOutput.Evidence.NativeOrigins!);
        Assert.Equal("GUIDED", validatedOrigin.Namespace);
        Assert.Equal(answeredSecond.Answers[1].Id, validatedOrigin.Guided!.AnswerId);
        Assert.DoesNotContain(final.Frame.Coverage.Prospective.Next.ActiveOutputs,
            x => x.Addition.Claim is "Bob owns delivery." or "Carol owns delivery.");
        Assert.Equal("base", thirdProvider.RequestedSections[0]);
        Assert.Contains(thirdProvider.RequestedSections, x => x.StartsWith("compact-response:", StringComparison.Ordinal));
        AssertScopedDecisionProtocol(thirdProvider, 1);
        Assert.Equal(answeredSecond.Answers.Select(x => x.Id), thirdProvider.AnswerEvidence.EnumerateArray().Select(x => x.GetProperty("reference").GetProperty("answerId").GetGuid()));
        Assert.Equal(answeredSecond.Answers.Select(x => x.Text), thirdProvider.AnswerEvidence.EnumerateArray().Select(x => x.GetProperty("text").GetString()));
        Console.WriteLine($"owned third requests={thirdProvider.Calls} costs=[{string.Join(',', thirdProvider.ActualInputCosts)}] replies=[{string.Join(',', thirdProvider.ActualToolReplyBytes.Select(x => $"{x.Key}={x.Value}"))}]");
        Assert.False(thirdProvider.ReplayedNativeCalls);
        await third.Conversation.AdvanceCandidateAsync(final);
        Assert.Equal(new[] { thirdOperation.Candidate }, f.Store.GetProgress(f.Handle, f.Baseline)!.ConfirmedCandidates);
        var after = f.Progress();
        f.AssertUnchanged(after); // Includes zero guarded database writes and disposed fresh contexts.
    }

    /// <summary>Installs a resolved view but pauses on actual questions without confirming the candidate.</summary>
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task Owned_RAM_advance_installs_only_resolved_views_and_pauses_actual_questions(int outputs, bool unresolved)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        if (unresolved) native.Provider.Questions = DecisionQuestions();
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair, outputs);
        var provider = new SharedDecisionProvider { Mode = unresolved ? "unresolved-extra" : "covered" };
        using var http = new HttpClient(provider);
        var outcome = await native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http));
        var before = f.Store.GetProgress(f.Handle, f.Baseline)!;
        Assert.Null(f.Store.ReserveFinalization(f.Handle, f.Baseline, before.Version));
        await native.Conversation.AdvanceCandidateAsync(outcome);
        var progress = f.Store.GetProgress(f.Handle, f.Baseline)!;
        Assert.Equal(before.Version + 1, progress.Version);
        Assert.False(progress.OperationInFlight);
        Assert.Equal(unresolved ? 0 : 1, progress.ConfirmedCandidates.Count);
        Assert.Equal(f.Baseline.CandidateIds[unresolved ? 0 : 1], progress.CurrentCandidate);
        Assert.False(f.Operation.IsLive);
        Assert.False(f.Operation.Lifetime.IsCancellationRequested); // No disposal/cancellation callback at commit.
        Assert.False(f.Store.ValidateCurrentView(f.Handle, f.Baseline, f.Operation, f.Pin));
        var questions = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        if (unresolved)
        {
            var round = Assert.IsType<TimelineFactGuidedQuestionRound>(questions.UnansweredRound);
            Assert.Equal(outcome.Result.Questions.Select(x => x.Question), round.Questions.Select(x => x.Text));
            Assert.Equal(DecisionQuestions().Select(x => (x.Question, x.Reason)), outcome.Result.Questions.Take(2).Select(x => (x.Question, x.Reason)));
            Assert.Equal("Which scope applies?", outcome.Result.Questions[2].Question);
            Assert.Null(f.Store.ReserveOperation(f.Handle, f.Baseline, progress.Version, frame.Candidate));
            Assert.True(f.Store.SubmitAnswers(f.Handle, f.Baseline, progress.Version, frame.Candidate,
                round.Questions.Select(x => new TimelineFactGuidedAnswerInput(x.Id, "Actual user answer.")).ToArray()));
            progress = f.Store.GetProgress(f.Handle, f.Baseline)!;
        }
        else Assert.Empty(questions.Rounds);
        using var next = f.Store.ReserveOperation(f.Handle, f.Baseline, progress.Version, progress.CurrentCandidate!.Value)!;
        Assert.NotNull(next);
        var pin = f.Store.AcquireCurrentView(f.Handle, f.Baseline, next)!;
        Assert.Same(unresolved ? f.Pin.View : frame.Coverage.Prospective.Next, pin.View);
        Assert.Equal(f.Pin.View.ActiveHistory, pin.View.ActiveHistory);
        Assert.Equal(unresolved ? 0 : outputs, pin.View.ActiveOutputs.Count);
        Assert.Same(outcome.Result, pin.Decision); // Immutable semantic DATA, not the resource-bearing outcome frame.
        var input = await TimelineFactGuidedReviewInput.CreateOwnedAsync(f.Store, f.Handle, f.Baseline, next, pin, () => f.Caller, f.Fresh);
        Assert.Same(f.Original, input.Original);
        if (!unresolved)
        {
            using var successor = new Native(f, input, operation: next);
            var successorPair = new PairProvider { States = ["Compatible"] };
            var successorFrame = await DecisionFrameAsync(successor, successorPair, 1, pin.View);
            var raw = TimelineFactGuidedToolConversation.ExpandCandidateFrame(successorFrame.Evidence);
            Assert.Equal(2, raw.GetProperty("nativeResponses").GetArrayLength());
            Assert.Same(pin.View, successorFrame.Coverage.Prospective.Previous);
            Assert.Equal(outputs + 1, successorFrame.Coverage.Prospective.Next.ActiveOutputs.Count);
            Assert.Equal(outputs, successorPair.Inputs.Count);
            Assert.Same(Assert.Single(pin.View.Responses).ResolveNativeSource(successorFrame.Coverage.Prospective.Next, pin.View.Anchor),
                TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(pin.View.Responses[0], successorFrame.Coverage.Prospective.Next));
            Assert.Null(f.Store.ReserveFinalization(f.Handle, f.Baseline, next.Version));
            Assert.Equal(2, successor.Provider.Requests);
        }
        var published = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome)));
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(published);
    }

    /// <summary>Prevents replay after genuine advancement and finalization have consumed authority.</summary>
    [Fact]
    public async Task Owned_RAM_advance_cannot_republish_after_genuine_completion_and_finalization()
    {
        await using var f = await Fixture.CreateAsync(covered: true, single: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var provider = new SharedDecisionProvider { Mode = "covered" };
        using var http = new HttpClient(provider);
        var outcome = await native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http));
        await native.Conversation.AdvanceCandidateAsync(outcome);
        var progress = f.Store.GetProgress(f.Handle, f.Baseline)!;
        Assert.Equal(f.Baseline.CandidateIds, progress.ConfirmedCandidates);
        Assert.Null(progress.CurrentCandidate);
        var finalization = f.Store.ReserveFinalization(f.Handle, f.Baseline, progress.Version);
        Assert.NotNull(finalization);
        Assert.Equal(progress.Version + 1, finalization.Version);
        var before = f.Progress();
        await Assert.ThrowsAsync<TimelineFactConflictException>(() => native.Conversation.AdvanceCandidateAsync(outcome));
        Assert.Equal(TimelineFactGuidedFinalizationStatus.Reserved, f.Store.GetFinalizationStatus(finalization));
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(2, native.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Requires the actual decision outcome for this owner before modifying in-memory progress.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owned_RAM_advance_rejects_missing_or_foreign_actual_outcomes(bool foreign)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        var input = await f.CreateOwnedAsync();
        using var native = new Native(f, input);
        using var other = new Native(f, input);
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var otherFrame = await DecisionFrameAsync(other, new PairProvider(), 0);
        var provider = new SharedDecisionProvider { Mode = "covered" };
        using var http = new HttpClient(provider);
        var own = await native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http));
        var supplied = foreign ? await other.Conversation.DecideCandidateAsync(otherFrame, DecisionJudge(http)) : null;
        var before = f.Progress();
        var error = await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(supplied!));
        Assert.IsType<TimelineFactConflictException>(error);
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(own)));
        Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, f.Operation)!.View);
        AssertScopedDecisionProtocol(provider, foreign ? 2 : 1);
        f.AssertUnchanged(before);
    }

    /// <summary>Guards against reentering expiry cleanup while publication holds the store gate.</summary>
    [Fact]
    public async Task Owned_RAM_advance_does_not_reenter_expiry_cleanup_under_publication_gate()
    {
        var clock = new AdvanceClock();
        await using var f = await Fixture.CreateAsync(covered: true, clock: clock);
        var opens = 0;
        var callerReads = 0;
        using var native = new Native(f, await f.CreateOwnedAsync(), trustedCaller: () =>
        {
            if (opens == 6 && ++callerReads == 2) clock.Advance(); // First publication-gate identity read.
            return f.Caller;
        });
        var frame = await DecisionFrameAsync(native, new PairProvider(), 0);
        var provider = new SharedDecisionProvider { Mode = "covered" };
        using var http = new HttpClient(provider);
        var outcome = await native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http));
        var other = f.Store.RegisterCaptured(f.Original, f.Caller.ActorId);
        using var otherOperation = f.Store.ReserveOperation(other, f.Baseline, 0, frame.Candidate)!;
        var gate = typeof(TimelineFactGuidedSessionStore).GetField("gate", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(f.Store)!;
        var callbacks = 0;
        var held = false;
        using var registration = otherOperation.Lifetime.Register(() => { callbacks++; held = Monitor.IsEntered(gate); });
        f.OnOpen = _ => opens++;
        var error = await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome));
        f.OnOpen = null;
        Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
        Assert.Equal(6, opens);
        Assert.Equal(0, callbacks);
        Assert.Null(f.Store.GetProgress(f.Handle, f.Baseline)); // Next access sweeps the expired OTHER slot.
        Assert.Equal(1, callbacks);
        Assert.False(held);
        f.AssertUnchanged(f.Progress());
    }

    /// <summary>Checks that late freshness failures are terminal and leave the in-memory state unchanged.</summary>
    [Theory]
    [InlineData("retire")]
    [InlineData("replace")]
    [InlineData("session-cancel")]
    [InlineData("caller-cancel")]
    [InlineData("admin")]
    [InlineData("source")]
    [InlineData("permission")]
    [InlineData("version")]
    [InlineData("questions")]
    public async Task Owned_RAM_advance_final_freshness_races_are_sticky_and_zero_mutating(string change)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var native = new Native(f, await f.CreateOwnedAsync());
        var pair = new PairProvider { States = ["Compatible"] };
        var frame = await DecisionFrameAsync(native, pair, 0);
        var provider = new SharedDecisionProvider { Mode = "covered" };
        using var http = new HttpClient(provider);
        using var caller = new CancellationTokenSource();
        var outcome = await native.Conversation.DecideCandidateAsync(frame, DecisionJudge(http));
        var opens = 0;
        var fired = 0;
        var expected = f.Progress();
        TimelineFactGuidedOperation? replacement = null;
        f.OnOpen = _ =>
        {
            if (++opens != 6) return; // Last disposed-context freshness fence, after publication preparation.
            f.Hook.Once = () =>
            {
                fired++;
                if (change == "retire") Assert.True(f.Operation.TryComplete());
                else if (change == "replace")
                {
                    f.Operation.Dispose();
                    replacement = f.Store.ReserveOperation(f.Handle, f.Baseline, f.Operation.Version, f.Operation.Candidate);
                    Assert.NotNull(replacement);
                }
                else if (change == "session-cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
                else if (change == "caller-cancel") caller.Cancel();
                else if (change == "admin") f.Caller = f.Caller with { Administrator = true };
                else if (change == "questions") Assert.True(f.Store.PublishTrustedQuestions(f.Handle, f.Baseline,
                    f.Operation.Version, f.Operation.Candidate, f.Operation, ["Competing question round?"]));
                else
                {
                    using var db = f.Seed.Unguarded();
                    if (change == "source") db.Set<TimelineEntry>().Single(x => x.Id == f.Seed.Entry.Id).Content += " changed";
                    else if (change == "permission") db.Set<Project>().Single().OwnerId = Guid.NewGuid();
                    else db.Set<Timeline>().Single().FactRevision++;
                    db.SaveChanges(); // Explicit fixture mutation at the final authorization read.
                }
                expected = f.Progress();
            };
        };
        try
        {
            var error = await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome, caller.Token));
            f.OnOpen = null;
            Assert.True(error is TimelineFactConflictException or UnauthorizedAccessException or OperationCanceledException, error?.ToString());
            Assert.Equal(6, opens);
            Assert.Equal(1, fired);
            Assert.Same(error, native.Conversation.Failure);
            Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome)));
            if (replacement is not null || f.Operation.IsLive)
                Assert.Same(f.Pin.View, f.Store.AcquireCurrentView(f.Handle, f.Baseline, replacement ?? f.Operation)!.View);
            AssertScopedDecisionProtocol(provider, 1);
            Assert.Equal(2, native.Provider.Requests);
            f.AssertUnchanged(expected);
        }
        finally { f.OnOpen = null; replacement?.Dispose(); }
    }

    /// <summary>Checks source retention when two genuine decisions publish or when a successor is canceled.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Successor_sharing_two_genuine_decisions_publish_or_cancel_without_losing_sources(bool cancel)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var first = new Native(f, await f.CreateOwnedAsync());
        var firstFrame = await DecisionFrameAsync(first, new PairProvider(), 0);
        var firstProvider = new SharedDecisionProvider { Mode = "covered" };
        using var firstHttp = new HttpClient(firstProvider);
        var firstOutcome = await first.Conversation.DecideCandidateAsync(firstFrame, DecisionJudge(firstHttp));
        await first.Conversation.AdvanceCandidateAsync(firstOutcome);
        var progress = f.Store.GetProgress(f.Handle, f.Baseline)!;
        using var operation = f.Store.ReserveOperation(f.Handle, f.Baseline, progress.Version, progress.CurrentCandidate!.Value)!;
        var pin = f.Store.AcquireCurrentView(f.Handle, f.Baseline, operation)!;
        var input = await TimelineFactGuidedReviewInput.CreateOwnedAsync(f.Store, f.Handle, f.Baseline, operation, pin, () => f.Caller, f.Fresh);
        using var second = new Native(f, input, operation: operation);
        var frame = await DecisionFrameAsync(second, new PairProvider { States = ["Compatible"] }, 1, pin.View);
        var raw = ExpectedUnsharedFrame(f, frame.Coverage, operation);
        Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence).GetRawText());
        Assert.Equal(2, raw.GetProperty("nativeResponses").GetArrayLength());
        foreach (var field in new[] { "Identity", "Source" })
        {
            var original = raw.GetProperty("nativeResponses")[0].GetProperty("originalEvidence").GetProperty(field).GetRawText();
            Assert.Equal(original, raw.GetProperty("nativeResponses")[1].GetProperty("originalEvidence").GetProperty(field).GetRawText());
            Console.WriteLine($"successor exactRepeatedOriginal{field}Bytes={Encoding.UTF8.GetByteCount(original)} occurrences=2");
        }
        var aliases = frame.Evidence.GetProperty("references");
        Assert.Equal(aliases.GetProperty("/nativeResponses/0/originalEvidence/Passages").GetString(),
            aliases.GetProperty("/nativeResponses/1/originalEvidence/Passages").GetString());
        Assert.Empty(firstFrame.Coverage.Prospective.Next.ActiveOutputs);
        Assert.Single(frame.Coverage.Prospective.Next.ActiveOutputs);
        Assert.NotEmpty(raw.GetProperty("historicalClaims").GetProperty("original").EnumerateArray());
        var source = pin.View.Responses[0].ResolveNativeSource(frame.Coverage.Prospective.Next, pin.View.Anchor);
        Assert.True(JsonElement.DeepEquals(source.OriginalEvidence, raw.GetProperty("nativeResponses")[0].GetProperty("originalEvidence")));
        Assert.True(JsonElement.DeepEquals(source.RetainedEvidence, raw.GetProperty("nativeResponses")[0].GetProperty("retainedEvidence")));
        LogSuccessorPreliminary(frame, raw);
        ObserveSuccessorGroups(frame, raw);
        var provider = new SharedDecisionProvider();
        using var http = new HttpClient(provider);
        var probe = new DecisionProbe(new CustomOpenAIClient("fake-offline-credential", http));
        var judge = new TimelineFactGuidedCandidateDecisionAgent(probe, "gpt-4o-mini");
        OutcomeReceipt outcome;
        try { outcome = await second.Conversation.DecideCandidateAsync(frame, judge); }
        finally { Console.WriteLine($"successor observedAgentFactories={probe.Factories} decisionHTTP={provider.Calls} httpBodyBytes={provider.RequestBytes} reservedAtHTTP={provider.ReservedCalls?.ToString() ?? "unobserved"}"); }
        Assert.Same(outcome, await second.Conversation.DecideCandidateAsync(frame, judge));
        Assert.Same(outcome, await second.Conversation.RequireIssuedCandidateOutcomeAsync(outcome));
        var manifest = provider.Input.GetProperty("evidence");
        Assert.Equal(frame.Coverage.Prospective.Next.Responses.Select(x => x.Id),
            manifest.GetProperty("responseIds").EnumerateArray().Select(x => x.GetGuid()));
        Assert.True(JsonElement.DeepEquals(raw.GetProperty("findings"), manifest.GetProperty("findings")));
        Assert.Equal(f.Original.Source.Content, provider.OriginalEvidence.GetProperty("source").GetProperty("content").GetString());
        var current = provider.CurrentEvidence.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
        Assert.Equal(operation.Candidate, current.CandidateId);
        Assert.Equal(input.Select(operation.Candidate).Passages, current.Passages);
        Assert.Equal("current", provider.ResponseEvidence.GetProperty("source").GetProperty("section").GetString());
        if (cancel) Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        var before = f.Progress();
        Exception? cancelled = null;
        if (cancel)
        {
            cancelled = await Record.ExceptionAsync(() => second.Conversation.AdvanceCandidateAsync(outcome));
            Assert.True(cancelled is TimelineFactConflictException or OperationCanceledException, cancelled?.ToString());
        }
        else
        {
            await second.Conversation.AdvanceCandidateAsync(outcome);
            var complete = f.Store.GetProgress(f.Handle, f.Baseline)!;
            Assert.Equal(f.Baseline.CandidateIds, complete.ConfirmedCandidates);
            Assert.Null(complete.CurrentCandidate);
            Assert.Equal(operation.Version + 1, complete.Version);
            Assert.False(complete.OperationInFlight);
            Assert.False(f.Store.ValidateCurrentView(f.Handle, f.Baseline, operation, pin));
            Assert.NotNull(f.Store.ReserveFinalization(f.Handle, f.Baseline, complete.Version));
            before = f.Progress();
        }
        var error = await Record.ExceptionAsync(() => second.Conversation.AdvanceCandidateAsync(outcome));
        Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
        Assert.Same(error, await Record.ExceptionAsync(() => second.Conversation.AdvanceCandidateAsync(outcome)));
        if (cancel) Assert.Same(cancelled, error);
        var stale = await Record.ExceptionAsync(() => first.Conversation.AdvanceCandidateAsync(firstOutcome));
        Assert.True(stale is TimelineFactConflictException or OperationCanceledException, stale?.ToString());
        Assert.Same(source, pin.View.Responses[0].ResolveNativeSource(frame.Coverage.Prospective.Next, pin.View.Anchor));
        AssertScopedDecisionProtocol(firstProvider, 1);
        AssertScopedDecisionProtocol(provider, 1);
        Assert.Equal(1, probe.Factories);
        Assert.Equal(2, first.Provider.Requests);
        Assert.Equal(2, second.Provider.Requests);
        f.AssertUnchanged(before);
    }

    /// <summary>Measures the raw successor frame and optional candidate data before comparing sharing strategies.</summary>
    private static long LogSuccessorPreliminary(CandidateFrame frame, JsonElement raw, JsonElement? candidate = null)
    {
        var evidence = candidate ?? frame.Evidence;
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var type = typeof(TimelineFactGuidedCandidateDecisionAgent);
        var instructions = (string)type.GetField("Instructions", flags)!.GetRawConstantValue()!;
        var schema = (JsonElement)type.GetField("Schema", flags)!.GetValue(null)!;
        var payload = TimelineFactStructuredResponse.SerializeInput(new { inputId = Guid.NewGuid().ToString("D"),
            candidateId = $"{frame.Candidate.EntryId:D}:{frame.Candidate.GenerationId:D}:{frame.Candidate.AdditionId:D}",
            viewId = frame.View.ViewId.ToString("D"), responseId = frame.ResponseId.ToString("D"),
            candidate = frame.Candidate, view = frame.View, evidence });
        var chat = CustomOpenAIClient.StrictJsonSchemaOptions(schema, "guided_candidate_decision");
        chat.MaxOutputTokens = TimelineFactReviewOptions.OutputTokens;
        Microsoft.Extensions.AI.ChatMessage[] messages = [new(Microsoft.Extensions.AI.ChatRole.System, instructions), new(Microsoft.Extensions.AI.ChatRole.User, payload)];
        var units = new AgentRequestTokenCounter().CountTokens(messages, chat, default);
        Console.WriteLine($"successor rawBytes={Encoding.UTF8.GetByteCount(raw.GetRawText())} encodedBytes={Encoding.UTF8.GetByteCount(evidence.GetRawText())} derivedDecisionEnvelopeBytes={Encoding.UTF8.GetByteCount(payload)} derivedPreliminaryUnits={units} derivedProjectedBytes={(units - 2048) / 6} allowance=121856");
        // Reconstructed preliminary input, NOT an observed SDK request/count or the actual input nonce.
        try { AgentInputBudget.Admit(messages, chat, new(128000, 2048), default); Console.WriteLine("successor derivedPreliminary=admitted"); }
        catch (AgentInputBudgetException error) { Console.WriteLine($"successor derivedPreliminary={error.Reason}"); }
        return units;
    }

    // Bounded RAM-only policy experiments over the authentic frame; no variant is dispatched or admitted as proof.
    /// <summary>Examines repeated values in the successor data to quantify possible sharing.</summary>
    private static void ObserveSuccessorGroups(CandidateFrame frame, JsonElement raw)
    {
        var nodes = new List<(string Path, string Raw)>();
        void Scan(JsonElement value, string path)
        {
            if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return;
            nodes.Add((path, value.GetRawText()));
            if (value.ValueKind == JsonValueKind.Object)
                foreach (var property in value.EnumerateObject()) Scan(property.Value, path + "/" + property.Name.Replace("~", "~0").Replace("/", "~1"));
            else
            {
                var index = 0;
                foreach (var item in value.EnumerateArray()) Scan(item, path + "/" + index++);
            }
        }
        Scan(raw, "");
        var originals = nodes.ToDictionary(x => x.Path, x => x.Raw, StringComparer.Ordinal);
        var assign = typeof(TimelineFactGuidedToolConversation).GetMethod("AssignCandidateFrameValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        var trials = 0;
        foreach (var group in nodes.GroupBy(x => x.Raw, StringComparer.Ordinal).Where(x => x.Count() > 1 && Encoding.UTF8.GetByteCount(x.Key) >= 64)
            .OrderByDescending(x => (long)(x.Count() - 1) * Encoding.UTF8.GetByteCount(x.Key)))
        {
            Console.WriteLine($"successor group paths={string.Join(';', group.Select(x => x.Path))} occurrences={group.Count()} bytes={Encoding.UTF8.GetByteCount(group.Key)}");
            if (++trials > 16) continue;
            var variant = JsonNode.Parse(frame.Evidence.GetRawText())!;
            var references = variant["references"]!.AsObject();
            void Put(string path, JsonNode? value) => assign.Invoke(null, [variant["frame"]!, path, value]);
            foreach (var key in references.Select(x => x.Key).Where(key => group.Any(x => x.Path == key
                || x.Path.StartsWith(key + "/", StringComparison.Ordinal) || key.StartsWith(x.Path + "/", StringComparison.Ordinal))).ToArray())
            {
                Put(key, JsonNode.Parse(originals[key]));
                references.Remove(key);
            }
            var pool = variant["values"]!.AsArray();
            var source = "/values/" + pool.Count;
            pool.Add(JsonNode.Parse(group.Key));
            foreach (var item in group) { Put(item.Path, null); references.Add(item.Path, source); }
            var values = new JsonArray();
            var remap = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var reference in references.ToArray())
            {
                var pointer = reference.Value!.GetValue<string>();
                if (!pointer.StartsWith("/values/", StringComparison.Ordinal)) continue;
                if (!remap.TryGetValue(pointer, out var mapped))
                {
                    mapped = "/values/" + values.Count;
                    remap.Add(pointer, mapped);
                    values.Add(pool[int.Parse(pointer.AsSpan(8), System.Globalization.CultureInfo.InvariantCulture)]!.DeepClone());
                }
                references[reference.Key] = mapped;
            }
            variant["values"] = values;
            var packed = JsonSerializer.SerializeToElement(variant, JsonSerializerOptions.Web);
            Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(packed).GetRawText());
            Console.WriteLine($"successor RAM-priority-group={trials} derivedUnits={LogSuccessorPreliminary(frame, raw, packed)}");
        }
    }

    // One bounded greedy observation: existing aliases remain intact; no variant is dispatched.
    /// <summary>Examines repeated groups associated with compatible answered evidence in the raw frame.</summary>
    private static void ObserveCompatibleAnswerGroups(CandidateFrame frame, JsonElement raw)
    {
        var nodes = new List<(string Path, string Raw)>();
        void Scan(JsonElement value, string path)
        {
            if (value.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array)) return;
            nodes.Add((path, value.GetRawText()));
            if (value.ValueKind == JsonValueKind.Object)
                foreach (var property in value.EnumerateObject()) Scan(property.Value, path + "/" + property.Name.Replace("~", "~0").Replace("/", "~1"));
            else
            {
                var index = 0;
                foreach (var item in value.EnumerateArray()) Scan(item, path + "/" + index++);
            }
        }
        Scan(raw, "");
        var groups = nodes.GroupBy(x => x.Raw, StringComparer.Ordinal)
            .Where(x => x.Count() > 1 && Encoding.UTF8.GetByteCount(x.Key) >= 64)
            .OrderByDescending(x => (long)(x.Count() - 1) * Encoding.UTF8.GetByteCount(x.Key)).ToArray();
        var assign = typeof(TimelineFactGuidedToolConversation).GetMethod("AssignCandidateFrameValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        var best = frame.Evidence;
        var bestUnits = LogSuccessorPreliminary(frame, raw, best);
        var evaluated = 0;
        var accepted = 0;
        foreach (var group in groups)
        {
            var variant = JsonNode.Parse(best.GetRawText())!;
            var refs = variant["references"]!.AsObject();
            var visible = group.Where(item => !refs.Any(existing => item.Path == existing.Key
                || item.Path.StartsWith(existing.Key + "/", StringComparison.Ordinal)
                || existing.Key.StartsWith(item.Path + "/", StringComparison.Ordinal))).ToArray();
            var values = best.GetProperty("values");
            string? source = best.GetProperty("nativeQuestions").GetRawText() == group.Key ? "/nativeQuestions" : null;
            for (var i = 0; source is null && i < values.GetArrayLength(); i++)
                if (values[i].GetRawText() == group.Key) source = "/values/" + i;
            if (visible.Length < (source is null ? 2 : 1)) continue;
            if (evaluated == 16) break; // At most sixteen eligible complete-wrapper evaluations.
            evaluated++;
            if (source is null)
            {
                var pool = variant["values"]!.AsArray();
                source = "/values/" + pool.Count;
                pool.Add(JsonNode.Parse(group.Key));
            }
            foreach (var item in visible)
            {
                assign.Invoke(null, [variant["frame"]!, item.Path, null]);
                refs.Add(item.Path, source);
            }
            var packed = JsonSerializer.SerializeToElement(variant, JsonSerializerOptions.Web);
            Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(packed).GetRawText());
            var units = LogSuccessorPreliminary(frame, raw, packed);
            var improved = units < bestUnits;
            Console.WriteLine($"answer-compatible trial={evaluated} paths={string.Join(';', visible.Select(x => x.Path))} occurrences={visible.Length} subtreeBytes={Encoding.UTF8.GetByteCount(group.Key)} existingSource={source} accepted={improved} aliases={refs.Count} pool={packed.GetProperty("values").GetArrayLength()}");
            if (improved) { best = packed; bestUnits = units; accepted++; }
        }
        Console.WriteLine($"answer-compatible evaluated={evaluated} accepted={accepted} bestUnits={bestUnits} aliases={best.GetProperty("references").EnumerateObject().Count()} pool={best.GetProperty("values").GetArrayLength()}");
    }

    // Offline prototype only. Parts are literal JSON text strings or tagged {"r":index} references.
    // Values are ordered: a value can reference only earlier values; root may reference any value.
    // Concatenating expanded parts restores the complete original JSON; tags never occur as literal DATA.
    // IDs are operation-local representation indices, never source identity or authorization.
    /// <summary>Describes the experimental sharing format used by the answer graph measurement.</summary>
    private const string GraphDirections = """
        The evidence is an offline graph prototype: format segment-graph-v1; values and root are ordered arrays
        of parts. A string part is literal JSON text; an object {"r":number} refers to values[number].
        Expand recursively by concatenating parts. Value references point only backwards; root may reference
        any value. Tags are graph syntax, not literal source objects. Judge the fully expanded evidence.
        """;

    /// <summary>Models bounded answer graph sharing and expansion for test measurements, not for production.</summary>
    private static class AnswerGraphPrototype
    {
        /// <summary>Caps the JSON byte size.</summary>
        private const int MaxBytes = 8 * 1024 * 1024;

        /// <summary>Caps the number of values in the graph.</summary>
        private const int MaxNodes = 100000;

        /// <summary>Caps the number of references processed during expansion.</summary>
        private const int MaxRefs = 200000;

        /// <summary>Caps recursive traversal depth.</summary>
        private const int MaxDepth = 64;

        /// <summary>Tracks the original byte range and nested values of a parsed JSON node.</summary>
        /// <param name="Start">Start of the node's original byte range.</param>
        /// <param name="End">Exclusive end of the original byte range.</param>
        /// <param name="Children">Nested values in their original order.</param>
        private sealed record Node(int Start, int End, IReadOnlyList<Node> Children);


        /// <summary>Reads one JSON value and its child byte ranges while enforcing node and depth limits.</summary>
        private static Node ReadValue(ref Utf8JsonReader reader, int depth, ref int count)
        {
            if (++count > MaxNodes || depth > MaxDepth) throw new InvalidOperationException("Graph node/depth limit.");
            var start = checked((int)reader.TokenStartIndex);
            var children = new List<Node>();
            if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            {
                var end = reader.TokenType == JsonTokenType.StartObject ? JsonTokenType.EndObject : JsonTokenType.EndArray;
                while (reader.Read() && reader.TokenType != end)
                {
                    if (reader.TokenType == JsonTokenType.PropertyName && !reader.Read()) throw new InvalidOperationException("Missing property value.");
                    children.Add(ReadValue(ref reader, depth + 1, ref count));
                }
                if (reader.TokenType != end) throw new InvalidOperationException("Missing container end.");
            }
            return new(start, checked((int)reader.BytesConsumed), children);
        }

        /// <summary>Replaces repeated verbatim ranges with bounded references while preserving the original byte sequence.</summary>
        internal static JsonElement Encode(string original)
        {
            var bytes = Encoding.UTF8.GetBytes(original);
            if (bytes.Length > MaxBytes) throw new InvalidOperationException("Graph input limit.");
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = MaxDepth });
            if (!reader.Read()) throw new InvalidOperationException("Missing graph input.");
            var count = 0;
            var root = ReadValue(ref reader, 0, ref count);
            if (reader.Read()) throw new InvalidOperationException("Trailing graph input.");
            var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
            string Text(Node node) => Encoding.UTF8.GetString(bytes, node.Start, node.End - node.Start);
            void Count(Node node)
            {
                var raw = Text(node);
                if (Encoding.UTF8.GetByteCount(raw) >= 64) occurrences[raw] = occurrences.GetValueOrDefault(raw) + 1;
                foreach (var child in node.Children) Count(child);
            }
            Count(root);
            var ids = new Dictionary<string, int>(StringComparer.Ordinal);
            var values = new JsonArray();
            var refs = 0;
            JsonArray Parts(Node node)
            {
                var parts = new JsonArray();
                var cursor = node.Start;
                foreach (var child in node.Children)
                {
                    var literal = Encoding.UTF8.GetString(bytes, cursor, child.Start - cursor);
                    if (literal.Length != 0) parts.Add(literal);
                    var raw = Text(child);
                    if (occurrences.GetValueOrDefault(raw) > 1)
                    {
                        if (!ids.TryGetValue(raw, out var id))
                        {
                            var value = Parts(child); // Children precede parent: a DAG, never a recursive identity.
                            id = values.Count;
                            ids.Add(raw, id);
                            values.Add(value);
                        }
                        if (++refs > MaxRefs) throw new InvalidOperationException("Graph reference limit.");
                        parts.Add(new JsonObject { ["r"] = id });
                    }
                    else
                    {
                        foreach (var part in Parts(child).ToArray()) parts.Add(part?.DeepClone());
                    }
                    cursor = child.End;
                }
                var tail = Encoding.UTF8.GetString(bytes, cursor, node.End - cursor);
                if (tail.Length != 0) parts.Add(tail);
                return parts;
            }
            var rootParts = Parts(root);
            if (root.Start != 0) rootParts.Insert(0, Encoding.UTF8.GetString(bytes, 0, root.Start));
            if (root.End != bytes.Length) rootParts.Add(Encoding.UTF8.GetString(bytes, root.End, bytes.Length - root.End));
            var result = JsonSerializer.SerializeToElement(new { format = "segment-graph-v1", values, root = rootParts }, JsonSerializerOptions.Web);
            if (Encoding.UTF8.GetByteCount(result.GetRawText()) > MaxBytes) throw new InvalidOperationException("Graph output limit.");
            return result;
        }

        /// <summary>Reconstructs the original text only from well-formed, bounded, backward-referencing graph parts.</summary>
        internal static string Expand(JsonElement graph)
        {
            if (Encoding.UTF8.GetByteCount(graph.GetRawText()) > MaxBytes || graph.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Invalid graph size.");
            var properties = graph.EnumerateObject().Select(x => x.Name).ToArray();
            if (!properties.SequenceEqual(new[] { "format", "values", "root" })
                || graph.GetProperty("format").GetString() != "segment-graph-v1"
                || graph.GetProperty("values").ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Invalid graph envelope.");
            var values = graph.GetProperty("values");
            if (values.GetArrayLength() > MaxNodes) throw new InvalidOperationException("Graph node limit.");
            var expanded = new List<string>();
            var depths = new List<int>();
            var refs = 0;
            var partsCount = 0;
            long expandedBytes = 0;
            (string Text, int Depth) Parts(JsonElement parts, int available)
            {
                if (parts.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Invalid graph parts.");
                var builder = new StringBuilder();
                var size = 0;
                var depth = 1;
                foreach (var part in parts.EnumerateArray())
                {
                    if (++partsCount > MaxNodes) throw new InvalidOperationException("Graph part limit.");
                    string text;
                    if (part.ValueKind == JsonValueKind.String) text = part.GetString()!;
                    else
                    {
                        if (part.ValueKind != JsonValueKind.Object || part.EnumerateObject().Count() != 1
                            || !part.TryGetProperty("r", out var r) || !r.TryGetInt32(out var id)
                            || id < 0 || id >= available || ++refs > MaxRefs) throw new InvalidOperationException("Invalid graph reference.");
                        text = expanded[id];
                        depth = Math.Max(depth, checked(depths[id] + 1));
                    }
                    size = checked(size + Encoding.UTF8.GetByteCount(text));
                    if (size > MaxBytes || depth > MaxDepth) throw new InvalidOperationException("Graph expansion limit.");
                    builder.Append(text);
                }
                return (builder.ToString(), depth);
            }
            for (var i = 0; i < values.GetArrayLength(); i++)
            {
                var value = Parts(values[i], i);
                expandedBytes = checked(expandedBytes + Encoding.UTF8.GetByteCount(value.Text));
                if (expandedBytes > 8L * MaxBytes) throw new InvalidOperationException("Graph aggregate expansion limit.");
                expanded.Add(value.Text);
                depths.Add(value.Depth);
            }
            var result = Parts(graph.GetProperty("root"), values.GetArrayLength()).Text;
            using var document = JsonDocument.Parse(result, new JsonDocumentOptions { MaxDepth = MaxDepth });
            return result;
        }
    }

    /// <summary>Measures graph encoding against raw answered frame data.</summary>
    private static void MeasureAnsweredGraphPrototype(CandidateFrame frame, JsonElement raw)
    {
        var graph = AnswerGraphPrototype.Encode(raw.GetRawText());
        Assert.Equal(raw.GetRawText(), AnswerGraphPrototype.Expand(graph));
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var type = typeof(TimelineFactGuidedCandidateDecisionAgent);
        var instructions = (string)type.GetField("Instructions", flags)!.GetRawConstantValue()! + "\n" + GraphDirections;
        var schema = (JsonElement)type.GetField("Schema", flags)!.GetValue(null)!;
        var payload = TimelineFactStructuredResponse.SerializeInput(new { inputId = Guid.NewGuid().ToString("D"),
            candidateId = $"{frame.Candidate.EntryId:D}:{frame.Candidate.GenerationId:D}:{frame.Candidate.AdditionId:D}",
            viewId = frame.View.ViewId.ToString("D"), responseId = frame.ResponseId.ToString("D"),
            candidate = frame.Candidate, view = frame.View, evidence = graph });
        var chat = CustomOpenAIClient.StrictJsonSchemaOptions(schema, "guided_candidate_decision");
        chat.MaxOutputTokens = TimelineFactReviewOptions.OutputTokens;
        Microsoft.Extensions.AI.ChatMessage[] messages = [new(Microsoft.Extensions.AI.ChatRole.System, instructions), new(Microsoft.Extensions.AI.ChatRole.User, payload)];
        var units = new AgentRequestTokenCounter().CountTokens(messages, chat, default);
        Console.WriteLine($"answer-graph rawBytes={Encoding.UTF8.GetByteCount(raw.GetRawText())} graphBytes={Encoding.UTF8.GetByteCount(graph.GetRawText())} derivedEnvelopeBytes={Encoding.UTF8.GetByteCount(payload)} derivedUnits={units} allowance=121856 margin={121856 - units}");
        try { AgentInputBudget.Admit(messages, chat, new(128000, 2048), default); Console.WriteLine("answer-graph derivedPreliminary=admitted"); }
        catch (AgentInputBudgetException error) { Console.WriteLine($"answer-graph derivedPreliminary={error.Reason}"); }
    }

    /// <summary>Checks lossless literals, ordering, raw numbers, and nested shared values in the graph prototype.</summary>
    [Fact]
    public void Answer_graph_prototype_preserves_literals_order_raw_numbers_and_nested_sharing()
    {
        var literal = """ { "a/b~c": [ {"$ref":"/values/0","tag":{"r":0},"n":-0,"d":1.2300e+04,"u":"e\u0301 / \u00e9 / \ud83e\udded"}, {"$ref":"/values/0","tag":{"r":0},"n":-0,"d":1.2300e+04,"u":"e\u0301 / \u00e9 / \ud83e\udded"} ], "q":["same?","same?"] } """;
        var graph = AnswerGraphPrototype.Encode(literal);
        Assert.Equal(literal, AnswerGraphPrototype.Expand(graph));
        Assert.Equal(graph.GetRawText(), AnswerGraphPrototype.Encode(literal).GetRawText());
        Assert.NotEmpty(graph.GetProperty("values").EnumerateArray());
    }

    /// <summary>Rejects malformed, recursive, and out-of-range references in the prototype graph.</summary>
    [Theory]
    [InlineData("{\"format\":\"segment-graph-v1\",\"values\":[[{\"r\":0}]],\"root\":[]}")]
    [InlineData("{\"format\":\"segment-graph-v1\",\"values\":[],\"root\":[{\"r\":0}]}")]
    [InlineData("{\"format\":\"segment-graph-v1\",\"values\":[],\"root\":[{\"r\":-1}]}")]
    [InlineData("{\"format\":\"segment-graph-v1\",\"values\":[],\"root\":[{\"r\":0,\"extra\":1}]}")]
    [InlineData("{\"format\":\"segment-graph-v1\",\"values\":[],\"root\":[7]}")]
    public void Answer_graph_prototype_rejects_malformed_or_recursive_references(string text)
    {
        using var document = JsonDocument.Parse(text);
        Assert.ThrowsAny<Exception>(() => AnswerGraphPrototype.Expand(document.RootElement));
    }

    /// <summary>Exercises the prototype's expansion depth and byte limits.</summary>
    [Fact]
    public void Answer_graph_prototype_rejects_oversized_and_excessively_deep_expansion()
    {
        var values = new JsonArray(new JsonArray("\"" + new string('x', 1024 * 1024) + "\""));
        values.Add(new JsonArray(new JsonObject { ["r"] = 0 }, new JsonObject { ["r"] = 0 }));
        values.Add(new JsonArray(new JsonObject { ["r"] = 1 }, new JsonObject { ["r"] = 1 }));
        values.Add(new JsonArray(new JsonObject { ["r"] = 2 }, new JsonObject { ["r"] = 2 }, new JsonObject { ["r"] = 0 }));
        var graph = JsonSerializer.SerializeToElement(new { format = "segment-graph-v1", values, root = new JsonArray(new JsonObject { ["r"] = 3 }) });
        Assert.Throws<InvalidOperationException>(() => AnswerGraphPrototype.Expand(graph));
        var deep = new JsonArray(new JsonArray("0"));
        for (var i = 1; i < 65; i++) deep.Add(new JsonArray(new JsonObject { ["r"] = i - 1 }));
        var chain = JsonSerializer.SerializeToElement(new { format = "segment-graph-v1", values = deep, root = new JsonArray(new JsonObject { ["r"] = 64 }) });
        Assert.Throws<InvalidOperationException>(() => AnswerGraphPrototype.Expand(chain));
    }

    /// <summary>Observes decision harness construction while forwarding to the native client.</summary>
    /// <param name="inner">The client used for actual native dispatch.</param>
    private sealed class DecisionProbe(CustomOpenAIClient inner) : ICustomChatClient, ICustomAgentClient
    {
        internal int Factories;

        /// <summary>Passes ordinary chat-client acquisition through to the native client.</summary>
        public Microsoft.Extensions.AI.IChatClient GetChatClient(string model) => inner.GetChatClient(model);

        /// <summary>Observes regular agent construction and delegates it to the underlying client.</summary>
        public Microsoft.Agents.AI.AIAgent CreateAgent(string model, string name, string instructions, List<Microsoft.Extensions.AI.AITool> tools)
        {
            Factories++;
            return inner.CreateAgent(model, name, instructions, tools);
        }

        /// <summary>Forwards native harness construction to the underlying client.</summary>
        public Microsoft.Agents.AI.AIAgent CreateHarnessAgent(string model, string name, string instructions, List<Microsoft.Extensions.AI.AITool> tools)
            => inner.CreateHarnessAgent(model, name, instructions, tools);
    }

    /// <summary>Checks that sharing can find repeats within unique parents without merging distinct source identities.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Successor_sharing_descends_unique_parents_and_preserves_exact_source_identity(bool different)
    {
        using var document = JsonDocument.Parse("""
            {"nativeQuestions":[],"a/b~c":{"payload":{"unique":1,"Identity":{"text":"identity that must remain complete and literal","n":9007199254740993,"decimal":1.2300e+04},"Source":{"text":"  e\u0301 / \u00e9 / \ud83e\udded\r\n","marker":{"$ref":"/values/0"},"zero":-0,"ordered":[3,null,1,1]}}},"other":{"payload":{"unique":2}}}
            """);
        var node = JsonNode.Parse(document.RootElement.GetRawText())!;
        foreach (var field in new[] { "Identity", "Source" }) node["other"]!["payload"]![field] = node["a/b~c"]!["payload"]![field]!.DeepClone();
        if (different) node["other"]!["payload"]!["Source"]!["zero"] = 0;
        var raw = JsonSerializer.SerializeToElement(node, JsonSerializerOptions.Web);
        var encoded = TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw);
        Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(encoded).GetRawText());
        Assert.Equal(encoded.GetRawText(), TimelineFactGuidedToolConversation.EncodeCandidateFrame(raw).GetRawText());
        var references = encoded.GetProperty("references");
        Assert.Contains(references.EnumerateObject(), x => x.Name == "/a~1b~0c/payload/Identity");
        Assert.Equal(!different, references.TryGetProperty("/other/payload/Source", out _));
        Assert.DoesNotContain(references.EnumerateObject(), x => x.Name is "/a~1b~0c/payload" or "/other/payload");
        var plain = JsonSerializer.SerializeToElement(new { format = encoded.GetProperty("format"),
            referenceRule = encoded.GetProperty("referenceRule"), frame = raw, values = Array.Empty<object>(),
            references = new Dictionary<string, string>(), nativeQuestions = raw.GetProperty("nativeQuestions") }, JsonSerializerOptions.Web);
        Assert.True(Encoding.UTF8.GetByteCount(encoded.GetRawText()) < Encoding.UTF8.GetByteCount(plain.GetRawText()));
    }

    /// <summary>Resumes the same candidate after answering and carries the original guided literal through a native decision.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Answered_round_continues_same_candidate_through_native_GUIDED_delivery_and_real_decision(bool cancel)
    {
        await using var f = await Fixture.CreateAsync(covered: true);
        using var first = new Native(f, await f.CreateOwnedAsync());
        first.Provider.Questions = DecisionQuestions();
        var firstFrame = await DecisionFrameAsync(first, new PairProvider(), 1);
        var firstProvider = new SharedDecisionProvider { Mode = "unresolved-extra" };
        using var firstHttp = new HttpClient(firstProvider);
        var unresolved = await first.Conversation.DecideCandidateAsync(firstFrame, DecisionJudge(firstHttp));
        await first.Conversation.AdvanceCandidateAsync(unresolved);
        var paused = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        var round = Assert.IsType<TimelineFactGuidedQuestionRound>(paused.UnansweredRound);
        Assert.Equal(unresolved.Result.Questions.Select(x => x.Question), round.Questions.Select(x => x.Text));
        Assert.Equal(DecisionQuestions().Select(x => (x.Question, x.Reason)), unresolved.Result.Questions.Take(2).Select(x => (x.Question, x.Reason)));
        Assert.Equal("Which scope applies?", unresolved.Result.Questions[2].Question);
        Assert.Equal(f.Operation.Candidate, paused.CurrentCandidate);
        Assert.Empty(f.Store.GetProgress(f.Handle, f.Baseline)!.ConfirmedCandidates);
        Assert.Null(f.Store.ReserveOperation(f.Handle, f.Baseline, paused.Version, f.Operation.Candidate));
        var texts = new[] { "  Alice owns delivery.\r\n", "Delivery only.", "No testing." };
        var submitted = round.Questions.Select((q, i) => new TimelineFactGuidedAnswerInput(q.Id, texts[i])).ToArray();
        Assert.True(f.Store.SubmitAnswers(f.Handle, f.Baseline, paused.Version, round.Candidate, submitted));
        var answered = f.Store.GetQuestions(f.Handle, f.Baseline)!;
        Assert.Null(answered.UnansweredRound);
        Assert.Equal(paused.Version + 1, answered.Version);
        Assert.Equal(texts, answered.Answers.Select(x => x.Text));
        Assert.Equal(round.Questions.Select(x => x.Id), answered.Answers.Select(x => x.QuestionId));
        Assert.All(answered.Answers, x =>
        {
            Assert.NotEqual(Guid.Empty, x.Id);
            Assert.Equal(f.Caller.ActorId, x.OwnerId);
            Assert.Equal(f.Handle.Id, x.SessionId);
            Assert.Equal(round.Candidate, x.Candidate);
            Assert.Equal(round.Number, x.Round);
        });
        var afterAnswers = f.Progress();
        Assert.False(f.Store.SubmitAnswers(f.Handle, f.Baseline, paused.Version, round.Candidate, submitted));
        f.AssertUnchanged(afterAnswers);
        using var operation = f.Store.ReserveOperation(f.Handle, f.Baseline, answered.Version, round.Candidate)!;
        Assert.NotNull(operation);
        Assert.NotSame(f.Operation, operation);
        Assert.Equal(answered.Version + 1, operation.Version);
        Assert.Equal(f.Operation.Candidate, operation.Candidate);
        var pin = f.Store.AcquireCurrentView(f.Handle, f.Baseline, operation)!;
        Assert.NotSame(f.Pin, pin);
        Assert.Same(f.Pin.View, pin.View); // Unresolved effects were never installed.
        Assert.Empty(pin.View.Responses);
        Assert.False(f.Store.ValidateCurrentView(f.Handle, f.Baseline, operation, f.Pin));
        var input = await TimelineFactGuidedReviewInput.CreateOwnedAsync(f.Store, f.Handle, f.Baseline, operation, pin, () => f.Caller, f.Fresh);
        Assert.Same(f.Original, input.Original);
        using var native = new Native(f, input, operation: operation);
        native.Provider.WithAnswers = true;
        var provider = new SharedDecisionProvider { Mode = "answered", CompactResponses = true };
        using var http = new HttpClient(provider);
        var probe = new DecisionProbe(new CustomOpenAIClient("fake-offline-credential", http));
        try
        {
            var frame = await DecisionFrameAsync(native, new PairProvider(), 1, pin.View);
            Assert.Equal(operation.Candidate, frame.Candidate);
            Assert.Same(pin.View, frame.Coverage.Prospective.Previous);
            var raw = ExpectedUnsharedFrame(f, frame.Coverage, operation);
            var measured = await (await TimelineFactGuidedToolConversation.DecisionCapability.IssueAsync(native.Conversation, frame, default))
                .ReadAsync($"response:{frame.ResponseId:D}", default);
            var nativeResponse = raw.GetProperty("nativeResponses")[0];
            Assert.True(JsonElement.DeepEquals(nativeResponse.GetProperty("assignments"), measured.GetProperty("assignments")));
            Assert.True(JsonElement.DeepEquals(nativeResponse.GetProperty("outputs"), measured.GetProperty("outputs")));
            Assert.True(JsonElement.DeepEquals(nativeResponse.GetProperty("intents"), measured.GetProperty("intents")));
            Assert.True(JsonElement.DeepEquals(nativeResponse.GetProperty("parsedResponse").GetProperty("questions"), measured.GetProperty("questions")));
            Assert.False(measured.TryGetProperty("originalEvidence", out _));
            Assert.False(measured.TryGetProperty("retainedEvidence", out _));
            Assert.Equal("current", measured.GetProperty("source").GetProperty("section").GetString());
            Assert.True(JsonElement.DeepEquals(JsonSerializer.SerializeToElement(operation.Candidate, JsonSerializerOptions.Web),
                measured.GetProperty("source").GetProperty("candidate")));
            Console.WriteLine($"answered responseProjectionUtf8Bytes={Encoding.UTF8.GetByteCount(nativeResponse.GetRawText())} actualResponseUtf8Bytes={Encoding.UTF8.GetByteCount(measured.GetRawText())}");
            Assert.Equal(raw.GetRawText(), TimelineFactGuidedToolConversation.ExpandCandidateFrame(frame.Evidence).GetRawText());
            var retained = raw.GetProperty("executionEvidence").Deserialize<TimelineFactGuidedRetainedTool[]>(JsonSerializerOptions.Web)!;
            Assert.Equal(new[] { "read_current_source", "discover_effective_state", "read_guided_answers" }, retained.Select(x => x.Tool));
            var delivered = retained[2].Payload.Deserialize<TimelineFactGuidedAnswerPayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(operation.Candidate, delivered.RequestingCandidate);
            Assert.Equal(texts, delivered.Passages.Select(x => x.Text));
            Assert.Equal(round.Questions.Select(x => x.Text), delivered.Passages.Select(x => x.Question));
            Assert.Equal(answered.Answers.Select(x => x.Id), delivered.Passages.Select(x => x.Reference.AnswerId));
            Assert.All(delivered.Passages, x =>
            {
                Assert.Equal("GUIDED", x.Reference.Namespace);
                Assert.Equal(f.Caller.ActorId, x.Reference.OwnerId);
                Assert.Equal(round.Number, x.Reference.Round);
                Assert.Equal(0, x.Start);
                Assert.Equal(x.Text.Length, x.Length);
            });
            var response = Assert.Single(frame.Coverage.Prospective.Next.Responses);
            var origin = Assert.Single(Assert.Single(response.Outputs).Evidence.NativeOrigins!);
            Assert.Equal("GUIDED", origin.Namespace);
            Assert.Equal(delivered.Passages[0].Reference, origin.Guided);
            Assert.Equal(texts[0], origin.Quote);
            var source = response.ResolveNativeSource(frame.Coverage.Prospective.Next, pin.View.Anchor);
            Assert.Equal(3, source.RetainedEvidence.GetArrayLength());
            LogSuccessorPreliminary(frame, raw);
            ObserveCompatibleAnswerGroups(frame, raw);
            MeasureAnsweredGraphPrototype(frame, raw);
            var outcome = await native.Conversation.DecideCandidateAsync(frame,
                new TimelineFactGuidedCandidateDecisionAgent(probe, "gpt-4o-mini"));
            var actual = provider.Input.GetProperty("evidence");
            Assert.Equal(answered.Answers.Select(x => x.Id), actual.GetProperty("answerIds").EnumerateArray().Select(x => x.GetGuid()));
            Assert.Equal(new[] { response.Id }, actual.GetProperty("responseIds").EnumerateArray().Select(x => x.GetGuid()));
            Assert.True(JsonElement.DeepEquals(raw.GetProperty("findings"), actual.GetProperty("findings")));
            Assert.Equal(f.Original.Source.Title, provider.OriginalEvidence.GetProperty("source").GetProperty("title").GetString());
            Assert.Equal(f.Original.Source.Content, provider.OriginalEvidence.GetProperty("source").GetProperty("content").GetString());
            var actualCurrent = provider.CurrentEvidence.Deserialize<TimelineFactGuidedCurrentSourcePayload>(JsonSerializerOptions.Web)!;
            Assert.Equal(operation.Candidate, actualCurrent.CandidateId);
            Assert.Equal(input.Select(operation.Candidate).Passages, actualCurrent.Passages);
            Assert.True(JsonElement.DeepEquals(measured, TimelineFactGuidedToolConversation.DecisionCapability.ExpandCompactResponse(
                provider.ResponseEvidence, actual, provider.CurrentEvidence, provider.AnswerEvidence)));
            Assert.Equal(new[] { "base", "answers", $"compact-response:{frame.ResponseId:D}" }, provider.RequestedSections);
            var actualAnswers = provider.AnswerEvidence.EnumerateArray().ToArray();
            Assert.Equal(texts, actualAnswers.Select(x => x.GetProperty("text").GetString()));
            Assert.Equal(round.Questions.Select(x => x.Text), actualAnswers.Select(x => x.GetProperty("question").GetString()));
            Assert.Equal(delivered.Passages.Select(x => x.Reference), actualAnswers.Select(x =>
                x.GetProperty("reference").Deserialize<TimelineFactGuidedAnswerReference>(JsonSerializerOptions.Web)));
            Assert.All(actualAnswers, x =>
            {
                Assert.Equal(0, x.GetProperty("start").GetInt32());
                Assert.Equal(x.GetProperty("text").GetString()!.Length, x.GetProperty("length").GetInt32());
                Assert.Equal(x.GetProperty("text").GetString(), x.GetProperty("quote").GetString());
            });
            Assert.Equal(4, provider.ActualRequestBytes.Count);
            Assert.Equal(4, provider.ActualInputCosts.Count);
            Assert.Equal(new[] { 1, 2, 3, 4 }, provider.ActualReservations);
            Assert.All(provider.ActualInputCosts, count => Assert.InRange(count, 0, 121856));
            Assert.Equal("Resolved", outcome.Result.Decision);
            Assert.Empty(outcome.Result.Questions);
            Assert.Same(outcome, await native.Conversation.RequireIssuedCandidateOutcomeAsync(outcome));
            if (cancel) Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
            var expected = f.Progress();
            if (cancel)
            {
                var error = await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome));
                Assert.True(error is TimelineFactConflictException or OperationCanceledException, error?.ToString());
                Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.AdvanceCandidateAsync(outcome)));
            }
            else
            {
                await native.Conversation.AdvanceCandidateAsync(outcome);
                var progress = f.Store.GetProgress(f.Handle, f.Baseline)!;
                Assert.Equal(operation.Version + 1, progress.Version);
                Assert.Equal(new[] { operation.Candidate }, progress.ConfirmedCandidates);
                Assert.Equal(f.Baseline.CandidateIds[1], progress.CurrentCandidate);
                Assert.Null(f.Store.GetQuestions(f.Handle, f.Baseline)!.UnansweredRound);
                Assert.False(f.Store.ValidateCurrentView(f.Handle, f.Baseline, operation, pin));
                using (var next = f.Store.ReserveOperation(f.Handle, f.Baseline, progress.Version, progress.CurrentCandidate!.Value)!)
                {
                    Assert.Same(frame.Coverage.Prospective.Next, f.Store.AcquireCurrentView(f.Handle, f.Baseline, next)!.View);
                    Assert.True(f.Store.GetProgress(f.Handle, f.Baseline)!.OperationInFlight);
                }
                Assert.False(f.Store.GetProgress(f.Handle, f.Baseline)!.OperationInFlight);
                expected = f.Progress();
            }
            Assert.False(f.Store.SubmitAnswers(f.Handle, f.Baseline, paused.Version, round.Candidate, submitted));
            var stale = await Record.ExceptionAsync(() => first.Conversation.AdvanceCandidateAsync(unresolved));
            Assert.True(stale is TimelineFactConflictException or OperationCanceledException, stale?.ToString());
            Assert.Equal(new[] { "original", "current", $"response:{firstFrame.ResponseId:D}" }, firstProvider.RequestedSections);
            Assert.Equal(firstProvider.RequestedSections.Count + 1, firstProvider.Calls);
            Assert.Equal(4, provider.Calls);
            Assert.Equal(1, probe.Factories);
            Assert.Equal(4, native.Provider.Requests);
            f.AssertUnchanged(expected);
        }
        finally { Console.WriteLine($"answered nativeHTTP={native.Provider.Requests} decisionFactories={probe.Factories} decisionHTTP={provider.Calls} actualBytes=[{string.Join(',', provider.ActualRequestBytes)}] actualCounter=[{string.Join(',', provider.ActualInputCosts)}] reservations=[{string.Join(',', provider.ActualReservations)}] requested=[{string.Join(',', provider.RequestedSections.Select(x => x.Split(':')[0]))}]"); }
    }

    /// <summary>Provides questions with equal literal text and distinct reasons to check ordering and identity.</summary>
    private static TimelineFactGuidedWireQuestion[] DecisionQuestions()
        => [new("  Duplicate?\r\n🧭", " first reason "), new("  Duplicate?\r\n🧭", "second reason")];

    /// <summary>Issues a native response, projects active outputs, completes pair coverage, and captures the decision frame.</summary>
    private static async Task<CandidateFrame> DecisionFrameAsync(Native native, PairProvider pair, int outputs = 3,
        TimelineFactGuidedEffectiveState? previous = null)
    {
        native.Provider.WithTool = native.Provider.Nonempty = true;
        native.Provider.OutputCount = outputs;
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        var active = (previous?.ActiveOutputIds ?? []).Concat(response.Outputs.Select(x => x.Id));
        var prospective = await native.Conversation.PrepareProspectiveAsync(execution, active, previous?.SelectedIntents.Select(x => x.Id) ?? []);
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        return await native.Conversation.PrepareCandidateFrameAsync(coverage);
    }

    /// <summary>Creates the real candidate decision agent over the supplied scripted transport.</summary>
    private static TimelineFactGuidedCandidateDecisionAgent DecisionJudge(HttpClient http)
        => new(new CustomOpenAIClient("fake-offline-credential", http), "gpt-4o-mini");

    /// <summary>Waits for the native transport barrier while surfacing an earlier decision failure instead of timing out.</summary>
    private static async Task DecisionEnteredAsync(SharedDecisionProvider provider, Task<OutcomeReceipt> pending)
    {
        await Task.WhenAny(provider.Entered.Task, pending).WaitAsync(TimeSpan.FromSeconds(10));
        if (pending.IsCompleted) await pending; // Surface pre-dispatch failure, never mislabel an unentered timeout.
        await provider.Entered.Task;
        Assert.False(pending.IsCompleted);
    }
    // End B2 encoded owner integration tests.

    // Whole-response access authenticates frozen DATA, not an installed prefix or live permission.
    /// <summary>Preserves the original whole-response data while revalidating its current owner on access.</summary>
    [Theory]
    [InlineData(0, "retire")]
    [InlineData(1, "retire")]
    [InlineData(0, "cancel")]
    [InlineData(0, "source")]
    [InlineData(0, "permission")]
    public async Task Whole_response_source_is_exact_frozen_data_while_current_owner_still_revalidates(int outputs, string change)
    {
        await using var f = await Fixture.CreateAsync();
        var input = await f.CreateOwnedAsync();
        using var native = new Native(f, input);
        native.Provider.WithTool = native.Provider.Nonempty = true;
        native.Provider.OutputCount = outputs;
        native.Provider.Questions = DecisionQuestions();
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        var prospective = await native.Conversation.PrepareProspectiveAsync(execution, response.Outputs.Select(x => x.Id), []);
        var pair = new PairProvider { States = ["Compatible"] };
        using var http = new HttpClient(pair);
        var coverage = await native.Conversation.CompleteActivePairsAsync(prospective, PairJudge(http));
        var frame = await native.Conversation.PrepareCandidateFrameAsync(coverage);
        var source = response.ResolveNativeSource(prospective.Next, prospective.Next.Anchor);
        Assert.Same(source, response.ResolveNativeSource(prospective.Next, prospective.Next.Anchor));
        Assert.Same(source, TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(response, prospective.Next));
        if (outputs != 0) Assert.Same(source, response.ResolveNativeSource(prospective.Next, prospective.Next.Anchor, response.Outputs[0]));
        Assert.Equal(execution.UnadmittedResult.GetRawText(), source.Response.GetRawText());
        Assert.Equal(JsonSerializer.Serialize(execution.RetainedEvidence), source.RetainedEvidence.GetRawText());
        var selected = input.Select(f.Operation.Candidate);
        Assert.Equal(JsonSerializer.Serialize(new { input.Baseline.Identity, selected.Id, selected.Candidate,
            selected.Passages, input.Original.Source, input.Original.Questions }), source.OriginalEvidence.GetRawText());
        Assert.Equal(f.Handle.Id, source.SessionId);
        Assert.Equal(f.Operation.Candidate, source.Candidate);
        Assert.Equal(f.Operation.Version, source.OperationVersion);
        if (change is "source" or "permission")
        {
            await using var db = f.Seed.Unguarded();
            if (change == "source") (await db.Set<TimelineEntry>().SingleAsync(x => x.Id == f.Seed.Entry.Id)).Content += " changed";
            else (await db.Set<Project>().SingleAsync()).OwnerId = Guid.NewGuid();
            await db.SaveChangesAsync(); // Explicit fixture mutation, not provenance readback.
        }
        else if (change == "cancel") Assert.True(f.Store.Cancel(f.Handle, f.Baseline));
        else
        {
            Assert.True(f.Operation.TryComplete());
            Assert.False(f.Operation.Lifetime.IsCancellationRequested);
        }
        var before = f.Progress();
        Assert.Same(source, response.ResolveNativeSource(prospective.Next, prospective.Next.Anchor));
        var error = await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateFrameAsync(frame));
        Assert.True(error is TimelineFactConflictException or OperationCanceledException or UnauthorizedAccessException, error?.ToString());
        Assert.Same(error, await Record.ExceptionAsync(() => native.Conversation.RequireIssuedCandidateFrameAsync(frame)));
        Assert.Equal(2, native.Provider.Requests);
        Assert.Empty(pair.Inputs);
        Assert.Same(f.Pin.View, prospective.Previous);
        f.AssertUnchanged(before);
    }

    /// <summary>Rejects structural receipt reuse across receivers, source positions, or output identities.</summary>
    [Fact]
    public async Task Whole_response_source_native_DATA_prefixes_reject_foreign_receivers_positions_and_outputs()
    {
        await using var f = await Fixture.CreateAsync();
        TimelineFactGuidedReviewInput input;
        await using (var db = f.Open())
            input = await TimelineFactGuidedReviewInput.CaptureAsync(db, f.Caller.Scope, f.Caller.ActorId, false);
        var handle = f.Store.Register(input.Baseline);
        var initial = TimelineFactGuidedEffectiveState.Empty(new(handle.Id, input.Baseline, input.Original.Facts));
        var before = f.Progress();
        var empty = await EmitFrozenSourceDataAsync(f, input, handle, initial, 0);
        var first = initial.Prepare(initial.Anchor, initial.Identity, [empty], [], []).Next;
        var emptySource = empty.ResolveNativeSource(first, first.Anchor);
        var second = await EmitFrozenSourceDataAsync(f, input, handle, first, 1);
        var third = await EmitFrozenSourceDataAsync(f, input, handle, first, 0);
        var active = second.Outputs.Select(x => x.Id).ToArray();
        var proper = first.Prepare(first.Anchor, first.Identity, [second], active, []).Next;
        var displaced = first.Prepare(first.Anchor, first.Identity, [third, second], active, []).Next;
        var source = second.ResolveNativeSource(proper, proper.Anchor);
        Assert.Same(emptySource, empty.ResolveNativeSource(proper, proper.Anchor));
        Assert.Same(emptySource, TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(empty, proper));
        Assert.Same(source, second.ResolveNativeSource(proper, proper.Anchor, second.Outputs[0]));
        Assert.Same(source, TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(second, proper));
        Assert.Same(third.ResolveNativeSource(displaced, displaced.Anchor), TimelineFactGuidedToolConversation.RequirePriorCandidateFrameSource(third, displaced));
        proper.RequireNativeSources();
        var clone = TimelineFactGuidedResponse.PrepareOriginal(initial, emptySource); // Negative DATA branch, no owner-root mintage.
        var alternate = initial.Prepare(initial.Anchor, initial.Identity, [clone], [], []).Next;
        var legacy = TimelineFactGuidedResponse.Issue(initial, 7, new(), [], [], []);
        var legacyView = initial.Prepare(initial.Anchor, initial.Identity, [legacy], [], []).Next;
        var foreignAnchor = new TimelineFactGuidedAnchor(Guid.NewGuid(), input.Baseline, input.Original.Facts);
        var foreignView = TimelineFactGuidedEffectiveState.Empty(foreignAnchor);
        Assert.Throws<ArgumentException>(() => clone.ResolveNativeSource(first, first.Anchor));
        Assert.Throws<ArgumentException>(() => legacy.ResolveNativeSource(legacyView, legacyView.Anchor));
        Assert.Throws<ArgumentException>(() => empty.ResolveNativeSource(first, foreignAnchor));
        Assert.Throws<ArgumentException>(() => empty.ResolveNativeSource(foreignView, foreignAnchor));
        Assert.Throws<ArgumentException>(() => empty.ResolveNativeSource(initial, initial.Anchor));
        Assert.Throws<ArgumentException>(() => second.ResolveNativeSource(first, first.Anchor));
        Assert.Throws<ArgumentException>(() => second.ResolveNativeSource(displaced, displaced.Anchor));
        Assert.Throws<ArgumentException>(() => displaced.RequireNativeSources());
        Assert.Throws<ArgumentException>(() => alternate.Prepare(alternate.Anchor, alternate.Identity, [second], active, []));
        Assert.Throws<ArgumentException>(() => initial.Prepare(initial.Anchor, initial.Identity, [second], active, []));
        Assert.Throws<ArgumentException>(() => second.ResolveNativeSource(proper, proper.Anchor, second.Outputs[0] with { }));
        Assert.Throws<ArgumentException>(() => empty.ResolveNativeSource(proper, proper.Anchor, second.Outputs[0]));
        Assert.Empty(first.Catalogue);
        Assert.Empty(f.Pin.View.Responses); // These are authentic native-backed DATA views, never installed owner prefixes.
        f.AssertUnchanged(before);
    }

    /// <summary>Issues native response data for the frozen source comparisons.</summary>
    private static async Task<TimelineFactGuidedResponse> EmitFrozenSourceDataAsync(Fixture f,
        TimelineFactGuidedReviewInput input, TimelineFactGuidedSessionHandle handle,
        TimelineFactGuidedEffectiveState previous, int outputs)
    {
        var version = f.Store.GetProgress(handle, input.Baseline)!.Version;
        using var operation = f.Store.ReserveOperation(handle, input.Baseline, version, input.Baseline.CandidateIds[0])!;
        Assert.NotNull(operation);
        using var native = new Native(f, input, previous, operation, handle);
        native.Provider.WithTool = native.Provider.Nonempty = true;
        native.Provider.OutputCount = outputs;
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        Assert.Equal(2, native.Provider.Requests);
        return response; // Old producer operation/client retire here; no live resources enter the returned proof.
    }
    // End whole-response frozen-source tests.

    /// <summary>Prepares a genuine prospective view with the requested active membership for pair coverage.</summary>
    private static async Task<ProspectiveReceipt> CoverageViewAsync(Native native, int active)
    {
        native.Provider.WithTool = native.Provider.Nonempty = true;
        native.Provider.OutputCount = 3;
        var execution = await native.RunAsync();
        var response = await native.IssueAsync(execution);
        return await native.Conversation.PrepareProspectiveAsync(execution, response.Outputs.Take(active).Select(x => x.Id), []);
    }

    /// <summary>Creates a native pair judge over the local fixture transport.</summary>
    private static TimelineFactGuidedPairJudgmentAgent PairJudge(HttpClient http)
        => new(new CustomOpenAIClient("fake-offline-credential", http), "gpt-4o-mini");

    /// <summary>Scripts pair judgments with controlled state ordering and a selectable malformed reply.</summary>
    private sealed class PairProvider : HttpMessageHandler
    {
        internal readonly List<JsonElement> Inputs = [];
        internal string[] States = ["Conflict", "Unresolved", "Compatible"];
        internal int PauseAt, FailAt, MalformedAt;
        internal Action<int>? BeforeReply;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Echoes the actual pair identities with the selected judgment or malformed reply.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var packet = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            using var payload = JsonDocument.Parse(packet.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
            var input = payload.RootElement.Clone();
            Inputs.Add(input);
            var number = Inputs.Count;
            if (PauseAt == number)
            {
                Entered.TrySetResult();
                await Release.Task; // A real SDK await; the producer still validates the returned native reply.
            }
            BeforeReply?.Invoke(number);
            if (FailAt == number) return new(HttpStatusCode.TooManyRequests) { Content = new StringContent("{}") };
            var pair = input.GetProperty("pair");
            var reply = JsonSerializer.Serialize(new { inputId = input.GetProperty("inputId").GetString(),
                viewId = pair.GetProperty("sourceView").GetProperty("viewId").GetString(),
                leftId = pair.GetProperty("left").GetProperty("value").GetString(), rightId = pair.GetProperty("right").GetProperty("value").GetString(),
                state = States[(number - 1) % States.Length], rationale = "Synthetic semantic finding, not approval." });
            var body = JsonSerializer.Serialize(new { id = "offline-pair", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = "stop", message = new { role = "assistant", content = MalformedAt == number ? "{}" : reply } } } });
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Seeds persisted evidence and obtains a genuine registration, operation, and view pin.</summary>
    private sealed class Fixture : IAsyncDisposable
    {
        internal TimelineFactReviewFixture Seed = null!;
        internal TimelineFactReviewSnapshot Original = null!;
        internal TimelineFactGuidedSessionStore Store = new(4, TimeSpan.FromHours(1));
        internal TimelineFactGuidedSessionHandle Handle = null!;
        internal TimelineFactGuidedOperation Operation = null!;
        internal TimelineFactGuidedSessionStore.CurrentViewPin Pin = null!;
        internal TimelineFactGuidedCaller Caller = null!;

        /// <summary>Exposes the exact registered baseline from the pinned view.</summary>
        internal TimelineFactGuidedBaseline Baseline => Pin.View.Anchor.Baseline;
        internal readonly List<ProjectTimelineDbContext> Opened = [];
        internal Action<int>? OnOpen;
        private static readonly ReadHook SharedHook = new();

        /// <summary>Uses the shared materialization interceptor with per-flow callbacks.</summary>
        internal ReadHook Hook => SharedHook;
        private readonly WriteGuard writes = new();

        /// <summary>Creates durable history and current evidence before capturing and pinning the first guided candidate.</summary>
        internal static async Task<Fixture> CreateAsync(int metadata = 0, bool covered = false, bool single = false,
            TimeProvider? clock = null)
        {
            var f = new Fixture { Seed = await TimelineFactReviewFixture.CreateAsync() };
            if (clock is not null)
            {
                f.Store.Dispose();
                f.Store = new(4, TimeSpan.FromHours(1), clock);
            }
            await f.Seed.AcceptAsync("Alice owns delivery.", "alice");
            await f.Seed.NewSourceAsync();
            await using var raw = f.Seed.Unguarded();
            var timeline = await raw.Set<Timeline>().SingleAsync();
            var revision = timeline.FactRevision++;
            var id = Guid.NewGuid();
            var fingerprint = TimelineFactEvidence.Fingerprint(f.Seed.Entry);
            var claims = new[] { "Alice owns delivery.", "Bob owns testing." };
            if (covered) Array.Reverse(claims); // The store reserves the first durable candidate only.
            if (single) claims = claims.TakeLast(1).ToArray(); // Still genuinely persisted and captured before registration.
            var additions = claims.Select((claim, index) => new TimelineFactAddition
            {
                Id = Guid.Parse(index == 0 ? "ffffffff-ffff-ffff-ffff-ffffffffffff" : "00000000-0000-0000-0000-000000000001"),
                ProposalId = id, Claim = claim, EntityKey = "person", EntityType = "Person", SourceQuote = claim
            }).ToArray();
            var effective = TimelineEntryClarificationEvidence.EffectiveFingerprint(f.Seed.Entry, []);
            raw.AddRange(additions);
            raw.AddRange(new TimelineFactProposal { Id = id, EntryId = f.Seed.Entry.Id, Status = "Generated",
                ExpectedRevision = revision + 1, SourceFingerprint = fingerprint },
                new TimelineFactJob { Id = id, EntryId = f.Seed.Entry.Id, Kind = "Extraction", State = "Completed",
                    WorkKey = $"extraction:{f.Seed.Entry.Id:N}:{id:N}", SourceFingerprint = fingerprint, ExtractionRevision = revision,
                    ExtractionResultHash = TimelineFactEvidence.ResultHash(additions.OrderBy(x => x.Id).Select(TimelineFactEvidence.CandidateEvidence).ToArray()),
                    EffectiveInputFingerprint = metadata == 0 ? null : effective,
                    ExtractionInputJson = metadata == 0 ? null : JsonSerializer.Serialize(new TimelineExtractionSnapshot(
                        TimelineExtractionSource.From(f.Seed.Entry), new(id, fingerprint, effective, []), null)),
                    ExtractionSupportJson = metadata == 2 ? "[]" : null });
            await raw.SaveChangesAsync();
            f.Caller = new(f.Seed.Scope, f.Seed.Actor.Id, false);
            await using var capture = f.Open();
            f.Original = await TimelineFactReviewSnapshot.CaptureAsync(capture, new(capture, f.Caller.Scope, f.Caller.ActorId, false));
            f.Handle = f.Store.RegisterCaptured(f.Original, f.Caller.ActorId);
            var baseline = f.Store.Find(f.Handle, BaselineFor(f.Original, f.Caller))!.Baseline;
            f.Operation = f.Store.ReserveOperation(f.Handle, baseline, 0, baseline.CandidateIds[0])!;
            f.Pin = f.Store.AcquireCurrentView(f.Handle, baseline, f.Operation)!;
            f.Opened.Clear(); // Capture is separately disposed before the fixture is returned.
            return f;
        }

        /// <summary>Rebuilds a lookup baseline from persisted capture and caller scope.</summary>
        private static TimelineFactGuidedBaseline BaselineFor(TimelineFactReviewSnapshot s, TimelineFactGuidedCaller caller)
            => new(new(caller.ActorId, caller.Scope, s.ExpectedRevision, s.SourceFingerprint, s.SourceStatus, s.SourceCreatedAtUtc,
                s.Source.AuthorId, s.Source.EntryNumber, s.Generation!.Id, s.Generation.ExpectedRevision, s.Generation.ExtractionRevision!.Value,
                s.Generation.ResultHash!, s.Generation.EffectiveInputFingerprint, s.Generation.InputJson, s.Generation.SupportJson, s.Coverage),
                s.Generation.Candidates.Select(x => x.Id));

        /// <summary>Opens and records an instrumented context so tests can observe acquisition and disposal.</summary>
        internal ProjectTimelineDbContext Open()
        {
            var db = new ProjectTimelineDbContext(new DbContextOptionsBuilder<ProjectTimelineDbContext>(
                (DbContextOptions<ProjectTimelineDbContext>)Seed.Db.GetService<IDbContextOptions>()).AddInterceptors(writes, Hook).Options);
            Opened.Add(db);
            OnOpen?.Invoke(Opened.Count);
            return db;
        }

        /// <summary>Adapts context creation to the asynchronous acquisition delegate.</summary>
        internal Task<ProjectTimelineDbContext> Fresh(CancellationToken _) => Task.FromResult(Open());

        /// <summary>Requests owned input from the real store and exact retained pin, optionally substituting acquisition.</summary>
        internal Task<TimelineFactGuidedReviewInput> CreateOwnedAsync(
            Func<CancellationToken, Task<ProjectTimelineDbContext>>? fresh = null, CancellationToken ct = default)
            => TimelineFactGuidedReviewInput.CreateOwnedAsync(Store, Handle, Baseline, Operation, Pin, () => Caller, fresh ?? Fresh, ct);

        /// <summary>Serializes accounting and questions for exact comparisons.</summary>
        internal string Progress() => JsonSerializer.Serialize(new { Progress = Store.GetProgress(Handle, Baseline), Questions = Store.GetQuestions(Handle, Baseline) });

        /// <summary>Requires unchanged progress, no writes, and disposal of every tracked read context.</summary>
        internal void AssertUnchanged(string before)
        {
            Assert.Equal(before, Progress());
            Assert.Equal(0, writes.Attempts);
            Assert.All(Opened, db => Assert.Throws<ObjectDisposedException>(() => db.ChangeTracker.Entries().ToArray()));
        }

        /// <summary>Releases the operation and store before disposing the seed fixture.</summary>
        public async ValueTask DisposeAsync()
        {
            Operation.Dispose();
            Store.Dispose();
            await Seed.DisposeAsync();
        }
    }

    /// <summary>Drives native execution, readback, and issuance against an offline HTTP script.</summary>
    private sealed class Native : IDisposable
    {
        private readonly Fixture fixture;
        private readonly TimelineFactGuidedReviewInput input;
        private readonly TimelineFactGuidedSessionHandle handle;
        private readonly TimelineFactGuidedOperation operation;
        private readonly TimelineFactGuidedEffectiveState predecessor;
        private readonly TimelineFactGuidedCaller caller;
        private readonly HttpClient http;
        internal readonly OfflineProvider Provider = new();
        internal readonly TimelineFactGuidedToolConversation Conversation;
        internal int Factories;

        /// <summary>Binds a conversation to a genuine issued catalogue and the chosen owner and predecessor.</summary>
        internal Native(Fixture fixture, TimelineFactGuidedReviewInput input,
            TimelineFactGuidedEffectiveState? predecessor = null, TimelineFactGuidedOperation? operation = null,
            TimelineFactGuidedSessionHandle? handle = null, Func<TimelineFactGuidedCaller>? trustedCaller = null)
        {
            this.fixture = fixture;
            this.input = input;
            this.handle = handle ?? fixture.Handle;
            this.operation = operation ?? fixture.Operation;
            this.predecessor = predecessor ?? input.OwnedPin?.View
                ?? TimelineFactGuidedEffectiveState.Empty(new(this.handle.Id, input.Baseline, input.Original.Facts));
            caller = fixture.Caller;
            var catalogue = fixture.Store.IssueAnswerCatalogue(this.handle, input.Baseline,
                this.operation.Version, this.operation.Candidate, this.operation)!;
            Assert.NotNull(catalogue); // Wrong-operation tests still use a genuine current issued catalogue.
            Conversation = new(input, fixture.Store, this.handle, this.operation, catalogue,
                this.predecessor, trustedCaller ?? (() => fixture.Caller), fixture.Open);
            http = new(Provider);
        }

        /// <summary>Runs the authorized conversation and counts native provider factory creation.</summary>
        internal Task<TimelineFactGuidedExecution> RunAsync() => Conversation.RunAuthorizedAsync(() =>
        {
            Factories++;
            return CustomOpenAIClient.CreateReviewClient("fake-offline-credential", http, new(false));
        }, new { data = "one owned singleton" }, new());

        /// <summary>Requests readback for the supplied completion and original or substituted input.</summary>
        internal Task<TimelineFactGuidedExecution> ReadAsync(TimelineFactGuidedExecution completion,
            TimelineFactGuidedReviewInput? originalInput = null) => Conversation.RequireIssuedCompletionAsync(
                completion, originalInput ?? input, handle, operation, predecessor, caller);

        /// <summary>Requests issuance using the retained binding and the live answer catalogue.</summary>
        internal Task<TimelineFactGuidedResponse> IssueAsync(TimelineFactGuidedExecution execution) => Conversation.IssueOriginalResponseAsync(
            execution, input, handle, operation, predecessor, caller, fixture.Store,
            fixture.Store.IssueAnswerCatalogue(handle, input.Baseline, operation.Version, operation.Candidate, operation)!);

        /// <summary>Releases the client and offline HTTP handler.</summary>
        public void Dispose() => http.Dispose();
    }

    /// <summary>Scripts source and answer turns and optionally returns a late completion for retirement tests.</summary>
    private sealed class OfflineProvider : HttpMessageHandler
    {
        internal int Requests;
        internal bool WithTool;
        internal bool WithAnswers;
        internal bool Nonempty;
        internal int OutputCount = 1;
        internal int AnswerIndex;
        internal string[]? ClaimTexts;
        internal IReadOnlyList<TimelineFactGuidedWireQuestion> Questions = [];
        internal bool Pause;
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Produces the configured tool sequence and grounds final claims in the actual delivered return packet.</summary>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            if (Pause)
            {
                Entered.TrySetResult();
                await Release.Task; // Deliberately return a late native reply even if cancellation was requested.
            }
            var tool = WithTool && Requests == 1 || WithAnswers && (Requests is 2 or 3);
            var toolName = Requests == 1 ? "read_current_source" : Requests == 2 ? "discover_effective_state" : "read_guided_answers";
            var arguments = "{}";
            if (WithAnswers && Requests == 3)
            {
                using var packet = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var discovery = packet.RootElement.GetProperty("messages").EnumerateArray().Last(x => x.GetProperty("role").GetString() == "tool").GetProperty("content").GetString()!;
                using var data = JsonDocument.Parse(discovery);
                arguments = JsonSerializer.Serialize(new { answerIds = data.RootElement.GetProperty("guidedAnswers").EnumerateArray().Select(x => x.GetProperty("answerId").GetGuid()).ToArray() });
            }
            var final = "{\"additions\":[],\"invalidations\":[],\"questions\":[],\"invalidationAssessments\":[]}";
            if (Nonempty && !tool)
            {
                using var packet = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                var content = packet.RootElement.GetProperty("messages").EnumerateArray().Last(x => x.GetProperty("role").GetString() == "tool").GetProperty("content").GetString()!;
                TimelineFactGuidedWireOrigin origin;
                var claim = "Prospective native claim.";
                if (WithAnswers)
                {
                    var answer = JsonSerializer.Deserialize<TimelineFactGuidedAnswerPayload>(content, JsonSerializerOptions.Web)!.Passages[AnswerIndex];
                    origin = new("GUIDED", null, answer.Reference, answer.Start, answer.Length, answer.Text);
                    claim = answer.Text.Trim();
                }
                else
                {
                    var current = JsonSerializer.Deserialize<TimelineFactGuidedCurrentSourcePayload>(content, JsonSerializerOptions.Web)!;
                    var passage = current.Passages.First(x => x.Field == "Title");
                    origin = new("Current", new(current.CandidateId, current.SourceFingerprint,
                        passage.Id, passage.Field, passage.AnswerReference), null, passage.Start, passage.Length, passage.Text!);
                }
                final = JsonSerializer.Serialize(new TimelineFactGuidedReviewResult(Enumerable.Range(0, OutputCount).Select(i =>
                    new TimelineFactGuidedWireAddition(ClaimTexts?[i] ?? claim, "native", "Test", origin.Quote, [origin])).ToList(), [], Questions, []), TimelineFactGuidedReviewContract.Json);
            }
            object message = tool ? new { role = "assistant", content = (string?)null, tool_calls = new[] {
                new { id = Requests == 1 ? "owned-current" : Requests == 2 ? "owned-discover" : "owned-answers",
                    type = "function", function = new { name = toolName, arguments } } } }
                : new { role = "assistant", content = final };
            var body = JsonSerializer.Serialize(new { id = "offline-owned", model = "gpt-4o-mini", created = 0,
                choices = new[] { new { index = 0, finish_reason = tool ? "tool_calls" : "stop", message } },
                usage = new { prompt_tokens = 7, completion_tokens = 3, total_tokens = 10 } });
            return new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>Advances synthetic time to the fixture's session expiry boundary.</summary>
    private sealed class AdvanceClock : TimeProvider
    {
        private long timestamp;

        /// <summary>Reports timestamps in duration ticks.</summary>
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        /// <summary>Reads the current synthetic timestamp.</summary>
        public override long GetTimestamp() => timestamp;

        /// <summary>Advances to the one-hour expiry boundary without a real delay.</summary>
        internal void Advance() => timestamp += TimeSpan.FromHours(1).Ticks;
    }

    /// <summary>Triggers a one-shot race during materialization without modifying the entity.</summary>
    private sealed class ReadHook : IMaterializationInterceptor
    {
        /// <summary>Holds the callback so nested async flows consume the same one-shot action.</summary>
        /// <param name="action">The action to exchange atomically on the first materialization.</param>
        private sealed class Pending(Action? action)
        {
            internal Action? Action = action;
        }
        private readonly AsyncLocal<Pending?> once = new();

        /// <summary>Installs a pending one-shot action in the current async flow.</summary>
        internal Action? Once { get => once.Value?.Action; set => once.Value = new(value); }

        /// <summary>Consumes the pending action atomically and returns the unchanged entity.</summary>
        public object InitializedInstance(MaterializationInterceptionData data, object entity)
        {
            var pending = once.Value;
            var action = pending is null ? null : Interlocked.Exchange(ref pending.Action, null);
            action?.Invoke();
            return entity;
        }
    }

    /// <summary>Rejects any save attempted while acquiring or revalidating owned input.</summary>
    private sealed class WriteGuard : SaveChangesInterceptor
    {
        internal int Attempts;

        /// <summary>Counts and rejects a synchronous attempt to save.</summary>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            Attempts++;
            throw new InvalidOperationException("Owned input must not write.");
        }

        /// <summary>Counts and rejects an asynchronous attempt to save.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            Attempts++;
            throw new InvalidOperationException("Owned input must not write.");
        }
    }
}
