using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Aether.Launcher;

/// <summary>
/// Opens a file below a directory by walking the directory tree through native directory
/// handles. Every child is opened relative to its already-open parent and with
/// FILE_OPEN_REPARSE_POINT, so a path component cannot be silently followed as a junction
/// or symbolic link between a path check and the subsequent open.
///
/// This API is Windows-only. It deliberately fails closed for unsupported path forms and
/// native API failures. Handles are opened without FILE_SHARE_WRITE/FILE_SHARE_DELETE and
/// ancestor directory handles are retained for the entire lifetime of the returned handle lease or read stream.
/// </summary>
public static class WindowsHandleFileGuard
{
    private const uint FileReadData = 0x0001;
    private const uint FileReadAttributes = 0x0080;
    private const uint FileTraverse = 0x0020;
    // FILE_LIST_DIRECTORY and FILE_READ_DATA share the same access-mask bit;
    // this name is used only when opening a directory object.
    private const uint FileListDirectory = 0x0001;
    private const uint Synchronize = 0x00100000;

    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;
    private const uint FileFlagOpenReparsePoint = 0x00200000;
    private const uint FileFlagBackupSemantics = 0x02000000;

    private const uint ObjCaseInsensitive = 0x00000040;
    private const uint FileOpen = 1;
    private const uint FileSynchronousIoNonalert = 0x00000020;
    private const uint FileOpenReparsePoint = 0x00200000;
    private const uint FileAttributeNormal = 0x00000080;
    private const int FileIdInfoClass = 18; // FILE_INFO_BY_HANDLE_CLASS.FileIdInfo
    private const int FileNamesInformationClass = 12; // FILE_INFORMATION_CLASS.FileNamesInformation
    private const int StatusNoMoreFiles = unchecked((int)0x80000006);

    private const uint AttributeDirectory = 0x00000010;
    private const uint AttributeDevice = 0x00000040;
    private const uint AttributeReparsePoint = 0x00000400;
    private const int MaxComponentLength = 255;
    private const int MaxPathLength = 32760;
    private const int MaxPathComponents = 256;
    private const int ReadBufferSize = 16 * 1024;
    private const int DirectoryQueryBufferSize = 64 * 1024;
    private const int MaxDirectoryEnumerationEntries = 50000;

    /// <summary>
    /// Opens a regular file strictly below <paramref name="rootDirectory"/> and returns its
    /// handle lease. The lease must be disposed by the caller. The file is opened for
    /// attributes only; use TryOpenReadFileWithinDirectory when its contents are needed.
    /// </summary>
    public static bool TryOpenFileHandleWithinDirectory(
        string? rootDirectory,
        string? relativeFilePath,
        [NotNullWhen(true)] out GuardedFileHandle? fileHandle,
        out long fileLength,
        out string? failureReason)
    {
        fileHandle = null;
        if (!TryOpenContainedFile(
                rootDirectory,
                relativeFilePath,
                readData: false,
                maximumBytes: long.MaxValue,
                out var nativeHandle,
                out var directoryHandles,
                out fileLength,
                out failureReason))
        {
            return false;
        }

        fileHandle = new GuardedFileHandle(nativeHandle!, directoryHandles!);
        return true;
    }

