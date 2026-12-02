using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aether.Launcher;
using Aether.Services;

namespace Aether.Plugins;

/// <summary>
/// Framed, bounded JSON protocol shared by the host and the opt-in plugin worker.
/// The pipe is local-only, current-user-only and authenticated with a per-launch random token.
/// The worker starts with a Windows restricted primary token (LUA and maximum privileges disabled).
/// This reduces privileges but is not an AppContainer or a complete filesystem/network sandbox.
/// </summary>
internal static class PluginWorkerProtocol
{
    internal const int MaximumFrameBytes = 64 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        MaxDepth = 8
    };

    internal static async Task WriteAsync(Stream stream, PluginWorkerMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(message);
        ValidateMessage(message);
        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length == 0 || payload.Length > MaximumFrameBytes)
            throw new InvalidDataException("Plugin worker IPC frame is empty or exceeds 64 KiB.");

        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload.AsMemory(), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<PluginWorkerMessage?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[sizeof(int)];
        var headerBytes = await ReadAtMostAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (headerBytes == 0) return null;
        if (headerBytes != header.Length)
            throw new EndOfStreamException("Plugin worker IPC frame header was truncated.");

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaximumFrameBytes)
            throw new InvalidDataException("Plugin worker IPC frame length is invalid.");

        var payload = new byte[length];
        var payloadBytes = await ReadAtMostAsync(stream, payload, cancellationToken).ConfigureAwait(false);
        if (payloadBytes != payload.Length)
            throw new EndOfStreamException("Plugin worker IPC frame payload was truncated.");

        var message = JsonSerializer.Deserialize<PluginWorkerMessage>(payload, JsonOptions);
        if (message is null)
            throw new InvalidDataException("Plugin worker IPC message is invalid.");
        ValidateMessage(message);
        return message;
    }

    private static void ValidateMessage(PluginWorkerMessage message)
    {
        if (message.ProtocolVersion != 1 || string.IsNullOrWhiteSpace(message.Kind) || message.Kind.Length > 32)
            throw new InvalidDataException("Plugin worker IPC protocol version or message kind is invalid.");

        static bool Empty(string? value) => string.IsNullOrEmpty(value);
        static bool Bounded(string? value, int maximum) => value is not null && value.Length > 0
            && value.Length <= maximum && !value.Any(char.IsControl);

        var valid = message.Kind switch
        {
            "auth" => Bounded(message.Token, 64) && Empty(message.PluginId) && Empty(message.PluginFolder)
                && Empty(message.EntryAssembly) && Empty(message.EntryType) && Empty(message.DataDirectory) && Empty(message.Error),
            "start" => Empty(message.Token) && Bounded(message.PluginId, 64) && Bounded(message.PluginFolder, 32768)
                && Bounded(message.EntryAssembly, 512) && Bounded(message.EntryType, 256)
                && Bounded(message.DataDirectory, 32768) && Empty(message.Error),
            "ready" or "stop" or "stopped" => Empty(message.Token) && Empty(message.PluginId)
                && Empty(message.PluginFolder) && Empty(message.EntryAssembly) && Empty(message.EntryType)
                && Empty(message.DataDirectory) && Empty(message.Error),
            "failed" => Empty(message.Token) && Empty(message.PluginId) && Empty(message.PluginFolder)
                && Empty(message.EntryAssembly) && Empty(message.EntryType) && Empty(message.DataDirectory)
                && (message.Error is null || message.Error.Length <= 512 && !message.Error.Any(char.IsControl)),
            _ => false
        };

        if (!valid)
            throw new InvalidDataException("Plugin worker IPC message contains unsupported fields or invalid values.");

        if (message.Kind == "auth")
        {
            try
            {
                if (Convert.FromBase64String(message.Token!).Length != 32)
                    throw new InvalidDataException("Plugin worker authentication token has an invalid length.");
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("Plugin worker authentication token is not valid Base64.", ex);
            }
        }
    }

    private static async Task<int> ReadAtMostAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0) break;
            offset += read;
        }
        return offset;
    }
}

