using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Aether.Plugins;

/// <summary>
/// Starts a worker with a restricted primary token. There is deliberately no Process.Start
/// fallback: if Windows cannot create the restricted process, the isolated worker is not started.
/// A restricted token reduces privileges; it is not an AppContainer or a complete sandbox.
/// </summary>
internal static class PluginWorkerRestrictedTokenLauncher
{
    private const uint TokenAssignPrimary = 0x0001;
    private const uint TokenDuplicate = 0x0002;
    private const uint TokenQuery = 0x0008;
    private const int TokenGroupsInformation = 2;
    private const int TokenPrivilegesInformation = 3;
    private const int TokenTypeInformation = 8;
    private const int TokenPrimary = 1;
    private const uint SecurityGroupEnabled = 0x00000004;
    private const uint SecurityGroupUseForDenyOnly = 0x00000010;
    private const uint SecurityPrivilegeEnabled = 0x00000002;
    private const int ErrorInsufficientBuffer = 122;
    private const int ErrorPrivilegeNotHeld = 1314;
    private const int MaximumTokenInformationBytes = 1024 * 1024;

    private const uint DisableMaximumPrivileges = 0x00000001;
    private const uint LuaToken = 0x00000004;

    private const uint CreateSuspended = 0x00000004;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateNoWindow = 0x08000000;
    private const uint Infinite = 0xFFFFFFFF;
    private const uint StillActiveExitCode = 259;
    private const int MaximumCommandLineCharacters = 32767;
    private const int MaximumEnvironmentCharacters = 32767;

    internal static SuspendedWorkerProcess StartSuspended(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Restricted plugin workers require Windows.");
        if (startInfo.UseShellExecute)
            throw new ArgumentException("Restricted workers must use direct process creation.", nameof(startInfo));
        if (startInfo.RedirectStandardInput || startInfo.RedirectStandardOutput || startInfo.RedirectStandardError)
            throw new NotSupportedException("Restricted worker startup does not support redirected standard handles.");
        if (!string.IsNullOrEmpty(startInfo.Arguments))
            throw new ArgumentException("Use ArgumentList rather than the raw Arguments string.", nameof(startInfo));
        if (string.IsNullOrWhiteSpace(startInfo.FileName) || !Path.IsPathFullyQualified(startInfo.FileName))
            throw new ArgumentException("The worker executable path must be absolute.", nameof(startInfo));

        var applicationPath = Path.GetFullPath(startInfo.FileName);
        if (!File.Exists(applicationPath))
            throw new FileNotFoundException("The worker executable does not exist.", applicationPath);

        var workingDirectory = string.IsNullOrWhiteSpace(startInfo.WorkingDirectory)
            ? Environment.CurrentDirectory
            : Path.GetFullPath(startInfo.WorkingDirectory);
        if (!Directory.Exists(workingDirectory))
            throw new DirectoryNotFoundException("The worker working directory does not exist.");

        var commandLine = BuildCommandLine(applicationPath, startInfo.ArgumentList);
        var environmentBlock = BuildEnvironmentBlock(startInfo.Environment);

        IntPtr sourceToken = IntPtr.Zero;
        IntPtr restrictedToken = IntPtr.Zero;
        IntPtr environment = IntPtr.Zero;
        ProcessInformation processInformation = default;
        var processCreated = false;

        try
        {
            var requiredTokenAccess = TokenDuplicate | TokenQuery | TokenAssignPrimary;
            if (!OpenProcessToken(GetCurrentProcess(), requiredTokenAccess, out sourceToken))
                throw LastWin32("Could not open the current process token for restricted worker creation.");

            var restrictionFlags = DisableMaximumPrivileges | LuaToken;
            if (!CreateRestrictedToken(sourceToken, restrictionFlags,
                    0, IntPtr.Zero, 0, IntPtr.Zero, 0, IntPtr.Zero, out restrictedToken))
                throw LastWin32("Windows could not create a restricted plugin worker token.");

            if (restrictedToken == IntPtr.Zero || !IsRestrictedTokenHandle(restrictedToken))
                throw new InvalidOperationException("Windows returned a worker token that failed the restricted-token privilege and group checks.");

            environment = Marshal.StringToHGlobalUni(environmentBlock);
            var startupInfo = new StartupInfo
            {
                Size = Marshal.SizeOf<StartupInfo>(),
                Window = startInfo.CreateNoWindow ? (short)0 : (short)1,
                Flags = startInfo.CreateNoWindow ? 0x00000001U : 0U
            };
            var creationFlags = CreateSuspended | CreateUnicodeEnvironment;
            if (startInfo.CreateNoWindow)
                creationFlags |= CreateNoWindow;

            var mutableCommandLine = new StringBuilder(commandLine, commandLine.Length + 1);
            if (!CreateProcessAsUserW(
                    restrictedToken,
                    applicationPath,
                    mutableCommandLine,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    false,
                    creationFlags,
                    environment,
                    workingDirectory,
                    ref startupInfo,
                    out processInformation))
            {
                var error = Marshal.GetLastWin32Error();
                var message = error == ErrorPrivilegeNotHeld
                    ? "Windows denied restricted worker creation because the caller lacks a required token privilege (commonly SE_INCREASE_QUOTA_NAME). No less-restricted fallback is permitted."
                    : "Windows could not create the plugin worker with its restricted token.";
                throw new Win32Exception(error, message);
            }

            processCreated = true;
            if (processInformation.ProcessHandle == IntPtr.Zero
                || processInformation.ThreadHandle == IntPtr.Zero
                || processInformation.ProcessId == 0
                || processInformation.ProcessId > int.MaxValue)
                throw new InvalidOperationException("Windows returned incomplete restricted worker process handles.");

            var result = new SuspendedWorkerProcess(
                processInformation.ProcessHandle,
                processInformation.ThreadHandle,
                processInformation.ProcessId);
            processInformation = default; // Ownership transferred to the wrapper.
            processCreated = false;
            return result;
        }
        finally
        {
            if (environment != IntPtr.Zero)
                Marshal.FreeHGlobal(environment);
            if (restrictedToken != IntPtr.Zero)
                CloseHandle(restrictedToken);
            if (sourceToken != IntPtr.Zero)
                CloseHandle(sourceToken);

            if (processInformation.ThreadHandle != IntPtr.Zero)
                CloseHandle(processInformation.ThreadHandle);
            if (processInformation.ProcessHandle != IntPtr.Zero)
            {
                if (processCreated)
                {
                    TerminateProcess(processInformation.ProcessHandle, StillActiveExitCode);
                    WaitForSingleObject(processInformation.ProcessHandle, Infinite);
                }
                CloseHandle(processInformation.ProcessHandle);
            }
        }
    }

