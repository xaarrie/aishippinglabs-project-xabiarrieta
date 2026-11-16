using ProjectTimeline.Evaluation;
using ProjectTimeline.EvaluationWeb;

if (args is ["--help"])
{
    Console.WriteLine(ComparisonOptions.UsageText);
    return;
}

var settings = EvaluationDirectorySettings.Load(AppContext.BaseDirectory, "ProjectTimeline.EvaluationWeb.appsettings.json");
var options = ComparisonOptions.Parse(args, settings.JsonFilesDirectory);
await using var app = ComparisonHost.Create(options);
await app.RunAsync();