internal sealed class PluginWorkerMessage
{
    public int ProtocolVersion { get; set; } = 1;
    public string Kind { get; set; } = string.Empty;
    public string? Token { get; set; }
    public string? PluginId { get; set; }
    public string? PluginFolder { get; set; }
    public string? EntryAssembly { get; set; }
    public string? EntryType { get; set; }
    public string? DataDirectory { get; set; }
    public string? Error { get; set; }
}

/// <summary>Host-side lifetime for one isolated plugin process.</summary>
internal sealed class OutOfProcessPluginSession : IDisposable
{
    private readonly Process _process;
    private readonly NamedPipeServerStream _pipe;
    private readonly PluginWorkerJob _job;
    private int _disposed;
    private int _expectedStop;

    private OutOfProcessPluginSession(Process process, NamedPipeServerStream pipe, PluginWorkerJob job, string pluginId)
    {
        _process = process;
        _pipe = pipe;
        _job = job;
        PluginId = pluginId;
        _process.EnableRaisingEvents = true;
        _process.Exited += OnWorkerExited;
    }

    internal string PluginId { get; }
    internal bool IsAlive
    {
        get
        {
            try { return !_process.HasExited; }
            catch { return false; }
        }
    }

    internal static async Task<OutOfProcessPluginSession> StartAsync(
        string pluginId,
        string pluginFolder,
        string entryAssembly,
        string entryType,
        string dataDirectory,
        TimeSpan startupTimeout,
        CancellationToken cancellationToken)
    {
        if (startupTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(startupTimeout));
        var pipeName = "aether-plugin-" + Guid.NewGuid().ToString("N");
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var pipe = new NamedPipeServerStream(
            pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
        Process? process = null;
        PluginWorkerJob? job = null;

        try
        {
            var processPath = ResolveWorkerExecutablePath();
            if (string.IsNullOrWhiteSpace(processPath))
                throw new InvalidOperationException("The current Aether process path is unavailable; isolated plugins cannot be started.");

            var startInfo = new ProcessStartInfo
            {
                FileName = processPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            PluginWorkerEnvironment.Configure(startInfo, token, dataDirectory);

            // Support both the normal apphost launch and `dotnet Aether.dll` development launch.
            if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var assemblyPath = typeof(PluginManager).Assembly.Location;
                if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
                    throw new InvalidOperationException("Aether assembly location is unavailable for worker launch.");
                startInfo.ArgumentList.Add(assemblyPath);
            }
            startInfo.ArgumentList.Add("--plugin-worker");
            startInfo.ArgumentList.Add(pipeName);

            // The process is created suspended with a restricted primary token. Assign it to the
            // kill-on-close Job Object before resuming the primary thread; there is no unrestricted
            // Process.Start fallback if restricted process creation is unavailable.
            using (var suspendedWorker = PluginWorkerRestrictedTokenLauncher.StartSuspended(startInfo))
            {
                if (!suspendedWorker.IsRestrictedToken)
                    throw new InvalidOperationException("The plugin worker token is not restricted.");
                job = PluginWorkerJob.CreateAndAssign(suspendedWorker.ProcessHandle);
                process = suspendedWorker.Resume();
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(startupTimeout);
            await pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);

            // Bind the authenticated pipe peer to the exact process instance created above.
            // CurrentUserOnly limits the user SID; the PID check additionally prevents another
            // same-user process from racing the worker and authenticating with a stolen pipe name.
            if (!TryGetNamedPipeClientProcessId(pipe, out var clientProcessId)
                || clientProcessId != unchecked((uint)process.Id))
                throw new UnauthorizedAccessException("Plugin worker pipe client is not the process started by Aether.");

            var authentication = await PluginWorkerProtocol.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
            if (authentication is null || authentication.ProtocolVersion != 1
                || !string.Equals(authentication.Kind, "auth", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(authentication.Token)
                || !FixedTimeTokenEquals(token, authentication.Token))
                throw new UnauthorizedAccessException("Plugin worker pipe authentication failed.");

            await PluginWorkerProtocol.WriteAsync(pipe, new PluginWorkerMessage
            {
                Kind = "start",
                ProtocolVersion = 1,
                PluginId = pluginId,
                PluginFolder = pluginFolder,
                EntryAssembly = entryAssembly,
                EntryType = entryType,
                DataDirectory = dataDirectory
            }, timeout.Token).ConfigureAwait(false);

            var response = await PluginWorkerProtocol.ReadAsync(pipe, timeout.Token).ConfigureAwait(false);
            if (response is null || response.ProtocolVersion != 1
                || !string.Equals(response.Kind, "ready", StringComparison.Ordinal))
                throw new InvalidOperationException("Plugin worker failed to initialize: " + BoundError(response?.Error));

            if (process.HasExited)
                throw new InvalidOperationException("Plugin worker exited immediately after initialization.");

            var session = new OutOfProcessPluginSession(process, pipe, job, pluginId);
            job = null;
            process = null;
            return session;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            job?.Dispose();
            pipe.Dispose();
            process?.Dispose();
            throw new TimeoutException($"Isolated plugin '{pluginId}' did not become ready within {startupTimeout.TotalSeconds:0.#} seconds.");
        }
        catch
        {
            TryKill(process);
            job?.Dispose();
            pipe.Dispose();
            process?.Dispose();
            throw;
        }
    }

    internal async Task StopAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _expectedStop, 1);
        try
        {
            if (!_process.HasExited && timeout > TimeSpan.Zero)
            {
                using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                bounded.CancelAfter(timeout);
                try
                {
                    await PluginWorkerProtocol.WriteAsync(_pipe,
                        new PluginWorkerMessage { Kind = "stop" }, bounded.Token).ConfigureAwait(false);
                    await _process.WaitForExitAsync(bounded.Token).ConfigureAwait(false);
                    if (_process.ExitCode != 0)
                        throw new InvalidOperationException($"Isolated plugin '{PluginId}' worker exited with code {_process.ExitCode}.");
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    LogService.Warn($"Isolated plugin '{PluginId}' exceeded its shutdown budget; terminating its worker process tree.");
                    TryKill(_process);
                    throw new TimeoutException($"Isolated plugin '{PluginId}' did not stop within {timeout.TotalSeconds:0.#} seconds.");
                }
                catch (IOException ex)
                {
                    LogService.Warn($"Isolated plugin '{PluginId}' disconnected during shutdown: {ex.Message}");
                    TryKill(_process);
                    throw;
                }
            }
            else if (!_process.HasExited)
            {
                TryKill(_process);
                throw new TimeoutException($"Isolated plugin '{PluginId}' had no remaining shutdown budget.");
            }
            else if (_process.ExitCode != 0)
            {
                throw new InvalidOperationException($"Isolated plugin '{PluginId}' worker exited unexpectedly with code {_process.ExitCode}.");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                TryKill(_process);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            try { _pipe.Dispose(); } catch { }
            try { _process.Dispose(); } catch { }
            try { _job.Dispose(); } catch { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Interlocked.Exchange(ref _expectedStop, 1);
        TryKill(_process);
        try { _pipe.Dispose(); } catch { }
        try { _process.Dispose(); } catch { }
        try { _job.Dispose(); } catch { }
    }

    private void OnWorkerExited(object? sender, EventArgs e)
    {
        if (Volatile.Read(ref _expectedStop) != 0) return;
        try
        {
            LogService.Warn($"Isolated plugin worker exited unexpectedly ({PluginId}, code {_process.ExitCode}).");
        }
        catch { LogService.Warn($"Isolated plugin worker exited unexpectedly ({PluginId})."); }
    }

    private static string? ResolveWorkerExecutablePath()
    {
        var testMode = Environment.GetEnvironmentVariable("AETHER_TEST_MODE");
        if (string.Equals(testMode, "1", StringComparison.Ordinal))
        {
            var configured = Environment.GetEnvironmentVariable("AETHER_PLUGIN_WORKER_EXECUTABLE");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                var candidate = Path.GetFullPath(configured);
                if (!Path.GetFileName(candidate).Equals("Aether.exe", StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(candidate)
                    || !File.Exists(Path.Combine(Path.GetDirectoryName(candidate)!, "Aether.dll")))
                    throw new InvalidOperationException("The test worker executable must be a built Aether.exe beside Aether.dll.");
                return candidate;
            }
        }
        return Environment.ProcessPath;
    }

    private static bool TryGetNamedPipeClientProcessId(NamedPipeServerStream pipe, out uint processId)
    {
        processId = 0;
        try
        {
            return GetNamedPipeClientProcessId(pipe.SafePipeHandle, out processId);
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
        catch (ObjectDisposedException) { return false; }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe,
        out uint clientProcessId);

    private static bool FixedTimeTokenEquals(string expected, string supplied)
    {
        try
        {
            var left = Encoding.ASCII.GetBytes(expected);
            var right = Encoding.ASCII.GetBytes(supplied);
            return left.Length == right.Length && CryptographicOperations.FixedTimeEquals(left, right);
        }
        catch { return false; }
    }

    private static string BoundError(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "no diagnostic was returned";
        var clean = new string(error.Where(ch => !char.IsControl(ch)).Take(512).ToArray());
        return clean.Length == 0 ? "no diagnostic was returned" : clean;
    }

    private static void TryKill(Process? process)
    {
        if (process is null) return;
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch { /* worker cleanup is best effort; host shutdown must continue */ }
    }
}


/// <summary>
/// Builds a minimal environment for the isolated worker. ProcessStartInfo otherwise inherits
/// every host environment variable, which can expose API keys, CI credentials, startup hooks,
/// profiler injection switches and test overrides to third-party plugin code.
/// This is environment hygiene, not a Windows security boundary.
/// </summary>
internal static class PluginWorkerEnvironment
{
    private static readonly string[] OptionalDirectoryVariables =
    {
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "PROGRAMDATA",
        "PROGRAMFILES",
        "PROGRAMFILES(X86)",
        "COMMONPROGRAMFILES",
        "COMMONPROGRAMFILES(X86)",
        "PUBLIC"
    };

    private static readonly string[] DotNetRootVariables =
    {
        "DOTNET_ROOT",
        "DOTNET_ROOT_X64",
        "DOTNET_ROOT_X86",
        "DOTNET_ROOT_ARM64"
    };

    internal static void Configure(ProcessStartInfo startInfo, string token, string pluginDataDirectory)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (string.IsNullOrWhiteSpace(token) || token.Length > 128)
            throw new ArgumentException("The worker capability token is invalid.", nameof(token));
        if (string.IsNullOrWhiteSpace(pluginDataDirectory) || !Path.IsPathFullyQualified(pluginDataDirectory))
            throw new ArgumentException("The plugin data directory must be an absolute path.", nameof(pluginDataDirectory));

        var dataRoot = Path.GetFullPath(pluginDataDirectory);
        EnsureOrdinaryDirectory(dataRoot);
        var workerDirectory = Path.Combine(dataRoot, ".worker-temp");
        EnsureOrdinaryDirectory(workerDirectory);

        var windowsRoot = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!IsAbsoluteExistingDirectory(windowsRoot))
            windowsRoot = Environment.GetEnvironmentVariable("SystemRoot") ?? string.Empty;
        if (!IsAbsoluteExistingDirectory(windowsRoot))
            throw new InvalidOperationException("The Windows system directory could not be resolved safely.");

        windowsRoot = Path.GetFullPath(windowsRoot);
        var system32 = Path.Combine(windowsRoot, "System32");
        if (!Directory.Exists(system32))
            throw new DirectoryNotFoundException("The Windows System32 directory is unavailable.");

        // Replace, rather than extend, the inherited environment. This intentionally drops
        // DOTNET_STARTUP_HOOKS, COR_*/CORECLR_*/COMPLUS_* profiler variables, arbitrary PATH entries,
        // host secrets and test-only overrides in normal launches.
        var environment = startInfo.Environment;
        environment.Clear();
        environment["SystemRoot"] = windowsRoot;
        environment["WINDIR"] = windowsRoot;
        environment["SystemDrive"] = Path.GetPathRoot(windowsRoot)?.TrimEnd(Path.DirectorySeparatorChar) ?? string.Empty;
        environment["OS"] = "Windows_NT";
        environment["PATH"] = system32 + Path.PathSeparator + windowsRoot;
        environment["PATHEXT"] = ".COM;.EXE;.BAT;.CMD";
        environment["COMSPEC"] = Path.Combine(system32, "cmd.exe");
        environment["TEMP"] = workerDirectory;
        environment["TMP"] = workerDirectory;
        environment["USERNAME"] = Environment.UserName;

        foreach (var name in OptionalDirectoryVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (IsAbsoluteExistingDirectory(value))
                environment[name] = Path.GetFullPath(value!);
        }

        // Preserve only runtime installation roots needed when the host was started with a
        // non-default .NET installation. Do not copy hostfxr startup hooks or additional deps.
        foreach (var name in DotNetRootVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (IsAbsoluteExistingDirectory(value))
                environment[name] = Path.GetFullPath(value!);
        }

        CopyAllowedScalar("DOTNET_ROLL_FORWARD", environment, "Disable", "LatestPatch", "Minor", "Major", "LatestMinor");
        CopyAllowedScalar("DOTNET_ROLL_FORWARD_TO_PRERELEASE", environment, "0", "1", "true", "false");
        CopyAllowedScalar("DOTNET_MULTILEVEL_LOOKUP", environment, "0", "1");

        // The regression runner deliberately uses a temporary app-data root. Pass this pair
        // only in explicit test mode; never forward general AETHER_* host variables.
        var testMode = Environment.GetEnvironmentVariable("AETHER_TEST_MODE");
        var testRoot = Environment.GetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY");
        if (string.Equals(testMode, "1", StringComparison.Ordinal)
            && IsAbsoluteExistingDirectory(testRoot))
        {
            environment["AETHER_TEST_MODE"] = "1";
            environment["AETHER_TEST_DATA_DIRECTORY"] = Path.GetFullPath(testRoot!);
        }

        environment[PluginWorkerRuntime.TokenEnvironmentVariable] = token;
        startInfo.WorkingDirectory = workerDirectory;
    }

    private static void CopyAllowedScalar(string name, System.Collections.Generic.IDictionary<string, string?> target, params string[] allowedValues)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (value is not null && allowedValues.Contains(value, StringComparer.OrdinalIgnoreCase))
            target[name] = value;
    }

    private static void EnsureOrdinaryDirectory(string path)
    {
        Directory.CreateDirectory(path);
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) == 0
            || (attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Plugin worker data/temp directory must be an ordinary directory.");
    }

    private static bool IsAbsoluteExistingDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return false;
        try { return Directory.Exists(path); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        { return false; }
    }
}

/// <summary>Windows Job Object configured to terminate the entire worker tree on close.</summary>
internal sealed class PluginWorkerJob : IDisposable
{
    private const uint ActiveProcessLimit = 0x00000008;
    private const uint ProcessMemoryLimit = 0x00000100;
    private const uint KillOnJobClose = 0x00002000;
    private const uint MaximumWorkerMemoryBytes = 1024U * 1024U * 1024U;
    private const int JobObjectExtendedLimitInformation = 9;
    private IntPtr _handle;