    private static string BuildCommandLine(string applicationPath, IEnumerable<string> arguments)
    {
        var parts = new List<string> { QuoteWindowsArgument(applicationPath) };
        foreach (var argument in arguments)
        {
            if (argument is null || argument.IndexOf('\0') >= 0)
                throw new ArgumentException("Worker arguments cannot contain null values or NUL characters.", nameof(arguments));
            parts.Add(QuoteWindowsArgument(argument));
        }

        var commandLine = string.Join(" ", parts);
        if (commandLine.Length >= MaximumCommandLineCharacters)
            throw new ArgumentException("Worker command line exceeds the Windows command-line limit.", nameof(arguments));
        return commandLine;
    }

    // Implements the Windows CRT command-line quoting rules, including runs of backslashes
    // before quotes and trailing backslashes before the final quote.
    private static string QuoteWindowsArgument(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        var backslashes = 0;
        foreach (var character in value)
        {
            if (character == '\\')
            {
                backslashes++;
                continue;
            }

            if (character == '"')
            {
                builder.Append('\\', checked(backslashes * 2 + 1));
                builder.Append('"');
                backslashes = 0;
                continue;
            }

            if (backslashes != 0)
                builder.Append('\\', backslashes);
            backslashes = 0;
            builder.Append(character);
        }

        if (backslashes != 0)
            builder.Append('\\', checked(backslashes * 2));
        builder.Append('"');
        return builder.ToString();
    }

    private static string BuildEnvironmentBlock(IDictionary<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        var entries = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in environment)
        {
            if (string.IsNullOrEmpty(pair.Key) || pair.Key.Contains('=') || pair.Key.IndexOf('\0') >= 0)
                throw new ArgumentException("Worker environment contains an invalid variable name.", nameof(environment));
            if (pair.Value is null)
                continue;
            if (pair.Value.IndexOf('\0') >= 0)
                throw new ArgumentException("Worker environment contains a NUL character.", nameof(environment));
            entries[pair.Key] = pair.Key + "=" + pair.Value;
        }

