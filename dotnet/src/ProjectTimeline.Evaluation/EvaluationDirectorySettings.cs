using System.Text.Json;

namespace ProjectTimeline.Evaluation;

/// <summary>Reads the optional evaluation directory from an executable's application-local settings.</summary>
public sealed class EvaluationDirectorySettings
{
    /// <summary>Gets the absolute directory for relative evaluation paths, if configured.</summary>
    public string? JsonFilesDirectory { get; }

    /// <summary>Stores the resolved directory or the absence of a configured directory.</summary>
    private EvaluationDirectorySettings(string? directory) => JsonFilesDirectory = directory;

    /// <summary>Loads the named settings file and resolves a configured directory against the application base.</summary>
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

            // Resolve a relative configured directory without depending on the process working directory.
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

        // Include the settings path so deployment errors identify the file to fix.
        FormatException InvalidSettings(Exception? inner = null) =>
            new($"Invalid Evaluation:JsonFilesDirectory in '{settingsPath}'; expected a nonempty directory string in an Evaluation object.", inner);
    }

    /// <summary>Resolves a full path without performing storage, containment, or overwrite checks.</summary>
    public string ResolveCanonicalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return JsonFilesDirectory is null || Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(path, JsonFilesDirectory);
    }
}