    private PluginWorkerJob(IntPtr handle) => _handle = handle;

    internal static PluginWorkerJob CreateAndAssign(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        return CreateAndAssign(process.Handle);
    }

    internal static PluginWorkerJob CreateAndAssign(IntPtr processHandle)
    {
        if (processHandle == IntPtr.Zero) throw new ArgumentException("A valid worker process handle is required.", nameof(processHandle));
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                "Could not create the plugin worker Job Object.");

        var job = new PluginWorkerJob(handle);
        try
        {
            var information = new ExtendedLimitInformation();
            information.BasicLimitInformation.LimitFlags = KillOnJobClose | ProcessMemoryLimit | ActiveProcessLimit;
            information.BasicLimitInformation.ActiveProcessLimit = 1;
            information.ProcessMemoryLimit = new UIntPtr(MaximumWorkerMemoryBytes);
            var size = System.Runtime.InteropServices.Marshal.SizeOf<ExtendedLimitInformation>();
            var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                System.Runtime.InteropServices.Marshal.StructureToPtr(information, memory, false);
                if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, memory, (uint)size))
                    throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                        "Could not configure memory and kill-on-close limits for the plugin worker Job Object.");
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); }

            if (!AssignProcessToJobObject(handle, processHandle))
                throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(),
                    "Could not assign the plugin worker to its kill-on-close Job Object.");
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero) CloseHandle(handle);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr jobAttributes, string? name);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint informationLength);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>
/// Entry point for the worker mode of the Aether executable. The worker deliberately runs
/// the same IAetherPlugin contract in another process; this permits fault termination but
/// does not reduce the worker's Windows user privileges or provide a sandbox.
/// </summary>
internal static class PluginWorkerRuntime
{
    internal const string TokenEnvironmentVariable = "AETHER_PLUGIN_WORKER_TOKEN";
    private const int MaximumPluginAssemblyBytes = 128 * 1024 * 1024;
    private const int MaximumEntryTypeLength = 256;

