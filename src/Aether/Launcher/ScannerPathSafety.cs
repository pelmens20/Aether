using System.IO;

namespace Aether.Launcher;

/// <summary>Shared, fail-closed path helpers for installed-store scanners.</summary>
public static class ScannerPathSafety
{
    /// <summary>
    /// Expands and normalizes an existing absolute directory without converting a volume
    /// root (for example, C:\) into a drive-relative path (C:).
    /// </summary>
    public static bool TryNormalizeExistingDirectory(string? candidate, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate)) return false;

        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(candidate.Trim().Trim('"'));
            if (!Path.IsPathRooted(expanded) || !Directory.Exists(expanded)) return false;

            normalized = NormalizeDirectoryPath(expanded);
            return normalized.Length > 0;
        }
        catch
        {
            normalized = string.Empty;
            return false;
        }
    }

    /// <summary>Normalizes an absolute directory and preserves volume/share roots.</summary>
    public static string NormalizeDirectoryPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Directory path cannot be empty.", nameof(path));

        var candidate = path.Trim().Trim('"');
        if (!Path.IsPathRooted(candidate))
            throw new ArgumentException("Directory path must be absolute.", nameof(path));

        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
    }

    /// <summary>
    /// Returns true only for an existing ordinary directory. Reparse points and paths whose
    /// attributes cannot be inspected are rejected so recursive scans do not escape their root.
    /// The caller may still explicitly choose a reparse point as the scan root itself.
    /// </summary>
    public static bool IsSafeDirectoryToTraverse(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathRooted(directoryPath)) return false;
        try
        {
            if (!Directory.Exists(directoryPath)) return false;
            var attributes = File.GetAttributes(directoryPath);
            return (attributes & FileAttributes.Directory) != 0
                && (attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Returns true only for an ordinary existing file, not a symlink or other reparse point.</summary>
    public static bool IsSafeFileToRead(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathRooted(filePath)) return false;
        try
        {
            if (!File.Exists(filePath)) return false;
            var attributes = File.GetAttributes(filePath);
            return (attributes & FileAttributes.Directory) == 0
                && (attributes & FileAttributes.ReparsePoint) == 0;
        }
        catch
        {
            return false;
        }
    }


    /// <summary>
    /// Verifies that a file is strictly below an ordinary install directory and that no
    /// directory component or the file itself is a reparse point. This closes the gap where
    /// a lexically-contained path could escape through a junction/symbolic-link parent.
    /// </summary>
    public static bool IsSafeFileWithinDirectory(string? candidatePath, string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(candidatePath) || string.IsNullOrWhiteSpace(directoryPath))
            return false;

        try
        {
            if (!IsStrictlyWithinDirectory(candidatePath, directoryPath))
                return false;

            var root = NormalizeDirectoryPath(directoryPath);
            if (!IsSafeDirectoryToTraverse(root))
                return false;

            var fullCandidate = Path.GetFullPath(candidatePath);
            var relative = Path.GetRelativePath(root, fullCandidate);
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
                return false;

            var segments = relative.Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
                return false;

            var current = root;
            for (var index = 0; index < segments.Length; index++)
            {
                current = Path.Combine(current, segments[index]);
                var attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return false;

                var isLast = index == segments.Length - 1;
                if (isLast)
                {
                    if ((attributes & FileAttributes.Directory) != 0 || !File.Exists(current))
                        return false;
                }
                else if ((attributes & FileAttributes.Directory) == 0 || !Directory.Exists(current))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Checks strict containment (the candidate must be below, not equal to, the directory).</summary>
    public static bool IsStrictlyWithinDirectory(string candidatePath, string directoryPath)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(candidatePath) || !Path.IsPathRooted(candidatePath)
                || string.IsNullOrWhiteSpace(directoryPath) || !Path.IsPathRooted(directoryPath))
                return false;

            var root = NormalizeDirectoryPath(directoryPath);
            var fullCandidate = Path.GetFullPath(candidatePath);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar)
                || root.EndsWith(Path.AltDirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            return fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