        var block = entries.Count == 0 ? "\0\0" : string.Join("\0", entries.Values) + "\0\0";
        if (block.Length > MaximumEnvironmentCharacters)
            throw new ArgumentException("Worker environment block exceeds the Windows environment limit.", nameof(environment));
        return block;
    }

    /// <summary>
    /// IsTokenRestricted only reports whether a token has restricting SIDs. A token created
    /// with DISABLE_MAX_PRIVILEGE/LUA_TOKEN and no SidsToRestrict is still a restricted
    /// token, but IsTokenRestricted correctly returns false for that shape. Verify the
    /// properties this launcher intentionally applies instead: no enabled privilege other
    /// than SeChangeNotifyPrivilege, and the Administrators SID (when present) is deny-only.
    /// </summary>
    internal static bool IsRestrictedTokenHandle(IntPtr tokenHandle)
    {
        if (tokenHandle == IntPtr.Zero)
            return false;

        IntPtr privileges = IntPtr.Zero;
        IntPtr groups = IntPtr.Zero;
        IntPtr tokenType = IntPtr.Zero;
        IntPtr administratorsSid = IntPtr.Zero;
        try
        {
            if (!TryGetTokenInformation(tokenHandle, TokenTypeInformation, out tokenType)
                || Marshal.ReadInt32(tokenType) != TokenPrimary
                || !TryGetTokenInformation(tokenHandle, TokenPrivilegesInformation, out privileges)
                || !TryGetTokenInformation(tokenHandle, TokenGroupsInformation, out groups))
                return false;

            var privilegeCount = unchecked((uint)Marshal.ReadInt32(privileges));
            const int luidAndAttributesSize = 12;
            if (privilegeCount > 4096 || 4L + (long)privilegeCount * luidAndAttributesSize > MaximumTokenInformationBytes)
                return false;

            for (var index = 0; index < privilegeCount; index++)
            {
                var entry = IntPtr.Add(privileges, checked(4 + (int)index * luidAndAttributesSize));
                var lowPart = unchecked((uint)Marshal.ReadInt32(entry));
                var highPart = Marshal.ReadInt32(entry, 4);
                var attributes = unchecked((uint)Marshal.ReadInt32(entry, 8));
                if ((attributes & SecurityPrivilegeEnabled) != 0 && !(lowPart == 23 && highPart == 0))
                    return false;
            }

            if (!ConvertStringSidToSidW("S-1-5-32-544", out administratorsSid))
                return false;

            var groupCount = unchecked((uint)Marshal.ReadInt32(groups));
            var groupOffset = IntPtr.Size == 8 ? 8 : 4;
            var sidAndAttributesSize = IntPtr.Size == 8 ? 16 : 8;
            if (groupCount > 8192 || (long)groupOffset + (long)groupCount * sidAndAttributesSize > MaximumTokenInformationBytes)
                return false;

            for (var index = 0; index < groupCount; index++)
            {
                var entry = IntPtr.Add(groups, checked(groupOffset + (int)index * sidAndAttributesSize));
                var sid = Marshal.ReadIntPtr(entry);
                var attributes = unchecked((uint)Marshal.ReadInt32(entry, IntPtr.Size));
                if (sid != IntPtr.Zero && EqualSid(sid, administratorsSid))
                {
                    if ((attributes & SecurityGroupEnabled) != 0
                        || (attributes & SecurityGroupUseForDenyOnly) == 0)
                        return false;
                }
            }

            return true;
        }
        catch (OverflowException)
        {
            return false;
        }
        finally
        {
            if (administratorsSid != IntPtr.Zero)
                LocalFree(administratorsSid);
            if (tokenType != IntPtr.Zero)
                Marshal.FreeHGlobal(tokenType);
            if (groups != IntPtr.Zero)
                Marshal.FreeHGlobal(groups);
            if (privileges != IntPtr.Zero)
                Marshal.FreeHGlobal(privileges);
        }
    }

    private static bool TryGetTokenInformation(IntPtr tokenHandle, int informationClass, out IntPtr buffer)
    {
        buffer = IntPtr.Zero;
        _ = GetTokenInformation(tokenHandle, informationClass, IntPtr.Zero, 0, out var requiredBytes);
        if (Marshal.GetLastWin32Error() != ErrorInsufficientBuffer
            || requiredBytes <= 0 || requiredBytes > MaximumTokenInformationBytes)
            return false;

        var allocated = Marshal.AllocHGlobal(requiredBytes);
        if (!GetTokenInformation(tokenHandle, informationClass, allocated, requiredBytes, out var returnedBytes)
            || returnedBytes < requiredBytes)
        {
            Marshal.FreeHGlobal(allocated);
            return false;
        }

        buffer = allocated;
        return true;
    }

    private static Win32Exception LastWin32(string message) =>
        new(Marshal.GetLastWin32Error(), message);

    internal sealed class SuspendedWorkerProcess : IDisposable
    {
        private readonly object _sync = new();
        private IntPtr _processHandle;
        private IntPtr _threadHandle;
        private bool _resumed;
        private bool _disposed;

        internal SuspendedWorkerProcess(IntPtr processHandle, IntPtr threadHandle, uint processId)
        {
            _processHandle = processHandle;
            _threadHandle = threadHandle;
            ProcessId = processId;
        }

        internal uint ProcessId { get; }
        internal IntPtr ProcessHandle
        {
            get
            {
                lock (_sync)
                    return _processHandle != IntPtr.Zero
                        ? _processHandle
                        : throw new ObjectDisposedException(nameof(SuspendedWorkerProcess));
            }
        }
        internal bool IsRestrictedToken => true;

        internal Process Resume()
        {
            lock (_sync)
            {
                if (_disposed)
                    throw new ObjectDisposedException(nameof(SuspendedWorkerProcess));
                if (_resumed)
                    throw new InvalidOperationException("Restricted worker primary thread has already been resumed.");

                var previousSuspendCount = ResumeThread(_threadHandle);
                if (previousSuspendCount == uint.MaxValue)
                    throw LastWin32("Could not resume the restricted plugin worker primary thread.");
                if (previousSuspendCount != 1)
                    throw new InvalidOperationException("Restricted worker primary thread did not have the expected single creation suspend count.");

                try
                {
                    var process = Process.GetProcessById(checked((int)ProcessId));
                    _ = process.Handle; // Open and cache a managed process handle before native handles are closed.
                    _resumed = true;
                    return process;
                }
                catch
                {
                    TerminateProcess(_processHandle, StillActiveExitCode);
                    WaitForSingleObject(_processHandle, Infinite);
                    throw;
                }
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;
                _disposed = true;

                var processHandle = _processHandle;
                var threadHandle = _threadHandle;
                _processHandle = IntPtr.Zero;
                _threadHandle = IntPtr.Zero;

                if (processHandle != IntPtr.Zero)
                {
                    if (!_resumed)
                    {
                        TerminateProcess(processHandle, StillActiveExitCode);
                        WaitForSingleObject(processHandle, Infinite);
                    }
                    CloseHandle(processHandle);
                }
                if (threadHandle != IntPtr.Zero)
                    CloseHandle(threadHandle);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public uint X;
        public uint Y;
        public uint XSize;
        public uint YSize;
        public uint XCountChars;
        public uint YCountChars;
        public uint FillAttribute;
        public uint Flags;
        public short Window;
        public short Reserved2Length;
        public IntPtr Reserved2;
        public IntPtr StandardInput;
        public IntPtr StandardOutput;
        public IntPtr StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr ProcessHandle;
        public IntPtr ThreadHandle;
        public uint ProcessId;
        public uint ThreadId;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateRestrictedToken(
        IntPtr existingTokenHandle,
        uint flags,
        uint disableSidCount,
        IntPtr sidsToDisable,
        uint deletePrivilegeCount,
        IntPtr privilegesToDelete,
        uint restrictedSidCount,
        IntPtr sidsToRestrict,
        out IntPtr newTokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        IntPtr tokenHandle,
        int tokenInformationClass,
        IntPtr tokenInformation,
        int tokenInformationLength,
        out int returnLength);

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSidToSidW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSidToSidW(string stringSid, out IntPtr sid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EqualSid(IntPtr sid1, IntPtr sid2);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("advapi32.dll", EntryPoint = "CreateProcessAsUserW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessAsUserW(
        IntPtr tokenHandle,
        string applicationName,
        StringBuilder commandLine,
        IntPtr processAttributes,
        IntPtr threadAttributes,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles,
        uint creationFlags,
        IntPtr environment,
        string currentDirectory,
        ref StartupInfo startupInfo,
        out ProcessInformation processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint ResumeThread(IntPtr threadHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(IntPtr processHandle, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