    internal static async Task<int> RunClientAsync(string pipeName)
    {
        var token = Environment.GetEnvironmentVariable(TokenEnvironmentVariable);
        Environment.SetEnvironmentVariable(TokenEnvironmentVariable, null);
        if (!IsValidPipeName(pipeName) || string.IsNullOrWhiteSpace(token) || token.Length > 128)
            return 20;

        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        using var connectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        try
        {
            await pipe.ConnectAsync(5000, connectTimeout.Token).ConfigureAwait(false);
            await PluginWorkerProtocol.WriteAsync(pipe, new PluginWorkerMessage
            {
                Kind = "auth",
                Token = token
            }, connectTimeout.Token).ConfigureAwait(false);

            var start = await PluginWorkerProtocol.ReadAsync(pipe, connectTimeout.Token).ConfigureAwait(false);
            if (start is null || start.ProtocolVersion != 1
                || !string.Equals(start.Kind, "start", StringComparison.Ordinal))
                return 21;

            return await LoadAndRunAsync(pipe, start).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return 22; }
        catch (IOException) { return 23; }
        catch (UnauthorizedAccessException) { return 24; }
    }

    private static async Task<int> LoadAndRunAsync(Stream pipe, PluginWorkerMessage request)
    {
        AssemblyLoadContext? loadContext = null;
        IAetherPlugin? plugin = null;
        try
        {
            if (!TryValidateRequest(request, out var pluginId, out var pluginFolder,
                    out var entryAssembly, out var dataDirectory, out var failure))
                throw new InvalidDataException(failure);

            if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                    pluginFolder, entryAssembly, out var assemblyLease,
                    out var assemblyLength, out var leaseFailure) || assemblyLease is null)
                throw new FileLoadException("Worker could not open the plugin assembly through a guarded handle: " + leaseFailure);

