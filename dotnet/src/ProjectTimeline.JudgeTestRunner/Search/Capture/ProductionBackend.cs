using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.AgentModels;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents.Tracking;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>Safe discovery fields for an actor authorized to read a timeline's project.</summary>
/// <param name="ActorId">Active actor with read access.</param>
/// <param name="OwnerId">Project owner identifier.</param>
/// <param name="ProjectId">Project identifier.</param>
/// <param name="ProjectCode">Project code.</param>
/// <param name="ProjectName">Project display name.</param>
/// <param name="TimelineId">Timeline identifier.</param>
/// <param name="TimelineCode">Timeline code.</param>
/// <param name="TimelineName">Timeline display name.</param>
/// <param name="Coverage">Coverage observed for this actor and timeline.</param>
public sealed record ScopeCandidate(
    Guid ActorId,
    Guid OwnerId,
    Guid ProjectId,
    string ProjectCode,
    string ProjectName,
    Guid TimelineId,
    string TimelineCode,
    string TimelineName,
    TimelineFactInformationCoverage Coverage);

/// <summary>Separates scope inspection and search execution from the console and runner.</summary>
public interface IEvaluationBackend
{
    /// <summary>Lists readable candidate scopes and their coverage.</summary>
    Task<IReadOnlyList<ScopeCandidate>> ListScopesAsync(CancellationToken ct);

    /// <summary>Checks the requested scope and returns its observed coverage.</summary>
    Task<EvaluationScope> InspectAsync(EvaluatorCommand command, CancellationToken ct);

    /// <summary>Creates an isolated session for one search attempt.</summary>
    IScenarioSession CreateSession(EvaluatorCommand command);
}

/// <summary>Runs scope inspection and search using read-only database transactions.</summary>
/// <param name="connection">Connection string for the database context.</param>
/// <param name="apiKey">Credential for capture; not needed for inspection or listing.</param>
/// <param name="telemetryOptions">Explicit host content policy; omitted keeps capture private.</param>
public sealed class ProductionBackend(string connection, string? apiKey, AgentTelemetryOptions? telemetryOptions = null) : IEvaluationBackend
{
    private readonly AgentTelemetryOptions contentPolicy = telemetryOptions ?? new(false);
    /// <summary>Creates a database context that does not track queried entities by default.</summary>
    private ProjectTimelineDbContext CreateDb() => new(new DbContextOptionsBuilder<ProjectTimelineDbContext>()
        .UseNpgsql(connection)
        .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
        .Options);

