using System.Diagnostics;
using System.IO;
using Aether.Core;
using Aether.Services;
using Aether.SystemLayer;

namespace Aether.Launcher;

/// <summary>
/// Technical launch pipeline: resolve target, start process, boost priority, return handle.
/// UI-agnostic. Direct EXE launches are performed while a guarded native handle lease pins
/// the validated file and every ancestor directory against write/delete/reparse replacement.
/// </summary>
public static class ProcessLaunchService
{
    public sealed record LaunchResult(bool Ok, Process? Process, string Message, string ResolvedTarget);

    public static LaunchResult Launch(LibraryItemDto item)
    {
        ArgumentNullException.ThrowIfNull(item);
        try
        {
            if (item.LaunchViaUri && !string.IsNullOrWhiteSpace(item.LaunchUri))
            {
                if (!IsValidSteamLaunchUri(item.LaunchUri) &&
                    !item.LaunchUri.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase) &&
                    !item.LaunchUri.StartsWith("uplay://", StringComparison.OrdinalIgnoreCase) &&
                    !item.LaunchUri.StartsWith("battlenet://", StringComparison.OrdinalIgnoreCase))
                {
                    // Allow generic http(s) as soft open.
                    if (!item.LaunchUri.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        !item.LaunchUri.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        return new LaunchResult(false, null, "Недопустимый URI запуска", item.LaunchUri);
                    }
                }

                var uriProcess = Process.Start(new ProcessStartInfo
                {
                    FileName = item.LaunchUri,
                    UseShellExecute = true
                });
                LogService.Info($"Launch URI: {item.Title} → {item.LaunchUri}");
                return new LaunchResult(uriProcess is not null, uriProcess,
                    uriProcess is null ? "Windows did not return a process for the launch URI." : "OK",
                    item.LaunchUri);
            }

            if (string.IsNullOrWhiteSpace(item.Path))
                return new LaunchResult(false, null, "Путь запуска не задан", item.Path ?? string.Empty);

            if (Path.GetExtension(item.Path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryStartGuardedExecutable(item.Path, item.LaunchArguments,
                        out var guardedProcess, out var guardedFailure, useShellExecute: true))
                {
                    return new LaunchResult(false, null, guardedFailure ?? "Executable launch was rejected.", item.Path);
                }

                if (guardedProcess is not null)
                    PerformanceService.BoostProcess(guardedProcess);
                LogService.Info($"Launch guarded exe: {item.Title} → {item.Path}");
                return new LaunchResult(true, guardedProcess, "OK", item.Path);
            }

            // Preserve legacy shell associations for shortcuts and non-EXE targets. These
            // targets do not receive the executable identity guarantees described above.
            if (!File.Exists(item.Path))
                return new LaunchResult(false, null, "Файл не найден: " + item.Path, item.Path);

            var psi = new ProcessStartInfo
            {
                FileName = item.Path,
                WorkingDirectory = Path.GetDirectoryName(item.Path) ?? AppContext.BaseDirectory,
                UseShellExecute = true
            };
            if (!string.IsNullOrWhiteSpace(item.LaunchArguments))
                psi.Arguments = item.LaunchArguments;

            var process = Process.Start(psi);
            if (process is not null)
                PerformanceService.BoostProcess(process);

            LogService.Info($"Launch shell target: {item.Title} → {item.Path}");
            return new LaunchResult(process is not null, process,
                process is null ? "Windows did not return a process for the launch target." : "OK", item.Path);
        }
        catch (Exception ex)
        {
            LogService.Error("ProcessLaunchService.Launch", ex);
            return new LaunchResult(false, null, ex.Message, item.Path ?? item.LaunchUri ?? string.Empty);
        }
    }

    /// <summary>
    /// Starts a regular PE executable while the guarded file/ancestor lease is held.
    /// The caller can preserve the previous shell-elevation behavior or request direct
    /// CreateProcess semantics. In either mode the guarded file/ancestor lease stays alive
    /// until the Windows launch API returns, preventing concurrent write, rename or replacement
    /// during image opening. This does not cover non-EXE shell targets or protocol URIs.
    /// </summary>
    public static bool TryStartGuardedExecutable(
        string executablePath,
        string? arguments,
        out Process? process,
        out string? failureReason,
        bool useShellExecute = false)
    {
        return TryStartGuardedExecutableCore(
            executablePath,
            useShellExecute,
            startInfo => startInfo.Arguments = arguments ?? string.Empty,
            startInfo => Process.Start(startInfo),
            out process,
            out failureReason);
    }

    /// <summary>Starts a guarded executable using separately escaped arguments.</summary>
    public static bool TryStartGuardedExecutable(
        string executablePath,
        IReadOnlyList<string> arguments,
        out Process? process,
        out string? failureReason)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return TryStartGuardedExecutableCore(
            executablePath,
            false,
            startInfo =>
            {
                foreach (var argument in arguments)
                    startInfo.ArgumentList.Add(argument);
            },
            startInfo => Process.Start(startInfo),
            out process,
            out failureReason);
    }

    // Injectable starter is internal solely so the Windows integration harness can assert
    // that write/rename attempts are denied at the exact moment CreateProcess is invoked.
    internal static bool TryStartGuardedExecutableCore(
        string executablePath,
        bool useShellExecute,
        Action<ProcessStartInfo>? configureStartInfo,
        Func<ProcessStartInfo, Process?> processStarter,
        out Process? process,
        out string? failureReason)
    {
        process = null;
        failureReason = null;
        ArgumentNullException.ThrowIfNull(processStarter);

        if (!OperatingSystem.IsWindows())
        {
            failureReason = "Guarded executable launch is available only on Windows.";
            return false;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(executablePath)
                || !Path.IsPathFullyQualified(executablePath)
                || !Path.GetExtension(executablePath).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                failureReason = "The guarded launch target must be an absolute .exe path.";
                return false;
            }

            var normalizedPath = Path.GetFullPath(executablePath);
            var installDirectory = Path.GetDirectoryName(normalizedPath);
            var executableName = Path.GetFileName(normalizedPath);
            if (string.IsNullOrWhiteSpace(installDirectory) || string.IsNullOrWhiteSpace(executableName))
            {
                failureReason = "The executable path does not contain a valid parent directory and file name.";
                return false;
            }

            if (!AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
                    installDirectory,
                    executableName,
                    out var executableLease,
                    out failureReason))
            {
                return false;
            }

            using (executableLease)
            {
                if (executableLease is null || executableLease.IsDisposed
                    || !string.Equals(executableLease.FullPath, normalizedPath, StringComparison.OrdinalIgnoreCase))
                {
                    failureReason = "The guarded executable lease did not resolve to the requested absolute path.";
                    return false;
                }

                var startInfo = new ProcessStartInfo
                {
                    FileName = executableLease.FullPath,
                    WorkingDirectory = installDirectory,
                    UseShellExecute = useShellExecute
                };
                configureStartInfo?.Invoke(startInfo);
                if (!string.Equals(startInfo.FileName, executableLease.FullPath, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(startInfo.WorkingDirectory, installDirectory, StringComparison.OrdinalIgnoreCase)
                    || startInfo.UseShellExecute != useShellExecute)
                {
                    failureReason = "The process start configuration attempted to bypass the guarded executable target.";
                    return false;
                }

                // Do not move this call outside the using scope: the lease is the security
                // boundary that prevents the executable path or contents changing before
                // Windows has opened the image for the new process.
                process = processStarter(startInfo);
                if (process is null)
                {
                    failureReason = "Windows did not return a process for the guarded executable.";
                    return false;
                }

                return true;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidOperationException
                                   or System.ComponentModel.Win32Exception or UnauthorizedAccessException
                                   or NotSupportedException or System.Security.SecurityException)
        {
            process?.Dispose();
            process = null;
            failureReason = "Guarded executable launch failed (" + ex.GetType().Name + "): " + ex.Message;
            LogService.Warn(failureReason);
            return false;
        }
    }

    public static bool IsValidSteamLaunchUri(string value)
    {
        return Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && string.Equals(uri.Scheme, "steam", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Host, "rungameid", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(uri.AbsolutePath.Trim('/'), out _);
    }
}