            if (assemblyLength <= 0 || assemblyLength > MaximumPluginAssemblyBytes)
            {
                assemblyLease.Dispose();
                throw new InvalidDataException("Plugin assembly size is outside the 128 MiB limit.");
            }

            var context = new AssemblyLoadContext("AetherIsolatedPlugin_" + pluginId + "_" + Guid.NewGuid().ToString("N"), true);
            loadContext = context;
            var resolver = new AssemblyDependencyResolver(Path.Combine(pluginFolder, entryAssembly));
            context.Resolving += (_, name) => ResolveGuardedDependency(context, resolver, pluginFolder, name);

            Assembly assembly;
            using (assemblyLease)
                assembly = context.LoadFromAssemblyPath(Path.Combine(pluginFolder, entryAssembly));

            var type = assembly.GetType(request.EntryType!, throwOnError: false)
                       ?? assembly.GetTypes().FirstOrDefault(candidate =>
                           candidate.FullName == request.EntryType || candidate.Name == request.EntryType);
            if (type is null || type.IsAbstract || type.ContainsGenericParameters || !typeof(IAetherPlugin).IsAssignableFrom(type))
                throw new InvalidOperationException("Plugin entry type is not a concrete IAetherPlugin implementation.");
            if (type.GetConstructor(Type.EmptyTypes) is not { IsPublic: true })
                throw new InvalidOperationException("Plugin entry type must have a public parameterless constructor.");

