using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using ProjectTimeline.BusinessLogic;
using ProjectTimeline.BusinessLogic.Agents;
using ProjectTimeline.BusinessLogic.Agents.Tools;
using ProjectTimeline.DataAccessLogic;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace ProjectTimeline.Tests;

/// <summary>Keeps PostgreSQL cases disabled unless the operator explicitly opts in.</summary>
public sealed class TimelineFactPostgresFactAttribute : FactAttribute
{
    /// <summary>Skips the case at discovery without opening a connection when opt-in is absent.</summary>
    public TimelineFactPostgresFactAttribute()
    {
        if (!TimelineFactPostgresSafety.Enabled(Environment.GetEnvironmentVariable("PROJECT_TIMELINE_FACTS_POSTGRES_TESTS")))
            Skip = "PostgreSQL opt-in disabled; no connection attempted.";
    }
}

/// <summary>Enforces dedicated integration configuration, disposable database ownership and sanitized reporting.</summary>
public static class TimelineFactPostgresSafety
{
    /// <summary>Accepts only the exact operator opt-in marker.</summary>
    public static bool Enabled(string? value) => value == "1";

    /// <summary>Allows cleanup only for the exact internally generated name after acknowledged creation.</summary>
    public static bool Owns(string name, string generated, bool created) => created && name == generated
        && name.StartsWith("timeline_facts_test_", StringComparison.Ordinal)
        && name.Length == 52 && Guid.TryParseExact(name[20..], "N", out _);

    /// <summary>Requires a dedicated maintenance connection with no application fallback or provider payload logging.</summary>
    public static string RequireConnection(string? flag, string? connection)
    {
        if (!Enabled(flag) || string.IsNullOrWhiteSpace(connection))
            throw new InvalidOperationException("Explicit PostgreSQL test opt-in and dedicated connection are required.");
        try
        {
            var parsed = new NpgsqlConnectionStringBuilder(connection);
            if (parsed.Database != "postgres" || string.IsNullOrWhiteSpace(parsed.Host) || string.IsNullOrWhiteSpace(parsed.Username))
                throw new InvalidOperationException();
            parsed.Pooling = false;
            parsed.IncludeErrorDetail = false;
            parsed.LogParameters = false;
            parsed.Timeout = 15;
            parsed.CommandTimeout = 30;
            return parsed.ConnectionString;
        }
        catch { throw new InvalidOperationException("Dedicated test connection must explicitly target the postgres maintenance database."); }
    }

    /// <summary>Reports primary and cleanup failures separately using fixed labels and fixture line numbers.</summary>
    public static XunitException ReportFailure(string? phase, Exception? primary, Exception? cleanup, string? cleanupStatus)
    {
        var safePhase = primary is null && cleanup is not null ? "Cleanup" : phase is
            "Configuration" or "MaintenanceOpen" or "CreateDatabase" or "Migrate" or "Body" or "Cleanup" ? phase : "Unknown";
        var safeCleanup = cleanup is not null ? "Uncertain" : cleanupStatus is
            "NotNeeded" or "Dropped" or "Uncertain" ? cleanupStatus : "Uncertain";
        var failure = Classify(primary);
        var disposal = Classify(cleanup);
        return new XunitException($"PGSAFE phase={safePhase} types={failure.Types} sqlstate={failure.SqlState} line={failure.Line} cleanup={safeCleanup} cleanup_types={disposal.Types} cleanup_sqlstate={disposal.SqlState} cleanup_line={disposal.Line}");
    }

    /// <summary>Walks inner exceptions to retain bounded type labels and canonical SQL states without copying messages.</summary>
    internal static (string Types, string SqlState, int Line) Classify(Exception? error)
    {
        var types = new List<string>();
        var states = new List<string>();
        var line = 0;
        // Bound emitted labels, not the search for an inner PostgreSQL failure.
        for (; error is not null; error = error.InnerException)
        {
            if (types.Count < 8) types.Add(error switch
            {
                PostgresException => "PostgresException",
                NpgsqlException => "NpgsqlException",
                DbUpdateConcurrencyException => "DbUpdateConcurrencyException",
                DbUpdateException => "DbUpdateException",
                XunitException => "XunitException",
                InvalidCastException => "InvalidCastException",
                NotSupportedException => "NotSupportedException",
                NotImplementedException => "NotImplementedException",
                FormatException => "FormatException",
                OverflowException => "OverflowException",
                TypeLoadException => "TypeLoadException",
                TypeInitializationException => "TypeInitializationException",
                MissingMethodException => "MissingMethodException",
                ObjectDisposedException => "ObjectDisposedException",
                TimelineFactConflictException => "TimelineFactConflictException",
                InvalidOperationException => "InvalidOperationException",
                ArgumentException => "ArgumentException",
                TimeoutException => "TimeoutException",
                System.IO.IOException => "IOException",
                System.Net.Sockets.SocketException => "SocketException",
                AggregateException => "AggregateException",
                TaskCanceledException => "TaskCanceledException",
                OperationCanceledException => "OperationCanceledException",
                _ => "OtherException"
            });
            if (error is PostgresException postgres)
            {
                var state = postgres.SqlState;
                var safeState = state is { Length: 5 } && state.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'Z')
                    ? state : "Unknown";
                if (states.Count < 8 && !states.Contains(safeState)) states.Add(safeState);
            }
            if (line == 0) line = FixtureLine(error);
        }
        return (types.Count == 0 ? "None" : string.Join(",", types),
            states.Count == 0 ? "None" : string.Join(",", states), line);
    }

    /// <summary>Returns a positive source location only for frames owned by the integration fixture.</summary>
    private static int FixtureLine(Exception error)
    {
        // Async/lambda state machines are nested in the fixture. Never read or emit file/member names.
        foreach (var frame in new System.Diagnostics.StackTrace(error, true).GetFrames())
            for (var type = frame.GetMethod()?.DeclaringType; type is not null; type = type.DeclaringType)
                if (type == typeof(TimelineFactPostgresTests) && frame.GetFileLineNumber() > 0)
                    return frame.GetFileLineNumber();
        return 0;
    }
}

/// <summary>Checks opt-in, cleanup ownership and diagnostic sanitization without connecting to PostgreSQL.</summary>
public sealed class TimelineFactPostgresSafetyTests
{
    /// <summary>Only expected update exception shapes preserve a typed deadlock observation.</summary>
    [Theory]
    [InlineData("update", "40P01", true)]
    [InlineData("optional-outer", "40P01", true)]
    [InlineData("update", "40001", false)]
    [InlineData("optional-outer", "40001", false)]
    [InlineData("update", "23505", false)]
    [InlineData("optional-outer", "23505", false)]
    [InlineData("raw", "40P01", false)]
    [InlineData("programming", "40P01", false)]
    [InlineData("outer-raw", "40P01", false)]
    [InlineData("unknown-outer", "40P01", false)]
    [InlineData("extra-outer", "40P01", false)]
    [InlineData("inner-wrapper", "40P01", false)]
    public async Task Wrapped_deadlock_observer_requires_update_and_typed_postgres_in_known_shape(
        string shape, string state, bool expected)
    {
        var postgres = new PostgresException("synthetic probe", "ERROR", "ERROR", state);
        var update = new DbUpdateException("synthetic update", postgres);
        Exception error = shape switch
        {
            "update" => update,
            "optional-outer" => new InvalidOperationException("synthetic provider wrapper", update),
            "raw" => postgres,
            "programming" => new InvalidOperationException("40P01 is only message text"),
            "outer-raw" => new InvalidOperationException("synthetic wrapper", postgres),
            "unknown-outer" => new Exception("unsupported wrapper", update),
            "extra-outer" => new InvalidOperationException("outer", new InvalidOperationException("inner", update)),
            "inner-wrapper" => new DbUpdateException("update", new InvalidOperationException("inner", postgres)),
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        // Exercise the actual private callback without a context, connection or PostgreSQL opt-in.
        var probeType = typeof(TimelineFactPostgresTests).GetNestedType("ContinuationCommandFailureProbe",
            System.Reflection.BindingFlags.NonPublic)!;
        var probe = (ISaveChangesInterceptor)Activator.CreateInstance(probeType, nonPublic: true)!;
        await probe.SaveChangesFailedAsync(new DbContextErrorEventData(null!, (_, _) => "", null!, error));
        Assert.Equal(expected, (bool)probeType.GetProperty("Wrapped")!.GetValue(probe)!);
    }

    /// <summary>Missing or approximate opt-in cannot authorize use of a connection string.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("true")]
    [InlineData("0")]
    public void Non_explicit_flags_cannot_reach_connection_parsing(string? flag)
    {
        Assert.False(TimelineFactPostgresSafety.Enabled(flag));
        Assert.Throws<InvalidOperationException>(() => TimelineFactPostgresSafety.RequireConnection(flag, "not a connection"));
    }

    /// <summary>Opt-in alone cannot substitute for a valid explicit PostgreSQL maintenance target.</summary>
    [Fact]
    public void Opt_in_still_requires_dedicated_maintenance_connection()
    {
        Assert.Throws<InvalidOperationException>(() => TimelineFactPostgresSafety.RequireConnection("1", null));
        Assert.Throws<InvalidOperationException>(() => TimelineFactPostgresSafety.RequireConnection("1", "Host=localhost;Username=test;Database=projecttimeline"));
        Assert.Throws<InvalidOperationException>(() => TimelineFactPostgresSafety.RequireConnection("1", "malformed"));
    }

    /// <summary>Both failures retain safe fields while payloads are omitted from the message and exception chain.</summary>
    [Fact]
    public void Reporting_preserves_safe_primary_and_cleanup_fields_without_payloads()
    {
        // Reuse the synthetic sentinel across payload fields so any accidental disclosure is visible.
        const string secret = "Host=secret-host;Username=secret-user;Password=secret-password;Database=raw-database-name";
        var primary = new DbUpdateException(secret,
            new PostgresException(secret, "ERROR", "ERROR", "40P01", detail: secret, tableName: secret));
        primary.Data[secret] = secret;
        var cleanup = new InvalidOperationException(secret);
        var diagnostic = TimelineFactPostgresSafety.ReportFailure("Migrate", primary, cleanup, "Dropped");
        Assert.Equal("PGSAFE phase=Migrate types=DbUpdateException,PostgresException sqlstate=40P01 line=0 cleanup=Uncertain cleanup_types=InvalidOperationException cleanup_sqlstate=None cleanup_line=0", diagnostic.Message);
        Assert.Null(diagnostic.InnerException);
        Assert.DoesNotContain(secret, diagnostic.Message);
    }

    /// <summary>Only known phases are printed; arbitrary labels normalize to the fallback.</summary>
    [Theory]
    [InlineData("Configuration", "Configuration")]
    [InlineData("MaintenanceOpen", "MaintenanceOpen")]
    [InlineData("CreateDatabase", "CreateDatabase")]
    [InlineData("Migrate", "Migrate")]
    [InlineData("Body", "Body")]
    [InlineData("Cleanup", "Cleanup")]
    [InlineData("Unknown", "Unknown")]
    [InlineData("secret-phase", "Unknown")]
    [InlineData(null, "Unknown")]
    public void Reporting_allows_only_fixed_phases(string? phase, string expected)
    {
        var diagnostic = TimelineFactPostgresSafety.ReportFailure(phase, new Exception("secret-message"), null, "NotNeeded");
        Assert.Equal($"PGSAFE phase={expected} types=OtherException sqlstate=None line=0 cleanup=NotNeeded cleanup_types=None cleanup_sqlstate=None cleanup_line=0", diagnostic.Message);
        Assert.Null(diagnostic.InnerException);
    }

    /// <summary>Cleanup status does not replace the primary failure or imply cleanup threw an exception.</summary>
    [Theory]
    [InlineData("NotNeeded", "NotNeeded")]
    [InlineData("Dropped", "Dropped")]
    [InlineData("Uncertain", "Uncertain")]
    [InlineData("secret-status", "Uncertain")]
    [InlineData(null, "Uncertain")]
    public void Reporting_preserves_primary_after_cleanup_without_inventing_cleanup_errors(string? status, string expected)
    {
        var diagnostic = TimelineFactPostgresSafety.ReportFailure("Body", new XunitException("secret-assertion"), null, status);
        Assert.Equal($"PGSAFE phase=Body types=XunitException sqlstate=None line=0 cleanup={expected} cleanup_types=None cleanup_sqlstate=None cleanup_line=0", diagnostic.Message);
    }

    /// <summary>A cleanup-only exception is reported in the cleanup phase with no invented primary classification.</summary>
    [Fact]
    public void Reporting_classifies_cleanup_only_failure_separately()
    {
        var cleanup = new AggregateException("secret-outer", new PostgresException("secret-inner", "ERROR", "ERROR", "40001"));
        var diagnostic = TimelineFactPostgresSafety.ReportFailure("Body", null, cleanup, "NotNeeded");
        Assert.Equal("PGSAFE phase=Cleanup types=None sqlstate=None line=0 cleanup=Uncertain cleanup_types=AggregateException,PostgresException cleanup_sqlstate=40001 cleanup_line=0", diagnostic.Message);
        Assert.Null(diagnostic.InnerException);
    }

    /// <summary>Provides an unknown exception name and message to verify neither can enter output.</summary>
    private sealed class SecretDatabasePasswordException(string message) : Exception(message);

    /// <summary>Arbitrary exception names, data entries and frames outside the fixture cannot supply diagnostic fields.</summary>
    [Fact]
    public void Reporting_ignores_arbitrary_exception_names_data_and_nonfixture_source_lines()
    {
        Exception error;
        try { throw new SecretDatabasePasswordException("Password=secret;Database=raw-name"); }
        catch (Exception ex) { error = ex; }
        error.Data["line"] = 12345;
        var diagnostic = TimelineFactPostgresSafety.ReportFailure("Body", error, null, "Dropped");
        Assert.Equal("PGSAFE phase=Body types=OtherException sqlstate=None line=0 cleanup=Dropped cleanup_types=None cleanup_sqlstate=None cleanup_line=0", diagnostic.Message);
    }

    /// <summary>Invalid SQL state shapes normalize to a safe label instead of being copied into output.</summary>
    [Theory]
    [InlineData("40p01")]
    [InlineData("400011")]
    [InlineData("Password=secret;Database=raw-name")]
    public void Reporting_rejects_noncanonical_sqlstates(string state)
    {
        var error = new DbUpdateException("secret-outer", new PostgresException("secret-inner", "ERROR", "ERROR", state));
        var diagnostic = TimelineFactPostgresSafety.ReportFailure("Body", error, null, "Dropped");
        Assert.Equal("PGSAFE phase=Body types=DbUpdateException,PostgresException sqlstate=Unknown line=0 cleanup=Dropped cleanup_types=None cleanup_sqlstate=None cleanup_line=0", diagnostic.Message);
    }

    /// <summary>Bounding the printed exception types must not prevent finding a deeper typed SQL state.</summary>
    [Fact]
    public void Reporting_bounds_type_output_without_losing_deeper_sqlstate()
    {
        Exception error = new PostgresException("secret", "ERROR", "ERROR", "40001");
        for (var i = 0; i < 12; i++) error = new InvalidOperationException("secret", error);
        var diagnostic = TimelineFactPostgresSafety.ReportFailure("Body", error, null, "Dropped");
        Assert.Equal($"PGSAFE phase=Body types={string.Join(",", Enumerable.Repeat("InvalidOperationException", 8))} sqlstate=40001 line=0 cleanup=Dropped cleanup_types=None cleanup_sqlstate=None cleanup_line=0", diagnostic.Message);
    }

    /// <summary>Cleanup requires the owned generated name and successful creation acknowledgement.</summary>
    [Fact]
    public void Cleanup_requires_exact_generated_name_and_successful_creation()
    {
        var owned = "timeline_facts_test_" + Guid.NewGuid().ToString("N");
        // Prefix length is part of the deletion boundary, not a caller-supplied database selector.
        Assert.True(TimelineFactPostgresSafety.Owns(owned, owned, true));
        Assert.False(TimelineFactPostgresSafety.Owns(owned, owned, false));
        Assert.False(TimelineFactPostgresSafety.Owns(owned, "timeline_facts_test_" + Guid.NewGuid().ToString("N"), true));
        Assert.False(TimelineFactPostgresSafety.Owns("projecttimeline", "projecttimeline", true));
        Assert.False(TimelineFactPostgresSafety.Owns(owned + "\";", owned + "\";", true));
    }
}

/// <summary>Covers relational behavior only with administrator setup and explicit operator opt-in to a disposable database.</summary>
/// <param name="output">Receives bounded diagnostics rather than raw provider failures.</param>
public sealed class TimelineFactPostgresTests(ITestOutputHelper output)
{
    /// <summary>Owns one generated database and never attempts cleanup after an unacknowledged creation.</summary>
    private sealed class DisposableDatabase : IAsyncDisposable
    {
        private readonly string generated = "timeline_facts_test_" + Guid.NewGuid().ToString("N");
        private readonly string maintenance;
        private bool created;
        /// <summary>Tracks the current lifecycle phase for safe failure reporting.</summary>
        public string Phase { get; set; } = "Configuration";

