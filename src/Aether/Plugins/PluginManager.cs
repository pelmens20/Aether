using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aether.Launcher;
using Aether.Services;

namespace Aether.Plugins;

/// <summary>
/// Discovers, validates and manages opt-in local plugins under %LOCALAPPDATA%\Aether\Plugins.
/// Plugins execute with the host process identity and are not sandboxed.
/// </summary>
public static class PluginManager
{
    private const int MaxPluginFolders = 100;
    private const int MaxManifestBytes = 32 * 1024;
    private const int MaxPluginAssemblyBytes = 128 * 1024 * 1024;
    private const int MaxPluginIdLength = 64;
    private static readonly TimeSpan PluginInitializationTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan TotalPluginInitializationBudget = TimeSpan.FromSeconds(30);

    private static readonly object Gate = new();
    private static readonly List<LoadedPlugin> Loaded = new();
    private static readonly List<LoadedWorkerPlugin> LoadedWorkers = new();
    private static string? _statusText = "Плагины: не загружены";
    private static Task? _initializationTask;
    private static CancellationTokenSource? _initializationCancellation;
    private static bool _shuttingDown;

    public static event Action<string>? StatusChanged;

    public static string PluginDirectory
    {
        get
        {
            var testMode = Environment.GetEnvironmentVariable("AETHER_TEST_MODE");
            var testDirectory = Environment.GetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY");
            var appRoot = string.Equals(testMode, "1", StringComparison.Ordinal)
                          && !string.IsNullOrWhiteSpace(testDirectory)
                ? Path.GetFullPath(testDirectory)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aether");
            var root = Path.Combine(appRoot, "Plugins");
            Directory.CreateDirectory(root);
            return root;
        }
    }

    public static string StatusText
    {
        get { lock (Gate) return _statusText ?? "Плагины: не загружены"; }
        private set
        {
            lock (Gate) _statusText = value;
            try { StatusChanged?.Invoke(value); } catch { /* UI listeners must not break host */ }
        }
    }

    /// <summary>Returns valid and invalid plugin folders so the UI can explain rejected entries.</summary>
    public static IReadOnlyList<PluginInfo> GetCatalog() => BuildCatalog(validPlugins: null, cancellationToken: CancellationToken.None);

