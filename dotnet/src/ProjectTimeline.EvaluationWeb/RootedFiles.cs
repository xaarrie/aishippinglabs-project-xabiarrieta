namespace ProjectTimeline.EvaluationWeb;

/// <summary>Describes one visible directory or JSONL file in the browser.</summary>
/// <param name="Name">Display name of the entry.</param>
/// <param name="Path">Slash-separated path relative to the configured root.</param>
public sealed record DirectoryItem(string Name, string Path);

/// <summary>Describes the current directory and its visible children for navigation.</summary>
/// <param name="Path">Current root-relative path, empty at the root.</param>
/// <param name="Parent">Parent path, or null if navigation is already at the root.</param>
/// <param name="Directories">Child directories sorted by ordinal name.</param>
/// <param name="Files">Child JSONL files sorted by ordinal name.</param>
public sealed record DirectoryListing(
    string Path,
    string? Parent,
    IReadOnlyList<DirectoryItem> Directories,
    IReadOnlyList<DirectoryItem> Files);

/// <summary>
/// A server-selected, trusted local root; request paths are relative slash-separated names only.
/// Reparse points are rejected rather than resolved, including the store's persistent sidecar.
/// This is not a sandbox against another local process replacing paths during a filesystem call.
/// </summary>
public sealed class RootedFiles
{
    private readonly string root;

    /// <summary>Normalizes the configured directory and validates it before serving requests.</summary>
    public RootedFiles(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        this.root = System.IO.Path.GetFullPath(root);
        CheckRoot();
    }

    /// <summary>Lists selectable directories and JSONL files at the requested root-relative path.</summary>
    public DirectoryListing List(string relative)
    {
        var directory = Resolve(relative, directory: true);
        var directories = new List<DirectoryItem>();
        var files = new List<DirectoryItem>();
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = System.IO.Path.GetFileName(path);
            if (!ValidSegment(name))
                continue;
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;

            var item = new DirectoryItem(name, relative.Length == 0 ? name : relative + "/" + name);
            if (attributes.HasFlag(FileAttributes.Directory))
                directories.Add(item);
            else if (IsJsonl(name))
                files.Add(item);
        }

        var slash = relative.LastIndexOf('/');
        return new DirectoryListing(relative, relative.Length == 0 ? null : slash < 0 ? "" : relative[..slash],
            directories.OrderBy(item => item.Name, StringComparer.Ordinal).ToArray(),
            files.OrderBy(item => item.Name, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Resolves an existing JSONL file and checks that any lock sidecar is neither a directory nor a link.</summary>
    public string ExistingJsonl(string relative)
    {
        if (string.IsNullOrEmpty(relative) || !IsJsonl(relative))
            throw new ArgumentException("Select an existing .jsonl file by relative path.");
        var path = Resolve(relative, directory: false);

        // The store can open the lock sidecar for writing even when reading the JSONL.
        try
        {
            var attributes = File.GetAttributes(path + ".lock");
            if (attributes.HasFlag(FileAttributes.ReparsePoint) || attributes.HasFlag(FileAttributes.Directory))
                throw new ArgumentException("Linked or directory lock sidecars are not allowed.");
        }
        catch (FileNotFoundException) { }
        return path;
    }

    /// <summary>Checks each relative component and resolves the path with the required final entry type.</summary>
    private string Resolve(string relative, bool directory)
    {
        CheckRoot(); // Also reject root/ancestor links introduced after startup.
        if (relative.Length == 0 && directory)
            return root;

        var segments = relative.Split('/');
        if (segments.Any(segment => !ValidSegment(segment)))
            throw new ArgumentException("Invalid relative path; traversal and absolute paths are not allowed.");

        // Inspect each segment rather than validating only the final entry.
        var current = root;
        for (var index = 0; index < segments.Length; index++)
        {
            current = System.IO.Path.Combine(current, segments[index]);
            var attributes = File.GetAttributes(current);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("Linked files and directories are not allowed.");
            var needsDirectory = directory || index < segments.Length - 1;
            if (attributes.HasFlag(FileAttributes.Directory) != needsDirectory)
                throw new KeyNotFoundException("Selected file or directory does not exist.");
        }
        return current;
    }

    /// <summary>Requires the configured root and all ancestors to exist without reparse points.</summary>
    private void CheckRoot()
    {
        for (var ancestor = new DirectoryInfo(root); ancestor is not null; ancestor = ancestor.Parent)
        {
            if (!ancestor.Exists)
                throw new DirectoryNotFoundException("The configured root must exist.");
            if (ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new ArgumentException("The configured root and its ancestors must not be links.");
        }
    }

    /// <summary>Recognizes the JSONL extension regardless of case.</summary>
    private static bool IsJsonl(string name) =>
        System.IO.Path.GetExtension(name).Equals(".jsonl", StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks one name against traversal, separator, and reserved-name rules.</summary>
    private static bool ValidSegment(string value)
    {
        if (value.Length == 0 || value is "." or ".." || value.EndsWith('.') || value.EndsWith(' '))
            return false;
        if (value.Any(character => char.IsControl(character) || "\\/:*?\"<>|".Contains(character)))
            return false;

        // Check the stem as a device name even when it has a file extension.
        var stem = value.Split('.')[0].ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL") &&
            !(stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
              stem[3] is >= '0' and <= '9');
    }
}
