using System.Text.Json;
using ProjectTimeline.Evaluation;
using Npgsql;

namespace ProjectTimeline.SearchFactsEvaluator;

/// <summary>Console entry point for legacy search capture and scope inspection.</summary>
public static class Program
{
    /// <summary>Validates inputs and configuration, then lists scopes, preflights, or captures responses.</summary>
    public static async Task<int> ExecuteAsync(
        string[] args,
        Func<string, string?> environment,
        TextWriter output,
        Func<string, string?, IEvaluationBackend>? backendFactory = null,
        CancellationToken ct = default,
        Func<EvaluationDirectorySettings>? loadSettings = null)
    {
        if (args is ["--help"])
        {
            await output.WriteLineAsync(EvaluatorCommand.Usage);
            return 0;
        }

        EvaluatorCommand command;
        ScenarioInput? input = null;
        SearchComparisonExporter? comparison = null;
        string connection;
        string? key = null;
        try
        {
            command = EvaluatorCommand.Parse(args, loadSettings?.Invoke());
            if (!command.ListScopes)
            {
                var bytes = await File.ReadAllBytesAsync(command.Input!, ct);
                // An opt-in comparison batch is validated before any backend is created.
                if (command.ComparisonOutput is { } comparisonPath)
                {
                    var parsedInput = SearchComparisonExporter.ParseInput(bytes, command.Input!);
                    input = parsedInput.Input;
                    EvaluationRunner.ValidateOutput(input.Path, command.Output!);
                    comparison = await SearchComparisonExporter.PrepareAsync(comparisonPath, input, parsedInput.Definitions, command.Output!, ct);
                }
                else
                {
                    input = ScenarioInput.Parse(bytes, command.Input!);
                    EvaluationRunner.ValidateOutput(input.Path, command.Output!);
                }
            }

            connection = environment("ConnectionStrings__ProjectTimeline") ?? "";
            var parsed = new NpgsqlConnectionStringBuilder(connection);
            if (string.IsNullOrWhiteSpace(parsed.Host) || string.IsNullOrWhiteSpace(parsed.Database)
                || string.IsNullOrWhiteSpace(parsed.Username))
                throw new ArgumentException();

            // Listing and preflight inspect the database without a model call.
            if (!command.Preflight && !command.ListScopes)
            {
                key = environment("OPENAI_API_KEY");
                if (string.IsNullOrWhiteSpace(key))
                    throw new ArgumentException();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception)
        {
            await output.WriteLineAsync("Invalid input, output paths, arguments or configuration. Require UTF-8 CSV, new adjacent output paths, explicit scope and connection environment; execution also needs OPENAI_API_KEY.");
            await output.WriteLineAsync(EvaluatorCommand.Usage);
            return 1;
        }

        try
        {
            var backend = backendFactory?.Invoke(connection, key) ?? new ProductionBackend(connection, key);
            if (command.ListScopes)
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(await backend.ListScopesAsync(ct), EvaluationRunner.Json));
                return 0;
            }

            var scope = await backend.InspectAsync(command, ct);
            if (command.Preflight)
            {
                await output.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    input!.Path,
                    input.Sha256,
                    ScenarioCount = input.Scenarios.Count,
                    Scope = scope,
                    Model = ProjectTimeline.BusinessLogic.Agents.Framework.AgentModelPolicy.ChatModel,
                    Mode = "Preflight"
                }, EvaluationRunner.Json));
                return 0;
            }

            var manifest = await EvaluationRunner.RunAsync(
                input!,
                scope,
                command.Output!,
                () => backend.CreateSession(command),
                ct,
                comparison is null ? null : comparison.Capture);
            await output.WriteLineAsync($"{manifest.Status}: persisted={manifest.Persisted}, returned={manifest.Returned}, failed={manifest.Failed}, cancelled={manifest.Cancelled}, unstarted={manifest.Unstarted}.");

            // Separate commit boundary: legacy JSONL/manifest are already durable and closed.
            if (comparison is not null)
            {
                try
                {
                    await comparison.PublishAsync(manifest, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (ProjectTimeline.Evaluation.EvaluationConcurrencyException)
                {
                    await output.WriteLineAsync("Comparison export failed: VersionConflict. Legacy artifacts are preserved; no automatic retry.");
                    return 2;
                }
                catch (Exception)
                {
                    await output.WriteLineAsync("Comparison export failed: PublicationFailure. Legacy artifacts are preserved.");
                    return 2;
                }
            }

            return ct.IsCancellationRequested ? 130 : manifest.Status == "Completed" && manifest.Failed == 0 ? 0 : 2;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return 130;
        }
        catch (Exception ex)
        {
            await output.WriteLineAsync($"Stopped: {EvaluationRunner.Classify(ex).Code}. Inspect configuration/database privately; existing local artifacts are preserved. No exception details logged.");
            return 2;
        }
    }
}