    /// <summary>Builds the plugin catalogue away from the caller (normally the WPF dispatcher).</summary>
    public static Task<IReadOnlyList<PluginInfo>> GetCatalogAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<PluginInfo>>(
            () => BuildCatalog(validPlugins: null, cancellationToken: cancellationToken), cancellationToken);
    }

    public static IReadOnlyList<PluginInfo> DiscoveredPlugins => GetCatalog();

    /// <summary>Starts plugin discovery and initialization without blocking the WPF dispatcher.</summary>
    public static Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (Gate)
        {
            if (_shuttingDown) return Task.CompletedTask;
            if (_initializationTask is not null) return _initializationTask;

            _initializationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var initializationToken = _initializationCancellation.Token;
            // Publish the shared Task before the worker can raise status events or finish.
            _initializationTask = Task.Run(() => InitializeCoreAsync(initializationToken));
            return _initializationTask;
        }
    }

    private static async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            // This method itself runs on a worker; no catalog filesystem work is performed
            // on the WPF dispatcher.
            cancellationToken.ThrowIfCancellationRequested();
            var discovered = DiscoverInternal(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var enabled = discovered.Where(d => d.Manifest.Enabled).ToList();
            if (enabled.Count == 0)
            {
                StatusText = "Плагины: нет включённых допустимых плагинов";
                return;
            }

            var loaded = 0;
            var failed = 0;
            var initializationClock = Stopwatch.StartNew();
            for (var index = 0; index < enabled.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = enabled[index];
                var remainingBudget = TotalPluginInitializationBudget - initializationClock.Elapsed;
                if (remainingBudget <= TimeSpan.Zero)
                {
                    failed += enabled.Count - index;
                    LogService.Warn($"Plugin initialization budget exhausted; skipped {enabled.Count - index} remaining enabled plugin(s).");
                    break;
                }

                try
                {
                    await LoadAndInitializeAsync(entry,
                        remainingBudget < PluginInitializationTimeout ? remainingBudget : PluginInitializationTimeout,
                        cancellationToken).ConfigureAwait(false);
                    loaded++;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    failed++;
                    LogService.Error($"Plugin load failed: {entry.Manifest.Id}", ex);
                }
            }

            StatusText = failed == 0
                ? $"Плагины: загружено {loaded}"
                : $"Плагины: загружено {loaded}, ошибок/пропусков {failed}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            StatusText = "Плагины: инициализация отменена";
        }
        catch (Exception ex)
        {
            LogService.Error("PluginManager.InitializeAsync failed", ex);
            StatusText = "Плагины: ошибка инициализации";
        }
        finally
        {
            lock (Gate)
            {
                _initializationCancellation?.Dispose();
                _initializationCancellation = null;
            }
        }
    }

    public static async Task ShutdownAllAsync(CancellationToken cancellationToken = default)
    {
        Task? initializationTask;
        CancellationTokenSource? initializationCancellation;
        lock (Gate)
        {
            _shuttingDown = true;
            initializationTask = _initializationTask;
            initializationCancellation = _initializationCancellation;
        }

        try { initializationCancellation?.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { LogService.Warn("Plugin initialization cancellation callback failed: " + ex.Message); }
        var shutdownClock = Stopwatch.StartNew();
        var totalShutdownBudget = TimeSpan.FromSeconds(8);
        if (initializationTask is not null)
        {
            try
            {
                await initializationTask.WaitAsync(totalShutdownBudget, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                LogService.Warn("Plugin initialization did not stop within the shutdown budget; unfinished plugin tasks retain their load contexts until completion.");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn("Plugin initialization ended during shutdown: " + ex.Message);
            }
        }

        List<LoadedPlugin> snapshot;
        lock (Gate)
        {
            snapshot = Loaded.ToList();
            Loaded.Clear();
        }

        for (var index = 0; index < snapshot.Count; index++)
        {
            var item = snapshot[index];
            if (cancellationToken.IsCancellationRequested)
            {
                foreach (var pending in snapshot.Skip(index))
                    StartLateShutdown(pending);
                throw new OperationCanceledException(cancellationToken);
            }

            var remaining = totalShutdownBudget - shutdownClock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                LogService.Warn($"Plugin shutdown budget exhausted before ({item.Info.Id}); its load context remains rooted until shutdown completes.");
                StartLateShutdown(item);
                continue;
            }

            using var shutdownCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            shutdownCancellation.CancelAfter(remaining);
            Task? shutdownTask = null;
            var shutdownSucceeded = false;
            try
            {
                // Invoke plugin code on a worker: an implementation may block synchronously
                // before returning its Task, so calling ShutdownAsync directly would bypass WaitAsync.
                shutdownTask = Task.Run(async () =>
                {
                    var operation = item.Instance.ShutdownAsync(shutdownCancellation.Token)
                                    ?? throw new InvalidOperationException("Plugin ShutdownAsync returned null.");
                    await operation.ConfigureAwait(false);
                });
                await shutdownTask.WaitAsync(remaining, cancellationToken).ConfigureAwait(false);
                shutdownSucceeded = true;
            }
            catch (TimeoutException)
            {
                shutdownCancellation.Cancel();
                LogService.Warn($"Plugin shutdown timed out ({item.Info.Id}); its load context will remain rooted until plugin code completes.");
                if (shutdownTask is not null) _ = ObserveLateShutdownAsync(item, shutdownTask);
                else try { item.LoadContext?.Unload(); } catch { }
                continue;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                shutdownCancellation.Cancel();
                if (shutdownTask is not null) _ = ObserveLateShutdownAsync(item, shutdownTask);
                else try { item.LoadContext?.Unload(); } catch { }
                foreach (var pending in snapshot.SkipWhile(candidate => !ReferenceEquals(candidate, item)).Skip(1))
                    StartLateShutdown(pending);
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Plugin shutdown error ({item.Info.Id}): {ex.Message}");
            }

            try
            {
                if (shutdownSucceeded) item.Context.LogInfo("Shutdown completed.");
                else item.Context.LogWarn("Shutdown failed; plugin load context is being unloaded after the task ended.");
            }
            catch { }
            try { item.LoadContext?.Unload(); } catch { }
        }

        List<LoadedWorkerPlugin> workerSnapshot;
        lock (Gate)
        {
            workerSnapshot = LoadedWorkers.ToList();
            LoadedWorkers.Clear();
        }

        foreach (var worker in workerSnapshot)
        {
            var remaining = totalShutdownBudget - shutdownClock.Elapsed;
            try
            {
                await worker.Session.StopAsync(remaining, cancellationToken).ConfigureAwait(false);
                LogService.Info($"Isolated plugin worker stopped: {worker.Info.Id}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                worker.Session.Dispose();
                foreach (var pending in workerSnapshot.SkipWhile(item => !ReferenceEquals(item, worker)).Skip(1))
                    pending.Session.Dispose();
                throw;
            }
            catch (Exception ex)
            {
                LogService.Warn($"Isolated plugin worker shutdown failed ({worker.Info.Id}): {ex.Message}");
                worker.Session.Dispose();
            }
        }

        StatusText = "Плагины: остановлены";
    }

    public static void SetEnabled(string pluginId, bool enabled)
    {
        _ = SetEnabledCore(pluginId, enabled, CancellationToken.None);
    }

    /// <summary>Updates the manifest off the WPF dispatcher and supports cancellation before commit.</summary>
    public static Task<bool> SetEnabledAsync(
        string pluginId, bool enabled, CancellationToken cancellationToken = default)
    {
        return Task.Run(() => SetEnabledCore(pluginId, enabled, cancellationToken), cancellationToken);
    }

    private static bool SetEnabledCore(string pluginId, bool enabled, CancellationToken cancellationToken)
    {
        var normalizedId = pluginId?.Trim();
        if (!IsValidPluginId(normalizedId))
        {
            LogService.Warn("Rejected plugin toggle because the supplied plugin ID is invalid.");
            return false;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selected = BuildCatalog(validPlugins: null, cancellationToken: cancellationToken)
                .FirstOrDefault(item => string.Equals(item.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
            if (selected is null || !selected.CanToggle || string.IsNullOrWhiteSpace(selected.Folder))
            {
                LogService.Warn($"Plugin toggle rejected for '{normalizedId}': manifest or assembly validation failed.");
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!TryReadManifest(selected.Folder, out var manifest, out var failureReason, cancellationToken) || manifest is null)
            {
                LogService.Warn($"Plugin toggle rejected for '{normalizedId}': {failureReason}");
                return false;
            }

            manifest.Enabled = enabled;
            var updated = JsonSerializer.Serialize(manifest, JsonOptions);
            var manifestPath = Path.Combine(selected.Folder, "plugin.json");
            var temporaryPath = Path.Combine(selected.Folder, ".plugin.json." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bytes = new UTF8Encoding(false, true).GetBytes(updated);
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(flushToDisk: true);
                }

                // Cancellation is honored before the atomic replacement; once commit starts,
                // finish the rename so callers never observe an intentionally half-written manifest.
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporaryPath, manifestPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); } catch { }
            }

            LogService.Info($"Plugin {normalizedId} enabled={enabled}");
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            LogService.Error($"Failed to update plugin enabled flag: {normalizedId}", ex);
            return false;
        }
    }

    public static void RefreshStatusFromDisk(IReadOnlyList<PluginInfo>? catalogSnapshot = null)
    {
        try
        {
            // Callers that already rendered a catalogue can reuse the same snapshot and
            // avoid repeating native directory enumeration/manifest reads.
            var discovered = catalogSnapshot ?? GetCatalog();
            var validEnabled = discovered.Count(d => d.CanToggle && d.Enabled);
            var rejected = discovered.Count(d => !d.CanToggle);
            var active = 0;
            lock (Gate) active = Loaded.Count + LoadedWorkers.Count(worker => worker.Session.IsAlive);
            StatusText = discovered.Count == 0
                ? "Плагины: каталог пуст"
                : $"Плагины: {discovered.Count} найдено, {validEnabled} включено, {active} активно, {rejected} отклонено";
        }
        catch (Exception ex)
        {
            LogService.Warn("RefreshStatusFromDisk: " + ex.Message);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static List<DiscoveredPlugin> DiscoverInternal(CancellationToken cancellationToken)
    {
        var valid = new List<DiscoveredPlugin>();
        _ = BuildCatalog(valid, cancellationToken);
        return valid;
    }

    private static List<PluginInfo> BuildCatalog(
        List<DiscoveredPlugin>? validPlugins, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new List<PluginInfo>();
        string root;
        try
        {
            root = PluginDirectory;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            LogService.Warn("Plugin catalog root is unavailable: " + ex.GetType().Name);
            return result;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
                root, MaxPluginFolders, cancellationToken,
                out var entries, out var skippedEntries, out var enumerationFailure)
            || entries is null)
        {
            if (!string.IsNullOrWhiteSpace(enumerationFailure))
                LogService.Warn("Plugin directory could not be enumerated through guarded handles: " + enumerationFailure);
            return result;
        }

        if (skippedEntries > 0)
            LogService.Warn($"Plugin catalog skipped {skippedEntries} unsafe or unavailable directory entries.");

        foreach (var entry in entries.Where(item => item.IsDirectory)
                     .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folderName = entry.Name;
            var folder = Path.Combine(root, folderName);
            var info = new PluginInfo
            {
                Id = folderName,
                Name = folderName,
                Folder = folder,
                CanToggle = false,
                Status = "Ошибка манифеста: проверка не пройдена"
            };

            if (!IsValidPluginId(folderName))
            {
                info.Status = "Ошибка манифеста: недопустимый ID плагина";
                result.Add(info);
                continue;
            }

            if (!TryReadManifest(folder, out var manifest, out var manifestFailure, cancellationToken) || manifest is null)
            {
                info.Status = "Ошибка манифеста: " + (manifestFailure ?? "не удалось прочитать plugin.json");
                result.Add(info);
                continue;
            }

            if (!string.Equals(manifest.Id, folderName, StringComparison.OrdinalIgnoreCase)
                || !IsValidPluginId(manifest.Id))
            {
                info.Status = "Ошибка манифеста: ID не совпадает с именем папки";
                result.Add(info);
                continue;
            }

            if (!IsValidManifestText(manifest.Name, 128, allowEmpty: true)
                || !IsValidManifestText(manifest.Version, 64, allowEmpty: false)
                || !IsValidManifestText(manifest.EntryType, 256, allowEmpty: false))
            {
                info.Status = "Ошибка манифеста: превышена длина или обнаружены управляющие символы";
                result.Add(info);
                continue;
            }

            if (!IsValidExecutionMode(manifest.ExecutionMode))
            {
                info.Status = "Ошибка манифеста: executionMode должен быть inProcess или isolated";
                result.Add(info);
                continue;
            }

            info.Name = string.IsNullOrWhiteSpace(manifest.Name) ? folderName : manifest.Name.Trim();
            info.Version = manifest.Version;
            info.Enabled = manifest.Enabled;
            info.EntryType = manifest.EntryType;
            info.ExecutionMode = manifest.ExecutionMode;

            if (!TryResolveAssemblyPath(folder, manifest.EntryAssembly, out var assemblyPath, out var relativeAssemblyPath, out var pathFailure))
            {
                info.Status = "Ошибка манифеста: " + pathFailure;
                result.Add(info);
                continue;
            }

            if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                    folder, relativeAssemblyPath, out var assemblyHandle, out var assemblyLength, out var assemblyFailure)
                || assemblyHandle is null)
            {
                info.Status = "Ошибка манифеста: сборка недоступна через guarded handle: " + assemblyFailure;
                result.Add(info);
                continue;
            }

            using (assemblyHandle)
            {
                if (assemblyLength <= 0 || assemblyLength > MaxPluginAssemblyBytes)
                {
                    info.Status = "Ошибка манифеста: размер сборки вне допустимого диапазона";
                    result.Add(info);
                    continue;
                }
            }

            info.AssemblyPath = assemblyPath;
            info.CanToggle = true;
            info.Status = "Проверен; выполнение разрешено только для доверенных локальных плагинов";
            result.Add(info);
            validPlugins?.Add(new DiscoveredPlugin
            {
                Folder = folder,
                Manifest = manifest,
                Info = info
            });
        }

        return result;
    }

    private static bool TryReadManifest(
        string pluginFolder, out PluginManifest? manifest, out string? failureReason,
        CancellationToken cancellationToken = default)
    {
        manifest = null;
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (!WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                pluginFolder, "plugin.json", MaxManifestBytes,
                out var stream, out var fileLength, out failureReason)
            || stream is null)
            return false;

        using (stream)
        {
            if (fileLength <= 0 || fileLength > MaxManifestBytes)
            {
                failureReason = "размер plugin.json пуст или превышает 32 KiB";
                return false;
            }

            try
            {
                using var reader = new StreamReader(stream, new UTF8Encoding(false, true),
                    detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: false);
                var json = reader.ReadToEnd();
                cancellationToken.ThrowIfCancellationRequested();
                if (json.Length > 0 && json[0] == '\uFEFF') json = json[1..]; // Accept UTF-8 BOM, never switch encodings.
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    failureReason = "корневое значение JSON должно быть объектом";
                    return false;
                }

                var propertyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (!propertyNames.Add(property.Name))
                    {
                        failureReason = "JSON содержит повторяющееся поле " + property.Name;
                        return false;
                    }
                }

                manifest = JsonSerializer.Deserialize<PluginManifest>(document.RootElement.GetRawText(), JsonOptions);
                if (manifest is null)
                {
                    failureReason = "JSON не содержит манифест плагина";
                    return false;
                }
                return true;
            }
            catch (Exception ex) when (ex is JsonException or IOException or ArgumentException)
            {
                failureReason = "JSON повреждён (" + ex.GetType().Name + ")";
                return false;
            }
        }
    }

    private static bool TryResolveAssemblyPath(
        string pluginFolder,
        string? configuredPath,
        out string assemblyPath,
        out string relativeAssemblyPath,
        out string failureReason)
    {
        assemblyPath = string.Empty;
        relativeAssemblyPath = string.Empty;
        failureReason = "путь сборки не задан";
        if (string.IsNullOrWhiteSpace(configuredPath)) return false;

        var candidate = configuredPath.Trim();
        if (candidate.Length > 512 || Path.IsPathFullyQualified(candidate) || Path.IsPathRooted(candidate)
            || candidate.Contains(':') || candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || candidate.Any(char.IsControl))
        {
            failureReason = "путь сборки должен быть относительным и ограниченным";
            return false;
        }

        var components = candidate.Split(new[] { '/', '\\' }, StringSplitOptions.None);
        if (components.Length == 0 || components.Any(part => string.IsNullOrWhiteSpace(part) || part == "." || part == ".."))
        {
            failureReason = "путь сборки содержит пустой, текущий или родительский компонент";
            return false;
        }
        if (!Path.GetExtension(candidate).Equals(".dll", StringComparison.OrdinalIgnoreCase))
        {
            failureReason = "входная сборка должна иметь расширение .dll";
            return false;
        }

        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pluginFolder));
            var full = Path.GetFullPath(Path.Combine(root, candidate));
            var prefix = root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                failureReason = "путь сборки выходит за пределы папки плагина";
                return false;
            }

            assemblyPath = full;
            relativeAssemblyPath = string.Join(Path.DirectorySeparatorChar.ToString(), components);
            failureReason = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            failureReason = "путь сборки некорректен (" + ex.GetType().Name + ")";
            return false;
        }
    }

    private static bool IsValidPluginId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        var id = value.Trim();
        if (id.Length > MaxPluginIdLength || id is "." or ".." || id.Contains("..", StringComparison.Ordinal))
            return false;
        return id.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')
                            || (ch >= '0' && ch <= '9') || ch is '.' or '-' or '_');
    }

    private static bool IsValidManifestText(string? value, int maximumLength, bool allowEmpty)
    {
        if (value is null) return allowEmpty;
        if ((!allowEmpty && string.IsNullOrWhiteSpace(value)) || value.Length > maximumLength) return false;
        return !value.Any(char.IsControl);
    }

    private static bool IsValidExecutionMode(string? mode) =>
        string.Equals(mode, "inProcess", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, "isolated", StringComparison.OrdinalIgnoreCase);


    private static async Task LoadAndInitializeAsync(DiscoveredPlugin entry, TimeSpan initializationTimeout, CancellationToken cancellationToken)
    {
        if (string.Equals(entry.Manifest.ExecutionMode, "isolated", StringComparison.OrdinalIgnoreCase))
        {
            var dataDirectory = Path.Combine(GetAppDataRoot(), "PluginData", entry.Manifest.Id);
            var worker = await OutOfProcessPluginSession.StartAsync(
                entry.Manifest.Id,
                entry.Folder,
                entry.Manifest.EntryAssembly,
                entry.Manifest.EntryType,
                dataDirectory,
                initializationTimeout,
                cancellationToken).ConfigureAwait(false);

            var accepted = false;
            lock (Gate)
            {
                if (!_shuttingDown && !cancellationToken.IsCancellationRequested)
                {
                    LoadedWorkers.Add(new LoadedWorkerPlugin { Info = entry.Info, Session = worker });
                    accepted = true;
                }
            }

            if (!accepted)
            {
                await worker.StopAsync(TimeSpan.FromSeconds(2), CancellationToken.None).ConfigureAwait(false);
                throw new OperationCanceledException("Plugin host is shutting down.", cancellationToken);
            }

            LogService.Info($"Isolated plugin worker started: {entry.Manifest.Id}");
            return;
        }

        if (!string.Equals(entry.Manifest.ExecutionMode, "inProcess", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Plugin execution mode is not supported.");

        var pluginLifecycleClock = Stopwatch.StartNew();
        var assemblyPath = entry.Info.AssemblyPath;
        if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                entry.Folder, entry.Manifest.EntryAssembly,
                out var assemblyLease, out var assemblyLength, out var leaseFailure)
            || assemblyLease is null)
            throw new FileNotFoundException("Plugin assembly failed guarded handle validation: " + leaseFailure, assemblyPath);

        if (assemblyLength <= 0 || assemblyLength > MaxPluginAssemblyBytes)
        {
            assemblyLease.Dispose();
            throw new InvalidDataException("Plugin assembly size is outside the configured limit.");
        }

        AssemblyLoadContext? loadContext = null;
        IAetherPlugin? instance = null;
        AetherPluginContext? context = null;
        try
        {
            using (assemblyLease)
            {
                var pluginLoadContext = new AssemblyLoadContext($"AetherPlugin_{entry.Manifest.Id}_{Guid.NewGuid():N}", isCollectible: true);
                loadContext = pluginLoadContext;
                var resolver = new AssemblyDependencyResolver(assemblyPath);
                pluginLoadContext.Resolving += (_, name) =>
                    LoadGuardedPluginDependency(pluginLoadContext, resolver, entry.Folder, name);

                var assembly = pluginLoadContext.LoadFromAssemblyPath(assemblyPath);
                var type = assembly.GetType(entry.Manifest.EntryType, throwOnError: false)
                           ?? assembly.GetTypes().FirstOrDefault(t =>
                               t.FullName == entry.Manifest.EntryType || t.Name == entry.Manifest.EntryType);
                if (type is null || !typeof(IAetherPlugin).IsAssignableFrom(type)
                    || type.IsAbstract || type.ContainsGenericParameters)
                    throw new InvalidOperationException($"Entry type is not a concrete IAetherPlugin: {entry.Manifest.EntryType}");

                var constructor = type.GetConstructor(Type.EmptyTypes);
                if (constructor is null || !constructor.IsPublic)
                    throw new InvalidOperationException("Plugin entry type must have a public parameterless constructor.");

                // Constructors and Id getters are plugin code too. Execute them away from
                // the WPF caller and include them in the same per-plugin lifecycle budget.
                var remainingForConstruction = initializationTimeout - pluginLifecycleClock.Elapsed;
                if (remainingForConstruction <= TimeSpan.Zero)
                    throw new TimeoutException($"Plugin lifecycle budget expired before construction ({entry.Manifest.Id}).");

                var constructionTask = Task.Run(() =>
                {
                    var created = Activator.CreateInstance(type) as IAetherPlugin
                                  ?? throw new InvalidOperationException("Failed to create plugin instance");
                    return (Instance: created, Id: created.Id);
                });

                (IAetherPlugin Instance, string Id) constructed;
                try
                {
                    constructed = await constructionTask.WaitAsync(remainingForConstruction, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
                {
                    LogService.Warn($"Plugin constructor did not finish within its lifecycle budget or was cancelled ({entry.Manifest.Id}); its load context remains rooted until construction returns.");
                    _ = ObserveLateConstructionAsync(constructionTask.ContinueWith(
                        completed => completed.GetAwaiter().GetResult().Instance,
                        CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default),
                        pluginLoadContext, entry.Manifest.Id);
                    loadContext = null;
                    throw;
                }

                instance = constructed.Instance;
                if (!string.Equals(constructed.Id, entry.Manifest.Id, StringComparison.OrdinalIgnoreCase))
                {
                    _ = ObserveLateConstructionAsync(Task.FromResult(instance!), pluginLoadContext, entry.Manifest.Id);
                    loadContext = null;
                    throw new InvalidOperationException($"Plugin Id mismatch: instance={constructed.Id}, manifest={entry.Manifest.Id}");
                }

                var appDataRoot = GetAppDataRoot();
                var dataDirectory = Path.Combine(appDataRoot, "PluginData", entry.Manifest.Id);
                context = new AetherPluginContext(entry.Manifest.Id, dataDirectory);
            }

            var remainingForInitialization = initializationTimeout - pluginLifecycleClock.Elapsed;
            if (remainingForInitialization <= TimeSpan.Zero)
            {
                _ = ObserveLateConstructionAsync(Task.FromResult(instance!), loadContext!, entry.Manifest.Id);
                loadContext = null;
                throw new TimeoutException($"Plugin lifecycle budget expired before InitializeAsync ({entry.Manifest.Id}).");
            }

            using var initializationCancellation = new CancellationTokenSource();
            // Async methods can still block synchronously before returning a Task. Run the
            // invocation itself off-thread so the timeout covers both invocation and awaits.
            var initializationTask = Task.Run(async () =>
            {
                var operation = instance!.InitializeAsync(context!, initializationCancellation.Token)
                                ?? throw new InvalidOperationException("Plugin InitializeAsync returned null.");
                await operation.ConfigureAwait(false);
            });
            try
            {
                await initializationTask.WaitAsync(remainingForInitialization, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                initializationCancellation.Cancel();
                LogService.Warn($"Plugin initialization timed out ({entry.Manifest.Id}) after {initializationTimeout.TotalSeconds:0.#} seconds; waiting for the plugin task before unloading its context.");
                _ = ObserveLateInitializationAsync(initializationTask, instance!, loadContext!, entry.Manifest.Id);
                loadContext = null;
                throw new TimeoutException($"Plugin lifecycle exceeded its remaining {initializationTimeout.TotalSeconds:0.#}-second budget.");
            }
            catch
            {
                initializationCancellation.Cancel();
                _ = ObserveLateInitializationAsync(initializationTask, instance!, loadContext!, entry.Manifest.Id);
                loadContext = null;
                throw;
            }

            lock (Gate)
            {
                if (!_shuttingDown && !cancellationToken.IsCancellationRequested)
                {
                    Loaded.Add(new LoadedPlugin
                    {
                        Info = entry.Info,
                        Instance = instance!,
                        Context = context!,
                        LoadContext = loadContext
                    });
                }
                else
                {
                    _ = ObserveLateConstructionAsync(Task.FromResult(instance!), loadContext!, entry.Manifest.Id);
                    loadContext = null;
                    throw new OperationCanceledException("Plugin host is shutting down.", cancellationToken);
                }
            }
            context!.LogInfo($"Loaded v{entry.Manifest.Version}");
            loadContext = null; // ownership transferred to Loaded
        }
        finally
        {
            try { loadContext?.Unload(); } catch { }
        }
    }

    private static Assembly? LoadGuardedPluginDependency(
        AssemblyLoadContext loadContext,
        AssemblyDependencyResolver resolver,
        string pluginFolder,
        AssemblyName assemblyName)
    {
        // Reuse already-loaded host/framework assemblies to preserve type identity
        // (especially IAetherPlugin) instead of loading a private duplicate.
        var hostAssembly = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(loaded =>
            AssemblyName.ReferenceMatchesDefinition(assemblyName, loaded.GetName()));
        if (hostAssembly is not null)
            return hostAssembly;

        var resolvedPath = resolver.ResolveAssemblyToPath(assemblyName);
        if (resolvedPath is null)
            return null;

        string relativePath;
        try
        {
            var root = Path.GetFullPath(pluginFolder);
            var fullPath = Path.GetFullPath(resolvedPath);
            relativePath = Path.GetRelativePath(root, fullPath);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            throw new FileLoadException("Plugin dependency path could not be normalized safely.", resolvedPath, ex);
        }

        if (!TryResolveAssemblyPath(pluginFolder, relativePath, out var assemblyPath,
                out var guardedRelativePath, out var failureReason))
            throw new FileLoadException("Plugin dependency was rejected: " + failureReason, resolvedPath);

        if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                pluginFolder, guardedRelativePath, out var dependencyLease,
                out var dependencyLength, out var leaseFailure) || dependencyLease is null)
            throw new FileLoadException("Plugin dependency failed guarded handle validation: " + leaseFailure, assemblyPath);

        using (dependencyLease)
        {
            if (dependencyLength <= 0 || dependencyLength > MaxPluginAssemblyBytes)
                throw new FileLoadException("Plugin dependency size is outside the configured limit.", assemblyPath);

            return loadContext.LoadFromAssemblyPath(assemblyPath);
        }
    }

    private static async Task ObserveLateConstructionAsync(
        Task<IAetherPlugin> constructionTask, AssemblyLoadContext loadContext, string pluginId)
    {
        try
        {
            var instance = await constructionTask.ConfigureAwait(false);
            // Best-effort cleanup: construction completed after the host timed out, so the
            // plugin was never initialized. ShutdownAsync may still release constructor resources.
            try
            {
                await Task.Run(async () =>
                {
                    var cleanup = instance.ShutdownAsync(CancellationToken.None)
                                  ?? throw new InvalidOperationException("Plugin ShutdownAsync returned null.");
                    await cleanup.ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { LogService.Warn($"Late plugin constructor cleanup failed ({pluginId}): {ex.Message}"); }
        }
        catch (Exception ex)
        {
            LogService.Warn($"Late plugin constructor failed ({pluginId}): {ex.Message}");
        }
        finally
        {
            try { loadContext.Unload(); } catch { }
        }
    }

    private static async Task ObserveLateInitializationAsync(
        Task initializationTask, IAetherPlugin instance, AssemblyLoadContext loadContext, string pluginId)
    {
        try
        {
            try { await initializationTask.ConfigureAwait(false); }
            catch (Exception ex) { LogService.Warn($"Late plugin initialization failed ({pluginId}): {ex.Message}"); }

            try
            {
                await Task.Run(async () =>
                {
                    var cleanup = instance.ShutdownAsync(CancellationToken.None)
                                  ?? throw new InvalidOperationException("Plugin ShutdownAsync returned null.");
                    await cleanup.ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            catch (Exception ex) { LogService.Warn($"Late plugin cleanup failed ({pluginId}): {ex.Message}"); }
        }
        finally
        {
            try { loadContext.Unload(); } catch { }
        }
    }

    private static void StartLateShutdown(LoadedPlugin item)
    {
        try
        {
            // Do not invoke arbitrary plugin code on the caller's shutdown thread.
            var task = Task.Run(async () =>
            {
                var operation = item.Instance.ShutdownAsync(CancellationToken.None)
                                ?? throw new InvalidOperationException("Plugin ShutdownAsync returned null.");
                await operation.ConfigureAwait(false);
            });
            _ = ObserveLateShutdownAsync(item, task);
        }
        catch (Exception ex)
        {
            LogService.Warn($"Could not schedule deferred plugin shutdown ({item.Info.Id}): {ex.Message}");
            try { item.LoadContext?.Unload(); } catch { }
        }
    }

    private static async Task ObserveLateShutdownAsync(LoadedPlugin item, Task shutdownTask)
    {
        var succeeded = false;
        try
        {
            await shutdownTask.ConfigureAwait(false);
            succeeded = true;
        }
        catch (Exception ex) { LogService.Warn($"Late plugin shutdown failed ({item.Info.Id}): {ex.Message}"); }
        finally
        {
            try
            {
                if (succeeded) item.Context.LogInfo("Late shutdown completed.");
                else item.Context.LogWarn("Late shutdown ended with an error.");
            }
            catch { }
            try { item.LoadContext?.Unload(); } catch { }
        }
    }

    private static string GetAppDataRoot()
    {
        var testMode = Environment.GetEnvironmentVariable("AETHER_TEST_MODE");
        var testDirectory = Environment.GetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY");
        if (string.Equals(testMode, "1", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(testDirectory))
            return Path.GetFullPath(testDirectory);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aether");
    }

    private sealed class DiscoveredPlugin
    {
        public string Folder { get; set; } = "";
        public PluginManifest Manifest { get; set; } = new();
        public PluginInfo Info { get; set; } = new();
    }

    private sealed class LoadedPlugin
    {
        public PluginInfo Info { get; set; } = new();
        public IAetherPlugin Instance { get; set; } = null!;
        public AetherPluginContext Context { get; set; } = null!;
        public AssemblyLoadContext? LoadContext { get; set; }
    }

    private sealed class LoadedWorkerPlugin
    {
        public PluginInfo Info { get; set; } = new();
        public OutOfProcessPluginSession Session { get; set; } = null!;
    }
}

/// <summary>Public view of a valid or rejected plugin candidate for the UI and diagnostics.</summary>
public sealed class PluginInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public bool Enabled { get; set; }
    public bool CanToggle { get; set; }
    public string Status { get; set; } = "";
    public string AssemblyPath { get; set; } = "";
    public string EntryType { get; set; } = "";
    public string ExecutionMode { get; set; } = "inProcess";
    public string Folder { get; set; } = "";
}
