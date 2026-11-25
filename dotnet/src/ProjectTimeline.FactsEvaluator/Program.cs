using ProjectTimeline.Evaluation;

namespace ProjectTimeline.FactsEvaluator;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };
        Console.CancelKeyPress += handler;
        try
        {
            return await FactEvaluatorCommand.ExecuteAsync(args, Console.Out, Console.Error, ct: cancellation.Token,
                loadSettings: () => EvaluationDirectorySettings.Load(AppContext.BaseDirectory, "ProjectTimeline.FactsEvaluator.appsettings.json"));
        }
        finally
        {
            Console.CancelKeyPress -= handler;
        }
    }
}
