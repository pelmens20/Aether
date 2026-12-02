using System;
using System.Collections.Generic;
using System.Linq;

namespace Aether.Services;

/// <summary>
/// A process-tree edge captured from one Windows process snapshot. The child identity
/// includes its creation time so a recycled PID cannot silently inherit an old edge.
/// </summary>
public readonly record struct ProcessTreeNode(
    GameProcessIdentity Identity,
    int ParentProcessId,
    bool IsIgnored = false);

/// <summary>
/// Resolves descendants of already verified game-process roots. This is deliberately a
/// supporting signal for session lifetime only; callers must not use a descendant as a
/// priority-boost target unless its executable path independently matches the game install.
/// </summary>
public static class ProcessLineageResolver
{
    private static readonly TimeSpan DefaultLaunchClockSkew = TimeSpan.FromSeconds(10);

    public static IReadOnlySet<GameProcessIdentity> ResolveDescendants(
        IEnumerable<ProcessTreeNode> processNodes,
        IEnumerable<GameProcessIdentity> verifiedRoots,
        DateTime launchRequestedUtc,
        int maxDepth = 4,
        int maxProcesses = 128,
        TimeSpan? launchClockSkew = null)
    {
        ArgumentNullException.ThrowIfNull(processNodes);
        ArgumentNullException.ThrowIfNull(verifiedRoots);
        if (maxDepth < 1 || maxDepth > 16)
            throw new ArgumentOutOfRangeException(nameof(maxDepth), "Process lineage depth must be between 1 and 16.");
        if (maxProcesses < 1 || maxProcesses > 2048)
            throw new ArgumentOutOfRangeException(nameof(maxProcesses), "Tracked descendant count must be between 1 and 2048.");

        var requestedUtc = launchRequestedUtc.Kind == DateTimeKind.Utc
            ? launchRequestedUtc
            : launchRequestedUtc.ToUniversalTime();
        var skew = launchClockSkew ?? DefaultLaunchClockSkew;
        if (skew < TimeSpan.Zero || skew > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(launchClockSkew), "Launch clock skew must be between zero and one minute.");
        // Clamp instead of calling DateTime.Subtract directly: a valid UTC launch
        // timestamp near DateTime.MinValue must not overflow while applying the
        // small clock-skew allowance.
        var earliestAllowedTicks = requestedUtc.Ticks < skew.Ticks
            ? DateTime.MinValue.Ticks
            : requestedUtc.Ticks - skew.Ticks;

        // A PID that appears more than once in a snapshot is ambiguous; never build an edge
        // through it. This also makes malformed synthetic snapshots fail closed in tests.
        var nodesByPid = new Dictionary<int, ProcessTreeNode>();
        var ambiguousPids = new HashSet<int>();
        foreach (var node in processNodes)
        {
            var pid = node.Identity.ProcessId;
            if (pid <= 0) continue;
            if (!nodesByPid.TryAdd(pid, node)) ambiguousPids.Add(pid);
        }
        foreach (var pid in ambiguousPids) nodesByPid.Remove(pid);

        var childrenByParent = new Dictionary<int, List<ProcessTreeNode>>();
        foreach (var node in nodesByPid.Values)
        {
            if (node.IsIgnored || node.ParentProcessId <= 0 || ambiguousPids.Contains(node.ParentProcessId)) continue;
            if (!childrenByParent.TryGetValue(node.ParentProcessId, out var children))
            {
                children = new List<ProcessTreeNode>();
                childrenByParent.Add(node.ParentProcessId, children);
            }
            children.Add(node);
        }

        var roots = verifiedRoots.ToHashSet();
        var queue = new Queue<(GameProcessIdentity Identity, int Depth)>();
        var visited = new HashSet<GameProcessIdentity>(roots);
        var descendants = new HashSet<GameProcessIdentity>();

        foreach (var root in roots)
        {
            if (nodesByPid.TryGetValue(root.ProcessId, out var current)
                && current.Identity == root)
                queue.Enqueue((root, 0));
        }

        while (queue.Count > 0)
        {
            var (parentIdentity, depth) = queue.Dequeue();
            if (depth >= maxDepth || !childrenByParent.TryGetValue(parentIdentity.ProcessId, out var children))
                continue;

            foreach (var child in children)
            {
                if (child.Identity.ProcessId == parentIdentity.ProcessId
                    || child.Identity.StartTimeUtcTicks < parentIdentity.StartTimeUtcTicks
                    || child.Identity.StartTimeUtcTicks < earliestAllowedTicks
                    || !visited.Add(child.Identity))
                    continue;

                descendants.Add(child.Identity);
                if (descendants.Count >= maxProcesses) break;
                queue.Enqueue((child.Identity, depth + 1));
            }
            if (descendants.Count >= maxProcesses) break;
        }

        return descendants;
    }
}
