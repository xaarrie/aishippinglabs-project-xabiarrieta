using Microsoft.EntityFrameworkCore;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents.Framework;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.DataAccessLogic;

namespace ProjectTimeline.UI.WebApi;

/// <summary>Registers fact processing, on-demand review, and optional background polling.</summary>
/// <remarks>
/// Deployment handoff: install official pgvector and apply migrations before starting this application.
/// Startup schema failures are fatal. ProcessingEnabled defaults FALSE: no startup queue drain or legacy scan.
/// After migration and explicit billing approval set TimelineFacts__ProcessingEnabled=true and OPENAI_API_KEY
/// (existing credential convention). Optional TimelineFacts__ExtractionModel defaults to the shared chat model;
/// MaxJobsPerCycle defaults to 10 (1..100); PollSeconds defaults to 15 (1..300). Backfill is explicit enqueue only.
/// Review requests invoke the fact-only planner on demand, not the background gate. No whole-history fallback.
/// </remarks>
public static class TimelineFactHosting
{
    /// <summary>Wires the fact services and defers provider construction until it is needed.</summary>
    public static IServiceCollection AddTimelineFacts(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAgentTelemetryOptions(configuration);
        services.AddScoped<ITimelineFactProvider>(sp =>
        {
            var key = configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY");
            if (string.IsNullOrWhiteSpace(key))
                throw new TimelineFactProviderException("Unavailable");

            // Share the client and model between extraction and support verification.
            var client = new CustomOpenAIClient(
                key, transport: null, isolateHarnessFacilities: false,
                telemetryOptions: sp.GetRequiredService<AgentTelemetryOptions>());
            var model = configuration["TimelineFacts:ExtractionModel"]
                ?? ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel;
            return new TimelineFactOpenAIProvider(
                new TimelineFactExtractionAgent(client, model),
                new TimelineFactSemanticVerifierAgent(client, model),
                client);
        });
        services.AddScoped<TimelineFactService>();
        services.AddScoped(sp => new TimelineFactApplication(
            sp.GetRequiredService<ProjectTimelineDbContext>(),
            () => new LocalCustomHarnessAgent(CustomOpenAIClient.CreateReviewClient(
                Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "",
                telemetryOptions: sp.GetRequiredService<AgentTelemetryOptions>())),
            sp.GetRequiredService<TimelineFactProcessing>(),
            () => new CustomOpenAIClient(
                configuration["OPENAI_API_KEY"] ?? Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? "",
                transport: null,
                isolateHarnessFacilities: false,
                telemetryOptions: sp.GetRequiredService<AgentTelemetryOptions>())));
        services.AddScoped(sp => new TimelineFactProcessing(
            () => new ProjectTimelineDbContext(sp.GetRequiredService<DbContextOptions<ProjectTimelineDbContext>>()),
            new DeferredProvider(() => sp.GetRequiredService<ITimelineFactProvider>())));
        services.AddHostedService<TimelineFactPoller>();
        return services;
    }

    /// <summary>Delays provider resolution so enqueueing needs neither a key nor a remote client.</summary>
    /// <param name="resolve">The factory for the real fact provider.</param>
    private sealed class DeferredProvider(Func<ITimelineFactProvider> resolve) : ITimelineFactProvider
    {
        /// <summary>Gets the resolved provider's configured extraction model.</summary>
        public string ExtractionModel => resolve().ExtractionModel;

        /// <summary>Delegates candidate extraction to the resolved provider.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct) =>
            resolve().ExtractAsync(source, ct);

        /// <summary>Delegates extraction with its outcome details to the resolved provider.</summary>
        public Task<TimelineFactExtractionOutcome> ExtractOutcomeAsync(TimelineFactExtraction source, CancellationToken ct) =>
            resolve().ExtractOutcomeAsync(source, ct);

        /// <summary>Delegates claim embedding to the resolved provider.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct) => resolve().EmbedAsync(claim, ct);
    }
}

/// <summary>Processes bounded batches of due jobs while background fact processing is enabled.</summary>
/// <param name="scopes">Creates independent service scopes for listing and processing jobs.</param>
/// <param name="configuration">Supplies the opt-in flag, batch size, and poll interval.</param>
/// <param name="logger">Reports cycle failures without provider or connection details.</param>
public sealed class TimelineFactPoller(
    IServiceScopeFactory scopes, IConfiguration configuration, ILogger<TimelineFactPoller> logger) : BackgroundService
{
    /// <summary>Attempts one batch and returns the number of selected jobs when the cycle completes.</summary>
    public async Task<int> PollOnceAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!configuration.GetValue("TimelineFacts:ProcessingEnabled", false))
            return 0;

        var limit = Math.Clamp(configuration.GetValue("TimelineFacts:MaxJobsPerCycle", 10), 1, 100);
        Guid[] ids;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ProjectTimelineDbContext>();
            var now = DateTime.UtcNow;
            // Include due work and jobs whose previous worker lease expired or is missing.
            ids = await db.TimelineFactJobs.AsNoTracking()
                .Where(x => ((x.State == "Pending" || x.State == "Retry") && (x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now))
                    || (x.State == "Running" && (x.LeaseExpiresAtUtc == null || x.LeaseExpiresAtUtc <= now)))
                .OrderBy(x => x.CreatedAtUtc)
                .ThenBy(x => x.Id)
                .Take(limit)
                .Select(x => x.Id)
                .ToArrayAsync(ct);
        }

        foreach (var id in ids)
        {
            ct.ThrowIfCancellationRequested();
            // Process each selected job in a fresh scope, outside the listing context.
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<TimelineFactProcessing>()
                .ProcessAsync(id, "fact-poller:" + Guid.NewGuid().ToString("N"), ct);
            ct.ThrowIfCancellationRequested();
        }
        return ids.Length;
    }

    /// <summary>Runs polling cycles at the configured interval until the host requests shutdown.</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                logger.LogWarning("Timeline fact processing cycle failed; queued work remains retryable. Verify deployment configuration.");
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(Math.Clamp(configuration.GetValue("TimelineFacts:PollSeconds", 15), 1, 300)),
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