        /// <summary>Separates acknowledged cleanup from uncertain creation or cleanup.</summary>
        public string CleanupStatus { get; private set; } = "NotNeeded";

        /// <summary>Loads the maintenance connection only through the explicit integration gate.</summary>
        public DisposableDatabase() => maintenance = TimelineFactPostgresSafety.RequireConnection(
            Environment.GetEnvironmentVariable("PROJECT_TIMELINE_FACTS_POSTGRES_TESTS"),
            Environment.GetEnvironmentVariable("PROJECT_TIMELINE_FACTS_TEST_CONNECTION"));

        /// <summary>Opens a separate tracker for the owned database with optional timing or failure probes.</summary>
        public ProjectTimelineDbContext Context(params IInterceptor[] interceptors) => new(Options(interceptors));

        /// <summary>Targets only an acknowledged owned database and uses production migrations.</summary>
        public DbContextOptions<ProjectTimelineDbContext> Options(params IInterceptor[] interceptors)
        {
            if (!TimelineFactPostgresSafety.Owns(generated, generated, created)) throw new InvalidOperationException("Test database not owned.");
            var connection = new NpgsqlConnectionStringBuilder(maintenance) { Database = generated };
            return new DbContextOptionsBuilder<ProjectTimelineDbContext>()
                .UseNpgsql(connection.ConnectionString, x => x.MigrationsAssembly("ProjectTimeline.Database"))
                .AddInterceptors(interceptors).Options;
        }

        /// <summary>Creates the generated database, migrates it and reloads the provider's vector types.</summary>
        public async Task CreateAsync()
        {
            Phase = "MaintenanceOpen";
            await using var connection = new NpgsqlConnection(maintenance);
            await connection.OpenAsync();
            Phase = "CreateDatabase";
            // Identifier is generated internally, never taken from configuration. No FORCE or session termination.
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{generated}\" TEMPLATE template0", connection);
            // A failed CREATE acknowledgement is uncertain, but never authorizes DROP without created=true.
            CleanupStatus = "Uncertain";
            await command.ExecuteNonQueryAsync();
            created = true;
            Phase = "Migrate";
            await using var db = Context();
            await db.Database.MigrateAsync();
            // Raw SQL CREATE EXTENSION is not detected by the provider's automatic type reload.
            var migrationConnection = (NpgsqlConnection)db.Database.GetDbConnection();
            await db.Database.OpenConnectionAsync();
            try { await migrationConnection.ReloadTypesAsync(); }
            finally { await db.Database.CloseConnectionAsync(); }
        }

