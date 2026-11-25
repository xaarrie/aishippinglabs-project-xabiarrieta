using System.Text.Json;

namespace ProjectTimeline.Evaluation;

public sealed class EvaluationDirectorySettings
{
    public string? JsonFilesDirectory { get; }

    private EvaluationDirectorySettings(string? directory) => JsonFilesDirectory = directory;

    // Each executable supplies its own deployed settings filename. Relative directories use this base, never CWD.
    public static EvaluationDirectorySettings Load(string applicationBaseDirectory, string settingsFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationBaseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFileName);
        if (!Path.IsPathFullyQualified(applicationBaseDirectory))
            throw new ArgumentException("The application base directory must be absolute.", nameof(applicationBaseDirectory));
        // Restrict this input to a filename so path components cannot redirect settings resolution.
        if (Path.IsPathRooted(settingsFileName) || settingsFileName.IndexOfAny(['/', '\\']) >= 0 || settingsFileName is "." or "..")
            throw new ArgumentException("Settings must use an application-local filename.", nameof(settingsFileName));
        var settingsPath = Path.Combine(applicationBaseDirectory, settingsFileName);
        try
        {
            using var stream = File.OpenRead(settingsPath);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw InvalidSettings();
            if (!root.TryGetProperty("Evaluation", out var evaluation))
                return new(null);
            if (evaluation.ValueKind != JsonValueKind.Object)
                throw InvalidSettings();
            if (!evaluation.TryGetProperty(nameof(JsonFilesDirectory), out var directory))
                return new(null);
            if (directory.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(directory.GetString()))
                throw InvalidSettings();
            return new(Path.GetFullPath(directory.GetString()!, applicationBaseDirectory));
        }
        catch (FileNotFoundException)
        {
            return new(null);
        }
        catch (DirectoryNotFoundException)
        {
            return new(null);
        }
        catch (JsonException exception)
        {
            throw InvalidSettings(exception);
        }
        catch (ArgumentException exception)
        {
            throw InvalidSettings(exception);
        }

        FormatException InvalidSettings(Exception? inner = null) =>
            new($"Invalid Evaluation:JsonFilesDirectory in '{settingsPath}'; expected a nonempty directory string in an Evaluation object.", inner);
    }

    // This only selects a path; callers retain their existing storage/containment/overwrite checks.
    public string ResolveCanonicalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return JsonFilesDirectory is null || Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(path, JsonFilesDirectory);
    }
}
