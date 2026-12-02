using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Aether.Services;

/// <summary>
/// A launch target currently monitored by one game-session tracker.
/// If an executable is supplied, only that exact executable is a direct match;
/// directory-wide matching is reserved for launch targets without a known EXE.
/// </summary>
public sealed record GameProcessTarget(
    string Key,
    string InstallDirectory,
    string? ExpectedExecutablePath = null,
    DateTime? LaunchRequestedUtc = null);

/// <summary>A process candidate captured from one stable Windows process handle.</summary>
public sealed record GameProcessCandidate(
    GameProcessIdentity Identity,
    string ExecutablePath,
    bool IsIgnoredHelper = false);

/// <summary>
/// Assigns each process to at most one active game target. Exact executable matches win
/// over directory matches; otherwise the deepest matching install directory wins. A tie
/// is ambiguous and deliberately produces no owner, preventing duplicate play-time counts
/// when two library entries point at the same or overlapping installation directories.
/// </summary>
public static class GameProcessMatchResolver
{
    public static IReadOnlyDictionary<string, IReadOnlySet<GameProcessIdentity>> Assign(
        IEnumerable<GameProcessTarget> targets,
        IEnumerable<GameProcessCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(candidates);

        var normalizedTargets = new List<NormalizedTarget>();
        var targetKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targets)
        {
            if (target is null || string.IsNullOrWhiteSpace(target.Key)
                || string.IsNullOrWhiteSpace(target.InstallDirectory))
                continue;

            var key = target.Key.Trim();
            if (!targetKeys.Add(key))
                throw new ArgumentException("Game process target keys must be unique.", nameof(targets));

            if (!TryNormalizeDirectory(target.InstallDirectory, out var directory))
                continue;

            string? expectedExecutable = null;
            if (!string.IsNullOrWhiteSpace(target.ExpectedExecutablePath))
            {
                if (!TryNormalizeFilePath(target.ExpectedExecutablePath, out expectedExecutable))
                    continue;
            }

            normalizedTargets.Add(new NormalizedTarget(
                key,
                directory,
                expectedExecutable,
                GetLaunchFloorTicks(target.LaunchRequestedUtc)));
        }

        var assignments = normalizedTargets.ToDictionary(
            target => target.Key,
            _ => (IReadOnlySet<GameProcessIdentity>)new HashSet<GameProcessIdentity>(),
            StringComparer.OrdinalIgnoreCase);
        var mutableAssignments = normalizedTargets.ToDictionary(
            target => target.Key,
            _ => new HashSet<GameProcessIdentity>(),
            StringComparer.OrdinalIgnoreCase);

        // A malformed snapshot may repeat an identity. It is unsafe to choose one of its
        // conflicting paths, so duplicate identities are discarded before arbitration.
        var uniqueCandidates = new List<NormalizedCandidate>();
        foreach (var group in candidates.Where(candidate => candidate is not null)
                     .GroupBy(candidate => candidate.Identity))
        {
            var entries = group.ToArray();
            if (entries.Length != 1 || entries[0].IsIgnoredHelper
                || !TryNormalizeFilePath(entries[0].ExecutablePath, out var executablePath))
                continue;

            uniqueCandidates.Add(new NormalizedCandidate(entries[0].Identity, executablePath));
        }

        foreach (var candidate in uniqueCandidates)
        {
            NormalizedTarget? winner = null;
            MatchRank bestRank = default;
            var bestCount = 0;

            foreach (var target in normalizedTargets)
            {
                if (candidate.Identity.StartTimeUtcTicks < target.LaunchFloorTicks
                    || !TryGetRank(target, candidate.ExecutablePath, out var rank))
                    continue;

                var comparison = rank.CompareTo(bestRank);
                if (winner is null || comparison > 0)
                {
                    winner = target;
                    bestRank = rank;
                    bestCount = 1;
                }
                else if (comparison == 0)
                {
                    bestCount++;
                }
            }

            // Equal specificity means the same executable could belong to more than one
            // game. Fail closed instead of crediting the process to both sessions.
            if (winner is not null && bestCount == 1)
                mutableAssignments[winner.Key].Add(candidate.Identity);
        }