    /// <summary>Starts a transaction guarded against writes, to be disposed without commit.</summary>
    private static async Task<IDbContextTransaction> ReadOnlyAsync(ProjectTimelineDbContext db, CancellationToken ct)
    {
        var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            // Enforce read-only behavior at the database, not just in the entity tracker.
            await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    /// <summary>Verifies that the requested scope has eligible facts before capture.</summary>
    public async Task<EvaluationScope> InspectAsync(EvaluatorCommand command, CancellationToken ct)
    {
        await using var db = CreateDb();
        await using var transaction = await ReadOnlyAsync(db, ct);
        return await InspectAsync(db, command, ct);
    }

    /// <summary>Checks actor and timeline identity and measures coverage under the caller's transaction.</summary>
    private static async Task<EvaluationScope> InspectAsync(
        ProjectTimelineDbContext db,
        EvaluatorCommand command,
        CancellationToken ct,
        bool requireFacts = true)
    {
        var role = await db.Users.Where(x => x.Id == command.ActorId && x.IsActive)
            .Select(x => x.UserRole.RoleName).SingleOrDefaultAsync(ct)
            ?? throw new ScopeSafetyException(ScopeFailure.ActorUnavailable);
        var project = await db.Timelines.Where(x => x.Id == command.TimelineId)
            .Select(x => (Guid?)x.ProjectId).SingleOrDefaultAsync(ct)
            ?? throw new ScopeSafetyException(ScopeFailure.ScopeUnavailable);
        if (project != command.ExpectedProjectId)
            throw new ScopeSafetyException(ScopeFailure.ProjectMismatch);

        // Use the same actor and scope as the search agent when measuring coverage.
        var evidence = await new TimelineFactInformationSearch(db, new(project, command.TimelineId), command.ActorId,
            role == "Admin").CaptureCoverageAsync("coverage", ct);
        if (requireFacts && evidence.Coverage.AcceptedValidFacts == 0)
            throw new ScopeSafetyException(ScopeFailure.NoEligibleFacts);

        return new(command.ActorId, command.TimelineId, project, role, evidence.Coverage);
    }

    /// <summary>Lists authorized actor and timeline pairs, including those without eligible facts.</summary>
    public async Task<IReadOnlyList<ScopeCandidate>> ListScopesAsync(CancellationToken ct)
    {
        await using var db = CreateDb();
        await using var transaction = await ReadOnlyAsync(db, ct);
        // Project only the safe discovery fields, never user profiles, entry text or fact content.
        var actors = await db.Users.Where(x => x.IsActive).OrderBy(x => x.Id)
            .Select(x => new { x.Id, Administrator = x.UserRole.RoleName == "Admin" }).ToListAsync(ct);
        var timelines = await db.Timelines
            .OrderBy(x => x.Project.Code)
            .ThenBy(x => x.Code)
            .Select(x => new
            {
                x.Id,
                x.Code,
                x.Name,
                x.ProjectId,
                x.Project.OwnerId,
                ProjectCode = x.Project.Code,
                ProjectName = x.Project.Name
            })
            .ToListAsync(ct);

        var candidates = new List<ScopeCandidate>();
        foreach (var timeline in timelines)
        foreach (var actor in actors)
        {
            if (!await new ProjectAuthorization(db).CanReadAsync(timeline.ProjectId, actor.Id, actor.Administrator, ct))
                continue;

            var command = new EvaluatorCommand(null, null, actor.Id, timeline.Id, timeline.ProjectId, true, false);
            var scope = await InspectAsync(db, command, ct, requireFacts: false);
            candidates.Add(new(actor.Id, timeline.OwnerId, timeline.ProjectId, timeline.ProjectCode, timeline.ProjectName,
                timeline.Id, timeline.Code, timeline.Name, scope.Coverage));
        }

        return candidates;
    }

    /// <summary>Creates a search session with its own database context.</summary>
    public IScenarioSession CreateSession(EvaluatorCommand command) => new ProductionSession(CreateDb(), command, apiKey!, contentPolicy);

    /// <summary>Owns the context and captured observations for a search attempt.</summary>
    /// <param name="db">Database context owned by the session.</param>
    /// <param name="command">Requested read scope.</param>
    /// <param name="key">Credential used by the search agent.</param>
    /// <param name="policy">Immutable content policy shared by this session and its native client.</param>
    private sealed class ProductionSession(ProjectTimelineDbContext db, EvaluatorCommand command, string key, AgentTelemetryOptions policy) : IScenarioSession
    {
        private CapturingAgent? capture;
        private TimelineFactCitationCapture? citations;

        /// <summary>Latest citation snapshot from the attempt.</summary>
        public TimelineFactCitationSnapshot? CitationDiagnostics => citations?.Snapshot;

        /// <summary>Messages returned through the capturing agent.</summary>
        public IReadOnlyList<CapturedMessage> Messages => capture?.Messages ?? [];

        /// <summary>Safe failure diagnostic observed by the capturing agent, if any.</summary>
        public AgentFailureDiagnostic? AgentFailure => capture?.FailureDiagnostic;

        /// <summary>Usage snapshot recorded when the attempt exits.</summary>
        public AgentCostSnapshot? Cost { get; private set; }

        /// <summary>Scope rechecked within the session's transaction, if inspection succeeded.</summary>
        public EvaluationScope? ObservedScope { get; private set; }

        /// <summary>Rechecks scope and runs search while collecting returned messages, citations, and cost.</summary>
        public async Task<TimelineFactInformationResponse> RunAsync(string question, CancellationToken ct)
        {
            using var cost = AgentCostSession.Start();
            var citationCapture = new TimelineFactCitationCapture();
            citations = citationCapture;
            try
            {
                await using var transaction = await ReadOnlyAsync(db, ct);
                var scope = await InspectAsync(db, command, ct);
                ObservedScope = scope;

                // Wrap returned messages while sharing the explicit host content policy.
                var tracker = new FunctionCallTracker();
                return await new SearchEntriesAgent(
                    db,
                    new(scope.ProjectId, scope.TimelineId),
                    scope.ActorId,
                    scope.Role == "Admin",
                    agentFactory: () => capture = new CapturingAgent(new LocalCustomHarnessAgent(
                        new CustomOpenAIClient(key, transport: null, isolateHarnessFacilities: true, telemetryOptions: policy))),
                    callTracker: tracker,
                    telemetryOptions: policy).RunAsync(question, ct, citationCapture);
            }
            finally
            {
                // Finalize usage even when the search fails or is cancelled.
                cost.Dispose();
                Cost = cost.GetSnapshot();
            }
        }

        /// <summary>Disposes the database context owned by the session.</summary>
        public ValueTask DisposeAsync() => db.DisposeAsync();
    }
}
