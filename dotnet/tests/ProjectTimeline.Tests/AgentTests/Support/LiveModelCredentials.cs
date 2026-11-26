using Microsoft.Extensions.Configuration;

namespace ProjectTimeline.Tests.AgentTests.Support;

/// <summary>Resolves live-test credentials only after opt-in and keeps failure details out of diagnostics.</summary>
internal static class LiveModelCredentials
{
    /// <summary>Identifies the setting shared by the environment and dedicated test configuration.</summary>
    private const string Key = "OPENAI_API_KEY";

    /// <summary>Defers reading the standard sources until paid live execution is enabled.</summary>
    public static string ResolveForLiveExecution(string? gate) => ResolveForLiveExecution(gate,
        () => Resolve(() => Environment.GetEnvironmentVariable(Key), ReadUserSecrets));

    /// <summary>Checks opt-in before invoking the supplied resolver, allowing tests to avoid external configuration.</summary>
    public static string ResolveForLiveExecution(string? gate, Func<string> resolve)
    {
        if (LiveModelGate.SkipReason(gate) is { } disabledReason)
            throw new InvalidOperationException(disabledReason);

        return resolve();
    }

    /// <summary>Prefers a nonblank environment value, falls back to the supplied store, and sanitizes read failures.</summary>
    public static string Resolve(Func<string?> readEnvironment, Func<string?> readUserSecrets)
    {
        string? key;
        try
        {
            key = readEnvironment();
            if (string.IsNullOrWhiteSpace(key))
                key = readUserSecrets();
        }
        catch
        {
            // Configuration exceptions can include file paths, malformed content or credentials.
            throw new InvalidOperationException("Live optimizer credentials could not be read. Configure OPENAI_API_KEY in the environment or dedicated test User Secrets. No model was invoked.");
        }

        LiveModelGate.RequireCredentials(!string.IsNullOrWhiteSpace(key));
        return key!;
    }

    /// <summary>Reads the optional test-assembly setting without enabling configuration reloads.</summary>
    private static string? ReadUserSecrets()
    {
        var configuration = new ConfigurationBuilder()
            .AddUserSecrets(typeof(LiveModelCredentials).Assembly, optional: true, reloadOnChange: false)
            .Build();
        try
        {
            return configuration[Key];
        }
        finally
        {
            (configuration as IDisposable)?.Dispose();
        }
    }
}
