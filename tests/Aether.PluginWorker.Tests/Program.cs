using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.IO.Pipes;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Aether.Plugins;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static int Main(string[] args)
    {
        if (args.Length == 2 && string.Equals(args[0], "--worker-environment-probe", StringComparison.Ordinal))
            return WriteEnvironmentProbe(args[1]);
        if (args.Length == 2 && string.Equals(args[0], "--worker-token-probe", StringComparison.Ordinal))
            return WriteRestrictedTokenProbe(args[1]);

        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Aether plugin worker environment tests require Windows.");
            return 2;
        }

        var root = Path.Combine(Path.GetTempPath(), "Aether-PluginWorker-Env-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var names = new[]
        {
            "AETHER_HOST_SECRET", "DOTNET_STARTUP_HOOKS", "DOTNET_ADDITIONAL_DEPS",
            "COR_ENABLE_PROFILING", "COR_PROFILER", "CORECLR_ENABLE_PROFILING",
            "CORECLR_PROFILER", "COMPLUS_ReadyToRun", "DOTNET_ROLL_FORWARD", "PATH",
            "AETHER_TEST_MODE", "AETHER_TEST_DATA_DIRECTORY"
        };
        var original = names.ToDictionary(name => name, Environment.GetEnvironmentVariable, StringComparer.OrdinalIgnoreCase);

        try
        {
            Run("Named pipe peer PID can be bound to the expected process", TestNamedPipePeerProcessIdentity);
            Run("Restricted worker starts with a verifiably restricted primary token", () =>
                TestRestrictedTokenWorkerLaunch(root));
            Run("Worker environment removes inherited secrets, startup hooks and profiler switches", () =>
                TestSanitizedEnvironment(root));
            Run("Worker environment forwards only the explicit regression data-root pair", () =>
                TestTestModeAllowlist(root));
            Run("Worker startup rejects relative or file-backed data directories", () =>
                TestInvalidDataDirectories(root));
        }
        finally
        {
            foreach (var pair in original)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            try { Directory.Delete(root, recursive: true); }
            catch (Exception ex) { Console.Error.WriteLine("Temporary test cleanup warning: " + ex.Message); }
        }

        Console.WriteLine($"Plugin worker environment tests: passed={_passed}; failed={_failed}");
        return _failed == 0 ? 0 : 1;
    }


    private static void TestRestrictedTokenWorkerLaunch(string root)
    {
        var dataDirectory = Path.Combine(root, "restricted-token-data");
        Directory.CreateDirectory(dataDirectory);
        var reportPath = Path.Combine(dataDirectory, "restricted-token-probe.json");
        var processPath = Environment.ProcessPath
                          ?? throw new InvalidOperationException("Current process path is unavailable.");
        var startInfo = new ProcessStartInfo
        {
            FileName = processPath,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        InvokeConfigure(startInfo, "restricted-token-test-capability", dataDirectory);
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        startInfo.ArgumentList.Add("--worker-token-probe");
        startInfo.ArgumentList.Add(reportPath);

        using var suspended = PluginWorkerRestrictedTokenLauncher.StartSuspended(startInfo);
        Assert(suspended.IsRestrictedToken, "Launcher did not report a verified restricted token.");
        using var job = PluginWorkerJob.CreateAndAssign(suspended.ProcessHandle);
        using var child = suspended.Resume();
        if (!child.WaitForExit(10000))
        {
            try { child.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException("Restricted-token probe did not exit within 10 seconds.");
        }
        Assert(child.ExitCode == 0, "Restricted-token probe exited with code " + child.ExitCode + ".");
        var report = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(reportPath))
                     ?? throw new InvalidDataException("Restricted-token probe report was invalid.");
        Assert(report.TryGetValue("isRestricted", out var value) && value.ValueKind == JsonValueKind.True,
            "Worker did not independently verify its restricted token.");
    }

    private static int WriteRestrictedTokenProbe(string outputPath)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x0008, out token))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Could not query child token.");
            var isRestricted = PluginWorkerRestrictedTokenLauncher.IsRestrictedTokenHandle(token);
            File.WriteAllText(outputPath, JsonSerializer.Serialize(new
            {
                isRestricted,
                processId = Environment.ProcessId
            }));
            return isRestricted ? 0 : 4;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Restricted-token probe failed: " + ex.Message);
            return 3;
        }
        finally
        {
            if (token != IntPtr.Zero)
                CloseHandle(token);
        }
    }

    private static void TestNamedPipePeerProcessIdentity()
    {
        var pipeName = "aether-worker-pid-test-" + Guid.NewGuid().ToString("N");
        using var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        var connect = client.ConnectAsync(5000);
        server.WaitForConnection();
        connect.GetAwaiter().GetResult();
        Assert(GetNamedPipeClientProcessId(server.SafePipeHandle, out var clientPid),
            "GetNamedPipeClientProcessId failed for a connected local pipe.");
        Assert(clientPid == (uint)Environment.ProcessId,
            $"Named pipe peer PID mismatch: expected {Environment.ProcessId}, got {clientPid}.");
        Assert(clientPid != 0, "Named pipe peer PID must not be zero.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);

    private static int WriteEnvironmentProbe(string outputPath)
    {
        try
        {
            var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
            {
                ["AETHER_HOST_SECRET"] = Environment.GetEnvironmentVariable("AETHER_HOST_SECRET"),
                ["DOTNET_STARTUP_HOOKS"] = Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS"),
                ["COR_ENABLE_PROFILING"] = Environment.GetEnvironmentVariable("COR_ENABLE_PROFILING"),
                ["TEMP"] = Environment.GetEnvironmentVariable("TEMP"),
                ["TMP"] = Environment.GetEnvironmentVariable("TMP"),
                ["PATH"] = Environment.GetEnvironmentVariable("PATH"),
                ["AETHER_PLUGIN_WORKER_TOKEN"] = Environment.GetEnvironmentVariable("AETHER_PLUGIN_WORKER_TOKEN"),
                ["DOTNET_ROLL_FORWARD"] = Environment.GetEnvironmentVariable("DOTNET_ROLL_FORWARD")
            };
            File.WriteAllText(outputPath, JsonSerializer.Serialize(values));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Environment probe failed: " + ex.Message);
            return 3;
        }
    }

    private static void TestSanitizedEnvironment(string root)
    {
        var dataDirectory = Path.Combine(root, "plugin-data");
        Environment.SetEnvironmentVariable("AETHER_HOST_SECRET", "host-secret-must-not-leak");
        Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS", Path.Combine(root, "evil-startup-hook.dll"));
        Environment.SetEnvironmentVariable("DOTNET_ADDITIONAL_DEPS", Path.Combine(root, "evil.deps.json"));
        Environment.SetEnvironmentVariable("COR_ENABLE_PROFILING", "1");
        Environment.SetEnvironmentVariable("COR_PROFILER", "{11111111-1111-1111-1111-111111111111}");
        Environment.SetEnvironmentVariable("CORECLR_ENABLE_PROFILING", "1");
        Environment.SetEnvironmentVariable("CORECLR_PROFILER", "{22222222-2222-2222-2222-222222222222}");
        Environment.SetEnvironmentVariable("COMPLUS_ReadyToRun", "0");
        Environment.SetEnvironmentVariable("DOTNET_ROLL_FORWARD", "Major");
        Environment.SetEnvironmentVariable("PATH", root);
        Environment.SetEnvironmentVariable("AETHER_TEST_MODE", null);
        Environment.SetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY", null);

        var startInfo = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath ?? "Aether.exe",
            UseShellExecute = false
        };
        InvokeConfigure(startInfo, "fixture-token-256-bit", dataDirectory);

        Assert(!startInfo.Environment.ContainsKey("AETHER_HOST_SECRET"), "Host secret leaked into worker environment.");
        Assert(!startInfo.Environment.ContainsKey("DOTNET_STARTUP_HOOKS"), "DOTNET_STARTUP_HOOKS leaked into worker environment.");
        Assert(!startInfo.Environment.ContainsKey("DOTNET_ADDITIONAL_DEPS"), "DOTNET_ADDITIONAL_DEPS leaked into worker environment.");
        Assert(!startInfo.Environment.ContainsKey("COR_ENABLE_PROFILING") && !startInfo.Environment.ContainsKey("COR_PROFILER"),
            "COR profiler injection variables leaked into worker environment.");
        Assert(!startInfo.Environment.ContainsKey("CORECLR_ENABLE_PROFILING") && !startInfo.Environment.ContainsKey("CORECLR_PROFILER"),
            "CORECLR profiler injection variables leaked into worker environment.");
        Assert(!startInfo.Environment.ContainsKey("COMPLUS_ReadyToRun"), "COMPLUS runtime override leaked into worker environment.");
        Assert(startInfo.Environment.TryGetValue("PATH", out var path) && !string.Equals(path, root, StringComparison.OrdinalIgnoreCase),
            "Worker PATH was not replaced with the minimal system PATH.");
        Assert(startInfo.Environment.TryGetValue("AETHER_PLUGIN_WORKER_TOKEN", out var token)
               && token == "fixture-token-256-bit", "Worker capability token was not supplied.");
        Assert(startInfo.Environment.TryGetValue("DOTNET_ROLL_FORWARD", out var rollForward) && rollForward == "Major",
            "A safe .NET roll-forward policy was not preserved.");

        var temporaryDirectory = Path.Combine(dataDirectory, ".worker-temp");
        Assert(Directory.Exists(temporaryDirectory), "Worker-private temporary directory was not created.");
        Assert(Path.GetFullPath(startInfo.WorkingDirectory) == Path.GetFullPath(temporaryDirectory),
            "Worker current directory is not its plugin-private temporary directory.");
        Assert(startInfo.Environment.TryGetValue("TEMP", out var temp) && temp == temporaryDirectory,
            "TEMP does not point to the plugin-private temporary directory.");
        Assert(startInfo.Environment.TryGetValue("TMP", out var tmp) && tmp == temporaryDirectory,
            "TMP does not point to the plugin-private temporary directory.");
        Assert((File.GetAttributes(temporaryDirectory) & FileAttributes.ReparsePoint) == 0,
            "Worker temporary directory is a reparse point.");

        // Start a real child with the configured ProcessStartInfo to verify the environment
        // is not merely correct in the in-memory dictionary but is delivered to CreateProcess.
        var probePath = Path.Combine(dataDirectory, "environment-probe.json");
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("Current process path is unavailable.");
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(Program).Assembly.Location);
        startInfo.ArgumentList.Add("--worker-environment-probe");
        startInfo.ArgumentList.Add(probePath);
        using (var child = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start environment probe child."))
        {
            if (!child.WaitForExit(10000))
            {
                try { child.Kill(entireProcessTree: true); } catch { }
                throw new TimeoutException("Environment probe child did not exit within 10 seconds.");
            }
            Assert(child.ExitCode == 0, "Environment probe child exited with code " + child.ExitCode + ".");
        }
        var childEnvironment = JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(probePath))
                              ?? throw new InvalidDataException("Environment probe report was invalid.");
        Assert(childEnvironment.TryGetValue("AETHER_HOST_SECRET", out var childSecret) && childSecret is null,
            "Actual child process received a host secret.");
        Assert(childEnvironment.TryGetValue("DOTNET_STARTUP_HOOKS", out var childHooks) && childHooks is null,
            "Actual child process received DOTNET_STARTUP_HOOKS.");
        Assert(childEnvironment.TryGetValue("COR_ENABLE_PROFILING", out var childProfiler) && childProfiler is null,
            "Actual child process received a COR profiler override.");
        Assert(childEnvironment.TryGetValue("DOTNET_ROLL_FORWARD", out var childRollForward) && childRollForward == "Major",
            "Actual child process did not receive the allowlisted .NET roll-forward policy.");
        Assert(childEnvironment.TryGetValue("TEMP", out var childTemp) && childTemp == temporaryDirectory,
            "Actual child process did not receive the private TEMP directory.");
    }

    private static void TestTestModeAllowlist(string root)
    {
        var dataRoot = Path.Combine(root, "explicit-test-root");
        Directory.CreateDirectory(dataRoot);
        Environment.SetEnvironmentVariable("AETHER_TEST_MODE", "1");
        Environment.SetEnvironmentVariable("AETHER_TEST_DATA_DIRECTORY", dataRoot);
        Environment.SetEnvironmentVariable("AETHER_HOST_SECRET", "another-secret");

        var startInfo = new ProcessStartInfo { FileName = Environment.ProcessPath ?? "Aether.exe", UseShellExecute = false };
        InvokeConfigure(startInfo, "token", Path.Combine(root, "plugin-data-test"));

        Assert(startInfo.Environment.TryGetValue("AETHER_TEST_MODE", out var mode) && mode == "1",
            "Explicit AETHER_TEST_MODE was not preserved for test workers.");
        Assert(startInfo.Environment.TryGetValue("AETHER_TEST_DATA_DIRECTORY", out var forwardedRoot)
               && Path.GetFullPath(forwardedRoot!) == Path.GetFullPath(dataRoot),
            "Explicit test data root was not preserved.");
        Assert(!startInfo.Environment.ContainsKey("AETHER_HOST_SECRET"), "Allowlisting test variables reintroduced arbitrary AETHER_* variables.");
    }

    private static void TestInvalidDataDirectories(string root)
    {
        var startInfo = new ProcessStartInfo { FileName = Environment.ProcessPath ?? "Aether.exe", UseShellExecute = false };
        var rejectedRelative = false;
        try { InvokeConfigure(startInfo, "token", "relative\\plugin-data"); }
        catch (ArgumentException) { rejectedRelative = true; }
        Assert(rejectedRelative, "Relative plugin data directory was accepted.");

        var filePath = Path.Combine(root, "not-a-directory.txt");
        File.WriteAllText(filePath, "x");
        var rejectedFile = false;
        try { InvokeConfigure(startInfo, "token", filePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { rejectedFile = true; }
        Assert(rejectedFile, "A file path was accepted as the plugin data directory.");
    }


    private static void InvokeConfigure(ProcessStartInfo startInfo, string token, string dataDirectory)
    {
        var workerType = typeof(PluginManager).Assembly.GetType("Aether.Plugins.PluginWorkerEnvironment", throwOnError: true)!;
        var configure = workerType.GetMethod("Configure", BindingFlags.Static | BindingFlags.NonPublic)
                        ?? throw new MissingMethodException(workerType.FullName, "Configure");
        try { configure.Invoke(null, new object[] { startInfo, token, dataDirectory }); }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw(); }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    private static void Run(string name, Action test)
    {
        try
        {
            test();
            _passed++;
            Console.WriteLine("[PASS] " + name);
        }
        catch (Exception ex)
        {
            _failed++;
            Console.Error.WriteLine("[FAIL] " + name + ": " + ex.Message);
        }
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
