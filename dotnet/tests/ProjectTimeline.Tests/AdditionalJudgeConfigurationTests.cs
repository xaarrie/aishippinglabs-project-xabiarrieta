using ProjectTimeline.JudgeTestRunner;
using Xunit;

namespace ProjectTimeline.Tests;

public sealed class AdditionalJudgeConfigurationTests
{
    [Theory]
    [InlineData("extraction")]
    [InlineData("validation")]
    [InlineData("search")]
    [InlineData("reconciliation")]
    [InlineData("isolated-reconciliation")]
    [InlineData("regeneration")]
    [InlineData("guided-pair")]
    public async Task ConfigurationFallsBackToFileAndEnvironmentWins(string suite)
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "synthetic.json");
            await File.WriteAllTextAsync(file, "{\"OPENAI_API_KEY\":\"synthetic-file-key\",\"ConnectionStrings\":{\"ProjectTimeline\":\"synthetic-file-connection\"}}");
            var args = new List<string> { suite, "--test-id", "test", "--config-file", file };
            if (suite == "search") args.AddRange(["--actor-id", "11111111-1111-1111-1111-111111111111", "--timeline-id", "22222222-2222-2222-2222-222222222222", "--expected-project-id", "33333333-3333-3333-3333-333333333333"]);
            var output = new StringWriter(); var error = new StringWriter(); var calls = 0;
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            {
                calls++;
                Assert.Equal("synthetic-env-key", lookup("OPENAI_API_KEY"));
                Assert.Equal("synthetic-file-connection", lookup("ConnectionStrings__ProjectTimeline"));
                return Task.FromResult(7);
            }
            var result = await JudgeTestRunnerCommand.RunConfiguredAsync(args.ToArray(), output, error, Run, Run, Run,
                name => name == "OPENAI_API_KEY" ? "synthetic-env-key" : null);
            Assert.Equal(7, result); Assert.Equal(1, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Task<int> FileKey(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            {
                Assert.Equal("synthetic-file-key", lookup("OPENAI_API_KEY"));
                Assert.Equal("synthetic-env-connection", lookup("ConnectionStrings__ProjectTimeline"));
                return Task.FromResult(8);
            }
            Assert.Equal(8, await JudgeTestRunnerCommand.RunConfiguredAsync(args.ToArray(), output, error, FileKey, FileKey, FileKey,
                name => name == "ConnectionStrings__ProjectTimeline" ? "synthetic-env-connection" : null));
            Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task InvalidConfigAndArgumentsNeverDispatchOrCreateArtifacts()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "bad.json");
            await File.WriteAllTextAsync(file, "{ synthetic-private-marker");
            var root = Path.Combine(dir, "artifacts");
            var calls = 0;
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, CancellationToken _____) { calls++; return Task.FromResult(0); }
            foreach (var path in new[] { file, Path.Combine(dir, "missing.json") })
            {
                var output = new StringWriter(); var error = new StringWriter();
                Assert.Equal(2, await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "test", "--evaluations-root", root, "--config-file", path], output, error, Run, Run, Run, _ => null));
                Assert.Equal("", output.ToString()); Assert.Equal("Invalid configuration file." + Environment.NewLine, error.ToString());
                Assert.False(Directory.Exists(root)); Assert.Equal(0, calls);
            }
            var invalidOutput = new StringWriter(); var invalidError = new StringWriter();
            Assert.Equal(2, await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "test", "--config-file", file, "--config-file", file], invalidOutput, invalidError, Run, Run, Run, _ => null));
            Assert.Equal("", invalidOutput.ToString()); Assert.Equal("Invalid arguments.\n" + JudgeTestRunnerCommand.Usage + Environment.NewLine, invalidError.ToString());
            Assert.Equal(0, calls); Assert.False(Directory.Exists(root));
            var missingOutput = new StringWriter(); var missingError = new StringWriter();
            Assert.Equal(2, await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "test", "--config-file"], missingOutput, missingError, Run, Run, Run, _ => null));
            Assert.Equal("", missingOutput.ToString()); Assert.Equal("Invalid arguments.\n" + JudgeTestRunnerCommand.Usage + Environment.NewLine, missingError.ToString());
            Assert.Equal(0, calls); Assert.False(Directory.Exists(root));
            var helpOutput = new StringWriter(); var helpError = new StringWriter();
            Assert.Equal(0, await JudgeTestRunnerCommand.RunConfiguredAsync(["--help"], helpOutput, helpError, Run, Run, Run, _ => throw new Exception()));
            Assert.Equal(JudgeTestRunnerCommand.Usage + Environment.NewLine, helpOutput.ToString()); Assert.Equal("", helpError.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task LaunchProfileSelectsSoleKeyAndRespectsEnvironmentPrecedence()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "synthetic.json");
            await File.WriteAllTextAsync(file, "{\"profiles\":{\"no-key\":{\"environmentVariables\":{\"OTHER\":\"ignored\"}},\"local\":{\"environmentVariables\":{\"openai_api_key\":\"synthetic-key\",\"ConnectionStrings__ProjectTimeline\":\"synthetic-connection\",\"OTHER\":\"ignored\"}}}}");
            var output = new StringWriter(); var error = new StringWriter(); var calls = 0;
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            {
                calls++; Assert.Equal("synthetic-key", lookup("OPENAI_API_KEY"));
                Assert.Equal("synthetic-env-connection", lookup("ConnectionStrings__ProjectTimeline"));
                Assert.Null(lookup("OTHER")); return Task.FromResult(7);
            }
            Assert.Equal(7, await JudgeTestRunnerCommand.RunConfiguredAsync(["reconciliation", "--test-id", "test", "--config-file", file], output, error, Run, Run, Run,
                name => name == "ConnectionStrings__ProjectTimeline" ? "synthetic-env-connection" : null));
            Assert.Equal(1, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
            Task<int> Override(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            { Assert.Equal("synthetic-env-key", lookup("OPENAI_API_KEY")); Assert.Equal("synthetic-connection", lookup("ConnectionStrings__ProjectTimeline")); return Task.FromResult(8); }
            Assert.Equal(8, await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "test", "--config-file", file], output, error, Override, Override, Override,
                name => name == "OPENAI_API_KEY" ? "synthetic-env-key" : null));
            Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData("{\"profiles\":{\"a\":{\"environmentVariables\":{\"OPENAI_API_KEY\":\"x\"}},\"b\":{\"environmentVariables\":{\"OPENAI_API_KEY\":\"x\"}}}}")]
    [InlineData("{\"profiles\":{\"a\":{},\"A\":{}}}")]
    [InlineData("{\"profiles\":{\"a\":{\"environmentVariables\":{\"OTHER\":\"x\",\"other\":\"y\"}}}}")]
    [InlineData("{\"profiles\":[]}")]
    [InlineData("{\"profiles\":{\"a\":[]}}")]
    [InlineData("{\"profiles\":{\"a\":{\"environmentVariables\":[]}}}")]
    [InlineData("{\"profiles\":{\"a\":{\"environmentVariables\":{\"OPENAI_API_KEY\":42}}}}")]
    [InlineData("{\"profiles\":{\"a\":{\"environmentVariables\":{\"ConnectionStrings__ProjectTimeline\":false}}}}")]
    public async Task InvalidLaunchProfilesFailBeforeDispatch(string json)
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "synthetic.json"); await File.WriteAllTextAsync(file, json);
            var root = Path.Combine(dir, "artifacts"); var calls = 0; var output = new StringWriter(); var error = new StringWriter();
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> ____, CancellationToken _____) { calls++; return Task.FromResult(0); }
            Assert.Equal(2, await JudgeTestRunnerCommand.RunConfiguredAsync(["reconciliation", "--test-id", "test", "--evaluations-root", root, "--config-file", file], output, error, Run, Run, Run, _ => null));
            Assert.Equal("", output.ToString()); Assert.Equal("Invalid configuration file." + Environment.NewLine, error.ToString());
            Assert.Equal(0, calls); Assert.False(Directory.Exists(root));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task LaunchProfilesWithoutKeyLeaveLookupMissing()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "synthetic.json"); await File.WriteAllTextAsync(file, "{\"profiles\":{\"a\":{\"environmentVariables\":{\"OTHER\":\"x\"}}}}");
            var output = new StringWriter(); var error = new StringWriter(); var calls = 0;
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            { calls++; Assert.Null(lookup("OPENAI_API_KEY")); Assert.Null(lookup("ConnectionStrings__ProjectTimeline")); return Task.FromResult(6); }
            Assert.Equal(6, await JudgeTestRunnerCommand.RunConfiguredAsync(["reconciliation", "--test-id", "test", "--config-file", file], output, error, Run, Run, Run, _ => null));
            Assert.Equal(1, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task ExplicitLogfireSettingsRespectEnvironmentPrecedence()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "synthetic.json");
            await File.WriteAllTextAsync(file, "{\"Logfire\":{\"Endpoint\":\"https://logfire-eu.pydantic.dev/v1/traces\",\"Token\":\"synthetic-file-token\",\"ServiceName\":\"synthetic-service\"}}");
            var output = new StringWriter(); var error = new StringWriter(); var calls = 0;
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            {
                calls++;
                Assert.Equal("https://logfire-eu.pydantic.dev/v1/traces", lookup("Logfire__Endpoint"));
                Assert.Equal("synthetic-env-token", lookup("Logfire__Token"));
                Assert.Equal("synthetic-service", lookup("Logfire__ServiceName"));
                return Task.FromResult(0);
            }
            Assert.Equal(0, await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "test", "--config-file", file], output, error, Run, Run, Run,
                name => name == "Logfire__Token" ? "synthetic-env-token" : null));
            Assert.Equal(1, calls); Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task SelectedProfileSuppliesOnlyAllowlistedLogfireSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "synthetic.json");
            await File.WriteAllTextAsync(file, "{\"profiles\":{\"local\":{\"environmentVariables\":{\"OPENAI_API_KEY\":\"dummy\",\"Logfire__Endpoint\":\"https://logfire-eu.pydantic.dev/v1/traces\",\"Logfire__Token\":\"file-token\",\"Logfire__ServiceName\":\"file-service\",\"Logfire__ReadKey\":\"do-not-use\"}}}}");
            var output = new StringWriter(); var error = new StringWriter();
            Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
            {
                Assert.Equal("https://logfire-eu.pydantic.dev/v1/traces", lookup("Logfire__Endpoint"));
                Assert.Equal("environment-token", lookup("Logfire__Token"));
                Assert.Equal("file-service", lookup("Logfire__ServiceName"));
                Assert.Null(lookup("Logfire__ReadKey"));
                return Task.FromResult(0);
            }
            Assert.Equal(0, await JudgeTestRunnerCommand.RunConfiguredAsync(["extraction", "--test-id", "test", "--config-file", file], output, error, Run, Run, Run,
                name => name switch { "Logfire__Token" => "environment-token", "DOTNET_ENVIRONMENT" => "Development", _ => null },
                telemetryTransport: () => new SyntheticSink()));
            Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class SyntheticSink : HttpMessageHandler
    {
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken) => new(System.Net.HttpStatusCode.OK);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
    }

    [Fact]
    public async Task WithoutFileUsesEnvironmentOnly()
    {
        Task<int> Run(string[] _, TextWriter __, TextWriter ___, Func<string, string?> lookup, CancellationToken ____)
        { Assert.Equal("synthetic-env", lookup("OPENAI_API_KEY")); return Task.FromResult(0); }
        var output = new StringWriter(); var error = new StringWriter();
        Assert.Equal(0, await JudgeTestRunnerCommand.RunConfiguredAsync(["validation", "--test-id", "test"], output, error, Run, Run, Run, name => name == "OPENAI_API_KEY" ? "synthetic-env" : null));
        Assert.Equal("", output.ToString()); Assert.Equal("", error.ToString());
    }
}