        /// <summary>Drops only a database whose generated identity and creation were verified.</summary>
        public async ValueTask DisposeAsync()
        {
            Phase = "Cleanup";
            if (!TimelineFactPostgresSafety.Owns(generated, generated, created)) return;
            await using var connection = new NpgsqlConnection(maintenance);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP DATABASE \"{generated}\"", connection);
            await command.ExecuteNonQueryAsync();
            created = false;
            CleanupStatus = "Dropped";
        }
    }

    /// <summary>Runs each case in its own database and sanitizes both primary and cleanup failures before emitting output.</summary>
    private static async Task RunAsync(Func<DisposableDatabase, Task> body)
    {
        DisposableDatabase? database = null;
        Exception? primary = null, cleanup = null;
        var phase = "Configuration";
        try
        {
            database = new DisposableDatabase();
            await database.CreateAsync();
            database.Phase = "Body";
            await body(database);
        }
        // Capture the primary phase before disposal; assertions can wrap raw provider exceptions too.
        catch (Exception ex) { primary = ex; phase = database?.Phase ?? "Configuration"; }
        finally
        {
            if (database is not null)
            {
                try { await database.DisposeAsync(); }
                catch (Exception ex) { cleanup = ex; }
            }
        }
        if (primary is not null || cleanup is not null)
            throw TimelineFactPostgresSafety.ReportFailure(phase, primary, cleanup, database?.CleanupStatus ?? "NotNeeded");
    }

    /// <summary>Identifies the common authenticated author and source scope.</summary>
    /// <param name="Actor">The stored user who owns the project and authors the source.</param>
    /// <param name="Scope">The persisted project, timeline and entry identity.</param>
    private sealed record Seed(Guid Actor, TimelineFactScope Scope);

    /// <summary>Persists the source hierarchy with text supporting the fixture claims.</summary>
    private static async Task<Seed> SeedAsync(DisposableDatabase database)
    {
        await using var db = database.Context();
        var role = await db.UserRoles.FirstAsync();
        var actor = new User { Email = "relational@example.test", DisplayName = "Test", PasswordHash = "fake", IDUserRole = role.Id };
        var project = new Project { Code = "P", Name = "Test", OwnerId = actor.Id };
        var timeline = new Timeline { ProjectId = project.Id, Code = "T", Name = "Test" };
        var entry = new TimelineEntry { TimelineId = timeline.Id, AuthorId = actor.Id, EntryNumber = 1, Title = "Original", Content = "Alice owns delivery. Bob owns testing." };
        db.AddRange(actor, project, timeline, entry);
        await db.SaveChangesAsync();
        return new(actor.Id, new(project.Id, timeline.Id, entry.Id));
    }

    /// <summary>Supplies a single addition backed by a verbatim quote in the baseline source.</summary>
    private static TimelineFactDraft Draft() => new([new("Alice owns delivery", "alice", "Person", "Alice owns delivery.")], [], []);

    /// <summary>Prepares a real pending review using the stored timeline revision.</summary>
    private static async Task<Guid> PrepareAsync(DisposableDatabase database, Seed seed, TimelineFactDraft? draft = null)
    {
        await using var db = database.Context();
        var revision = await db.Timelines.Select(x => x.FactRevision).SingleAsync();
        return (await new TimelineFactService(db).PrepareAsync(seed.Scope, seed.Actor, false, revision, draft ?? Draft())).Id;
    }

    /// <summary>Provides deterministic extraction and embedding for real persistence without a model call.</summary>
    private sealed class FakeProvider : ITimelineFactProvider
    {
        public int Extractions;
        public int Embeddings;

        /// <summary>Labels stored generation jobs with a synthetic model.</summary>
        public string ExtractionModel => "fake-extractor";

        /// <summary>Returns the fixture addition and counts invocations for replay assertions.</summary>
        public Task<IReadOnlyList<TimelineFactCandidate>> ExtractAsync(TimelineFactExtraction source, CancellationToken ct)
        {
            Extractions++;
            return Task.FromResult(Draft().Additions);
        }

        /// <summary>Returns a fixed vector of the mapped dimension and records embedding execution.</summary>
        public Task<float[]> EmbedAsync(string claim, CancellationToken ct)
        {
            Embeddings++;
            return Task.FromResult(Enumerable.Repeat(0.25f, 1536).ToArray());
        }
    }

    /// <summary>Uses a fixed query vector to isolate pgvector ranking from provider variability.</summary>
    private sealed class HybridQueryEmbedding : ProjectTimeline.BusinessLogic.Agents.Framework.ICustomEmbeddingClient
    {
        public int Calls;

        /// <summary>Honors cancellation before counting the call or returning the vector.</summary>
        public Task<float[]> EmbedAsync(string input, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult(Enumerable.Repeat(0.25f, 1536).ToArray());
        }
    }

    /// <summary>Checks cosine ranking, usable-vector coverage and storage immutability on the relational path.</summary>
    [TimelineFactPostgresFact]
    public Task Hybrid_postgres_cosine_coverage_and_immutability() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var proposal = await PrepareAsync(database, seed, new([
            new("Alice owns delivery", "validkey", "Person", "Alice owns delivery."),
            new("Bob owns testing", "zerokey", "Person", "Bob owns testing."),
            new("Delivery", "missingkey", "Person", "Alice owns delivery."),
            new("Testing", "otherkey", "Person", "Bob owns testing.")
        ], [], []));
        Guid valid, zero, other;
        await using (var db = database.Context())
        {
            await new TimelineFactService(db).AcceptAsync(seed.Scope, proposal, seed.Actor, false);
            var facts = await db.TimelineFacts.ToDictionaryAsync(x => x.EntityKey);
            valid = facts["validkey"].Id; zero = facts["zerokey"].Id; other = facts["otherkey"].Id;
        }
        Guid job;
        await using (var db = database.Context())
            job = await db.TimelineFactJobs.Where(x => x.FactId == valid).Select(x => x.Id).SingleAsync();
        var provider = new FakeProvider();
        Assert.Equal("Completed", await new TimelineFactProcessing(() => database.Context(), provider)
            .ProcessAsync(job, "hybrid-setup"));
        Assert.Equal(1, provider.Embeddings);

        // Simulate unusable historical vectors only inside this owned disposable database.
        var zeros = "[" + string.Join(",", Enumerable.Repeat("0", 1536)) + "]";
        var ones = "[" + string.Join(",", Enumerable.Repeat("1", 1536)) + "]";
        await using (var db = database.Context())
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"TimelineEntryFacts\" SET \"Embedding\" = CAST({zeros} AS vector), \"EmbeddedAtUtc\" = now() WHERE \"Id\" = {zero}");
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"TimelineEntryFacts\" SET \"Embedding\" = CAST({ones} AS vector), \"EmbeddingModel\" = {"incompatible"}, \"EmbeddedAtUtc\" = now() WHERE \"Id\" = {other}");
        }
        var before = await ReconciliationSnapshotAsync(database);
        var embeddings = new HybridQueryEmbedding();
        await using (var db = database.Context())
        {
            var search = new TimelineFactInformationSearch(db,
                new(seed.Scope.ProjectId, seed.Scope.TimelineId), seed.Actor, false);
            var semantic = await search.SearchHybridAsync("quasar", embeddings);
            Assert.Equal(valid, Assert.Single(semantic.Facts).Id);
            Assert.Equal(4, semantic.Coverage.AcceptedValidFacts);
            Assert.False(semantic.Coverage.Truncated);
            Assert.Contains(semantic.Coverage.Warnings, x => x.StartsWith("Partial vector coverage:", StringComparison.Ordinal));
            var lexical = await search.SearchHybridAsync("bob", embeddings);
            Assert.Contains(lexical.Facts, x => x.Id == zero);
            Assert.Contains(lexical.Facts, x => x.Id == valid);
            Assert.Equal(semantic.Revision, lexical.Revision);
        }
        Assert.Equal(2, embeddings.Calls);
        Assert.Equal(before, await ReconciliationSnapshotAsync(database));
    });

    /// <summary>Keeps the first sanitized observation per interceptor; absence does not prove no exception occurred.</summary>
    private sealed class VectorFailureProbe : DbCommandInterceptor, ISaveChangesInterceptor
    {
        private (string Types, string SqlState, int Line)? commandFailure, saveFailure;
        private string commandSources = "None", saveSources = "None";

        /// <summary>Classifies each exception by its first frame with a declaring namespace without emitting the namespace itself.</summary>
        public static string Sources(Exception? error)
        {
            var sources = new List<string>();
            for (; error is not null && sources.Count < 8; error = error.InnerException)
            {
                var ns = new System.Diagnostics.StackTrace(error, false).GetFrames()
                    .Select(x => x.GetMethod()?.DeclaringType?.Namespace).FirstOrDefault(x => x is not null);
                // Match an exact namespace or descendant, not another name with the same prefix.
                static bool InNamespace(string? value, string prefix) => value == prefix
                    || value?.StartsWith(prefix + ".", StringComparison.Ordinal) == true;
                sources.Add(ns is null ? "None" : InNamespace(ns, "Npgsql") ? "Npgsql"
                    : InNamespace(ns, "Pgvector") ? "Pgvector"
                    : InNamespace(ns, "Microsoft.EntityFrameworkCore") ? "EntityFramework"
                    : InNamespace(ns, "ProjectTimeline") ? "ProjectTimeline" : "Other");
            }
            return sources.Count == 0 ? "None" : string.Join(",", sources);
        }

        /// <summary>Captures the first command failure without retaining SQL or raw messages.</summary>
        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken ct = default)
        {
            if (commandFailure is null)
            {
                commandFailure = TimelineFactPostgresSafety.Classify(eventData.Exception);
                commandSources = Sources(eventData.Exception);
            }
            return Task.CompletedTask;
        }

        /// <summary>Captures the first save failure independently of command interception.</summary>
        public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken ct = default)
        {
            if (saveFailure is null)
            {
                saveFailure = TimelineFactPostgresSafety.Classify(eventData.Exception);
                saveSources = Sources(eventData.Exception);
            }
            return Task.CompletedTask;
        }

        /// <summary>Emits only sanitized command and save classifications with fixed missing-value labels.</summary>
        public string Diagnostic => $"PGVECTORFAIL command_types={commandFailure?.Types ?? "None"} command_sqlstate={commandFailure?.SqlState ?? "None"} command_sources={commandSources} save_types={saveFailure?.Types ?? "None"} save_sqlstate={saveFailure?.SqlState ?? "None"} save_sources={saveSources}";
    }

    /// <summary>Verifies the migrated model can persist and read a vector using deterministic provider output.</summary>
    [TimelineFactPostgresFact]
    public Task Migrations_frozen_model_and_vector_roundtrip_with_fake_provider() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var id = await PrepareAsync(database, seed);
        await using (var db = database.Context())
        {
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal("vector(1536)", db.Model.FindEntityType(typeof(TimelineFact))!.FindProperty(nameof(TimelineFact.Embedding))!.GetColumnType());
            Assert.Empty(await db.TimelineFacts.ToListAsync());
            await new TimelineFactService(db).AcceptAsync(seed.Scope, id, seed.Actor, false);
        }
        var provider = new FakeProvider();
        var probe = new VectorFailureProbe();
        var processor = new TimelineFactProcessing(() => database.Context(probe), provider);
        Guid job;
        await using (var db = database.Context()) job = await db.TimelineFactJobs.Select(x => x.Id).SingleAsync();
        var result = await processor.ProcessAsync(job, "test");
        output.WriteLine(probe.Diagnostic);
        await using (var diagnostic = database.Context())
        {
            var persisted = await diagnostic.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == job);
            var safeResult = result is "Completed" or "Retry" or "Failed" or "Skipped" or "Superseded" or "Cancelled" or "LostLease" or "NotDue" or "AwaitingClarification" ? result : "Other";
            var safeState = persisted.State is "Pending" or "Running" or "Completed" or "Retry" or "Failed" or "Skipped" or "Superseded" or "AwaitingClarification" ? persisted.State : "Other";
            var safeError = persisted.LastErrorCode switch
            {
                null => "None",
                "Timeout" or "RateLimited" or "InvalidResponse" or "Unavailable" or "Cancelled" => persisted.LastErrorCode,
                _ => "Other"
            };
            // Keep unexpected counters out of the diagnostic payload.
            static string Bounded(int value) => value is >= 0 and <= 8 ? value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "Other";
            output.WriteLine($"PGVECTOR result={safeResult} state={safeState} error={safeError} attempts={Bounded(persisted.Attempts)} embeddings={Bounded(provider.Embeddings)}");
        }
        Assert.Equal("Completed", result);
        Assert.Equal("Completed", await processor.ProcessAsync(job, "replay"));
        Assert.Equal(1, provider.Embeddings);
        await using var reader = database.Context();
        var fact = await reader.TimelineFacts.SingleAsync();
        Assert.Equal("Accepted", fact.Status);
        Assert.Equal(fact.Id, (await TimelineFactEvidence.Effective(reader, seed.Scope.TimelineId).SingleAsync()).Id);
        Assert.Equal(Enumerable.Repeat(0.25f, 1536), fact.Embedding!.ToArray());
        Assert.Equal("text-embedding-3-small", fact.EmbeddingModel);
        Assert.Equal("Original", (await reader.TimelineEntries.SingleAsync()).Title);
    });

    // Opt-in only. Not part of the offline F1 filter: this fixture creates/migrates/drops a dedicated database.
    /// <summary>Exercises PostgreSQL lexical matching, ranking and tie order with citation provenance.</summary>
    [TimelineFactPostgresFact]
    public Task Simple_FTS_lexemes_OR_rank_ties_chronology_and_citations() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var proposal = await PrepareAsync(database, seed, new([
            new("Alice owns delivery", "personkey", "Person", "Alice owns delivery. Bob owns testing."),
            new("Bob owns testing", "bob", "Person", "Bob owns testing.")], [], []));
        Guid alice, bob;
        Guid[] originalIds;
        await using (var db = database.Context())
        {
            await new TimelineFactService(db).AcceptAsync(seed.Scope, proposal, seed.Actor, false);
            alice = await db.TimelineFacts.Where(x => x.EntityKey == "personkey").Select(x => x.Id).SingleAsync();
            bob = await db.TimelineFacts.Where(x => x.EntityKey == "bob").Select(x => x.Id).SingleAsync();
            originalIds = await db.TimelineFacts.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        }
        TimelineFactScope later;
        await using (var db = database.Context())
        {
            var entry = new TimelineEntry { TimelineId = seed.Scope.TimelineId, AuthorId = seed.Actor, EntryNumber = 2,
                Title = "Later", Content = "Alice owns delivery. Café opens mañana. Bodyonly." };
            db.Add(entry); await db.SaveChangesAsync(); later = seed.Scope with { EntryId = entry.Id };
        }
        var next = seed with { Scope = later };
        var laterProposal = await PrepareAsync(database, next, new([
            new("Alice owns delivery", "personkey", "Person", "Alice owns delivery."),
            new("Café opens mañana", "café", "Place", "Café opens mañana.")], [], []));
        await using var reader = database.Context();
        await new TimelineFactService(reader).AcceptAsync(later, laterProposal, seed.Actor, false);
        var review = new TimelineFactSearch(reader, seed.Scope, seed.Actor, false);
        Assert.Equal(originalIds, (await review.SearchAsync("owns")).Select(x => x.Id));
        Assert.Empty(await review.SearchAsync("café")); // chronology remains anchored
        Assert.Empty(await review.SearchAsync("ALIC"));
        Assert.Empty(await review.SearchAsync("!? -- __"));
        var information = new TimelineFactInformationSearch(reader, new(seed.Scope.ProjectId, seed.Scope.TimelineId), seed.Actor, false);
        var ranked = await information.SearchAsync("alice delivery testing", 2);
        Assert.True(ranked.Coverage.Truncated); Assert.Equal(later.EntryId, ranked.Facts[0].EntryId);
        Assert.Equal(alice, ranked.Facts[1].Id); Assert.Equal(proposal, ranked.Facts[1].CreationReviewId);
        var fetched = Assert.Single(await review.FetchAsync([alice]));
        Assert.Equal(fetched.SourceFingerprint, ranked.Facts[1].SourceFingerprint);
        Assert.Equal(bob, Assert.Single((await information.SearchAsync("testing")).Facts).Id); // not Alice's source quote
        Assert.Empty((await information.SearchAsync("bodyonly Original")).Facts);
        Assert.Empty((await information.SearchAsync("cafe manana deliv")).Facts);
        Assert.Single((await information.SearchAsync("CAFÉ mañana")).Facts);
        Assert.Equal(2, (await information.SearchAsync("personkey")).Facts.Count);
        Assert.Single((await information.SearchAsync("Place")).Facts);
        using var tools = await TimelineFactInformationTools.CreateAsync(reader, new(seed.Scope.ProjectId, seed.Scope.TimelineId), seed.Actor, false);
        var research = await tools.search_facts_batch(["alice delivery testing"]);
        Assert.Equal(ranked.Facts.Select(x => x.Id), research.GetProperty("Results")[0].GetProperty("Facts").EnumerateArray().Take(2)
            .Select(x => x.GetProperty("Id").GetGuid()));
        Assert.Empty((await information.SearchAsync("missing | !absent:*")).Facts);
    });

    /// <summary>Uses the durable rejected-generation setup shared with offline continuation tests.</summary>
    private static async Task<TimelineFactJob> SeedRejectedContinuationAsync(TimelineFactHttpHost host)
    {
        var job = await TimelineFactHttpTests.SeedRejectedAsync(host, 2, 1);
        await host.Db.Entry(job).ReloadAsync(); // Compare persisted timestamp precision in immutable audits.
        return job;
    }

    /// <summary>Calls the real route using only the expected generation ID.</summary>
    private static Task<HttpResponseMessage> ContinueHttpAsync(TimelineFactHttpHost host, Guid generation) =>
        host.PostAsync($"/api/entries/{host.Entry.Id}/fact-generation/discard-unsupported",
            JsonSerializer.Serialize(new { expectedGenerationId = generation }));

    /// <summary>Requires the sanitized refresh response without provider failure details.</summary>
    private static async Task AssertRefreshAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var error = JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
        Assert.Single(error.EnumerateObject());
        Assert.Equal("Fact state changed. Refresh before discarding unsupported candidates.", error.GetProperty("error").GetString());
    }

    /// <summary>Reads persisted continuation state for exact rollback and replay comparisons.</summary>
    private static async Task<string> ContinuationSnapshotAsync(DisposableDatabase database)
    {
        await using var db = database.Context();
        return JsonSerializer.Serialize(new
        {
            Jobs = await db.TimelineFactJobs.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Timelines = await db.Timelines.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.FactRevision, x.ProjectId, x.Code, x.Name, x.CreatedAtUtc, x.UpdatedAtUtc }).ToArrayAsync(),
            Entries = await db.TimelineEntries.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.TimelineId, x.AuthorId, x.EntryNumber, x.Title, x.Content, x.Status, x.CreatedAtUtc, x.UpdatedAtUtc }).ToArrayAsync(),
            Proposals = await db.TimelineFactProposals.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Additions = await db.TimelineFactAdditions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            Facts = await db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.EntryId, x.CreationReviewId, x.AdditionId, x.ExtractionJobId, x.CandidateKey,
                    x.Claim, x.EntityKey, x.EntityType, x.SourceQuote, x.SourceKind, x.SourceFingerprint, x.ClarificationEvidence,
                    x.Status, x.Version, x.ConflictReason, x.Valid, x.InvalidatedAtUtc, x.InvalidationReviewId,
                    x.InvalidatedByFactId, x.EmbeddingModel, x.EmbeddedAtUtc, x.CreatedAtUtc, x.UpdatedAtUtc }).ToArrayAsync(),
            Invalidations = await db.TimelineFactInvalidations.CountAsync(),
            Questions = await db.TimelineEntryClarifications.CountAsync()
        });
    }

    /// <summary>Checks one-to-one correspondence between generated additions and stored non-effective drafts.</summary>
    private static async Task AssertDraftsMatchAdditionsAsync(ProjectTimelineDbContext db,
        TimelineFactProposal proposal, TimelineFactAddition[] additions)
    {
        var facts = await db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync();
        Assert.Equal(additions.Length, facts.Length);
        Assert.Equal(additions.Select(x => x.Id).Order(), facts.Select(x => x.Id));
        foreach (var addition in additions)
        {
            var fact = Assert.Single(facts, x => x.Id == addition.Id);
            Assert.Equal("Draft", fact.Status);
            Assert.Equal(proposal.EntryId, fact.EntryId);
            Assert.Equal(proposal.Id, fact.CreationReviewId);
            Assert.Equal(addition.Id, fact.AdditionId);
            Assert.Equal(proposal.Id, addition.ProposalId);
            Assert.Null(fact.ExtractionJobId);
            Assert.Null(fact.CandidateKey);
            Assert.Equal(addition.Claim, fact.Claim);
            Assert.Equal(addition.EntityKey, fact.EntityKey);
            Assert.Equal(addition.EntityType, fact.EntityType);
            Assert.Equal(addition.SourceQuote, fact.SourceQuote);
            Assert.Equal(addition.SourceKind, fact.SourceKind);
            Assert.Equal(proposal.SourceFingerprint, fact.SourceFingerprint);
            Assert.Equal(proposal.ClarificationEvidence, fact.ClarificationEvidence);
        }
    }

    /// <summary>Captures fields that supersession must preserve, including frozen audit evidence.</summary>
    private static string ImmutablePredecessor(TimelineFactJob job) => JsonSerializer.Serialize(
        JsonSerializer.SerializeToElement(job).EnumerateObject()
            .Where(x => x.Name is not ("State" or "Version" or "UpdatedAtUtc"))
            .ToDictionary(x => x.Name, x => x.Value));

    /// <summary>Verifies the sole successor completed with canonical draft evidence and intact predecessor audit.</summary>
    private static async Task<Guid> AssertSupportedSuccessorAsync(DisposableDatabase database,
        TimelineFactHttpHost host, TimelineFactJob predecessor, long revision)
    {
        await using var db = database.Context(); // Never rely on the seeding/request change tracker.
        var jobs = await db.TimelineFactJobs.ToArrayAsync();
        Assert.Equal(2, jobs.Length);
        Assert.All(jobs, x => Assert.Equal("Extraction", x.Kind));
        var original = Assert.Single(jobs, x => x.Id == predecessor.Id);
        Assert.Equal("Superseded", original.State);
        Assert.Equal(ImmutablePredecessor(predecessor), ImmutablePredecessor(original));
        var successor = Assert.Single(jobs, x => x.Id != predecessor.Id);
        Assert.Equal("Completed", successor.State);
        Assert.Equal(0, successor.Attempts);
        Assert.Null(successor.LeaseOwner);
        Assert.Null(successor.LeaseExpiresAtUtc);
        var proposal = await db.TimelineFactProposals.SingleAsync();
        Assert.Equal(successor.Id, proposal.Id);
        Assert.Equal("Generated", proposal.Status);
        Assert.Equal(revision + 2, await db.Timelines.Select(x => x.FactRevision).SingleAsync());
        var source = await db.TimelineEntries.SingleAsync();
        var snapshot = await db.ReadExtractionInputAsync(successor, source);
        Assert.Equal(predecessor.Id, snapshot.PredecessorId);
        Assert.Equal(predecessor.ExtractionFeedbackJson, TimelineExtractionFeedbackCodec.Encode(snapshot.ExtractionFeedback!));
        var additions = await db.TimelineFactAdditions.OrderBy(x => x.Claim).ToArrayAsync();
        Assert.Equal(new[] { "Original claim 0.", "Original claim 1." }, additions.Select(x => x.Claim));
        Assert.Equal(new[] { "entity-0", "entity-1" }, additions.Select(x => x.EntityKey));
        Assert.All(additions, x =>
        {
            Assert.Equal(successor.Id, x.ProposalId);
            Assert.Equal("OriginalType", x.EntityType);
            Assert.Equal(host.Entry.Content, x.SourceQuote);
        });
        var support = JsonSerializer.Deserialize<TimelineExtractionSupport[]>(successor.ExtractionSupportJson!)!;
        Assert.Equal(new[] { 0, 1 }, support.Select(x => x.CandidateIndex));
        Assert.Equal(additions.Select(x => x.Id), support.Select(x => x.AdditionId!.Value));
        Assert.All(support, x => Assert.All(x.Spans, span => Assert.Contains($":{successor.Id:N}:", span.Id)));
        Assert.Equal(TimelineFactEvidence.ResultHash(additions.Select(TimelineFactEvidence.CandidateEvidence)), successor.ExtractionResultHash);
        await db.ReadReconciliationEvidenceAsync(source, successor.Id);
        await AssertDraftsMatchAdditionsAsync(db, proposal, additions);
        Assert.Empty(await db.TimelineFactInvalidations.ToListAsync());
        Assert.Equal(0, host.AgentConstructions);
        return successor.Id;
    }

    /// <summary>Blocks each request's first save until both serializable transactions reach the same boundary.</summary>
    private sealed class ContinuationFirstSaveGate : SaveChangesInterceptor
    {
        private readonly ConcurrentDictionary<Guid, byte> contexts = new();
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int arrivals;

        /// <summary>Leaves setup and stale-request checks outside the barrier.</summary>
        public bool Armed { get; set; }

        /// <summary>Counts distinct contexts, not repeated saves from one request.</summary>
        public int Arrivals => Volatile.Read(ref arrivals);

        /// <summary>Verifies isolation and the pending successor before admitting either save.</summary>
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (!Armed || !contexts.TryAdd(eventData.Context!.ContextId.InstanceId, 0)) return result;
            Assert.Equal(IsolationLevel.Serializable, eventData.Context.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel);
            Assert.Contains(eventData.Context.ChangeTracker.Entries<TimelineFactJob>(),
                x => x.State == EntityState.Added && x.Entity.State == "Pending");
            if (Interlocked.Increment(ref arrivals) == 2) ready.TrySetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            return result;
        }
    }

    /// <summary>Concurrent requests commit one successor; later replays leave that state intact.</summary>
    [TimelineFactPostgresFact]
    public Task Discard_supported_http_concurrent_requests_and_replay_have_one_successor() => RunAsync(async database =>
    {
        var gate = new ContinuationFirstSaveGate();
        await using (var host = await TimelineFactHttpHost.CreateAsync(database.Options(gate)))
        {
            host.FailFactory = true;
            host.Client.Timeout = TimeSpan.FromSeconds(45);
            var predecessor = await SeedRejectedContinuationAsync(host);
            var revision = await host.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
            var before = await ContinuationSnapshotAsync(database);
            using (var stale = await ContinueHttpAsync(host, Guid.NewGuid())) await AssertRefreshAsync(stale);
            Assert.Equal(before, await ContinuationSnapshotAsync(database));
            gate.Armed = true;
            var responses = await Task.WhenAll(ContinueHttpAsync(host, predecessor.Id), ContinueHttpAsync(host, predecessor.Id));
            try
            {
                var success = Assert.Single(responses, x => x.StatusCode == HttpStatusCode.OK);
                await AssertRefreshAsync(Assert.Single(responses, x => x.StatusCode == HttpStatusCode.Conflict));
                var state = JsonSerializer.Deserialize<JsonElement>(await success.Content.ReadAsStringAsync());
                Assert.Equal("Pending", state.GetProperty("lifecycleState").GetString());
                Assert.Empty(state.GetProperty("facts").EnumerateArray());
                Assert.Equal("Generated", Assert.Single(state.GetProperty("proposals").EnumerateArray()).GetProperty("state").GetString());
            }
            finally { foreach (var response in responses) response.Dispose(); }
            Assert.Equal(2, gate.Arrivals);
            var successor = await AssertSupportedSuccessorAsync(database, host, predecessor, revision);
            var completed = await ContinuationSnapshotAsync(database);
            foreach (var generation in new[] { predecessor.Id, predecessor.Id, successor })
            {
                using var replay = await ContinueHttpAsync(host, generation);
                await AssertRefreshAsync(replay);
                Assert.Equal(completed, await ContinuationSnapshotAsync(database));
            }
        }
        // Host disposal must leave the disposable database intact for its actual owner.
        await using var reader = database.Context();
        Assert.Equal(2, await reader.TimelineFactJobs.CountAsync());
    });

    /// <summary>Confirms SQL writes in the open transaction before injecting a failure at a selected save.</summary>
    private sealed class ContinuationRollbackProbe(int failAfterSave, string? sqlState = null) : SaveChangesInterceptor
    {
        /// <summary>Lets fixture setup bypass observation when needed.</summary>
        public bool Armed { get; set; } = true;

        /// <summary>Counts completed relational writes rather than merely staged changes.</summary>
        public int CompletedSaves { get; private set; }

        /// <summary>Confirms the configured save boundary was reached.</summary>
        public bool Fired { get; private set; }

        /// <summary>Retains the server SQL state when a provider failure was requested.</summary>
        public string? ObservedSqlState { get; private set; }

        /// <summary>Checks intermediate rows before failing inside the same transaction.</summary>
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken ct = default)
        {
            if (!Armed) return result;
            var db = (ProjectTimelineDbContext)eventData.Context!;
            Assert.True(result > 0);
            Assert.Equal(IsolationLevel.Serializable, db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel);
            CompletedSaves++;
            // Read the SQL rows within the still-open transaction, not merely tracked entities.
            var jobs = await db.TimelineFactJobs.AsNoTracking().ToArrayAsync(ct);
            Assert.Equal(2, jobs.Length);
            Assert.Single(jobs, x => x.State == "Superseded");
            Assert.Single(jobs, x => x.State == (CompletedSaves == 1 ? "Pending" : "Completed"));
            Assert.Equal(CompletedSaves == 1 ? 0 : 1, await db.TimelineFactProposals.CountAsync(ct));
            if (CompletedSaves != failAfterSave) return result;
            Fired = true;
            if (sqlState is null) throw new InjectedFailure();
            try { await RaiseSqlFailureAsync(db.Database.GetDbConnection(), db.Database.CurrentTransaction!.GetDbTransaction(), sqlState, ct); }
            catch (PostgresException ex) { ObservedSqlState = ex.SqlState; throw; }
            throw new XunitException("Expected SQL failure probe did not fail.");
        }
    }

    /// <summary>Checks full rollback at the selected save boundary, then verifies a retry can produce one successor.</summary>
    private static async Task AssertContinuationRollbackAsync(DisposableDatabase database, int afterSave)
    {
        await using var host = await TimelineFactHttpHost.CreateAsync(database.Options());
        host.FailFactory = true;
        var predecessor = await SeedRejectedContinuationAsync(host);
        var revision = await host.Db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        var before = await ContinuationSnapshotAsync(database);
        var probe = new ContinuationRollbackProbe(afterSave);
        await using (var db = database.Context(probe))
            await Assert.ThrowsAsync<InjectedFailure>(() => new TimelineFactService(db).ContinueSupportedAsync(
                new(host.Project.Id, host.Timeline.Id, host.Entry.Id), host.Actor.Id, false, predecessor.Id));
        Assert.True(probe.Fired);
        Assert.Equal(afterSave, probe.CompletedSaves);
        // Includes the entire predecessor, revision, source, and zero successors/proposals/additions/facts.
        Assert.Equal(before, await ContinuationSnapshotAsync(database));
        using var retry = await ContinueHttpAsync(host, predecessor.Id);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await AssertSupportedSuccessorAsync(database, host, predecessor, revision);
    }

    /// <summary>Rolls back supersession and the pending successor after the first relational save.</summary>
    [TimelineFactPostgresFact]
    public Task Discard_supported_rolls_back_after_SQL_save_one() => RunAsync(database => AssertContinuationRollbackAsync(database, 1));

    /// <summary>Rolls back the completed successor and generated drafts even after the second relational save.</summary>
    [TimelineFactPostgresFact]
    public Task Discard_supported_rolls_back_after_SQL_save_two_before_commit() => RunAsync(database => AssertContinuationRollbackAsync(database, 2));

    /// <summary>Produces a real, allowlisted PostgreSQL failure inside the probe's existing transaction.</summary>
    private static async Task RaiseSqlFailureAsync(DbConnection connection, DbTransaction transaction, string state, CancellationToken ct)
    {
        if (state is not ("40001" or "40P01")) throw new InvalidOperationException("Unexpected test SQL state.");
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DO $probe$ BEGIN RAISE EXCEPTION 'continuation failure probe' USING ERRCODE = '{state}'; END $probe$;";
        command.CommandTimeout = 30;
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Fails an armed modification command and observes how EF exposes the typed provider failure.</summary>
    private sealed class ContinuationCommandFailureProbe : DbCommandInterceptor, ISaveChangesInterceptor
    {
        /// <summary>Defers failure injection until fixture setup completes.</summary>
        public bool Armed { get; set; }

        /// <summary>Ensures only one modification batch receives the failure.</summary>
        public bool Fired { get; private set; }

        /// <summary>Indicates a typed deadlock inside the expected EF update exception shape.</summary>
        public bool Wrapped { get; private set; }

        /// <summary>Records the server state before EF wraps the error.</summary>
        public string? ObservedSqlState { get; private set; }

        /// <summary>Checks the update wrapper without treating arbitrary messages as deadlocks.</summary>
        public Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken ct = default)
        {
            var error = eventData.Exception;
            if (error is InvalidOperationException { InnerException: DbUpdateException update }) error = update;
            Wrapped = error is DbUpdateException { InnerException: PostgresException { SqlState: "40P01" } };
            return Task.CompletedTask;
        }
        /// <summary>Injects the fault only into the first armed save command to exercise normal EF wrapping.</summary>
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (!Armed || Fired || eventData.CommandSource != CommandSource.SaveChanges) return result;
            Fired = true;
            // Failing inside the relational modification batch exercises EF's DbUpdateException wrapping.
            try { await RaiseSqlFailureAsync(command.Connection!, command.Transaction!, "40P01", ct); }
            catch (PostgresException ex) { ObservedSqlState = ex.SqlState; throw; }
            throw new XunitException("Expected SQL failure probe did not fail.");
        }
    }

    /// <summary>A server serialization failure after the second write rolls back and maps to the refresh response.</summary>
    [TimelineFactPostgresFact]
    public Task Discard_supported_http_raw_SQL_40001_returns_refresh_and_rolls_back() => RunAsync(async database =>
    {
        var probe = new ContinuationRollbackProbe(2, "40001") { Armed = false };
        await using var host = await TimelineFactHttpHost.CreateAsync(database.Options(probe));
        host.FailFactory = true;
        var predecessor = await SeedRejectedContinuationAsync(host);
        var before = await ContinuationSnapshotAsync(database);
        probe.Armed = true;
        using var response = await ContinueHttpAsync(host, predecessor.Id);
        await AssertRefreshAsync(response);
        Assert.True(probe.Fired);
        Assert.Equal(2, probe.CompletedSaves);
        Assert.Equal("40001", probe.ObservedSqlState);
        Assert.Equal(before, await ContinuationSnapshotAsync(database));
        Assert.Equal(0, host.AgentConstructions);
    });

    /// <summary>A deadlock wrapped by EF in a modification batch also produces a safe response and full rollback.</summary>
    [TimelineFactPostgresFact]
    public Task Discard_supported_http_wrapped_SQL_40P01_returns_refresh_and_rolls_back() => RunAsync(async database =>
    {
        var probe = new ContinuationCommandFailureProbe();
        await using var host = await TimelineFactHttpHost.CreateAsync(database.Options(probe));
        host.FailFactory = true;
        var predecessor = await SeedRejectedContinuationAsync(host);
        var before = await ContinuationSnapshotAsync(database);
        probe.Armed = true;
        using var response = await ContinueHttpAsync(host, predecessor.Id);
        await AssertRefreshAsync(response);
        Assert.True(probe.Fired);
        Assert.True(probe.Wrapped);
        Assert.Equal("40P01", probe.ObservedSqlState);
        Assert.Equal(before, await ContinuationSnapshotAsync(database));
        Assert.Equal(0, host.AgentConstructions);
    });

    /// <summary>Distinguishes an intentional test abort from provider or assertion failures.</summary>
    private sealed class InjectedFailure : Exception;

    /// <summary>Checks the acceptance transaction and forces failure after relational writes.</summary>
    private sealed class RollbackProbe : SaveChangesInterceptor
    {
        /// <summary>Requires an open serializable transaction at the save boundary.</summary>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            Assert.Equal(IsolationLevel.Serializable, eventData.Context!.Database.GetDbConnection().State == ConnectionState.Open
                ? eventData.Context.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel : IsolationLevel.Unspecified);
            return ValueTask.FromResult(result);
        }

        /// <summary>Aborts after SQL executes but before the surrounding operation commits.</summary>
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken ct = default)
            => throw new InjectedFailure();
    }

    /// <summary>Aborting acceptance after its SQL writes restores the preceding persisted state.</summary>
    [TimelineFactPostgresFact]
    public Task Serializable_acceptance_rolls_back_after_SQL_writes_before_commit() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var first = await PrepareAsync(database, seed);
        Guid old;
        await using (var db = database.Context())
        {
            await new TimelineFactService(db).AcceptAsync(seed.Scope, first, seed.Actor, false);
            old = await db.TimelineFacts.Select(x => x.Id).SingleAsync();
        }
        await using (var db = database.Context())
        {
            var source = await db.TimelineEntries.SingleAsync();
            var correction = new TimelineEntry { TimelineId = source.TimelineId, AuthorId = seed.Actor, EntryNumber = 2,
                Title = source.Title, Content = source.Content };
            db.Add(correction); await db.SaveChangesAsync();
            seed = seed with { Scope = seed.Scope with { EntryId = correction.Id } };
        }
        var replacement = await PrepareAsync(database, seed, new([new("Bob owns testing", "bob", "Person", "Bob owns testing.")], [new(old, "Replaced", 0)], []));
        long revision;
        await using (var db = database.Context()) revision = await db.Timelines.Select(x => x.FactRevision).SingleAsync();
        await using (var db = database.Context(new RollbackProbe()))
            await Assert.ThrowsAsync<InjectedFailure>(() => new TimelineFactService(db).AcceptAsync(seed.Scope, replacement, seed.Actor, false));
        await using var reader = database.Context();
        var original = await reader.TimelineFacts.SingleAsync();
        Assert.True(original.Valid);
        Assert.Null(original.InvalidatedByFactId);
        Assert.Null(original.InvalidationReviewId);
        Assert.Null(original.InvalidatedAtUtc);
        Assert.Single(await reader.TimelineFactJobs.ToListAsync());
        Assert.Equal("Pending", (await reader.TimelineFactProposals.SingleAsync(x => x.Id == replacement)).Status);
        Assert.Equal(revision, await reader.Timelines.Select(x => x.FactRevision).SingleAsync());
        var causeId = await reader.TimelineFactAdditions.Where(x => x.ProposalId == replacement).Select(x => x.Id).SingleAsync();
        await new TimelineFactService(reader).AcceptAsync(seed.Scope, replacement, seed.Actor, false);
        Assert.Equal(causeId, original.InvalidatedByFactId);
        Assert.Equal(causeId, (await reader.TimelineFacts.SingleAsync(x => x.CreationReviewId == replacement)).Id);
        await new TimelineFactService(reader).AcceptAsync(seed.Scope, replacement, seed.Actor, false);
        Assert.Equal(2, await reader.TimelineFacts.CountAsync());
        Assert.Equal(2, await reader.TimelineFactJobs.CountAsync());
    });

    /// <summary>Synchronizes acceptance attempts before either issues its save.</summary>
    private sealed class ConcurrentSaveGate : SaveChangesInterceptor
    {
        private int arrived;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Waits for both contexts with a bounded, cancellable wait.</summary>
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (Interlocked.Increment(ref arrived) == 2) ready.SetResult();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20), ct);
            return result;
        }
    }

    /// <summary>Racing acceptance and later replay leave one accepted fact and one embedding job.</summary>
    [TimelineFactPostgresFact]
    public Task Concurrent_acceptance_and_replay_have_no_duplicate_effects() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var id = await PrepareAsync(database, seed);
        var gate = new ConcurrentSaveGate();

        // Separate trackers ensure the barrier exercises database concurrency.
        async Task<bool> AcceptAsync()
        {
            await using var db = database.Context(gate);
            try { await new TimelineFactService(db).AcceptAsync(seed.Scope, id, seed.Actor, false); return true; }
            catch (TimelineFactConflictException) { return false; }
        }
        var outcomes = await Task.WhenAll(AcceptAsync(), AcceptAsync());
        Assert.Contains(true, outcomes);
        await using var reader = database.Context();
        await new TimelineFactService(reader).AcceptAsync(seed.Scope, id, seed.Actor, false);
        Assert.Single(await reader.TimelineFacts.ToListAsync());
        Assert.Single(await reader.TimelineFactJobs.ToListAsync());
        Assert.Equal("Accepted", (await reader.TimelineFactProposals.SingleAsync()).Status);
    });

    /// <summary>Reprocessing durable completion skips extraction and preserves the original addition and draft.</summary>
    [TimelineFactPostgresFact]
    public Task Durable_extraction_replay_does_not_duplicate_pending_proposals() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        Guid job;
        await using (var db = database.Context())
        {
            var source = await db.TimelineEntries.SingleAsync();
            var work = TimelineFactProcessing.NewExtractionJob(source);
            db.TimelineFactJobs.Add(work);
            await db.SaveChangesAsync();
            job = work.Id;
        }
        var provider = new FakeProvider();
        var processor = new TimelineFactProcessing(() => database.Context(), provider);
        Assert.Equal("Completed", await processor.ProcessAsync(job, "first"));
        Assert.Equal("Completed", await processor.ProcessAsync(job, "replay"));
        Assert.Equal(1, provider.Extractions);
        await using var reader = database.Context();
        var proposal = await reader.TimelineFactProposals.SingleAsync();
        Assert.Equal(job, proposal.Id);
        Assert.Equal("Generated", proposal.Status);
        var addition = Assert.Single(await reader.TimelineFactAdditions.ToListAsync());
        await AssertDraftsMatchAdditionsAsync(reader, proposal, [addition]);
        Assert.Single(await reader.TimelineFactJobs.ToListAsync());
        Assert.Equal(0, provider.Embeddings);
    });

    /// <summary>Holds the baseline against which separate relational actors stage a verdict.</summary>
    /// <param name="Seed">The authenticated author and source scope.</param>
    /// <param name="FactId">The generated draft identity.</param>
    /// <param name="Version">The draft version before staging.</param>
    /// <param name="Revision">The timeline revision before staging.</param>
    private sealed record ReconciliationCase(Seed Seed, Guid FactId, Guid Version, long Revision);

    /// <summary>Creates verifiable draft evidence through extraction and captures its persisted version and revision.</summary>
    private static async Task<ReconciliationCase> GenerateReconciliationDraftAsync(DisposableDatabase database, Seed seed)
    {
        var provider = new FakeProvider();
        var worker = new TimelineFactProcessing(() => database.Context(), provider);
        var generation = await worker.RequestGenerationAsync(seed.Scope, seed.Actor, false);
        Assert.Equal("Completed", await worker.ProcessAsync(generation, "reconciliation-setup"));
        Assert.Equal(1, provider.Extractions);
        Assert.Equal(0, provider.Embeddings);
        await using var db = database.Context();
        var proposal = await db.TimelineFactProposals.AsNoTracking().SingleAsync(x => x.Id == generation);
        var addition = await db.TimelineFactAdditions.AsNoTracking().SingleAsync(x => x.ProposalId == generation);
        var fact = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.EntryId == seed.Scope.EntryId);
        Assert.Equal("Generated", proposal.Status);
        Assert.Equal("Draft", fact.Status);
        Assert.Equal(addition.Id, fact.Id); Assert.Equal(addition.Id, fact.AdditionId);
        Assert.Equal(proposal.Id, fact.CreationReviewId); Assert.Equal(seed.Scope.EntryId, fact.EntryId);
        Assert.Null(fact.ExtractionJobId); Assert.Null(fact.CandidateKey);
        Assert.Equal(addition.Claim, fact.Claim); Assert.Equal(addition.EntityKey, fact.EntityKey);
        Assert.Equal(addition.EntityType, fact.EntityType); Assert.Equal(addition.SourceQuote, fact.SourceQuote);
        Assert.Equal(addition.SourceKind, fact.SourceKind); Assert.Equal(proposal.SourceFingerprint, fact.SourceFingerprint);
        Assert.Equal(proposal.ClarificationEvidence, fact.ClarificationEvidence);
        var revision = await db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync();
        return new(seed, fact.Id, fact.Version, revision);
    }

    /// <summary>Includes all mapped scalars, including vector values, in comparisons kept out of test output.</summary>
    private static SortedDictionary<string, object?> ReconciliationScalars(ProjectTimelineDbContext db, object entity) =>
        new(db.Entry(entity).Properties.ToDictionary(x => x.Metadata.Name,
            x => x.CurrentValue is Pgvector.Vector vector ? (object?)vector.ToArray() : x.CurrentValue));

    /// <summary>Reads ordered persisted rows so complete reconciliation state can be compared across transactions.</summary>
    private static async Task<string> ReconciliationSnapshotAsync(DisposableDatabase database)
    {
        await using var db = database.Context();
        return JsonSerializer.Serialize(new
        {
            Facts = (await db.TimelineFacts.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Relations = (await db.Set<TimelineFactRelation>().AsNoTracking().OrderBy(x => x.FactId).ThenBy(x => x.RelatedFactId).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Timelines = (await db.Timelines.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Entries = (await db.TimelineEntries.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Jobs = (await db.TimelineFactJobs.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Proposals = (await db.TimelineFactProposals.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Additions = (await db.TimelineFactAdditions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Invalidations = (await db.TimelineFactInvalidations.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x)),
            Clarifications = (await db.TimelineEntryClarifications.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync()).Select(x => ReconciliationScalars(db, x))
        });
    }

    /// <summary>Exercises the real persistence service with a scripted judge and optional query embedding.</summary>
    private static TimelineFactPersistedReconciliation ReconciliationService(ProjectTimelineDbContext db,
        Func<TimelineFactReconciliationAgent.Fact, IReadOnlyList<TimelineFactReconciliationAgent.Fact>, CancellationToken,
            Task<ReconciliationVerdict>> judge) => new(db, async (candidate, history, ct) =>
    {
        Assert.Null(db.Database.CurrentTransaction);
        return new TimelineFactReconciliationAgent.Judgment(await judge(candidate, history, ct), null);
    });

    /// <summary>Checks that a newly accepted fact has its canonical, unclaimed embedding job.</summary>
    private static async Task<TimelineFactJob> AssertPendingReconciliationEmbeddingAsync(ProjectTimelineDbContext db,
        TimelineFact fact, CancellationToken ct = default)
    {
        var job = await db.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.FactId == fact.Id && x.Kind == "Embedding", ct);
        Assert.Equal(fact.Id, job.FactId); Assert.Equal(fact.EntryId, job.EntryId);
        Assert.Equal($"embedding:{fact.Id:N}", job.WorkKey); Assert.Equal(fact.SourceFingerprint, job.SourceFingerprint);
        Assert.Equal("Pending", job.State); Assert.Equal("text-embedding-3-small", job.Model); Assert.Equal(0, job.Attempts);
        Assert.Null(job.NextAttemptAtUtc); Assert.Null(job.LeaseOwner); Assert.Null(job.LeaseExpiresAtUtc); Assert.Null(job.LastErrorCode);
        Assert.Null(job.ExtractionRevision); Assert.Null(job.ExtractionResultHash); Assert.Null(job.ExtractionInputJson);
        Assert.Null(job.EffectiveInputFingerprint); Assert.Null(job.ExtractionSupportJson); Assert.Null(job.ExtractionFeedbackJson);
        Assert.NotEqual(Guid.Empty, job.Id); Assert.NotEqual(Guid.Empty, job.Version);
        Assert.NotEqual(default, job.CreatedAtUtc); Assert.NotEqual(default, job.UpdatedAtUtc);
        return job;
    }

    /// <summary>Verifies verdict writes inside the open transaction before optionally aborting the operation.</summary>
    private sealed class ReconciliationSaveProbe(ReconciliationCase baseline, string status, Guid? related = null,
        bool fail = false, CancellationTokenSource? cancel = null, string? reason = null) : SaveChangesInterceptor
    {
        /// <summary>Restricts observation to the reconciliation save under test.</summary>
        public bool Armed { get; set; }

        /// <summary>Confirms the expected SQL effects were observed before any injected failure.</summary>
        public bool Fired { get; private set; }

        /// <summary>Reads back the verdict, revision, relations and queue before applying the requested abort.</summary>
        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken ct = default)
        {
            if (!Armed) return result;
            var db = (ProjectTimelineDbContext)eventData.Context!;
            Assert.True(result > 0);
            Assert.Equal(IsolationLevel.Serializable, db.Database.CurrentTransaction!.GetDbTransaction().IsolationLevel);
            var fact = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == baseline.FactId, ct);
            Assert.Equal(status, fact.Status);
            if (reason is not null) Assert.Equal(reason, fact.ConflictReason);
            Assert.NotEqual(baseline.Version, fact.Version);
            Assert.Equal(baseline.Revision + 1, await db.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync(ct));
            Assert.Equal(status == "Accepted" ? "Accepted" : "Draft",
                await db.TimelineEntries.AsNoTracking().Where(x => x.Id == baseline.Seed.Scope.EntryId).Select(x => x.Status).SingleAsync(ct));
            var relations = await db.Set<TimelineFactRelation>().AsNoTracking().Where(x => x.FactId == fact.Id).Select(x => x.RelatedFactId).ToArrayAsync(ct);
            Assert.Equal(related is null ? Array.Empty<Guid>() : [related.Value], relations);
            if (status == "Accepted") await AssertPendingReconciliationEmbeddingAsync(db, fact, ct);
            else Assert.False(await db.TimelineFactJobs.AsNoTracking().AnyAsync(x => x.FactId == fact.Id && x.Kind == "Embedding", ct));
            Fired = true;
            if (cancel is not null) { cancel.Cancel(); throw new OperationCanceledException(cancel.Token); }
            if (fail) throw new InjectedFailure();
            return result;
        }
    }

    /// <summary>Checks uncommitted relational effects and injects a controlled failure at the commit boundary.</summary>
    private sealed class ReconciliationPrecommitProbe(ReconciliationCase baseline, Func<int> judgeCalls) : DbTransactionInterceptor
    {
        /// <summary>Leaves setup commits outside the probe.</summary>
        public bool Armed { get; set; }

        /// <summary>Detects a retry at the commit boundary.</summary>
        public int Attempts { get; private set; }

        /// <summary>Confirms the expected transaction reached the injected failure.</summary>
        public bool Fired { get; private set; }

        /// <summary>Reads accepted rows in the very transaction about to commit before raising the synthetic error.</summary>
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken ct = default)
        {
            if (!Armed) return result;
            Attempts++;
            Assert.Equal(1, Attempts);
            Assert.Equal(1, judgeCalls());
            var db = Assert.IsType<ProjectTimelineDbContext>(eventData.Context);
            Assert.Same(transaction, db.Database.CurrentTransaction!.GetDbTransaction());
            Assert.Same(db.Database.GetDbConnection(), transaction.Connection);
            Assert.Equal(IsolationLevel.Serializable, transaction.IsolationLevel);
            await using var command = transaction.Connection!.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT f.\"Status\", f.\"Version\", t.\"FactRevision\", e.\"Status\", e.\"Id\", t.\"Id\" FROM \"TimelineEntryFacts\" f JOIN \"TimelineEntries\" e ON e.\"Id\" = f.\"EntryId\" JOIN \"Timelines\" t ON t.\"Id\" = e.\"TimelineId\" WHERE f.\"Id\" = @fact";
            var parameter = command.CreateParameter();
            parameter.ParameterName = "fact";
            parameter.Value = baseline.FactId;
            command.Parameters.Add(parameter);
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                Assert.True(await reader.ReadAsync(ct));
                Assert.Equal("Accepted", reader.GetString(0));
                Assert.NotEqual(baseline.Version, reader.GetGuid(1));
                Assert.Equal(baseline.Revision + 1, reader.GetInt64(2));
                Assert.Equal("Accepted", reader.GetString(3));
                Assert.Equal(baseline.Seed.Scope.EntryId, reader.GetGuid(4));
                Assert.Equal(baseline.Seed.Scope.TimelineId, reader.GetGuid(5));
                Assert.False(await reader.ReadAsync(ct));
            }
            var fact = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == baseline.FactId, ct);
            await AssertPendingReconciliationEmbeddingAsync(db, fact, ct);
            Fired = true;
            // Controlled pre-commit injection, not a server-generated serialization error.
            throw new PostgresException("synthetic pre-commit failure", "ERROR", "ERROR", "40001");
        }
    }

    /// <summary>A typed pre-commit failure restores the full snapshot without repeating judgment.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_precommit_serialization_restores_full_state() => RunAsync(async database =>
    {
        var setup = await GenerateReconciliationDraftAsync(database, await SeedAsync(database));
        var before = await ReconciliationSnapshotAsync(database);
        var calls = 0;
        var probe = new ReconciliationPrecommitProbe(setup, () => calls) { Armed = true };
        await using (var db = database.Context(probe))
        {
            var service = ReconciliationService(db, (candidate, history, ct) =>
            {
                calls++; Assert.Equal(setup.FactId, candidate.Id); Assert.Empty(history);
                return Task.FromResult(ReconciliationVerdict.Accepted());
            });
            var error = await Assert.ThrowsAsync<TimelineFactConflictException>(() =>
                service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false));
            Assert.Equal("Reconciliation evidence changed; refresh.", error.Message);
            Assert.Null(error.InnerException);
        }
        Assert.Equal(1, calls); Assert.Equal(1, probe.Attempts); Assert.True(probe.Fired);
        Assert.True(before == await ReconciliationSnapshotAsync(database));
    });

    /// <summary>Acceptance survives a fresh context with its revision, source status and pending embedding work.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_accepted_is_durable() => RunAsync(async database =>
    {
        var setup = await GenerateReconciliationDraftAsync(database, await SeedAsync(database));
        var probe = new ReconciliationSaveProbe(setup, "Accepted") { Armed = true };
        var calls = 0;
        await using (var db = database.Context(probe))
        {
            var service = ReconciliationService(db, (candidate, history, ct) =>
            {
                calls++; Assert.Equal(setup.FactId, candidate.Id); Assert.Empty(history);
                return Task.FromResult(ReconciliationVerdict.Accepted());
            });
            var result = await service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false);
            Assert.Equal("Accepted", result.Status); Assert.Null(result.Reason); Assert.Empty(result.RelatedIds);
        }
        Assert.Equal(1, calls); Assert.True(probe.Fired);
        Guid embeddingJob, reviewId;
        string fingerprint;
        await using (var reader = database.Context())
        {
            var fact = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
            Assert.Equal("Accepted", fact.Status); Assert.Null(fact.ConflictReason); Assert.NotEqual(setup.Version, fact.Version);
            Assert.Equal(setup.Revision + 1, await reader.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
            Assert.Equal("Accepted", await reader.TimelineEntries.AsNoTracking().Select(x => x.Status).SingleAsync());
            Assert.Equal(fact.Id, (await TimelineFactEvidence.Effective(reader, setup.Seed.Scope.TimelineId).SingleAsync()).Id);
            Assert.Empty(await reader.Set<TimelineFactRelation>().AsNoTracking().ToArrayAsync());
            Assert.Equal(fact.Id, fact.AdditionId); reviewId = Assert.IsType<Guid>(fact.CreationReviewId);
            fingerprint = fact.SourceFingerprint;
            embeddingJob = (await AssertPendingReconciliationEmbeddingAsync(reader, fact)).Id;
        }
        var provider = new FakeProvider();
        var processor = new TimelineFactProcessing(() => database.Context(), provider);
        Assert.Equal("Completed", await processor.ProcessAsync(embeddingJob, "reconciliation-embedding"));
        Assert.Equal("Completed", await processor.ProcessAsync(embeddingJob, "reconciliation-embedding-replay"));
        Assert.Equal(1, provider.Embeddings);
        await using (var reader = database.Context())
        {
            var fact = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
            Assert.Equal("Accepted", fact.Status); Assert.Equal(reviewId, fact.CreationReviewId);
            Assert.Equal(fact.Id, fact.AdditionId); Assert.Equal(fingerprint, fact.SourceFingerprint);
            Assert.Equal(Enumerable.Repeat(0.25f, 1536), fact.Embedding!.ToArray());
            Assert.Equal("text-embedding-3-small", fact.EmbeddingModel); Assert.NotNull(fact.EmbeddedAtUtc);
            Assert.Equal(fact.Id, (await TimelineFactEvidence.Effective(reader, setup.Seed.Scope.TimelineId).SingleAsync()).Id);
            Assert.Equal("Completed", (await reader.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == embeddingJob && x.FactId == fact.Id && x.Kind == "Embedding")).State);
        }
        var completed = await ReconciliationSnapshotAsync(database);
        await using (var db = database.Context())
        {
            var service = ReconciliationService(db, (_, _, _) => { calls++; return Task.FromResult(ReconciliationVerdict.Accepted()); });
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false));
        }
        Assert.Equal(1, calls); Assert.Equal(1, provider.Embeddings);
        Assert.True(completed == await ReconciliationSnapshotAsync(database));
    });

    /// <summary>Conflict persists a reason and prior fact link without altering cited accepted history.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_conflict_cites_unchanged_history() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var priorProposal = await PrepareAsync(database, seed);
        Guid priorId;
        string priorSnapshot;
        await using (var db = database.Context())
        {
            await new TimelineFactService(db).AcceptAsync(seed.Scope, priorProposal, seed.Actor, false);
            var prior = await db.TimelineFacts.AsNoTracking().SingleAsync();
            priorId = prior.Id; priorSnapshot = JsonSerializer.Serialize(ReconciliationScalars(db, prior));
            var next = new TimelineEntry { TimelineId = seed.Scope.TimelineId, AuthorId = seed.Actor, EntryNumber = 2,
                Title = "Later", Content = "Alice owns delivery. Bob owns testing." };
            db.Add(next); await db.SaveChangesAsync(); seed = seed with { Scope = seed.Scope with { EntryId = next.Id } };
        }
        var setup = await GenerateReconciliationDraftAsync(database, seed);
        var probe = new ReconciliationSaveProbe(setup, "Conflict", priorId) { Armed = true };
        // Use one expected reason for the judge reply and durable conflict assertions.
        const string reason = "The historical claim conflicts.";
        await using (var db = database.Context(probe))
        {
            var service = ReconciliationService(db, (candidate, history, ct) =>
            {
                Assert.Equal(setup.FactId, candidate.Id); Assert.Contains(history, x => x.Id == priorId);
                return Task.FromResult(ReconciliationVerdict.Conflict(reason, [priorId]));
            });
            var result = await service.ReconcileAsync(seed.Scope, setup.FactId, seed.Actor, false);
            Assert.Equal("Conflict", result.Status); Assert.Equal(reason, result.Reason); Assert.Equal([priorId], result.RelatedIds);
        }
        Assert.True(probe.Fired);
        await using var reader = database.Context();
        var fact = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
        Assert.Equal("Conflict", fact.Status); Assert.Equal(reason, fact.ConflictReason); Assert.NotEqual(setup.Version, fact.Version);
        Assert.False(await reader.TimelineFactJobs.AsNoTracking().AnyAsync(x => x.FactId == fact.Id && x.Kind == "Embedding"));
        Assert.False(await TimelineFactEvidence.Effective(reader, seed.Scope.TimelineId).AnyAsync(x => x.Id == fact.Id));
        Assert.Equal(setup.Revision + 1, await reader.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
        Assert.Equal("Draft", await reader.TimelineEntries.AsNoTracking().Where(x => x.Id == seed.Scope.EntryId).Select(x => x.Status).SingleAsync());
        var relation = Assert.Single(await reader.Set<TimelineFactRelation>().AsNoTracking().ToArrayAsync());
        Assert.Equal(setup.FactId, relation.FactId); Assert.Equal(priorId, relation.RelatedFactId);
        var historical = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == priorId);
        Assert.True(priorSnapshot == JsonSerializer.Serialize(ReconciliationScalars(reader, historical)));
    });

    /// <summary>Checks the worker skips queued embedding for an unresolved fact without producing a vector.</summary>
    private static async Task AssertReconciliationIneligibleEmbeddingSkippedAsync(DisposableDatabase database, bool conflict)
    {
        var setup = await GenerateReconciliationDraftAsync(database, await SeedAsync(database));
        if (conflict)
        {
            await using var db = database.Context();
            var service = ReconciliationService(db, (_, _, _) => Task.FromResult(ReconciliationVerdict.Conflict("Uncertain", [])));
            Assert.Equal("Conflict", (await service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false)).Status);
        }
        Guid jobId;
        await using (var db = database.Context())
        {
            var fact = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
            Assert.Equal(conflict ? "Conflict" : "Draft", fact.Status);
            var job = new TimelineFactJob { EntryId = fact.EntryId, FactId = fact.Id, Kind = "Embedding",
                WorkKey = $"embedding:{fact.Id:N}", SourceFingerprint = fact.SourceFingerprint };
            db.TimelineFactJobs.Add(job); await db.SaveChangesAsync(); jobId = job.Id;
        }
        var provider = new FakeProvider();
        var worker = new TimelineFactProcessing(() => database.Context(), provider);
        Assert.Equal("Skipped", await worker.ProcessAsync(jobId, "ineligible-embedding"));
        Assert.Equal(0, provider.Embeddings);
        await using var reader = database.Context();
        var stored = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
        Assert.Equal(conflict ? "Conflict" : "Draft", stored.Status); Assert.Null(stored.Embedding); Assert.Null(stored.EmbeddedAtUtc);
        Assert.Equal("Skipped", (await reader.TimelineFactJobs.AsNoTracking().SingleAsync(x => x.Id == jobId && x.FactId == stored.Id && x.Kind == "Embedding")).State);
    }

    /// <summary>A draft is ineligible for embedding execution even if a job exists.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_draft_embedding_work_is_skipped() => RunAsync(database => AssertReconciliationIneligibleEmbeddingSkippedAsync(database, false));

    /// <summary>A conflict is ineligible for embedding execution even if a job exists.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_conflict_embedding_work_is_skipped() => RunAsync(database => AssertReconciliationIneligibleEmbeddingSkippedAsync(database, true));

    /// <summary>Compares persisted state before and after a scripted judge abort without staging a verdict.</summary>
    private static async Task AssertReconciliationJudgeFailureAsync(DisposableDatabase database, bool cancel)
    {
        var setup = await GenerateReconciliationDraftAsync(database, await SeedAsync(database));
        var before = await ReconciliationSnapshotAsync(database);
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        await using (var db = database.Context())
        {
            var service = ReconciliationService(db, (candidate, history, ct) =>
            {
                calls++; Assert.Equal(setup.FactId, candidate.Id);
                if (cancel) { cancellation.Cancel(); ct.ThrowIfCancellationRequested(); }
                throw new TimelineFactProviderException("Unavailable");
            });
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false, cancellation.Token));
            else await Assert.ThrowsAsync<TimelineFactProviderException>(() => service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false, cancellation.Token));
        }
        Assert.Equal(1, calls);
        Assert.True(before == await ReconciliationSnapshotAsync(database));
    }

    /// <summary>A judge exception cannot change durable reconciliation state.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_judge_failure_has_no_writes() => RunAsync(database => AssertReconciliationJudgeFailureAsync(database, false));

    /// <summary>Cancellation during judgment cannot change durable reconciliation state.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_judge_cancellation_has_no_writes() => RunAsync(database => AssertReconciliationJudgeFailureAsync(database, true));

    /// <summary>Checks that already-written acceptance changes disappear after an in-transaction abort.</summary>
    private static async Task AssertReconciliationRollbackAsync(DisposableDatabase database, bool cancel)
    {
        var setup = await GenerateReconciliationDraftAsync(database, await SeedAsync(database));
        var before = await ReconciliationSnapshotAsync(database);
        using var cancellation = new CancellationTokenSource();
        var probe = new ReconciliationSaveProbe(setup, "Accepted", fail: !cancel, cancel: cancel ? cancellation : null) { Armed = true };
        await using (var db = database.Context(probe))
        {
            var service = ReconciliationService(db, (_, _, _) => Task.FromResult(ReconciliationVerdict.Accepted()));
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false, cancellation.Token));
            else await Assert.ThrowsAsync<InjectedFailure>(() => service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false, cancellation.Token));
        }
        Assert.True(probe.Fired);
        Assert.True(before == await ReconciliationSnapshotAsync(database));
    }

    /// <summary>An injected post-save error rolls back the accepted verdict and its associated writes.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_rolls_back_after_sql_save_failure() => RunAsync(database => AssertReconciliationRollbackAsync(database, false));

    /// <summary>Post-save cancellation rolls back the accepted verdict and its associated writes.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_rolls_back_after_sql_save_cancellation() => RunAsync(database => AssertReconciliationRollbackAsync(database, true));

    /// <summary>Checks an uncommitted conflict replacement and compares durable state after the selected abort.</summary>
    private static async Task AssertReconciliationConflictRollbackAsync(DisposableDatabase database, bool cancel)
    {
        var seed = await SeedAsync(database);
        var proposal = await PrepareAsync(database, seed);
        Guid priorId, embeddingJob;
        await using (var db = database.Context())
        {
            await new TimelineFactService(db).AcceptAsync(seed.Scope, proposal, seed.Actor, false);
            priorId = await db.TimelineFacts.AsNoTracking().Select(x => x.Id).SingleAsync();
            embeddingJob = await db.TimelineFactJobs.AsNoTracking().Where(x => x.FactId == priorId && x.Kind == "Embedding").Select(x => x.Id).SingleAsync();
        }
        var provider = new FakeProvider();
        var worker = new TimelineFactProcessing(() => database.Context(), provider);
        Assert.Equal("Completed", await worker.ProcessAsync(embeddingJob, "reconciliation-history"));
        Assert.Equal(1, provider.Embeddings);
        await using (var db = database.Context())
        {
            var prior = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == priorId);
            Assert.Equal("Accepted", prior.Status);
            Assert.Equal(Enumerable.Repeat(0.25f, 1536), prior.Embedding!.ToArray());
            Assert.Equal(priorId, (await TimelineFactEvidence.Effective(db, seed.Scope.TimelineId).SingleAsync()).Id);
            var next = new TimelineEntry { TimelineId = seed.Scope.TimelineId, AuthorId = seed.Actor, EntryNumber = 2,
                Title = "Later", Content = "Alice owns delivery. Bob owns testing." };
            db.Add(next); await db.SaveChangesAsync(); seed = seed with { Scope = seed.Scope with { EntryId = next.Id } };
        }
        var setup = await GenerateReconciliationDraftAsync(database, seed);
        await using (var db = database.Context())
        {
            Assert.Empty(await db.Set<TimelineFactRelation>().AsNoTracking().ToArrayAsync());
            var baselineHistory = await db.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == priorId);
            Assert.Equal(Enumerable.Repeat(0.25f, 1536), baselineHistory.Embedding!.ToArray());
        }
        var before = await ReconciliationSnapshotAsync(database);
        using var cancellation = new CancellationTokenSource();
        // Give the probe the replacement reason so it can verify the uncommitted write before aborting.
        const string reason = "The historical claim conflicts.";
        var probe = new ReconciliationSaveProbe(setup, "Conflict", priorId, fail: !cancel,
            cancel: cancel ? cancellation : null, reason: reason) { Armed = true };
        await using (var db = database.Context(probe))
        {
            var service = ReconciliationService(db, (candidate, history, ct) =>
            {
                Assert.Equal(setup.FactId, candidate.Id); Assert.Contains(history, x => x.Id == priorId);
                return Task.FromResult(ReconciliationVerdict.Conflict(reason, [priorId]));
            });
            if (cancel) await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.ReconcileAsync(seed.Scope, setup.FactId, seed.Actor, false, cancellation.Token));
            else await Assert.ThrowsAsync<InjectedFailure>(() => service.ReconcileAsync(seed.Scope, setup.FactId, seed.Actor, false, cancellation.Token));
        }
        Assert.True(probe.Fired);
        Assert.True(before == await ReconciliationSnapshotAsync(database));
        await using var reader = database.Context();
        var historical = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == priorId);
        Assert.Equal(Enumerable.Repeat(0.25f, 1536), historical.Embedding!.ToArray());
    }

    /// <summary>An injected post-save error rolls back conflict reason and relation changes.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_conflict_rolls_back_after_sql_save_failure() => RunAsync(database => AssertReconciliationConflictRollbackAsync(database, false));

    /// <summary>Post-save cancellation rolls back conflict reason and relation changes.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_conflict_rolls_back_after_sql_save_cancellation() => RunAsync(database => AssertReconciliationConflictRollbackAsync(database, true));

    /// <summary>A competing commit invalidates the staged revision without undoing the winning state.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_stale_revision_is_rejected_after_competing_commit() => RunAsync(async database =>
    {
        var setup = await GenerateReconciliationDraftAsync(database, await SeedAsync(database));
        await using (var competitor = database.Context())
        {
            var service = ReconciliationService(competitor, (_, _, _) =>
                Task.FromResult(ReconciliationVerdict.Conflict("Competing transition", [])));
            var result = await service.ReconcileAsync(setup.Seed.Scope, setup.FactId, setup.Seed.Actor, false);
            Assert.Equal("Conflict", result.Status);
        }
        var afterCompetitor = await ReconciliationSnapshotAsync(database);
        await using (var stale = database.Context())
        {
            var fact = await stale.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
            Assert.Equal("Conflict", fact.Status);
            Assert.NotEqual(setup.Version, fact.Version);
            Assert.Equal(setup.Revision + 1, await stale.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
            await using var tx = await stale.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            await Assert.ThrowsAsync<TimelineFactConflictException>(() => stale.StageFactReconciliationAsync(
                fact.Id, setup.Seed.Actor, false, fact.Version, setup.Revision, fact.SourceFingerprint, ReconciliationVerdict.Accepted()));
        }
        Assert.True(afterCompetitor == await ReconciliationSnapshotAsync(database));
    });

    /// <summary>The classifier accepts known concurrency shapes, not lookalike messages or unrelated failures.</summary>
    [Theory]
    [InlineData("observed", true)]
    [InlineData("raw", true)]
    [InlineData("update", true)]
    [InlineData("concurrency", true)]
    [InlineData("bare", false)]
    [InlineData("other-state", false)]
    [InlineData("update-other-state", false)]
    [InlineData("outer-raw", false)]
    [InlineData("extra-outer", false)]
    [InlineData("wrong-outer", false)]
    [InlineData("derived-outer", false)]
    [InlineData("derived-update", false)]
    [InlineData("inner-wrapper", false)]
    [InlineData("cancellation", false)]
    [InlineData("timeout", false)]
    [InlineData("null", false)]
    public void Reconciliation_concurrency_classifier_accepts_only_known_shapes(string shape, bool expected)
    {
        var serialization = new PostgresException("synthetic", "ERROR", "ERROR", "40001");
        var other = new PostgresException("synthetic", "ERROR", "ERROR", "40P01");
        Exception? error = shape switch
        {
            "observed" => new InvalidOperationException("synthetic", new DbUpdateException("synthetic", serialization)),
            "raw" => serialization,
            "update" => new DbUpdateException("synthetic", serialization),
            "concurrency" => new DbUpdateConcurrencyException(),
            "bare" => new InvalidOperationException("synthetic"),
            "other-state" => new InvalidOperationException("synthetic", new DbUpdateException("synthetic", other)),
            "update-other-state" => new DbUpdateException("synthetic", other),
            "outer-raw" => new InvalidOperationException("synthetic", serialization),
            "extra-outer" => new InvalidOperationException("synthetic", new InvalidOperationException("synthetic", new DbUpdateException("synthetic", serialization))),
            "wrong-outer" => new Exception("synthetic", new DbUpdateException("synthetic", serialization)),
            "derived-outer" => new TimelineFactConflictException("synthetic", new DbUpdateException("synthetic", serialization)),
            "derived-update" => new InvalidOperationException("synthetic", new DbUpdateConcurrencyException("synthetic", serialization)),
            "inner-wrapper" => new InvalidOperationException("synthetic", new DbUpdateException("synthetic", new InvalidOperationException("synthetic", serialization))),
            "cancellation" => new OperationCanceledException(),
            "timeout" => new TimeoutException(),
            "null" => null,
            _ => throw new ArgumentOutOfRangeException(nameof(shape))
        };
        Assert.Equal(expected, IsReconciliationConcurrencyFailure(error));
    }

    /// <summary>Recognizes expected losing-transaction outcomes without accepting arbitrary wrappers.</summary>
    private static bool IsReconciliationConcurrencyFailure(Exception? error) => error switch
    {
        DbUpdateConcurrencyException => true,
        PostgresException { SqlState: "40001" } => true,
        DbUpdateException { InnerException: PostgresException { SqlState: "40001" } } => true,
        InvalidOperationException outer when outer.GetType() == typeof(InvalidOperationException)
            && outer.InnerException is DbUpdateException update && update.GetType() == typeof(DbUpdateException)
            && update.InnerException is PostgresException { SqlState: "40001" } => true,
        _ => false
    };

    /// <summary>Two staged serializable writes cannot both commit; the losing verdict leaves the winner's snapshot intact.</summary>
    [TimelineFactPostgresFact]
    public Task Persisted_reconciliation_concurrent_staged_writes_preserve_winner() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var proposal = await PrepareAsync(database, seed);
        Guid priorId;
        await using (var db = database.Context())
        {
            await new TimelineFactService(db).AcceptAsync(seed.Scope, proposal, seed.Actor, false);
            priorId = await db.TimelineFacts.AsNoTracking().Select(x => x.Id).SingleAsync();
            var next = new TimelineEntry { TimelineId = seed.Scope.TimelineId, AuthorId = seed.Actor, EntryNumber = 2,
                Title = "Later", Content = "Alice owns delivery. Bob owns testing." };
            db.Add(next); await db.SaveChangesAsync(); seed = seed with { Scope = seed.Scope with { EntryId = next.Id } };
        }
        var setup = await GenerateReconciliationDraftAsync(database, seed);
        string fingerprint;
        await using (var reader = database.Context())
        {
            fingerprint = (await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId)).SourceFingerprint;
            Assert.Empty(await reader.Set<TimelineFactRelation>().AsNoTracking().ToArrayAsync());
        }
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var winnerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loserReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseWinner = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLoser = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // Stage both verdicts against the same baseline and let the caller choose commit order.
        async Task<(bool Committed, Exception? Failure)> ActorAsync(bool winner)
        {
            try
            {
                await using var db = database.Context();
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellation.Token);
                var verdict = winner ? ReconciliationVerdict.Accepted() : ReconciliationVerdict.Conflict("Losing conflict", [priorId]);
                await db.StageFactReconciliationAsync(setup.FactId, seed.Actor, false, setup.Version,
                    setup.Revision, fingerprint, verdict, cancellation.Token);
                (winner ? winnerReady : loserReady).TrySetResult();
                await (winner ? releaseWinner : releaseLoser).Task.WaitAsync(TimeSpan.FromSeconds(30), cancellation.Token);
                await db.SaveChangesAsync(cancellation.Token);
                await tx.CommitAsync(cancellation.Token);
                return (true, null);
            }
            catch (Exception ex) { return (false, ex); }
        }
        var winnerTask = ActorAsync(true);
        var loserTask = ActorAsync(false);
        try
        {
            await Task.WhenAll(winnerReady.Task, loserReady.Task).WaitAsync(TimeSpan.FromSeconds(30), cancellation.Token);
            releaseWinner.TrySetResult();
            var winner = await winnerTask.WaitAsync(TimeSpan.FromSeconds(30), cancellation.Token);
            Assert.True(winner.Committed);
            var winnerSnapshot = await ReconciliationSnapshotAsync(database);
            await using (var reader = database.Context())
            {
                var fact = await reader.TimelineFacts.AsNoTracking().SingleAsync(x => x.Id == setup.FactId);
                Assert.Equal("Accepted", fact.Status); Assert.Null(fact.ConflictReason); Assert.NotEqual(setup.Version, fact.Version);
                Assert.Equal(setup.Revision + 1, await reader.Timelines.AsNoTracking().Select(x => x.FactRevision).SingleAsync());
                await AssertPendingReconciliationEmbeddingAsync(reader, fact);
                Assert.Empty(await reader.Set<TimelineFactRelation>().AsNoTracking().ToArrayAsync());
            }
            releaseLoser.TrySetResult();
            var loser = await loserTask.WaitAsync(TimeSpan.FromSeconds(30), cancellation.Token);
            Assert.False(loser.Committed);
            var snapshotEqual = winnerSnapshot == await ReconciliationSnapshotAsync(database);
            var failure = TimelineFactPostgresSafety.Classify(loser.Failure);
            output.WriteLine($"PGRECONCURRENCY types={failure.Types} sqlstate={failure.SqlState} sources={VectorFailureProbe.Sources(loser.Failure)} winner_snapshot_equal={snapshotEqual}");
            Assert.True(snapshotEqual);
            Assert.True(IsReconciliationConcurrencyFailure(loser.Failure));
        }
        finally
        {
            releaseWinner.TrySetResult(); releaseLoser.TrySetResult();
            cancellation.Cancel();
            await Task.WhenAll(winnerTask, loserTask);
        }
    });

    /// <summary>Runs a competing acceptance at the timeline move's supersession read.</summary>
    private sealed class AcceptBeforeSupersession(Func<Task> accept) : DbCommandInterceptor
    {
        /// <summary>Marks the interleaving and prevents a second callback.</summary>
        public bool Fired { get; private set; }

        /// <summary>Recognizes the supersession query before invoking the competing acceptance.</summary>
        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (!Fired && command.CommandText.Contains("TimelineFactProposals")
                && command.CommandText.Contains("'Pending'") && command.CommandText.Contains("'Generated'"))
            {
                Fired = true;
                await accept();
            }
            return result;
        }
    }

    /// <summary>A competing empty acceptance makes the original revision stale and rolls back the entry move.</summary>
    [TimelineFactPostgresFact]
    public Task Timeline_move_racing_zero_addition_acceptance_rolls_back_on_original_timeline_CAS() => RunAsync(async database =>
    {
        var seed = await SeedAsync(database);
        var id = await PrepareAsync(database, seed, new([], [], []));
        Guid targetId;
        await using (var db = database.Context())
        {
            var target = new Timeline { ProjectId = seed.Scope.ProjectId, Code = "TARGET", Name = "Target" };
            db.Add(target); await db.SaveChangesAsync(); targetId = target.Id;
        }
        var gate = new AcceptBeforeSupersession(async () =>
        {
            await using var accepting = database.Context();
            await new TimelineFactService(accepting).AcceptAsync(seed.Scope, id, seed.Actor, false);
        });
        await using (var moving = database.Context(gate))
        {
            (await moving.TimelineEntries.SingleAsync()).TimelineId = targetId;
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => moving.SaveChangesAsync());
            Assert.True(gate.Fired);
        }
        await using var reader = database.Context();
        Assert.Equal(seed.Scope.TimelineId, (await reader.TimelineEntries.SingleAsync()).TimelineId);
        Assert.Equal("Accepted", (await reader.TimelineFactProposals.SingleAsync()).Status);
        Assert.Empty(await reader.TimelineFacts.ToListAsync()); Assert.Empty(await reader.TimelineFactJobs.ToListAsync());
        await new TimelineFactService(reader).AcceptAsync(seed.Scope, id, seed.Actor, false);
    });
}