    /// <summary>
    /// Validates an absolute directory path by opening the volume/share root and every
    /// component relative to the preceding handle. The returned path is for display and
    /// later re-validation only; it is not a persistent security lease.
    /// </summary>
    public static bool TryValidateDirectoryByPath(
        string? absoluteDirectoryPath,
        out string? normalizedDirectoryPath,
        out string? failureReason)
    {
        normalizedDirectoryPath = null;
        failureReason = null;

        if (!TryOpenAbsoluteDirectory(absoluteDirectoryPath, requireListDirectory: false,
                out _, out var directoryHandles, out failureReason))
            return false;

        try
        {
            normalizedDirectoryPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(absoluteDirectoryPath!));
            return true;
        }
        catch (Exception ex)
        {
            failureReason = DescribeFailure(ex);
            normalizedDirectoryPath = null;
            return false;
        }
        finally
        {
            DisposeDirectoryHandles(directoryHandles);
        }
    }

    /// <summary>
    /// Enumerates one directory by absolute path. Enumeration is performed against an
    /// already-open directory handle; each returned name is then opened relative to that
    /// same handle with FILE_OPEN_REPARSE_POINT and checked before it is exposed.
    /// Reparse points, device objects, invalid names and entries that disappear during
    /// enumeration are skipped and counted. The result is a snapshot, not a lasting lease.
    /// </summary>
    public static bool TryEnumerateDirectoryByPath(
        string? absoluteDirectoryPath,
        int maximumEntries,
        CancellationToken cancellationToken,
        out List<GuardedDirectoryEntry>? entries,
        out int skippedEntryCount,
        out string? failureReason)
    {
        entries = null;
        skippedEntryCount = 0;
        failureReason = null;

        if (maximumEntries < 1 || maximumEntries > MaxDirectoryEnumerationEntries)
        {
            failureReason = $"The directory entry limit must be between 1 and {MaxDirectoryEnumerationEntries}.";
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryOpenAbsoluteDirectory(absoluteDirectoryPath, requireListDirectory: true,
                out var directoryHandle, out var directoryHandles, out failureReason))
            return false;

        try
        {
            return TryEnumerateOpenedDirectory(
                directoryHandle!, maximumEntries, cancellationToken,
                out entries, out skippedEntryCount, out failureReason);
        }
        finally
        {
            DisposeDirectoryHandles(directoryHandles);
        }
    }

    /// <summary>
    /// Enumerates a directory strictly below <paramref name="rootDirectory"/>. An empty
    /// relative path means the root itself; all non-empty components are validated and
    /// opened relative to already-open directory handles.
    /// </summary>
    public static bool TryEnumerateDirectoryWithinDirectory(
        string? rootDirectory,
        string? relativeDirectoryPath,
        int maximumEntries,
        CancellationToken cancellationToken,
        out List<GuardedDirectoryEntry>? entries,
        out int skippedEntryCount,
        out string? failureReason)
    {
        entries = null;
        skippedEntryCount = 0;
        failureReason = null;

        if (maximumEntries < 1 || maximumEntries > MaxDirectoryEnumerationEntries)
        {
            failureReason = $"The directory entry limit must be between 1 and {MaxDirectoryEnumerationEntries}.";
            return false;
        }
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryOpenContainedDirectory(
                rootDirectory, relativeDirectoryPath, requireListDirectory: true,
                out var directoryHandle, out var directoryHandles, out failureReason))
        {
            return false;
        }

        try
        {
            return TryEnumerateOpenedDirectory(
                directoryHandle!, maximumEntries, cancellationToken,
                out entries, out skippedEntryCount, out failureReason);
        }
        finally
        {
            DisposeDirectoryHandles(directoryHandles);
        }
    }

    /// <summary>
    /// Opens an absolute Windows file path by splitting it into its volume/share root and
    /// relative components, then applying the same handle-relative traversal used by
    /// TryOpenReadFileWithinDirectory. The original component spelling is preserved so
    /// dot-segments, ADS syntax, trailing aliases and device namespaces are rejected.
    /// </summary>
    public static bool TryOpenReadFileByPath(
        string? absoluteFilePath,
        long maximumBytes,
        [NotNullWhen(true)] out Stream? stream,
        out long fileLength,
        out string? failureReason)
    {
        stream = null;
        fileLength = 0;
        failureReason = null;

        try
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath)
                || absoluteFilePath.Length > MaxPathLength
                || !Path.IsPathFullyQualified(absoluteFilePath))
            {
                failureReason = "The file path must be a fully qualified absolute Windows path.";
                return false;
            }

            var rootDirectory = Path.GetPathRoot(absoluteFilePath);
            if (string.IsNullOrEmpty(rootDirectory) || rootDirectory.Length >= absoluteFilePath.Length)
            {
                failureReason = "The absolute path does not identify a file below a drive or share root.";
                return false;
            }

            var relativeFilePath = absoluteFilePath[rootDirectory.Length..];
            // Some path APIs spell an UNC share root without its trailing separator.
            // Remove only that root delimiter; a second separator remains and is rejected
            // as an empty component by TryNormalizeRelativePath.
            var rootEndsWithSeparator = rootDirectory[^1] == Path.DirectorySeparatorChar
                || rootDirectory[^1] == Path.AltDirectorySeparatorChar;
            var relativeStartsWithSeparator = relativeFilePath.Length > 0
                && (relativeFilePath[0] == Path.DirectorySeparatorChar
                    || relativeFilePath[0] == Path.AltDirectorySeparatorChar);
            if (!rootEndsWithSeparator && relativeStartsWithSeparator)
                relativeFilePath = relativeFilePath[1..];

            return TryOpenReadFileWithinDirectory(
                rootDirectory,
                relativeFilePath,
                maximumBytes,
                out stream,
                out fileLength,
                out failureReason);
        }
        catch (Exception ex)
        {
            try { stream?.Dispose(); } catch { /* preserve the fail-closed result */ }
            stream = null;
            fileLength = 0;
            failureReason = DescribeFailure(ex);
            return false;
        }
    }

    /// <summary>
    /// Opens an absolute Windows file path and returns an attribute-only handle lease.
    /// The volume/share root and every path component are walked through native handles;
    /// the original component spelling is preserved so traversal and alias syntax fail closed.
    /// </summary>
    public static bool TryOpenFileHandleByPath(
        string? absoluteFilePath,
        [NotNullWhen(true)] out GuardedFileHandle? fileHandle,
        out long fileLength,
        out string? failureReason)
    {
        fileHandle = null;
        fileLength = 0;
        failureReason = null;

        try
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath)
                || absoluteFilePath.Length > MaxPathLength
                || !Path.IsPathFullyQualified(absoluteFilePath))
            {
                failureReason = "The file path must be a fully qualified absolute Windows path.";
                return false;
            }

            var rootDirectory = Path.GetPathRoot(absoluteFilePath);
            if (string.IsNullOrEmpty(rootDirectory) || rootDirectory.Length >= absoluteFilePath.Length)
            {
                failureReason = "The absolute path does not identify a file below a drive or share root.";
                return false;
            }

            var relativeFilePath = absoluteFilePath[rootDirectory.Length..];
            var rootEndsWithSeparator = rootDirectory[^1] == Path.DirectorySeparatorChar
                || rootDirectory[^1] == Path.AltDirectorySeparatorChar;
            var relativeStartsWithSeparator = relativeFilePath.Length > 0
                && (relativeFilePath[0] == Path.DirectorySeparatorChar
                    || relativeFilePath[0] == Path.AltDirectorySeparatorChar);
            if (!rootEndsWithSeparator && relativeStartsWithSeparator)
                relativeFilePath = relativeFilePath[1..];

            return TryOpenFileHandleWithinDirectory(
                rootDirectory,
                relativeFilePath,
                out fileHandle,
                out fileLength,
                out failureReason);
        }
        catch (Exception ex)
        {
            fileHandle?.Dispose();
            fileHandle = null;
            fileLength = 0;
            failureReason = DescribeFailure(ex);
            return false;
        }
    }

    /// <summary>
    /// Opens and returns a bounded read stream for a regular file strictly below
    /// <paramref name="rootDirectory"/>. The returned stream owns the final native handle
    /// and all ancestor directory handles until it is disposed.
    /// </summary>
    public static bool TryOpenReadFileWithinDirectory(
        string? rootDirectory,
        string? relativeFilePath,
        long maximumBytes,
        [NotNullWhen(true)] out Stream? stream,
        out long fileLength,
        out string? failureReason)
    {
        stream = null;
        fileLength = 0;
        failureReason = null;

        if (maximumBytes <= 0)
        {
            failureReason = "The maximum file size must be positive.";
            return false;
        }

        if (!TryOpenContainedFile(
                rootDirectory,
                relativeFilePath,
                readData: true,
                maximumBytes,
                out var handle,
                out var directoryHandles,
                out fileLength,
                out failureReason))
        {
            return false;
        }

        FileStream? fileStream = null;
        try
        {
            fileStream = new FileStream(handle!, FileAccess.Read, ReadBufferSize, isAsync: false);
            handle = null;
            stream = new GuardedReadStream(fileStream, directoryHandles!, fileLength);
            fileStream = null;
            directoryHandles = null;
            return true;
        }
        catch (Exception ex)
        {
            fileStream?.Dispose();
            handle?.Dispose();
            DisposeDirectoryHandles(directoryHandles);
            fileLength = 0;
            failureReason = DescribeFailure(ex);
            return false;
        }
    }

    private static bool TryOpenAbsoluteDirectory(
        string? absoluteDirectoryPath,
        bool requireListDirectory,
        out SafeFileHandle? directoryHandle,
        out List<SafeFileHandle>? heldDirectoryHandles,
        out string? failureReason)
    {
        directoryHandle = null;
        heldDirectoryHandles = null;
        failureReason = null;

        try
        {
            if (string.IsNullOrWhiteSpace(absoluteDirectoryPath)
                || absoluteDirectoryPath.Length > MaxPathLength
                || !Path.IsPathFullyQualified(absoluteDirectoryPath))
            {
                failureReason = "The directory path must be a fully qualified absolute Windows path.";
                return false;
            }

            var rootDirectory = Path.GetPathRoot(absoluteDirectoryPath);
            if (string.IsNullOrEmpty(rootDirectory))
            {
                failureReason = "The absolute directory path has no drive or UNC share root.";
                return false;
            }

            string relativeDirectoryPath;
            if (rootDirectory.Length > absoluteDirectoryPath.Length
                && string.Equals(
                    Path.TrimEndingDirectorySeparator(rootDirectory),
                    Path.TrimEndingDirectorySeparator(absoluteDirectoryPath),
                    StringComparison.OrdinalIgnoreCase))
            {
                // Some runtimes return the trailing separator in a UNC share root even
                // when the caller supplied the share name without that separator.
                rootDirectory = absoluteDirectoryPath;
                relativeDirectoryPath = string.Empty;
            }
            else
            {
                relativeDirectoryPath = absoluteDirectoryPath[rootDirectory.Length..];
                var rootEndsWithSeparator = rootDirectory[^1] == Path.DirectorySeparatorChar
                    || rootDirectory[^1] == Path.AltDirectorySeparatorChar;
                var relativeStartsWithSeparator = relativeDirectoryPath.Length > 0
                    && (relativeDirectoryPath[0] == Path.DirectorySeparatorChar
                        || relativeDirectoryPath[0] == Path.AltDirectorySeparatorChar);
                if (!rootEndsWithSeparator && relativeStartsWithSeparator)
                    relativeDirectoryPath = relativeDirectoryPath[1..];
            }

            return TryOpenContainedDirectory(
                rootDirectory, relativeDirectoryPath, requireListDirectory,
                out directoryHandle, out heldDirectoryHandles, out failureReason);
        }
        catch (Exception ex)
        {
            directoryHandle?.Dispose();
            directoryHandle = null;
            DisposeDirectoryHandles(heldDirectoryHandles);
            heldDirectoryHandles = null;
            failureReason = DescribeFailure(ex);
            return false;
        }
    }

    private static bool TryOpenContainedDirectory(
        string? rootDirectory,
        string? relativeDirectoryPath,
        bool requireListDirectory,
        out SafeFileHandle? directoryHandle,
        out List<SafeFileHandle>? heldDirectoryHandles,
        out string? failureReason)
    {
        directoryHandle = null;
        heldDirectoryHandles = null;
        failureReason = null;

        var openedDirectories = new List<SafeFileHandle>();
        var transferOwnership = false;
        SafeFileHandle? rootHandle = null;

        try
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Handle-based directory enumeration is available only on Windows.");

            if (!TryNormalizeRelativeDirectoryPath(relativeDirectoryPath, out var components, out failureReason))
                return false;

            var nativeVolumeRoot = NormalizeRootPath(rootDirectory, out var rootComponents);
            var allComponents = rootComponents.Concat(components).ToArray();
            var rootDesiredAccess = FileTraverse | FileReadAttributes | Synchronize;
            if (requireListDirectory && allComponents.Length == 0)
                rootDesiredAccess |= FileListDirectory;

            rootHandle = CreateFileW(
                nativeVolumeRoot,
                rootDesiredAccess,
                FileShareRead,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint,
                IntPtr.Zero);

            if (rootHandle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the volume/share directory root.");

            if (!TryGetInformation(rootHandle, out var rootInfo) || !IsOrdinaryDirectory(rootInfo))
                throw new IOException("The volume/share root is not an ordinary directory.");

            openedDirectories.Add(rootHandle);
            rootHandle = null;

            for (var index = 0; index < allComponents.Length; index++)
            {
                var isFinalComponent = index == allComponents.Length - 1;
                var childDirectory = OpenRelativeComponent(
                    openedDirectories[^1], allComponents[index], isDirectory: true,
                    listDirectory: requireListDirectory && isFinalComponent);
                if (!TryGetInformation(childDirectory, out var childInfo) || !IsOrdinaryDirectory(childInfo))
                {
                    childDirectory.Dispose();
                    throw new IOException("A directory path component is not an ordinary non-reparse directory.");
                }

                openedDirectories.Add(childDirectory);
            }

            directoryHandle = openedDirectories[^1];
            heldDirectoryHandles = openedDirectories;
            transferOwnership = true;
            return true;
        }
        catch (Exception ex)
        {
            directoryHandle = null;
            heldDirectoryHandles = null;
            failureReason = DescribeFailure(ex);
            return false;
        }
        finally
        {
            rootHandle?.Dispose();
            if (!transferOwnership)
                DisposeDirectoryHandles(openedDirectories);
        }
    }

    private static bool TryEnumerateOpenedDirectory(
        SafeFileHandle directoryHandle,
        int maximumEntries,
        CancellationToken cancellationToken,
        out List<GuardedDirectoryEntry>? entries,
        out int skippedEntryCount,
        out string? failureReason)
    {
        entries = null;
        skippedEntryCount = 0;
        failureReason = null;

        if (maximumEntries < 1 || maximumEntries > MaxDirectoryEnumerationEntries)
        {
            failureReason = $"The directory entry limit must be between 1 and {MaxDirectoryEnumerationEntries}.";
            return false;
        }

        var result = new List<GuardedDirectoryEntry>(Math.Min(maximumEntries, 1024));
        var enumeratedEntryCount = 0;
        var buffer = Marshal.AllocHGlobal(DirectoryQueryBufferSize);
        var restartScan = true;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Batch multiple names in each native query. Child entries are still
                // opened individually relative to this parent handle before exposure.
                var status = NtQueryDirectoryFile(
                    directoryHandle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                    out var ioStatusBlock, buffer, DirectoryQueryBufferSize,
                    FileNamesInformationClass, (byte)0,
                    IntPtr.Zero, restartScan ? (byte)1 : (byte)0);
                restartScan = false;

                if (status == StatusNoMoreFiles)
                    break;
                if (status < 0)
                    throw new IOException($"NtQueryDirectoryFile failed with NTSTATUS 0x{unchecked((uint)status):X8}.");

                var bytesReturned = checked((long)ioStatusBlock.Information.ToUInt64());
                if (bytesReturned == 0)
                    break;
                if (bytesReturned < 12 || bytesReturned > DirectoryQueryBufferSize)
                    throw new IOException("NtQueryDirectoryFile returned an invalid FILE_NAMES_INFORMATION buffer length.");

                long offset = 0;
                while (offset < bytesReturned)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var remainingBytes = bytesReturned - offset;
                    if (remainingBytes < 12)
                        throw new IOException("NtQueryDirectoryFile returned a truncated FILE_NAMES_INFORMATION header.");

                    var recordOffset = checked((int)offset);
                    var nextEntryOffset = Marshal.ReadInt32(buffer, recordOffset);
                    var fileNameLength = Marshal.ReadInt32(buffer, recordOffset + 8);
                    var availableNameBytes = remainingBytes - 12;
                    if (fileNameLength <= 0 || (fileNameLength & 1) != 0
                        || fileNameLength > MaxComponentLength * sizeof(char)
                        || fileNameLength > availableNameBytes
                        || (nextEntryOffset != 0
                            && (nextEntryOffset < 12 + fileNameLength
                                || nextEntryOffset > remainingBytes
                                || (nextEntryOffset & 3) != 0)))
                    {
                        throw new IOException("NtQueryDirectoryFile returned a malformed FILE_NAMES_INFORMATION entry.");
                    }

                    var name = Marshal.PtrToStringUni(
                        IntPtr.Add(buffer, recordOffset + 12), fileNameLength / sizeof(char));
                    if (string.IsNullOrEmpty(name))
                        throw new IOException("NtQueryDirectoryFile returned an empty directory entry name.");

                    if (name is "." or "..")
                    {
                        if (nextEntryOffset == 0) break;
                        offset += nextEntryOffset;
                        continue;
                    }

                    enumeratedEntryCount++;
                    if (enumeratedEntryCount > maximumEntries)
                        throw new IOException("The directory exceeded the configured entry enumeration limit.");

                    if (!IsSafeComponent(name))
                    {
                        skippedEntryCount++;
                    }
                    else
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        SafeFileHandle? childHandle = null;
                        try
                        {
                            // The name is opened relative to the same parent handle used by
                            // the directory query. Exact case is preserved for case-sensitive dirs.
                            childHandle = OpenRelativeComponent(
                                directoryHandle, name, isDirectory: false,
                                readData: false, listDirectory: false, caseInsensitive: false);
                            if (!TryGetInformation(childHandle, out var childInfo)
                                || (childInfo.FileAttributes & (AttributeDevice | AttributeReparsePoint)) != 0)
                            {
                                skippedEntryCount++;
                            }
                            else
                            {
                                var isDirectory = (childInfo.FileAttributes & AttributeDirectory) != 0;
                                var length = isDirectory ? 0 : GetFileLength(childInfo);
                                result.Add(new GuardedDirectoryEntry(name, isDirectory, length, childInfo.FileAttributes));
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex) when (ex is IOException or Win32Exception
                            or UnauthorizedAccessException or ArgumentException)
                        {
                            // A concurrently removed or inaccessible entry is omitted. Each
                            // successful entry still came from an opened object under this parent.
                            skippedEntryCount++;
                        }
                        finally
                        {
                            childHandle?.Dispose();
                        }
                    }

                    if (nextEntryOffset == 0)
                        break;
                    offset += nextEntryOffset;
                }
            }

            entries = result;
            return true;
        }
        catch (OperationCanceledException)
        {
            entries = null;
            throw;
        }
        catch (Exception ex)
        {
            entries = null;
            failureReason = DescribeFailure(ex);
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool TryNormalizeRelativeDirectoryPath(
        string? relativeDirectoryPath,
        out string[] components,
        out string? failureReason)
    {
        components = Array.Empty<string>();
        failureReason = null;
        if (string.IsNullOrEmpty(relativeDirectoryPath))
            return true;

        var normalized = relativeDirectoryPath.Replace('/', '\\');
        if (normalized.EndsWith('\\'))
        {
            // Permit one conventional trailing directory separator, but not an empty
            // component introduced by a doubled separator.
            normalized = normalized[..^1];
            if (normalized.Length == 0 || normalized.EndsWith('\\'))
            {
                failureReason = "The relative directory path contains an empty component.";
                return false;
            }
        }

        return TryNormalizeRelativePath(normalized, out components, out failureReason);
    }

    private static bool TryOpenContainedFile(
        string? rootDirectory,
        string? relativeFilePath,
        bool readData,
        long maximumBytes,
        out SafeFileHandle? fileHandle,
        out List<SafeFileHandle>? heldDirectoryHandles,
        out long fileLength,
        out string? failureReason)
    {
        fileHandle = null;
        heldDirectoryHandles = null;
        fileLength = 0;
        failureReason = null;

        var openedDirectories = new List<SafeFileHandle>();
        var transferDirectoryOwnership = false;
        SafeFileHandle? rootHandle = null;
        SafeFileHandle? candidateHandle = null;

        try
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Handle-based path validation is available only on Windows.");

            if (!TryNormalizeRelativePath(relativeFilePath, out var components, out failureReason))
                return false;

            var nativeVolumeRoot = NormalizeRootPath(rootDirectory, out var rootComponents);
            rootHandle = CreateFileW(
                nativeVolumeRoot,
                FileTraverse | FileReadAttributes | Synchronize,
                FileShareRead,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics | FileFlagOpenReparsePoint,
                IntPtr.Zero);

            if (rootHandle.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the installation root directory.");

            if (!TryGetInformation(rootHandle, out var rootInfo)
                || (rootInfo.FileAttributes & AttributeDirectory) == 0
                || (rootInfo.FileAttributes & (AttributeReparsePoint | AttributeDevice)) != 0)
            {
                throw new IOException("The installation root is not an ordinary directory.");
            }

            openedDirectories.Add(rootHandle);
            rootHandle = null;

            // Resolve every component between the volume/share root and install root
            // relative to the preceding handle as well. This prevents a reparse point in
            // the install root's ancestors from silently selecting a different root.
            foreach (var rootComponent in rootComponents)
            {
                var childRoot = OpenRelativeComponent(openedDirectories[^1], rootComponent, isDirectory: true);
                if (!TryGetInformation(childRoot, out var childRootInfo)
                    || (childRootInfo.FileAttributes & AttributeDirectory) == 0
                    || (childRootInfo.FileAttributes & (AttributeReparsePoint | AttributeDevice)) != 0)
                {
                    childRoot.Dispose();
                    throw new IOException("An installation-root component is not an ordinary directory.");
                }

                openedDirectories.Add(childRoot);
            }

            var parent = openedDirectories[^1];
            for (var index = 0; index < components.Length - 1; index++)
            {
                var childDirectory = OpenRelativeComponent(parent, components[index], isDirectory: true);
                if (!TryGetInformation(childDirectory, out var childInfo)
                    || (childInfo.FileAttributes & AttributeDirectory) == 0
                    || (childInfo.FileAttributes & (AttributeReparsePoint | AttributeDevice)) != 0)
                {
                    childDirectory.Dispose();
                    throw new IOException("An intermediate path component is not an ordinary directory.");
                }

                openedDirectories.Add(childDirectory);
                parent = childDirectory;
            }

            // First open the final object only for attributes. NtCreateFile's contract
            // says not to request FILE_READ_DATA when opening a directory, and type flags
            // cannot be combined with FILE_OPEN_REPARSE_POINT in a documented way.
            // Holding this non-write/non-delete-sharing handle pins the name while a
            // second read-data handle is acquired and identity-checked.
            candidateHandle = OpenRelativeComponent(parent, components[^1], isDirectory: false, readData: false);
            if (!TryGetInformation(candidateHandle, out var fileInfo)
                || !IsOrdinaryFile(fileInfo))
            {
                throw new IOException("The requested object is not an ordinary file.");
            }

            var candidateIdentity = GetFileIdentity(candidateHandle);
            fileLength = GetFileLength(fileInfo);
            EnsureFileLengthWithinLimit(fileLength, maximumBytes);

            if (readData)
            {
                SafeFileHandle? readHandle = null;
                try
                {
                    readHandle = OpenRelativeComponent(parent, components[^1], isDirectory: false, readData: true);
                    if (!TryGetInformation(readHandle, out var readInfo)
                        || !IsOrdinaryFile(readInfo)
                        || candidateIdentity != GetFileIdentity(readHandle))
                    {
                        throw new IOException("The file identity changed while acquiring the read handle.");
                    }

                    fileLength = GetFileLength(readInfo);
                    EnsureFileLengthWithinLimit(fileLength, maximumBytes);

                    // Release the attribute-only pin only after the read handle has
                    // been acquired and verified. Do not publish the output handle
                    // until this cleanup step has completed successfully.
                    candidateHandle.Dispose();
                    candidateHandle = null;
                    fileHandle = readHandle;
                    readHandle = null;
                }
                finally
                {
                    readHandle?.Dispose();
                }
            }
            else
            {
                fileHandle = candidateHandle;
                candidateHandle = null;
            }

            heldDirectoryHandles = openedDirectories;
            transferDirectoryOwnership = true;
            return true;
        }
        catch (Exception ex)
        {
            fileLength = 0;
            failureReason = DescribeFailure(ex);
            return false;
        }
        finally
        {
            candidateHandle?.Dispose();
            rootHandle?.Dispose();
            if (!transferDirectoryOwnership)
                DisposeDirectoryHandles(openedDirectories);
        }
    }

    private static void DisposeDirectoryHandles(List<SafeFileHandle>? handles)
    {
        if (handles is null)
            return;

        // Dispose every ancestor even if one native close reports an exceptional failure.
        // SafeHandle will also retain its finalization fallback for any handle that could
        // not be released synchronously.
        for (var index = handles.Count - 1; index >= 0; index--)
        {
            try
            {
                handles[index].Dispose();
            }
            catch
            {
                // Cleanup must continue in reverse order for the remaining handles.
            }
        }

        handles.Clear();
    }

    private static SafeFileHandle OpenRelativeComponent(
        SafeFileHandle parentDirectory,
        string component,
        bool isDirectory,
        bool readData = false,
        bool listDirectory = false,
        bool caseInsensitive = true)
    {
        var nameBuffer = Marshal.StringToHGlobalUni(component);
        var unicodeStringBuffer = IntPtr.Zero;

        try
        {
            var byteLength = checked((ushort)(component.Length * sizeof(char)));
            var unicodeName = new UnicodeString
            {
                Length = byteLength,
                MaximumLength = checked((ushort)(byteLength + sizeof(char))),
                Buffer = nameBuffer
            };

            unicodeStringBuffer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
            Marshal.StructureToPtr(unicodeName, unicodeStringBuffer, fDeleteOld: false);

            var objectAttributes = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = parentDirectory.DangerousGetHandle(),
                ObjectName = unicodeStringBuffer,
                Attributes = caseInsensitive ? ObjCaseInsensitive : 0,
                SecurityDescriptor = IntPtr.Zero,
                SecurityQualityOfService = IntPtr.Zero
            };

            var desiredAccess = FileReadAttributes | Synchronize;
            if (isDirectory)
                desiredAccess |= FileTraverse;
            if (listDirectory)
                desiredAccess |= FileListDirectory;
            if (!isDirectory && readData)
                desiredAccess |= FileReadData;

            // Do not force a file type through FILE_DIRECTORY_FILE / FILE_NON_DIRECTORY_FILE.
            // In particular, FILE_DIRECTORY_FILE's documented compatibility list does
            // not include FILE_OPEN_REPARSE_POINT. Open the object itself, then enforce
            // the required type from its handle metadata below.
            var createOptions = FileOpenReparsePoint | FileSynchronousIoNonalert;

            var status = NtCreateFile(
                out var handle,
                desiredAccess,
                ref objectAttributes,
                out _,
                IntPtr.Zero,
                FileAttributeNormal,
                FileShareRead,
                FileOpen,
                createOptions,
                IntPtr.Zero,
                0);

            if (status < 0)
            {
                handle?.Dispose();
                throw new IOException($"NtCreateFile failed with NTSTATUS 0x{unchecked((uint)status):X8}.");
            }

            if (handle is null || handle.IsInvalid)
            {
                handle?.Dispose();
                throw new IOException("NtCreateFile returned an invalid handle.");
            }

            return handle;
        }
        finally
        {
            if (unicodeStringBuffer != IntPtr.Zero)
                Marshal.FreeHGlobal(unicodeStringBuffer);
            Marshal.FreeHGlobal(nameBuffer);
        }
    }

    private static bool TryGetInformation(SafeFileHandle handle, out ByHandleFileInformation information)
    {
        return GetFileInformationByHandle(handle, out information);
    }

    private static bool IsOrdinaryFile(ByHandleFileInformation information)
    {
        return (information.FileAttributes & (AttributeDirectory | AttributeDevice | AttributeReparsePoint)) == 0;
    }

    private static bool IsOrdinaryDirectory(ByHandleFileInformation information)
    {
        return (information.FileAttributes & AttributeDirectory) != 0
            && (information.FileAttributes & (AttributeDevice | AttributeReparsePoint)) == 0;
    }

    private static long GetFileLength(ByHandleFileInformation information)
    {
        return ((long)information.FileSizeHigh << 32) | information.FileSizeLow;
    }

    private static void EnsureFileLengthWithinLimit(long fileLength, long maximumBytes)
    {
        if (fileLength < 0 || fileLength > maximumBytes)
            throw new IOException("The requested file exceeds the configured size limit.");
    }

    private static FileIdentity GetFileIdentity(SafeFileHandle handle)
    {
        var bufferSize = checked((uint)Marshal.SizeOf<FileIdInformation>());
        if (!GetFileInformationByHandleEx(
                handle,
                FileIdInfoClass,
                out var information,
                bufferSize))
        {
            throw new Win32Exception(
                Marshal.GetLastWin32Error(),
                "Could not query the opened file's 128-bit identity.");
        }

        return new FileIdentity(
            information.VolumeSerialNumber,
            information.FileId.High,
            information.FileId.Low);
    }

    private static string NormalizeRootPath(string? rootDirectory, out string[] rootComponents)
    {
        rootComponents = Array.Empty<string>();
        if (string.IsNullOrWhiteSpace(rootDirectory)
            || rootDirectory.Length > MaxPathLength
            || !Path.IsPathFullyQualified(rootDirectory))
        {
            throw new ArgumentException("The root directory must be an absolute Windows path within the supported length limit.", nameof(rootDirectory));
        }

        if (rootDirectory.StartsWith(@"\\?\", StringComparison.Ordinal)
            || rootDirectory.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new ArgumentException("Device-namespace paths are not supported.", nameof(rootDirectory));
        }

        // Validate the caller's original spelling before GetFullPath can collapse dot
        // segments or a Win32-compatible normalization can hide trailing dots/spaces.
        var rawRootParts = rootDirectory.Replace('/', '\\')
            .Split('\\', StringSplitOptions.RemoveEmptyEntries);
        var firstPartToValidate = rootDirectory.Length >= 2
            && char.IsAsciiLetter(rootDirectory[0])
            && rootDirectory[1] == ':' ? 1 : 0;
        for (var index = firstPartToValidate; index < rawRootParts.Length; index++)
        {
            if (!IsSafeComponent(rawRootParts[index]))
                throw new ArgumentException("The original root path contains an invalid component.", nameof(rootDirectory));
        }

        var fullPath = Path.GetFullPath(rootDirectory);
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal)
            || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            throw new ArgumentException("Normalized device-namespace paths are not supported.", nameof(rootDirectory));
        }

        fullPath = Path.TrimEndingDirectorySeparator(fullPath);
        var isDrivePath = fullPath.Length >= 3
            && char.IsAsciiLetter(fullPath[0])
            && fullPath[1] == ':'
            && fullPath[2] == '\\';
        var isUncPath = fullPath.StartsWith(@"\\", StringComparison.Ordinal);

        if (isDrivePath)
        {
            var volumeRoot = fullPath.Substring(0, 3);
            var remainder = fullPath.Substring(3);
            rootComponents = remainder.Length == 0
                ? Array.Empty<string>()
                : remainder.Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (rootComponents.Length > MaxPathComponents)
                throw new ArgumentException("The installation root has too many path components.", nameof(rootDirectory));
            if (rootComponents.Any(component => !IsSafeComponent(component)))
                throw new ArgumentException("The root path contains an invalid component.", nameof(rootDirectory));
            return @"\\?\" + volumeRoot;
        }

        if (isUncPath)
        {
            var uncParts = fullPath.Substring(2).Split('\\', StringSplitOptions.RemoveEmptyEntries);
            if (uncParts.Length < 2
                || !IsSafeComponent(uncParts[0])
                || !IsSafeComponent(uncParts[1]))
            {
                throw new ArgumentException("A UNC root must contain valid server and share names.", nameof(rootDirectory));
            }

            rootComponents = uncParts.Length == 2 ? Array.Empty<string>() : uncParts[2..];
            if (rootComponents.Length > MaxPathComponents)
                throw new ArgumentException("The installation root has too many path components.", nameof(rootDirectory));
            if (rootComponents.Any(component => !IsSafeComponent(component)))
                throw new ArgumentException("The root path contains an invalid component.", nameof(rootDirectory));
            return @"\\?\UNC\" + uncParts[0] + "\\" + uncParts[1] + "\\";
        }

        throw new ArgumentException("Only absolute drive and UNC paths are supported.", nameof(rootDirectory));
    }

    private static bool TryNormalizeRelativePath(
        string? relativeFilePath,
        out string[] components,
        out string? failureReason)
    {
        components = Array.Empty<string>();
        failureReason = null;

        if (string.IsNullOrWhiteSpace(relativeFilePath)
            || relativeFilePath.Length > MaxPathLength
            || relativeFilePath.IndexOf('\0') >= 0
            || Path.IsPathRooted(relativeFilePath)
            || relativeFilePath.Contains(':'))
        {
            failureReason = "The file path must be a non-empty relative path without a drive or ADS syntax.";
            return false;
        }

        var normalized = relativeFilePath.Replace('/', '\\');
        var parts = normalized.Split('\\', StringSplitOptions.None);
        if (parts.Length == 0)
        {
            failureReason = "The relative file path is empty.";
            return false;
        }

        if (parts.Length > MaxPathComponents)
        {
            failureReason = "The relative file path has too many components.";
            return false;
        }

        foreach (var part in parts)
        {
            if (!IsSafeComponent(part))
            {
                failureReason = "The relative file path contains an empty, traversal, or invalid component.";
                return false;
            }
        }

        components = parts;
        return true;
    }

    private static bool IsSafeComponent(string component)
    {
        if (string.IsNullOrEmpty(component)
            || component.Length > MaxComponentLength
            || component is "." or ".."
            || component[^1] is ' ' or '.')
        {
            return false;
        }

        foreach (var character in component)
        {
            if (character < 32 || character is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*')
                return false;
        }

        // Windows also treats some names with spaces before the extension as DOS device
        // aliases. Trim those from the stem before comparing the reserved-name set.
        var deviceStem = component.Split('.')[0].TrimEnd(' ');
        if (deviceStem.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || deviceStem.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || deviceStem.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || deviceStem.Equals("NUL", StringComparison.OrdinalIgnoreCase)
            || deviceStem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
            || deviceStem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (deviceStem.Length == 4
            && (deviceStem.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || deviceStem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)))
        {
            var suffix = deviceStem[3];
            if ((suffix >= '1' && suffix <= '9')
                || suffix is '¹' or '²' or '³')
            {
                return false;
            }
        }

        return true;
    }

    private static string DescribeFailure(Exception exception)
    {
        return exception switch
        {
            Win32Exception win32 => $"Win32 open failed (error {win32.NativeErrorCode}).",
            PlatformNotSupportedException => "The current operating system is not supported.",
            ArgumentException => "The supplied root or relative path is invalid.",
            IOException => exception.Message,
            _ => $"Handle-based file open failed ({exception.GetType().Name})."
        };
    }

    /// <summary>Metadata snapshot for one ordinary child opened below a guarded directory.</summary>
    public sealed record GuardedDirectoryEntry(string Name, bool IsDirectory, long Length, uint FileAttributes);

    /// <summary>
    /// Owns the final file handle together with every directory handle used to reach it.
    /// Keep this lease alive for the entire period in which the caller relies on the
    /// path-containment result.
    /// </summary>
    public sealed class GuardedFileHandle : IDisposable
    {
        private List<SafeFileHandle>? _directoryHandles;
        private int _disposed;

        internal GuardedFileHandle(SafeFileHandle handle, List<SafeFileHandle> directoryHandles)
        {
            Handle = handle;
            _directoryHandles = directoryHandles;
        }

        public SafeFileHandle Handle { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            var directoryHandles = Interlocked.Exchange(ref _directoryHandles, null);
            try
            {
                Handle.Dispose();
            }
            finally
            {
                DisposeDirectoryHandles(directoryHandles);
            }
        }
    }

    /// <summary>
    /// A read-only stream that keeps all ancestor directory handles alive until disposal.
    /// </summary>
    private sealed class GuardedReadStream : Stream
    {
        private FileStream? _inner;
        private List<SafeFileHandle>? _directoryHandles;
        private readonly long _maximumReadableLength;
        private int _disposed;

        public GuardedReadStream(
            FileStream inner,
            List<SafeFileHandle> directoryHandles,
            long maximumReadableLength)
        {
            _inner = inner;
            _directoryHandles = directoryHandles;
            _maximumReadableLength = maximumReadableLength;
        }

        private FileStream Inner => _inner ?? throw new ObjectDisposedException(nameof(GuardedReadStream));

        public override bool CanRead => _inner?.CanRead ?? false;
        public override bool CanSeek => _inner?.CanSeek ?? false;
        public override bool CanWrite => false;
        public override long Length
        {
            get
            {
                _ = Inner;
                return _maximumReadableLength;
            }
        }

        public override long Position { get => Inner.Position; set => Inner.Position = value; }

        public override void Flush() => Inner.Flush();

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(count));

            var inner = Inner;
            if (count == 0)
                return inner.Read(buffer, offset, 0);

            var allowedCount = GetAllowedReadCount(inner, count);
            return allowedCount == 0 ? 0 : inner.Read(buffer, offset, allowedCount);
        }

        public override int Read(Span<byte> buffer)
        {
            var inner = Inner;
            var allowedCount = GetAllowedReadCount(inner, buffer.Length);
            return allowedCount == 0 ? 0 : inner.Read(buffer[..allowedCount]);
        }

        public override int ReadByte()
        {
            var inner = Inner;
            return GetAllowedReadCount(inner, 1) == 0 ? -1 : inner.ReadByte();
        }

        public override Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(count));

            var inner = Inner;
            if (count == 0)
                return inner.ReadAsync(buffer, offset, 0, cancellationToken);

            var allowedCount = GetAllowedReadCount(inner, count);
            return allowedCount == 0
                ? Task.FromResult(0)
                : inner.ReadAsync(buffer, offset, allowedCount, cancellationToken);
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inner = Inner;
            var allowedCount = GetAllowedReadCount(inner, buffer.Length);
            return allowedCount == 0
                ? new ValueTask<int>(0)
                : inner.ReadAsync(buffer[..allowedCount], cancellationToken);
        }

        private int GetAllowedReadCount(FileStream inner, int requestedCount)
        {
            if (requestedCount <= 0)
                return 0;

            var remaining = _maximumReadableLength - inner.Position;
            if (remaining <= 0)
                return 0;

            return (int)Math.Min(requestedCount, remaining);
        }

        public override long Seek(long offset, SeekOrigin origin) => Inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException("The guarded stream is read-only.");
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The guarded stream is read-only.");

        protected override void Dispose(bool disposing)
        {
            if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                var inner = Interlocked.Exchange(ref _inner, null);
                var directoryHandles = Interlocked.Exchange(ref _directoryHandles, null);
                try
                {
                    inner?.Dispose();
                }
                finally
                {
                    try
                    {
                        DisposeDirectoryHandles(directoryHandles);
                    }
                    finally
                    {
                        base.Dispose(disposing);
                    }
                }

                return;
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                var inner = Interlocked.Exchange(ref _inner, null);
                var directoryHandles = Interlocked.Exchange(ref _directoryHandles, null);
                try
                {
                    if (inner is not null)
                        await inner.DisposeAsync().ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        DisposeDirectoryHandles(directoryHandles);
                    }
                    finally
                    {
                        await base.DisposeAsync().ConfigureAwait(false);
                    }
                }

                return;
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle fileHandle,
        out ByHandleFileInformation fileInformation);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle fileHandle,
        int fileInformationClass,
        out FileIdInformation fileInformation,
        uint bufferSize);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryDirectoryFile(
        SafeFileHandle fileHandle,
        IntPtr @event,
        IntPtr apcRoutine,
        IntPtr apcContext,
        out IoStatusBlock ioStatusBlock,
        IntPtr fileInformation,
        uint length,
        int fileInformationClass,
        byte returnSingleEntry,
        IntPtr fileName,
        byte restartScan);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(
        out SafeFileHandle fileHandle,
        uint desiredAccess,
        ref ObjectAttributes objectAttributes,
        out IoStatusBlock ioStatusBlock,
        IntPtr allocationSize,
        uint fileAttributes,
        uint shareAccess,
        uint createDisposition,
        uint createOptions,
        IntPtr eaBuffer,
        uint eaLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    // FILE_ID_INFO contains a 64-bit volume serial and a 128-bit file identifier.
    // The full identifier is compared when pinning the attribute handle to the read handle.
    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInformation
    {
        public ulong VolumeSerialNumber;
        public FileId128 FileId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileId128
    {
        public ulong Low;
        public ulong High;
    }

    private readonly record struct FileIdentity(ulong VolumeSerialNumber, ulong FileIdHigh, ulong FileIdLow);
}
