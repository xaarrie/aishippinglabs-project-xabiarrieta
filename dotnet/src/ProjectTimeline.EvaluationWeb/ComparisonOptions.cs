namespace ProjectTimeline.EvaluationWeb;

public sealed record ComparisonOptions(string Root, int Port = 7733)
{
    public const string UsageText = "Usage: ProjectTimeline.EvaluationWeb [--root <existing-directory>] [--port <1-65535>]";

    public static ComparisonOptions Parse(string[] args, string? configuredDirectory = null)
    {
        string? root = null;
        int? port = null;
        for (var index = 0; index < args.Length; index++)
        {
            var name = args[index];
            if (++index >= args.Length) throw Usage();
            var value = args[index];
            switch (name)
            {
                case "--root" when root is null && !string.IsNullOrWhiteSpace(value):
                    root = value;
                    break;
                case "--port" when port is null && int.TryParse(value, out var parsed) && parsed is > 0 and <= 65535:
                    port = parsed;
                    break;
                default:
                    throw Usage();
            }
        }
        root ??= configuredDirectory;
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException($"Evaluation:JsonFilesDirectory or --root <existing-directory> is required.\n{UsageText}");
        return new ComparisonOptions(root, port ?? 7733);
    }

    private static ArgumentException Usage() => new(UsageText);
}
