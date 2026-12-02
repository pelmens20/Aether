using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Aether.Core;
using Aether.SystemLayer;

namespace Aether.Services;

/// <summary>
/// Tracks game processes by their installation directory instead of tracking only the
/// launcher process returned by ShellExecute. This supports URI-based store launches and
/// games that replace a bootstrapper with a child process.
/// </summary>
public sealed class GameSessionTracker : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan DetectionWindow = TimeSpan.FromMinutes(3);
    private static readonly TimeSpan ProcessExitGrace = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan CheckpointInterval = TimeSpan.FromSeconds(30);
    private const int MaxRememberedLineageProcesses = 256;
    private const int MaxRememberedDirectProcesses = 128;
    private static int _parentSnapshotWarningLogged;
    private static readonly object ProcessSnapshotGate = new();
    private static readonly TimeSpan ProcessSnapshotCacheLifetime = TimeSpan.FromMilliseconds(750);
    private static ProcessScanResult? _cachedProcessScan;
    private static long _cachedProcessScanTimestamp;

    private static readonly HashSet<string> IgnoredProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam.exe", "steamwebhelper.exe", "battle.net.exe", "agent.exe", "ubisoftconnect.exe",
        "upc.exe", "uplaywebcore.exe", "ea.exe", "eadesktop.exe", "ealauncher.exe", "origin.exe",
        "rockstargameslauncher.exe", "socialclubhelper.exe", "epicgameslauncher.exe", "epicwebhelper.exe",
        "gamecenter.exe", "gamecenterclient.exe", "unins000.exe", "uninstall.exe", "setup.exe",
        "easyanticheat.exe", "easyanticheat_eos.exe", "easyanticheat_launcher.exe", "beservice.exe",
        "battleye.exe", "battleye_launcher.exe", "vgc.exe", "vgtray.exe", "riotclientservices.exe",
        "conhost.exe", "cmd.exe", "powershell.exe", "pwsh.exe", "explorer.exe", "werfault.exe",
        "wermgr.exe", "crashpad_handler.exe", "crashsender.exe", "dllhost.exe", "taskhostw.exe"
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, TrackingState> _tracking = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Action? _onSessionChanged;
    private bool _disposed;

    public GameSessionTracker(Action? onSessionChanged = null)
    {
        _onSessionChanged = onSessionChanged;
    }

    /// <summary>Returns whether at least one monitored game session is currently active.</summary>
    public bool HasActiveSessions
    {
        get
        {
            lock (_gate)
                return SettingsService.Current.ActiveGameSessions.Count > 0;
        }
    }

    /// <summary>Starts tracking a launched game. Path may be an executable or its install directory.</summary>
    public void Track(
        string itemId,
        string title,
        string source,
        string path,
        DateTime? launchRequestedUtc = null)
    {
        if (string.IsNullOrWhiteSpace(itemId) || string.IsNullOrWhiteSpace(path)) return;

        string fullPath;
        try { fullPath = Path.GetFullPath(path.Trim().Trim('"')); }
        catch (Exception ex)
        {
            LogService.Warn($"Game session tracking skipped for '{title}': invalid path ({ex.Message})");
            return;
        }

        var expectedExecutable = File.Exists(fullPath) ? fullPath : null;
        var installDirectory = Directory.Exists(fullPath)
            ? fullPath
            : Path.GetDirectoryName(fullPath);

        if (string.IsNullOrWhiteSpace(installDirectory) || !Directory.Exists(installDirectory))
        {
            LogService.Warn($"Game session tracking skipped for '{title}': installation directory not found ({fullPath})");
            return;
        }

        string normalizedRoot;
        try { normalizedRoot = NormalizeDirectoryPath(installDirectory); }
        catch { normalizedRoot = installDirectory; }

        var targetKey = expectedExecutable is null
            ? normalizedRoot
            : normalizedRoot + "|" + expectedExecutable;
        var requestedAt = NormalizeUtc(launchRequestedUtc ?? DateTime.UtcNow);
        TrackingState state;
        CancellationToken trackingToken;

        lock (_gate)
        {
            if (_disposed || _shutdown.IsCancellationRequested) return;
            trackingToken = _shutdown.Token;
            if (_tracking.ContainsKey(targetKey))
            {
                LogService.Info($"A game session is already being tracked for '{title}'");
                return;
            }

            state = new TrackingState
            {
                Key = targetKey,
                ItemId = itemId,
                Title = string.IsNullOrWhiteSpace(title) ? "Игра" : title,
                Source = string.IsNullOrWhiteSpace(source) ? "manual" : source,
                InstallDirectory = normalizedRoot,
                ExpectedExecutable = expectedExecutable,
                LaunchRequestedUtc = requestedAt
            };
            _tracking.Add(targetKey, state);
        }

        LogService.Info($"Started process monitoring for '{state.Title}' in '{state.InstallDirectory}'");
        _ = Task.Run(() => MonitorAsync(state, trackingToken));
    }

    public void RemapLibraryItemIds(IReadOnlyDictionary<string, string> remappedIds)
    {
        if (remappedIds.Count == 0) return;
        lock (_gate)
        {
            foreach (var state in _tracking.Values)
                if (remappedIds.TryGetValue(state.ItemId, out var newId)) state.ItemId = newId;

            foreach (var session in SettingsService.Current.ActiveGameSessions)
                if (remappedIds.TryGetValue(session.LibraryItemId, out var newId)) session.LibraryItemId = newId;

            foreach (var session in SettingsService.Current.GameSessionHistory)
                if (remappedIds.TryGetValue(session.LibraryItemId, out var newId)) session.LibraryItemId = newId;
        }
    }

    private async Task MonitorAsync(TrackingState state, CancellationToken cancellationToken)
    {
        var detectionDeadline = AddSaturatingUtc(state.LaunchRequestedUtc, DetectionWindow);
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var scan = FindGameProcesses();
                var now = DateTime.UtcNow;
                if (scan.Success)
                {
                    var assignments = AssignDirectGameProcesses(scan.Processes);
                    var directMatches = GetAssignedDirectMatches(state, scan.Processes, assignments);
                    foreach (var directMatch in directMatches)
                    {
                        if (state.KnownDirectProcesses.ContainsKey(directMatch.Identity)
                            || state.KnownDirectProcesses.Count < MaxRememberedDirectProcesses)
                            state.KnownDirectProcesses[directMatch.Identity] = new KnownDirectProcess(directMatch, now);
                    }
                    var activeProcesses = ResolveActiveGameProcesses(state, scan, directMatches, assignments, now);
                    // Descendants extend session lifetime, but only processes assigned to
                    // this exact game target may receive a priority lease.
                    UpdateGameProcessPriorities(state, directMatches, now);
                    if (activeProcesses.Count > 0)
                    {
                        state.LastMatchingProcessUtc = now;
                        if (state.Session is null)
                        {
                            var earliestStart = activeProcesses.Min(x => x.StartedAtUtc);
                            var sessionStart = earliestStart > state.LaunchRequestedUtc
                                ? earliestStart
                                : state.LaunchRequestedUtc;
                            StartSession(state, sessionStart);
                        }

                        if (state.Session is not null
                            && now - state.Session.LastCheckpointUtc >= CheckpointInterval)
                            CheckpointSession(state.Session, now);
                    }
                    else if (state.Session is not null
                             && now - state.LastMatchingProcessUtc >= ProcessExitGrace)
                    {
                        // The grace period confirms exit, but should not be added to play time.
                        var estimatedEnd = state.LastMatchingProcessUtc + PollInterval;
                        if (estimatedEnd > now) estimatedEnd = now;
                        CompleteSession(state, estimatedEnd, recovered: false);
                        return;
                    }
                }

                if (state.Session is null && now >= detectionDeadline)
                {
                    LogService.Warn($"Game process was not detected within three minutes: '{state.Title}' ({state.InstallDirectory})");
                    return;
                }

                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal application shutdown. The current session is checkpointed below.
        }
        catch (Exception ex)
        {
            LogService.Error($"Game process monitor failed for '{state.Title}'", ex);
        }
        finally
        {
            if (state.Session is not null)
                CompleteSession(state, DateTime.UtcNow, recovered: false);
            else
                RemoveTrackingState(state);
        }
    }

    private static void UpdateGameProcessPriorities(
        TrackingState state,
        IReadOnlyCollection<ProcessProbe> processes,
        DateTime observedAtUtc)
    {
        var present = processes.Select(probe => probe.Identity).ToHashSet();
        var shouldBoost = string.Equals(
            SettingsService.Current.PerformanceProfile, "max", StringComparison.OrdinalIgnoreCase);
        lock (state.ProcessPriorityGate)
        {
            if (!shouldBoost)
            {
                // A switch to Normal/Quiet rolls back boosts on the next successful monitor pass.
                foreach (var lease in state.PriorityLeases.Values.ToArray())
                    lease.Dispose();
                state.PriorityLeases.Clear();
                state.PriorityBoostAttempts.Clear();
                state.MissingProcessSinceUtc.Clear();
                return;
            }

            foreach (var probe in processes)
            {
                state.MissingProcessSinceUtc.Remove(probe.Identity);

                // One attempt per process lifetime. A reused PID has a different identity.
                if (!state.PriorityBoostAttempts.Add(probe.Identity)) continue;
                var lease = PerformanceService.TryBoostGameProcess(
                    probe.Identity.ProcessId,
                    probe.StartedAtUtc,
                    probe.ExecutablePath);
                if (lease is not null) state.PriorityLeases[probe.Identity] = lease;
            }

            foreach (var identity in state.PriorityBoostAttempts.ToArray())
            {
                if (present.Contains(identity)) continue;
                if (!state.MissingProcessSinceUtc.TryGetValue(identity, out var missingSince))
                {
                    state.MissingProcessSinceUtc[identity] = observedAtUtc;
                    continue;
                }
                if (observedAtUtc - missingSince < ProcessExitGrace) continue;

                if (state.PriorityLeases.Remove(identity, out var lease))
                    lease.Dispose();
                state.PriorityBoostAttempts.Remove(identity);
                state.MissingProcessSinceUtc.Remove(identity);
            }
        }
    }

    private static void RestoreGameProcessPriorities(TrackingState state)
    {
        lock (state.ProcessPriorityGate)
        {
            foreach (var lease in state.PriorityLeases.Values.ToArray())
                lease.Dispose();
            state.PriorityLeases.Clear();
            state.PriorityBoostAttempts.Clear();
            state.MissingProcessSinceUtc.Clear();
        }
    }

    private void StartSession(TrackingState state, DateTime startedAtUtc)
    {
        var session = new ActiveGameSessionDto
        {
            Id = Guid.NewGuid().ToString("N"),
            LibraryItemId = state.ItemId,
            Title = state.Title,
            Source = state.Source,
            InstallDirectory = state.InstallDirectory,
            StartedAtUtc = startedAtUtc,
            LastCheckpointUtc = startedAtUtc,
            AccumulatedSeconds = 0
        };

        lock (_gate)
        {
            if (state.Completed != 0 || state.Session is not null) return;
            state.Session = session;
            SettingsService.Current.ActiveGameSessions.Add(session);
            SettingsService.Save();
        }

        LogService.Info($"Game session started: '{state.Title}' at {startedAtUtc:O}");
        NotifySessionChanged();
    }

    private void CheckpointSession(ActiveGameSessionDto session, DateTime checkpointUtc)
    {
        var changed = false;
        lock (_gate)
        {
            var active = SettingsService.Current.ActiveGameSessions
                .FirstOrDefault(x => string.Equals(x.Id, session.Id, StringComparison.OrdinalIgnoreCase));
            if (active is null) return;

            var elapsed = Math.Max(0L, (long)(checkpointUtc - active.LastCheckpointUtc).TotalSeconds);
            if (elapsed <= 0) return;

            active.AccumulatedSeconds = Math.Max(0, active.AccumulatedSeconds) + elapsed;
            active.LastCheckpointUtc = checkpointUtc;
            var item = SettingsService.Current.Library.FirstOrDefault(x => x.Id == active.LibraryItemId);
            if (item is not null)
                item.PlayTimeSeconds = Math.Max(0, item.PlayTimeSeconds) + elapsed;
            SettingsService.Save();
            changed = true;
        }
        if (changed) NotifySessionChanged();
    }

    private void CompleteSession(TrackingState state, DateTime endedAtUtc, bool recovered)
    {
        if (Interlocked.Exchange(ref state.Completed, 1) != 0)
        {
            RestoreGameProcessPriorities(state);
            return;
        }
        RestoreGameProcessPriorities(state);

        var changed = false;
        lock (_gate)
        {
            if (state.Session is { } session)
            {
                var active = SettingsService.Current.ActiveGameSessions
                    .FirstOrDefault(x => string.Equals(x.Id, session.Id, StringComparison.OrdinalIgnoreCase));
                if (active is not null)
                {
                    var elapsed = Math.Max(0L, (long)(endedAtUtc - active.LastCheckpointUtc).TotalSeconds);
                    active.AccumulatedSeconds = Math.Max(0, active.AccumulatedSeconds) + elapsed;
                    active.LastCheckpointUtc = endedAtUtc;
                    var item = SettingsService.Current.Library.FirstOrDefault(x => x.Id == active.LibraryItemId);
                    if (item is not null)
                        item.PlayTimeSeconds = Math.Max(0, item.PlayTimeSeconds) + elapsed;

                    SettingsService.Current.ActiveGameSessions.Remove(active);
                    SettingsService.Current.GameSessionHistory.Add(new GameSessionHistoryDto
                    {
                        Id = active.Id,
                        LibraryItemId = active.LibraryItemId,
                        Title = active.Title,
                        Source = active.Source,
                        StartedAtUtc = active.StartedAtUtc,
                        EndedAtUtc = endedAtUtc,
                        DurationSeconds = active.AccumulatedSeconds,
                        Recovered = recovered
                    });
                    SettingsService.TrimGameSessionHistory();
                    SettingsService.Save();
                    changed = true;
                }
            }

            _tracking.Remove(state.Key);
        }

        if (changed)
        {
            LogService.Info($"Game session completed: '{state.Title}', {state.Session?.AccumulatedSeconds ?? 0} seconds");
            NotifySessionChanged();
        }
    }

    private void RemoveTrackingState(TrackingState state)
    {
        RestoreGameProcessPriorities(state);
        lock (_gate) _tracking.Remove(state.Key);
    }

    private void NotifySessionChanged()
    {
        try { _onSessionChanged?.Invoke(); }
        catch (Exception ex) { LogService.Warn("Game session UI refresh failed: " + ex.Message); }
    }

    private IReadOnlyDictionary<string, IReadOnlySet<GameProcessIdentity>> AssignDirectGameProcesses(
        IReadOnlyCollection<ProcessProbe> processSnapshot)
    {
        GameProcessTarget[] targets;
        lock (_gate)
        {
            targets = _tracking.Values
                .Where(state => state.Completed == 0)
                .Select(state => new GameProcessTarget(
                    state.Key,
                    state.InstallDirectory,
                    state.ExpectedExecutable,
                    state.LaunchRequestedUtc))
                .ToArray();
        }

        var candidates = processSnapshot.Select(process => new GameProcessCandidate(
            process.Identity,
            process.ExecutablePath,
            process.IsIgnoredHelper));
        return GameProcessMatchResolver.Assign(targets, candidates);
    }

    private static ProcessProbe[] GetAssignedDirectMatches(
        TrackingState state,
        IReadOnlyCollection<ProcessProbe> processSnapshot,
        IReadOnlyDictionary<string, IReadOnlySet<GameProcessIdentity>> assignments)
    {
        if (!assignments.TryGetValue(state.Key, out var identities) || identities.Count == 0)
            return Array.Empty<ProcessProbe>();
        var launchFloor = SubtractSaturatingUtc(state.LaunchRequestedUtc, TimeSpan.FromSeconds(10));
        return processSnapshot
            .Where(process => identities.Contains(process.Identity) && process.StartedAtUtc >= launchFloor)
            .ToArray();
    }

    private static IReadOnlyCollection<ProcessProbe> ResolveActiveGameProcesses(
        TrackingState state,
        ProcessScanResult scan,
        IReadOnlyCollection<ProcessProbe> directMatches,
        IReadOnlyDictionary<string, IReadOnlySet<GameProcessIdentity>> assignments,
        DateTime observedAtUtc)
    {
        var processSnapshot = scan.Processes;
        var roots = directMatches.Select(process => process.Identity).ToArray();
        var foreignDirectMatches = assignments
            .Where(pair => !string.Equals(pair.Key, state.Key, StringComparison.OrdinalIgnoreCase))
            .SelectMany(pair => pair.Value)
            .ToHashSet();
        foreach (var foreignIdentity in foreignDirectMatches)
        {
            state.KnownLineageLastSeenUtc.Remove(foreignIdentity);
            state.KnownDirectProcesses.Remove(foreignIdentity);
        }

        var retainedDirectIdentities = GameProcessMatchResolver.RetainPreviouslyVerified(
            state.KnownDirectProcesses.Keys,
            scan.ObservedProcessIdentities,
            foreignDirectMatches);
        var retainedDirectMatches = new List<ProcessProbe>();
        foreach (var identity in retainedDirectIdentities)
        {
            if (!state.KnownDirectProcesses.TryGetValue(identity, out var known)) continue;
            retainedDirectMatches.Add(known.Probe);
            state.KnownDirectProcesses[identity] = known with { LastSeenUtc = observedAtUtc };
        }

        foreach (var stale in state.KnownDirectProcesses
                     .Where(pair => !scan.ObservedProcessIdentities.Contains(pair.Key)
                         && observedAtUtc - pair.Value.LastSeenUtc > ProcessExitGrace)
                     .Select(pair => pair.Key)
                     .ToArray())
            state.KnownDirectProcesses.Remove(stale);

        var allVerifiedRoots = directMatches.Concat(retainedDirectMatches).ToArray();
        roots = allVerifiedRoots.Select(process => process.Identity).ToArray();

        if (roots.Length > 0)
        {
            // A process already assigned as another game's direct root cannot be pulled
            // into this game's tree as a descendant, even if the snapshot shows an edge.
            var nodes = processSnapshot
                .Where(process => !foreignDirectMatches.Contains(process.Identity))
                .Select(process => new ProcessTreeNode(
                    process.Identity,
                    process.ParentProcessId,
                    process.IsIgnoredHelper));
            var descendants = ProcessLineageResolver.ResolveDescendants(
                nodes,
                roots,
                state.LaunchRequestedUtc,
                maxDepth: 4,
                maxProcesses: MaxRememberedLineageProcesses);
            var currentIdentities = processSnapshot.Select(process => process.Identity).ToHashSet();
            foreach (var stale in state.KnownLineageLastSeenUtc.Keys
                         .Where(identity => !currentIdentities.Contains(identity)
                             && observedAtUtc - state.KnownLineageLastSeenUtc[identity] > ProcessExitGrace)
                         .ToArray())
                state.KnownLineageLastSeenUtc.Remove(stale);

            foreach (var descendant in descendants)
            {
                if (!processSnapshot.Any(process => process.Identity == descendant)) continue;
                if (!state.KnownLineageLastSeenUtc.ContainsKey(descendant)
                    && state.KnownLineageLastSeenUtc.Count >= MaxRememberedLineageProcesses)
                    break;
                state.KnownLineageLastSeenUtc[descendant] = observedAtUtc;
            }
        }

        // Keep previously linked children while their exact process lifetime remains present.
        // If a parent exits between polls, the child's identity still preserves the session.
        var knownDescendants = processSnapshot
            .Where(process => !foreignDirectMatches.Contains(process.Identity)
                && state.KnownLineageLastSeenUtc.ContainsKey(process.Identity))
            .ToArray();
        foreach (var process in knownDescendants)
            state.KnownLineageLastSeenUtc[process.Identity] = observedAtUtc;

        return allVerifiedRoots
            .Concat(knownDescendants)
            .GroupBy(process => process.Identity)
            .Select(group => group.First())
            .ToArray();
    }

    private static ProcessScanResult FindGameProcesses()
    {
        lock (ProcessSnapshotGate)
        {
            var timestamp = Stopwatch.GetTimestamp();
            if (_cachedProcessScan is not null
                && Stopwatch.GetElapsedTime(_cachedProcessScanTimestamp, timestamp) <= ProcessSnapshotCacheLifetime)
                return _cachedProcessScan;

            var scan = CaptureGameProcesses();
            _cachedProcessScan = scan;
            _cachedProcessScanTimestamp = Stopwatch.GetTimestamp();
            return scan;
        }
    }

    private static ProcessScanResult CaptureGameProcesses()
    {
        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Exception ex)
        {
            LogService.Warn("Could not enumerate Windows processes for game time tracking: " + ex.Message);
            return new ProcessScanResult(false, new List<ProcessProbe>(), new HashSet<GameProcessIdentity>());
        }

        IReadOnlyDictionary<int, int> parentProcessIds;
        try { parentProcessIds = WindowsProcessTreeSnapshot.CaptureParentProcessIds(); }
        catch (Exception ex)
        {
            // Direct executable matching still works if Toolhelp is unavailable; lineage is optional.
            parentProcessIds = new Dictionary<int, int>();
            if (Interlocked.Exchange(ref _parentSnapshotWarningLogged, 1) == 0)
                LogService.Warn("Could not capture process ancestry; direct game matching remains active: " + ex.Message);
        }

        var snapshot = new List<ProcessProbe>();
        var observedProcessIdentities = new HashSet<GameProcessIdentity>();

        foreach (var process in processes)
        {
            try
            {
                // Force the Process object to acquire and retain a stable OS handle before
                // reading PID, creation time and image path; this narrows PID-reuse races.
                _ = process.Handle;
                if (process.HasExited) continue;

                int processId;
                DateTime startedAtUtc;
                GameProcessIdentity identity;
                try
                {
                    processId = process.Id;
                    startedAtUtc = process.StartTime.ToUniversalTime();
                    identity = GameProcessIdentity.Create(processId, startedAtUtc);
                    observedProcessIdentities.Add(identity);
                }
                catch
                {
                    // Without a stable creation time we cannot safely distinguish PID reuse.
                    continue;
                }

                // Capture identity before MainModule. An access-denied image-path read may
                // still prove that an already verified PID+creation-time is alive.
                var modulePath = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(modulePath)) continue;

                string fullModulePath;
                try { fullModulePath = Path.GetFullPath(modulePath); }
                catch { continue; }

                var processName = Path.GetFileName(fullModulePath);
                var ignoredHelper = IsIgnoredGameHelper(processName);
                parentProcessIds.TryGetValue(processId, out var parentProcessId);

                snapshot.Add(new ProcessProbe(
                    identity,
                    startedAtUtc,
                    fullModulePath,
                    parentProcessId,
                    ignoredHelper));
            }
            catch
            {
                // Processes may exit or deny access between enumeration and MainModule access.
            }
            finally
            {
                try { process.Dispose(); } catch { }
            }
        }

        return new ProcessScanResult(true, snapshot, observedProcessIdentities);
    }

    private static string NormalizeDirectoryPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath) ?? string.Empty;
        while (fullPath.Length > root.Length
               && (fullPath.EndsWith(Path.DirectorySeparatorChar)
                   || fullPath.EndsWith(Path.AltDirectorySeparatorChar)))
            fullPath = fullPath[..^1];
        return fullPath;
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind == DateTimeKind.Utc
        ? value
        : value.ToUniversalTime();

    private static DateTime AddSaturatingUtc(DateTime value, TimeSpan delta)
    {
        var utc = NormalizeUtc(value);
        var ticks = utc.Ticks > DateTime.MaxValue.Ticks - delta.Ticks
            ? DateTime.MaxValue.Ticks
            : utc.Ticks + delta.Ticks;
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    private static DateTime SubtractSaturatingUtc(DateTime value, TimeSpan delta)
    {
        var utc = NormalizeUtc(value);
        var ticks = utc.Ticks < delta.Ticks
            ? DateTime.MinValue.Ticks
            : utc.Ticks - delta.Ticks;
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    private static bool IsIgnoredGameHelper(string processName)
    {
        if (IgnoredProcessNames.Contains(processName)) return true;
        var name = Path.GetFileNameWithoutExtension(processName);
        return name.Contains("crashreport", StringComparison.OrdinalIgnoreCase)
            || name.Contains("unins", StringComparison.OrdinalIgnoreCase)
            || name.Contains("updater", StringComparison.OrdinalIgnoreCase)
            || name.Contains("patcher", StringComparison.OrdinalIgnoreCase)
            || name.Contains("setup", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Flushes active sessions and stops all monitors when the shell is closing.</summary>
    public void Dispose()
    {
        TrackingState[] states;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            states = _tracking.Values.ToArray();
        }

        _shutdown.Cancel();
        foreach (var state in states)
        {
            if (state.Session is not null)
                CompleteSession(state, DateTime.UtcNow, recovered: false);
            else
                RemoveTrackingState(state);
        }

        _shutdown.Dispose();
    }

    private sealed class TrackingState
    {
        public required string Key { get; init; }
        public required string ItemId { get; set; }
        public required string Title { get; init; }
        public required string Source { get; init; }
        public required string InstallDirectory { get; init; }
        public string? ExpectedExecutable { get; init; }
        public required DateTime LaunchRequestedUtc { get; init; }
        public DateTime LastMatchingProcessUtc { get; set; }
        public ActiveGameSessionDto? Session { get; set; }
        public Dictionary<GameProcessIdentity, DateTime> KnownLineageLastSeenUtc { get; } = new();
        public Dictionary<GameProcessIdentity, KnownDirectProcess> KnownDirectProcesses { get; } = new();
        public object ProcessPriorityGate { get; } = new();
        public HashSet<GameProcessIdentity> PriorityBoostAttempts { get; } = new();
        public Dictionary<GameProcessIdentity, DateTime> MissingProcessSinceUtc { get; } = new();
        public Dictionary<GameProcessIdentity, PerformanceService.ProcessPriorityLease> PriorityLeases { get; } = new();
        public int Completed;
    }

    private sealed record ProcessProbe(
        GameProcessIdentity Identity,
        DateTime StartedAtUtc,
        string ExecutablePath,
        int ParentProcessId,
        bool IsIgnoredHelper);
    private sealed record KnownDirectProcess(ProcessProbe Probe, DateTime LastSeenUtc);
    private sealed record ProcessScanResult(
        bool Success,
        List<ProcessProbe> Processes,
        HashSet<GameProcessIdentity> ObservedProcessIdentities);
}