            plugin = Activator.CreateInstance(type) as IAetherPlugin
                     ?? throw new InvalidOperationException("Plugin entry constructor returned an invalid object.");
            if (!string.Equals(plugin.Id, pluginId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Plugin Id does not match the manifest.");

            Environment.SetEnvironmentVariable("AETHER_PLUGIN_WORKER_PLUGIN_ID", pluginId);
            var pluginContext = new AetherPluginContext(pluginId, dataDirectory);
            await plugin.InitializeAsync(pluginContext, CancellationToken.None).ConfigureAwait(false);
            await PluginWorkerProtocol.WriteAsync(pipe, new PluginWorkerMessage { Kind = "ready" }, CancellationToken.None)
                .ConfigureAwait(false);

            var command = await PluginWorkerProtocol.ReadAsync(pipe, CancellationToken.None).ConfigureAwait(false);
            if (command is null || !string.Equals(command.Kind, "stop", StringComparison.Ordinal))
            {
                // Parent exit or protocol loss: run bounded best-effort cleanup before leaving.
                await ShutdownBoundedAsync(plugin, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                return 25;
            }

            await ShutdownBoundedAsync(plugin, TimeSpan.FromSeconds(6)).ConfigureAwait(false);
            await PluginWorkerProtocol.WriteAsync(pipe, new PluginWorkerMessage { Kind = "stopped" }, CancellationToken.None)
                .ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                await PluginWorkerProtocol.WriteAsync(pipe, new PluginWorkerMessage
                {
                    Kind = "failed",
                    Error = BoundError(ex)
                }, CancellationToken.None).ConfigureAwait(false);
            }
            catch { }
            return 30;
        }
        finally
        {
            try { loadContext?.Unload(); } catch { }
        }
    }