        foreach (var target in normalizedTargets)
            assignments[target.Key] = mutableAssignments[target.Key];
        return assignments;
    }

    /// <summary>
    /// Keeps a previously verified process identity alive when Windows still reports its
    /// PID and creation time but the current snapshot cannot read its image path. This is
    /// a continuity signal only: callers must not use it as a new priority-boost proof.
    /// </summary>
    public static IReadOnlySet<GameProcessIdentity> RetainPreviouslyVerified(
        IEnumerable<GameProcessIdentity> previouslyVerified,
        IEnumerable<GameProcessIdentity> currentlyObserved,
        IEnumerable<GameProcessIdentity> assignedToAnotherTarget)
    {
        ArgumentNullException.ThrowIfNull(previouslyVerified);
        ArgumentNullException.ThrowIfNull(currentlyObserved);
        ArgumentNullException.ThrowIfNull(assignedToAnotherTarget);

        var observed = currentlyObserved.ToHashSet();
        var assignedElsewhere = assignedToAnotherTarget.ToHashSet();
        return previouslyVerified
            .Where(identity => observed.Contains(identity) && !assignedElsewhere.Contains(identity))
            .ToHashSet();
    }

    private static long GetLaunchFloorTicks(DateTime? launchRequestedUtc)
    {
        if (launchRequestedUtc is null) return DateTime.MinValue.Ticks;
        var requested = launchRequestedUtc.Value;
        var utc = requested.Kind switch
        {
            DateTimeKind.Utc => requested,
            DateTimeKind.Local => requested.ToUniversalTime(),
            _ => DateTime.SpecifyKind(requested, DateTimeKind.Utc)
        };
        const long skewTicks = TimeSpan.TicksPerSecond * 10;
        return utc.Ticks < skewTicks ? DateTime.MinValue.Ticks : utc.Ticks - skewTicks;
    }

    private static bool TryGetRank(NormalizedTarget target, string executablePath, out MatchRank rank)
    {
        if (target.ExpectedExecutablePath is not null)
        {
            if (string.Equals(executablePath, target.ExpectedExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                rank = new MatchRank(2, target.InstallDirectory.Length);
                return true;
            }

            // An explicit executable is a strict target. Do not silently broaden it to
            // every executable in the same folder (which may include launchers/updaters).
            rank = default;
            return false;
        }

        if (IsWithinDirectory(executablePath, target.InstallDirectory))
        {
            rank = new MatchRank(1, target.InstallDirectory.Length);
            return true;
        }

        rank = default;
        return false;
    }

    private static bool IsWithinDirectory(string filePath, string directoryPath)
    {
        var root = EnsureTrailingSeparator(directoryPath);
        return filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) || path.EndsWith(Path.AltDirectorySeparatorChar)
            ? path
            : path + Path.DirectorySeparatorChar;

    private static bool TryNormalizeDirectory(string path, out string normalized)
    {
        normalized = string.Empty;
        try
        {
            var fullPath = Path.GetFullPath(path.Trim().Trim('"'));
            var root = Path.GetPathRoot(fullPath) ?? string.Empty;
            while (fullPath.Length > root.Length
                   && (fullPath.EndsWith(Path.DirectorySeparatorChar)
                       || fullPath.EndsWith(Path.AltDirectorySeparatorChar)))
                fullPath = fullPath[..^1];
            normalized = fullPath;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryNormalizeFilePath(string path, out string normalized)
    {
        normalized = string.Empty;
        try
        {
            normalized = Path.GetFullPath(path.Trim().Trim('"'));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed record NormalizedTarget(
        string Key,
        string InstallDirectory,
        string? ExpectedExecutablePath,
        long LaunchFloorTicks);
    private sealed record NormalizedCandidate(GameProcessIdentity Identity, string ExecutablePath);
    private readonly record struct MatchRank(int MatchKind, int DirectorySpecificity) : IComparable<MatchRank>
    {
        public int CompareTo(MatchRank other)
        {
            var kind = MatchKind.CompareTo(other.MatchKind);
            return kind != 0 ? kind : DirectorySpecificity.CompareTo(other.DirectorySpecificity);
        }
    }
}
