namespace ProjectTimeline.EvaluationWeb;

/// <summary>Contains the data root and port for the local evaluation comparison host.</summary>
/// <param name="Root">Configured directory from which relative data paths resolve.</param>
/// <param name="Port">Port for the loopback listener.</param>
public sealed record ComparisonOptions(string Root, int Port = 7733)
{
    /// <summary>Lists the accepted command-line options for help and validation errors.</summary>
    public const string UsageText = "Usage: ProjectTimeline.EvaluationWeb [--root <existing-directory>] [--port <1-65535>]";

    /// <summary>Parses CLI option pairs, falling back to the configured directory if no root flag is supplied.</summary>
    public static ComparisonOptions Parse(string[] args, string? configuredDirectory = null)
    {
        string? root = null;
        int? port = null;
        for (var index = 0; index < args.Length; index++)
        {
            var name = args[index];
            if (++index >= args.Length)
                throw Usage();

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

        // An explicit root takes precedence over the deployed setting.
        root ??= configuredDirectory;
        if (string.IsNullOrWhiteSpace(root))
            throw new ArgumentException($"Evaluation:JsonFilesDirectory or --root <existing-directory> is required.\n{UsageText}");
        return new ComparisonOptions(root, port ?? 7733);
    }

    /// <summary>Creates the common error for an invalid or incomplete CLI option.</summary>
    private static ArgumentException Usage() => new(UsageText);
}
