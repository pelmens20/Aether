using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Aether.Core;
using Aether.Services;

namespace Aether.SystemLayer;

/// <summary>
/// Temporarily reduces CPU scheduling priority only for explicitly selected executable paths
/// in Aether's interactive Windows session while one or more confirmed game sessions are active.
/// It never suspends, terminates, or changes the power state of a process. Every change
/// is held by a lease to the original process handle and is restored when the game
/// session ends or the feature is disabled.
/// </summary>
public static class ResourceGovernorService
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<GameProcessIdentity>> ActiveGameSessions =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<GameProcessIdentity, ThrottledProcessLease> OriginalPriorities = new();
    private static readonly List<JournalEntry> DeferredRecoveryEntries = new();
    private static readonly TimeSpan RefreshIntervalIdle = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan RefreshIntervalActive = TimeSpan.FromSeconds(3);
    private static readonly string JournalPath = Path.Combine(SettingsService.AppDir, "resource-governor-leases.json");
    private const long MaximumJournalBytes = 256 * 1024;
    private const int MaximumJournalEntries = 2048;
    private static readonly JsonSerializerOptions JournalJsonOptions = new() { WriteIndented = true };
    private static DateTime _lastRefreshUtc = DateTime.MinValue;
    private static bool _released;

    /// <summary>
    /// Process-name fragments that remain protected even if a matching rule is configured.
    /// User rules are exact executable-path matches; unknown applications are always kept.
    /// </summary>
    private static readonly string[] AlwaysAllowNameParts =
    {
        "aether",
        "steam", "steamwebhelper", "steamservice", "steamerrorreporter",
        "discord",
        "voicemeeter", "rtkauduservice", "realtek", "nahimic", "ms-teams", "teams", "zoom",
        "epicgameslauncher", "epicwebhelper", "easportsse", "eadesktop", "origin",
        "battle.net", "agent", "blizzard", "upc", "ubisoftconnect", "uplay",
        "obs", "gameoverlayui", "overlay", "xboxgamebar", "nvcontainer", "nvidia", "amddvr", "radeonsoftware",
        "easyanticheat", "battleye", "vgc", "vgtray", "riotclient", "faceit", "mhyprotect",
        "explorer", "dwm", "csrss", "winlogon", "services", "lsass", "smss",
        "system", "registry", "fontdrvhost", "sihost", "taskhostw", "runtimebroker",
        "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "applicationframehost", "systemsettings", "securityhealthservice",
        "audiodg", "svchost", "conhost", "dllhost", "wininit", "msmpeng",
        "securityhealthsystray", "chrome", "centbrowser", "msedge", "msedgewebview2", "firefox",
        "widget", "gamebar", "gamingservices", "taskmgr", "ctfmon", "textinputhost"
    };

    /// <summary>Master switch. Requires at least one explicit BelowNormal rule; disabled by default.</summary>
    public static bool Enabled
    {
        get => SettingsService.Current.ResourceGovernorEnabled;
        set
        {
            lock (Gate)
            {
                var settings = SettingsService.Current;
                if (_released || settings.ResourceGovernorEnabled == value) return;

                if (value && !settings.BackgroundProcessRules.Any(rule =>
                        string.Equals(rule.Action, "belownormal", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("Сначала выберите хотя бы одно приложение для снижения приоритета.");

                var previousValue = settings.ResourceGovernorEnabled;
                settings.ResourceGovernorEnabled = value;
                if (!SettingsService.TrySave())
                {
                    // Do not partially activate/deactivate a system priority feature when
                    // its persistent user choice could not be committed.
                    settings.ResourceGovernorEnabled = previousValue;
                    throw new IOException("Could not persist the background-throttling setting.");
                }

                if (!value)
                {
                    RestoreAllLocked("disabled by user");
                    RetryDeferredRecoveryLocked();
                    Status = "Снижение фоновой нагрузки выключено";
                    return;
                }

                _lastRefreshUtc = DateTime.MinValue;
                RefreshLocked(force: true);
                if (ActiveGameSessions.Count == 0)
                    Status = "Ожидание подтверждённой игровой сессии";
            }
        }
    }

    public static bool IsActive
    {
        get
        {
            lock (Gate)
                return !_released && Enabled && ActiveGameSessions.Count > 0;
        }
    }

    public static string Status { get; private set; } = "Снижение фоновой нагрузки выключено";

    /// <summary>
    /// Restores leases left by an interrupted Aether process. Journal entries are accepted
    /// only when PID, creation time, Windows session and full executable path still match.
    /// </summary>
    public static void RecoverInterruptedLeases()
    {
        lock (Gate)
        {
            if (!File.Exists(JournalPath))
            {
                Status = Enabled
                    ? "Ожидание подтверждённой игровой сессии"
                    : "Снижение фоновой нагрузки выключено";
                return;
            }

            List<JournalEntry> entries;
            try
            {
                var info = new FileInfo(JournalPath);
                if (info.Length <= 0 || info.Length > MaximumJournalBytes)
                    throw new InvalidDataException("Resource governor recovery journal is empty or exceeds its size limit.");

                using var stream = new FileStream(JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                entries = JsonSerializer.Deserialize<List<JournalEntry>>(stream) ?? new List<JournalEntry>();
                if (entries.Count > MaximumJournalEntries)
                    throw new InvalidDataException("Resource governor recovery journal contains too many entries.");
            }
            catch (Exception ex)
            {
                QuarantineJournalLocked(ex.Message);
                return;
            }

            var unresolved = RestoreJournalEntriesLocked(entries, out var restored);
            DeferredRecoveryEntries.Clear();
            DeferredRecoveryEntries.AddRange(unresolved);
            if (PersistJournalLocked())
                Status = unresolved.Count > 0
                    ? $"Ожидается восстановление недоступных процессов: {unresolved.Count}"
                    : restored > 0
                        ? $"Восстановлено фоновых приоритетов после сбоя: {restored}"
                        : Enabled
                            ? "Ожидание подтверждённой игровой сессии"
                            : "Снижение фоновой нагрузки выключено";
        }
    }

    internal static bool IsValidJournalEntry(JournalEntry? entry)
    {
        if (entry is null || entry.ProcessId <= 4 || entry.StartTimeUtcTicks <= 0 || entry.SessionId < 0)
            return false;
        if (string.IsNullOrWhiteSpace(entry.ExecutablePath) || !Path.IsPathFullyQualified(entry.ExecutablePath))
            return false;
        return entry.OriginalPriority == (int)ProcessPriorityClass.Normal;
    }

    /// <summary>
    /// Registers or refreshes one confirmed game session. Identities must come from the
    /// tracker: direct install-path matches and descendants linked to those roots by the
    /// bounded PID/creation-time lineage resolver; arbitrary name-only matches are excluded.
    /// </summary>
    public static void UpdateGameSession(
        string sessionKey,
        IReadOnlyCollection<GameProcessIdentity> activeGameProcesses)
    {
        if (string.IsNullOrWhiteSpace(sessionKey)) return;

        lock (Gate)
        {
            // A late monitor poll must not re-arm the governor after ShellWindow shutdown.
            if (_released) return;

            if (!ActiveGameSessions.TryGetValue(sessionKey, out var identities))
            {
                identities = new HashSet<GameProcessIdentity>();
                ActiveGameSessions.Add(sessionKey, identities);
            }

            // Keep the last verified identities through a transient empty/incomplete process
            // snapshot. PID + creation time prevents a later unrelated process from inheriting
            // this protection.
            if (activeGameProcesses.Count > 0)
            {
                identities.Clear();
                identities.UnionWith(activeGameProcesses);
            }

            if (!Enabled)
            {
                Status = "Игровая сессия обнаружена; снижение фона выключено";
                return;
            }

            RefreshLocked(force: false);
        }
    }

    /// <summary>Releases one game session; background priorities restore after the last session.</summary>
    public static void EndGameSession(string sessionKey)
    {
        if (string.IsNullOrWhiteSpace(sessionKey)) return;

        lock (Gate)
        {
            if (_released) return;
            ActiveGameSessions.Remove(sessionKey);
            if (ActiveGameSessions.Count == 0)
            {
                RestoreAllLocked("game session ended");
                RetryDeferredRecoveryLocked();
                Status = Enabled
                    ? "Ожидание подтверждённой игровой сессии"
                    : "Снижение фоновой нагрузки выключено";
                return;
            }

            _lastRefreshUtc = DateTime.MinValue;
            RefreshLocked(force: true);
        }
    }

    /// <summary>For emergency shutdown and explicit rollback by the host.</summary>
    public static void Release(string reason = "released")
    {
        lock (Gate)
        {
            _released = true;
            ActiveGameSessions.Clear();
            RestoreAllLocked(reason);
            RetryDeferredRecoveryLocked();
            Status = "Снижение фоновой нагрузки выключено";
        }
    }

    /// <summary>Re-scan newly started processes, subject to a bounded scan interval.</summary>
    public static void Refresh()
    {
        lock (Gate)
        {
            if (_released) return;
            RefreshLocked(force: false);
        }
    }

    /// <summary>Applies edited per-application rules immediately during an active game.</summary>
    public static void RefreshImmediately()
    {
        lock (Gate)
        {
            if (_released) return;
            _lastRefreshUtc = DateTime.MinValue;
            RefreshLocked(force: true);
        }
    }

    private static void RefreshLocked(bool force)
    {
        if (_released || !Enabled || ActiveGameSessions.Count == 0)
        {
            if (!Enabled && OriginalPriorities.Count > 0)
                RestoreAllLocked("feature disabled");
            return;
        }

        var now = DateTime.UtcNow;
        var interval = ActiveGameSessions.Count > 0 ? RefreshIntervalActive : RefreshIntervalIdle;
        if (!force && now - _lastRefreshUtc < interval) return;
        _lastRefreshUtc = now;

        RetryDeferredRecoveryLocked();

        var protectedGameProcesses = ActiveGameSessions.Values
            .SelectMany(identities => identities)
            .ToHashSet();
        var configuredRules = SettingsService.Current.BackgroundProcessRules
            .Where(rule => string.Equals(rule.Action, "belownormal", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (configuredRules.Length == 0)
        {
            RestoreAllLocked("no explicit background application rules");
            Status = "Нет выбранных приложений для снижения приоритета";
            return;
        }

        // A rule removal, action change, or game-process reclassification must restore
        // the exact process immediately. Rules match canonical executable paths, never names.
        var releasedLeases = false;
        foreach (var pair in OriginalPriorities.ToArray())
        {
            var lease = pair.Value;
            var shouldKeepLease = !protectedGameProcesses.Contains(pair.Key)
                && !IsHardProtectedProcessName(lease.ProcessName)
                && HasMatchingThrottleRule(lease.ExecutablePath, configuredRules);
            if (shouldKeepLease) continue;

            OriginalPriorities.Remove(pair.Key);
            lease.DisposeAndReportRestoration();
            PreserveFailedRestorationLocked(lease);
            releasedLeases = true;
        }
        if (releasedLeases) PersistJournalLocked();

        int currentProcessId;
        int currentSessionId;
        try
        {
            using var current = Process.GetCurrentProcess();
            currentProcessId = current.Id;
            currentSessionId = current.SessionId;
        }
        catch (Exception ex)
        {
            Status = "Не удалось определить текущий сеанс Windows";
            LogService.Warn("Resource governor could not identify the current Windows session: " + ex.Message);
            return;
        }

        Process[] processes;
        try { processes = Process.GetProcesses(); }
        catch (Exception ex)
        {
            Status = "Не удалось перечислить фоновые процессы";
            LogService.Warn("Resource governor process enumeration failed: " + ex.Message);
            return;
        }

        var lowered = 0;
        var skipped = 0;
        foreach (var process in processes)
        {
            var transferredToLease = false;
            try
            {
                // Pin the OS process object before capturing PID/creation time. The lease
                // retains this Process handle until restoration, so PID reuse is harmless.
                _ = process.Handle;
                if (process.HasExited) { skipped++; continue; }

                var processId = process.Id;
                var startedAtUtc = process.StartTime.ToUniversalTime();
                var identity = GameProcessIdentity.Create(processId, startedAtUtc);
                var processSessionId = process.SessionId;
                var processName = process.ProcessName;
                var executablePath = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(executablePath)) { skipped++; continue; }
                executablePath = Path.GetFullPath(executablePath);
                var priority = process.PriorityClass;

                if (!ShouldThrottleCandidate(
                        processId, processSessionId, currentProcessId, currentSessionId,
                        priority, processName, executablePath, identity, protectedGameProcesses, configuredRules))
                {
                    skipped++;
                    continue;
                }

                if (OriginalPriorities.ContainsKey(identity))
                {
                    skipped++;
                    continue;
                }

                var lease = new ThrottledProcessLease(
                    process, identity, processSessionId, executablePath, priority, processName);
                OriginalPriorities.Add(identity, lease);

                // Persist the intended rollback before changing the OS priority. If the
                // journal cannot be flushed, fail closed and leave this process untouched.
                if (!PersistJournalLocked())
                {
                    OriginalPriorities.Remove(identity);
                    lease.Dispose();
                    skipped++;
                    continue;
                }

                if (lease.TryApply())
                {
                    transferredToLease = true;
                    lowered++;
                }
                else
                {
                    OriginalPriorities.Remove(identity);
                    lease.DisposeAndReportRestoration();
                    PreserveFailedRestorationLocked(lease);
                    PersistJournalLocked();
                    skipped++;
                }
            }
            catch (Exception ex)
            {
                skipped++;
                LogService.Warn("Resource governor skipped a process it could not safely inspect: " + ex.Message);
            }
            finally
            {
                if (!transferredToLease)
                {
                    try { process.Dispose(); } catch { }
                }
            }
        }

        // Drop exited instances promptly; each lease owns a handle to the exact process
        // object and can never restore a different process that reuses its PID.
        var removedExited = false;
        foreach (var pair in OriginalPriorities.ToArray())
        {
            if (pair.Value.IsAlive) continue;
            OriginalPriorities.Remove(pair.Key);
            pair.Value.DisposeAndReportRestoration();
            PreserveFailedRestorationLocked(pair.Value);
            removedExited = true;
        }
        if (removedExited) PersistJournalLocked();

        // Count all held leases, not only the processes changed during this scan.
        var totalLowered = OriginalPriorities.Count;
        Status = $"Снижение фоновой нагрузки активно: BelowNormal {totalLowered}, пропущено {skipped}";
        LogService.Info($"Resource governor scan completed: newly lowered={lowered}, held={totalLowered}, skipped={skipped}.");
    }

    internal static bool ShouldThrottleCandidate(
        int processId,
        int processSessionId,
        int currentProcessId,
        int currentSessionId,
        ProcessPriorityClass currentPriority,
        string processName,
        string executablePath,
        GameProcessIdentity identity,
        IReadOnlySet<GameProcessIdentity> protectedGameProcesses,
        IReadOnlyCollection<BackgroundProcessRuleDto> rules)
    {
        if (processId <= 4 || processId == currentProcessId) return false;
        if (processSessionId != currentSessionId) return false;
        if (protectedGameProcesses.Contains(identity)) return false;

        // Respect existing user/OS scheduling choices; Aether only lowers Normal to BelowNormal.
        if (currentPriority != ProcessPriorityClass.Normal) return false;
        if (string.IsNullOrWhiteSpace(processName) || string.IsNullOrWhiteSpace(executablePath)) return false;
        if (IsHardProtectedProcessName(processName)) return false;
        return HasMatchingThrottleRule(executablePath, rules);
    }

    internal static bool IsHardProtectedProcessName(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return true;
        var normalizedName = processName.ToLowerInvariant();
        return AlwaysAllowNameParts.Any(part => normalizedName.Contains(part, StringComparison.Ordinal));
    }

    private static bool HasMatchingThrottleRule(
        string executablePath,
        IReadOnlyCollection<BackgroundProcessRuleDto> rules)
    {
        if (string.IsNullOrWhiteSpace(executablePath)) return false;
        string normalizedPath;
        try
        {
            if (!Path.IsPathFullyQualified(executablePath)) return false;
            normalizedPath = Path.GetFullPath(executablePath);
        }
        catch { return false; }

        return rules.Any(rule => rule is not null
            && string.Equals(rule.Action, "belownormal", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(rule.ExecutablePath)
            && string.Equals(rule.ExecutablePath, normalizedPath, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsSameProcessInstance(Process process, GameProcessIdentity identity)
    {
        try
        {
            _ = process.Handle;
            return !process.HasExited
                && identity.Matches(process.Id, process.StartTime.ToUniversalTime());
        }
        catch
        {
            return false;
        }
    }

    private static void RestoreAllLocked(string reason)
    {
        var restored = 0;
        foreach (var lease in OriginalPriorities.Values.ToArray())
        {
            if (lease.DisposeAndReportRestoration()) restored++;
            PreserveFailedRestorationLocked(lease);
        }

        OriginalPriorities.Clear();
        PersistJournalLocked();
        _lastRefreshUtc = DateTime.MinValue;
        LogService.Info($"Resource governor released ({reason}); restored={restored}.");
    }

    private static void PreserveFailedRestorationLocked(ThrottledProcessLease lease)
    {
        if (lease.NeedsRecovery)
        {
            var entry = lease.ToJournalEntry();
            if (!DeferredRecoveryEntries.Contains(entry)) DeferredRecoveryEntries.Add(entry);
        }
    }

    private static void RetryDeferredRecoveryLocked()
    {
        if (DeferredRecoveryEntries.Count == 0) return;
        var unresolved = RestoreJournalEntriesLocked(DeferredRecoveryEntries, out _);
        DeferredRecoveryEntries.Clear();
        DeferredRecoveryEntries.AddRange(unresolved);
        PersistJournalLocked();
    }

    private static List<JournalEntry> RestoreJournalEntriesLocked(
        IEnumerable<JournalEntry> entries,
        out int restored)
    {
        var unresolved = new List<JournalEntry>();
        restored = 0;
        foreach (var entry in entries.Distinct())
        {
            if (!IsValidJournalEntry(entry)) continue;
            try
            {
                using var process = Process.GetProcessById(entry.ProcessId);
                _ = process.Handle;
                if (process.HasExited
                    || !entry.Identity.Matches(process.Id, process.StartTime.ToUniversalTime())
                    || process.SessionId != entry.SessionId)
                    continue;

                var actualPath = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(actualPath)
                    || !string.Equals(Path.GetFullPath(actualPath), entry.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Preserve priority changes made by the user or another optimizer.
                if (process.PriorityClass == ProcessPriorityClass.BelowNormal)
                {
                    var originalPriority = (ProcessPriorityClass)entry.OriginalPriority;
                    process.PriorityClass = originalPriority;
                    if (process.PriorityClass == originalPriority) restored++;
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                unresolved.Add(entry);
            }
            catch (UnauthorizedAccessException)
            {
                unresolved.Add(entry);
            }
            catch (Exception ex)
            {
                LogService.Warn($"Resource governor recovery skipped PID {entry.ProcessId}: {ex.Message}");
            }
        }
        return unresolved;
    }

    private static bool PersistJournalLocked()
        => WriteJournalEntriesLocked(OriginalPriorities.Values
            .Select(lease => lease.ToJournalEntry())
            .Concat(DeferredRecoveryEntries)
            .Distinct()
            .ToList());

    private static bool WriteJournalEntriesLocked(IReadOnlyCollection<JournalEntry> entries)
    {
        var temporaryPath = JournalPath + ".tmp";
        try
        {
            if (entries.Count == 0)
            {
                if (File.Exists(JournalPath)) File.Delete(JournalPath);
                if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
                return true;
            }

            if (entries.Count > MaximumJournalEntries)
                throw new InvalidDataException("Resource governor journal entry limit was exceeded.");

            Directory.CreateDirectory(SettingsService.AppDir);
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, entries, JournalJsonOptions);
                stream.Flush(flushToDisk: true);
                if (stream.Length > MaximumJournalBytes)
                    throw new InvalidDataException("Resource governor journal exceeded its size limit.");
            }

            File.Move(temporaryPath, JournalPath, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
            LogService.Error("Resource governor rollback journal could not be persisted; no new priority changes are allowed.", ex);
            return false;
        }
    }

    private static void QuarantineJournalLocked(string reason)
    {
        try
        {
            var quarantinePath = JournalPath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff");
            File.Move(JournalPath, quarantinePath, overwrite: false);
            LogService.Error("Invalid resource governor journal was quarantined: " + reason);
        }
        catch (Exception ex)
        {
            LogService.Error("Invalid resource governor journal could not be quarantined: " + reason, ex);
        }
    }

    public sealed record JournalEntry(
        int ProcessId,
        long StartTimeUtcTicks,
        int SessionId,
        string ExecutablePath,
        string ProcessName,
        int OriginalPriority)
    {
        [System.Text.Json.Serialization.JsonIgnore]
        public GameProcessIdentity Identity => new(ProcessId, StartTimeUtcTicks);
    }

    private sealed class ThrottledProcessLease : IDisposable
    {
        private Process? _process;
        private readonly GameProcessIdentity _identity;
        private readonly ProcessPriorityClass _originalPriority;
        private readonly int _sessionId;
        private readonly string _executablePath;
        private readonly string _processName;
        private bool _applied;

        public bool NeedsRecovery { get; private set; }
        public string ExecutablePath => _executablePath;
        public string ProcessName => _processName;

        public ThrottledProcessLease(
            Process process,
            GameProcessIdentity identity,
            int sessionId,
            string executablePath,
            ProcessPriorityClass originalPriority,
            string processName)
        {
            _process = process ?? throw new ArgumentNullException(nameof(process));
            _identity = identity;
            _sessionId = sessionId;
            _executablePath = executablePath;
            _originalPriority = originalPriority;
            _processName = processName;
        }

        public JournalEntry ToJournalEntry() => new(
            _identity.ProcessId,
            _identity.StartTimeUtcTicks,
            _sessionId,
            _executablePath,
            _processName,
            (int)_originalPriority);

        public bool IsAlive
        {
            get
            {
                var process = _process;
                return process is not null && IsSameProcessInstance(process, _identity);
            }
        }

        public bool TryApply()
        {
            var process = _process;
            if (process is null || !IsSameProcessInstance(process, _identity)) return false;

            try
            {
                var actualPath = process.MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(actualPath)
                    || !string.Equals(Path.GetFullPath(actualPath), _executablePath, StringComparison.OrdinalIgnoreCase))
                    return false;

                // Re-read before writing so we do not overwrite an intervening user/tool edit.
                if (process.PriorityClass != _originalPriority) return false;
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
                // Remember that the setter returned successfully before verification. If
                // the read-back fails, keep the lease and its journal so rollback is retried.
                _applied = true;
                return process.PriorityClass == ProcessPriorityClass.BelowNormal;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not lower priority for '{_processName}' (PID {_identity.ProcessId}): {ex.Message}");
                return _applied;
            }
        }

        public bool DisposeAndReportRestoration()
        {
            var process = Interlocked.Exchange(ref _process, null);
            if (process is null) return false;
            var restored = false;
            try
            {
                if (_applied)
                {
                    _ = process.Handle;
                    if (!process.HasExited
                        && _identity.Matches(process.Id, process.StartTime.ToUniversalTime())
                        && process.PriorityClass == ProcessPriorityClass.BelowNormal)
                    {
                        process.PriorityClass = _originalPriority;
                        restored = process.PriorityClass == _originalPriority;
                    }
                }
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 5)
            {
                NeedsRecovery = true;
                LogService.Warn($"Could not restore priority for '{_processName}' (PID {_identity.ProcessId}); rollback remains journaled: {ex.Message}");
            }
            catch (UnauthorizedAccessException ex)
            {
                NeedsRecovery = true;
                LogService.Warn($"Could not restore priority for '{_processName}' (PID {_identity.ProcessId}); rollback remains journaled: {ex.Message}");
            }
            catch (Exception ex)
            {
                LogService.Warn($"Could not restore priority for '{_processName}' (PID {_identity.ProcessId}): {ex.Message}");
            }
            finally
            {
                try { process.Dispose(); } catch { }
            }
            return restored;
        }

        public void Dispose() => DisposeAndReportRestoration();
    }
}