    private static async Task ShutdownBoundedAsync(IAetherPlugin plugin, TimeSpan timeout)
    {
        using var cancellation = new CancellationTokenSource(timeout);
        var shutdown = Task.Run(async () =>
        {
            var operation = plugin.ShutdownAsync(cancellation.Token)
                            ?? throw new InvalidOperationException("Plugin ShutdownAsync returned null.");
            await operation.ConfigureAwait(false);
        });
        try { await shutdown.WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException) { cancellation.Cancel(); throw; }
    }

    private static Assembly? ResolveGuardedDependency(
        AssemblyLoadContext context, AssemblyDependencyResolver resolver,
        string pluginFolder, AssemblyName assemblyName)
    {
        var shared = AssemblyLoadContext.Default.Assemblies.FirstOrDefault(candidate =>
            AssemblyName.ReferenceMatchesDefinition(assemblyName, candidate.GetName()));
        if (shared is not null) return shared;

        var resolved = resolver.ResolveAssemblyToPath(assemblyName);
        if (resolved is null) return null;
        var relative = Path.GetRelativePath(Path.GetFullPath(pluginFolder), Path.GetFullPath(resolved));
        if (!TryResolveRelativeDll(relative, out var safeRelative))
            throw new FileLoadException("Plugin dependency path escapes its plugin directory.");
        if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                pluginFolder, safeRelative, out var lease, out var length, out var reason) || lease is null)
            throw new FileLoadException("Plugin dependency failed guarded handle validation: " + reason);
        using (lease)
        {
            if (length <= 0 || length > MaximumPluginAssemblyBytes)
                throw new FileLoadException("Plugin dependency size is outside the 128 MiB limit.");
            return context.LoadFromAssemblyPath(Path.Combine(pluginFolder, safeRelative));
        }
    }

    private static bool TryValidateRequest(
        PluginWorkerMessage request,
        out string pluginId,
        out string pluginFolder,
        out string entryAssembly,
        out string dataDirectory,
        out string failure)
    {
        pluginId = request.PluginId?.Trim() ?? string.Empty;
        pluginFolder = string.Empty;
        entryAssembly = string.Empty;
        dataDirectory = string.Empty;
        failure = "Plugin worker start request is incomplete.";

        if (!IsValidPluginId(pluginId) || string.IsNullOrWhiteSpace(request.PluginFolder)
            || string.IsNullOrWhiteSpace(request.EntryAssembly) || string.IsNullOrWhiteSpace(request.EntryType)
            || request.EntryType.Length > MaximumEntryTypeLength || string.IsNullOrWhiteSpace(request.DataDirectory))
            return false;

        try
        {
            var root = Path.GetFullPath(PluginManager.PluginDirectory);
            pluginFolder = Path.GetFullPath(request.PluginFolder);
            var expectedFolder = Path.GetFullPath(Path.Combine(root, pluginId));
            if (!string.Equals(pluginFolder, expectedFolder, StringComparison.OrdinalIgnoreCase))
            {
                failure = "Plugin folder is outside the configured plugin root.";
                return false;
            }

            if (!TryResolveRelativeDll(request.EntryAssembly, out entryAssembly))
            {
                failure = "Plugin entry assembly path is invalid.";
                return false;
            }

            var appRoot = GetAppDataRoot();
            dataDirectory = Path.GetFullPath(request.DataDirectory);
            var expectedData = Path.GetFullPath(Path.Combine(appRoot, "PluginData", pluginId));
            if (!string.Equals(dataDirectory, expectedData, StringComparison.OrdinalIgnoreCase))
            {
                failure = "Plugin data directory is outside its assigned data root.";
                return false;
            }

            failure = string.Empty;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            failure = "Plugin worker paths are invalid (" + ex.GetType().Name + ").";
            return false;
        }
    }

    private static bool TryResolveRelativeDll(string candidate, out string safeRelative)
    {
        safeRelative = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 512
            || Path.IsPathFullyQualified(candidate) || Path.IsPathRooted(candidate)
            || candidate.Contains(':') || candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0
            || candidate.Any(char.IsControl) || !Path.GetExtension(candidate).Equals(".dll", StringComparison.OrdinalIgnoreCase))
            return false;
        var components = candidate.Split(new[] { '/', '\\' }, StringSplitOptions.None);
        if (components.Length == 0 || components.Any(part => string.IsNullOrWhiteSpace(part) || part is "." or ".."))
            return false;
        safeRelative = string.Join(Path.DirectorySeparatorChar.ToString(), components);
        return true;
    }

    private static bool IsValidPluginId(string value) =>
        value.Length is > 0 and <= 64 && value is not "." and not ".."
        && !value.Contains("..", StringComparison.Ordinal)
        && value.All(ch => (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z')
                           || (ch >= '0' && ch <= '9') || ch is '.' or '-' or '_');

    private static string GetAppDataRoot()
    {
        var testMode = Environment.GetEnvironmentVariable("AETHER_TEST_MODE");
        var testDirectory = Environment.GetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY");
        if (string.Equals(testMode, "1", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(testDirectory))
            return Path.GetFullPath(testDirectory);
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aether");
    }

    private static bool IsValidPipeName(string value) =>
        value.Length is > 0 and <= 64 && value.StartsWith("aether-plugin-", StringComparison.Ordinal)
        && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-');

    private static string BoundError(Exception exception)
    {
        var text = exception.GetType().Name + ": " + exception.Message;
        return new string(text.Where(ch => !char.IsControl(ch)).Take(512).ToArray());
    }
}
