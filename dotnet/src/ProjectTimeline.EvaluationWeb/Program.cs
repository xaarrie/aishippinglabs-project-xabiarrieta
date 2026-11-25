using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationWeb;

if (args is ["--help"])
{
    Console.WriteLine(ComparisonOptions.UsageText);
    return;
}

// Resolve the deployed settings beside the application, not the caller's working directory.
var settings = EvaluationDirectorySettings.Load(AppContext.BaseDirectory, "ProjectTimeline.EvaluationWeb.appsettings.json");
// Use the deployed directory as a fallback, not an override for an explicit root.
var options = ComparisonOptions.Parse(args, settings.JsonFilesDirectory);

await using var app = ComparisonHost.Create(options);
await app.RunAsync();
