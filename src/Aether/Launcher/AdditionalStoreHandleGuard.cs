using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;

namespace Aether.Launcher;

/// <summary>
/// Handle-based file I/O primitives for the non-Steam/Epic/VK Play store adapters.
/// The helpers are deliberately separate from registry discovery: registry values are
/// treated as untrusted path input and every filesystem operation is re-opened through
/// WindowsHandleFileGuard before data is consumed or an executable is accepted.
/// </summary>
public static class AdditionalStoreHandleGuard
{
    public const long MaxBattleNetDatabaseBytes = 32L * 1024 * 1024;
    public const long MaxEaInstallerDataBytes = 4L * 1024 * 1024;
    public const int MaxEaContentIds = 16;
    public const int MaxXmlDepth = 32;
    public const int MaxXmlNodes = 100_000;

    private const int CopyBufferSize = 64 * 1024;
    private const int MaxContentIdLength = 100;

    /// <summary>
    /// Reads ProgramData\Battle.net\Agent\product.db through one guarded native handle.
    /// The caller can pass a fixture ProgramData directory in tests; production should
    /// pass Environment.GetFolderPath(CommonApplicationData).
    /// </summary>
    public static bool TryReadBattleNetProductDatabase(
        string? commonApplicationDataDirectory,
        CancellationToken cancellationToken,
        out byte[]? database,
        out string? failureReason)
    {
        database = null;
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(commonApplicationDataDirectory)
            || commonApplicationDataDirectory.Length > 32_000
            || !Path.IsPathFullyQualified(commonApplicationDataDirectory))
        {
            failureReason = "The CommonApplicationData directory must be an absolute path within the supported length limit.";
            return false;
        }

        string databasePath;
        try
        {
            databasePath = Path.Combine(commonApplicationDataDirectory, "Battle.net", "Agent", "product.db");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            failureReason = "The Battle.net database path is invalid (" + ex.GetType().Name + ").";
            return false;
        }

        if (!WindowsHandleFileGuard.TryOpenReadFileByPath(
                databasePath,
                MaxBattleNetDatabaseBytes,
                out var stream,
                out var fileLength,
                out failureReason))
        {
            return false;
        }

        try
        {
            using (stream)
            {
                return TryCopyGuardedStream(
                    stream!, fileLength, MaxBattleNetDatabaseBytes,
                    cancellationToken, out database, out failureReason);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            database = null;
            failureReason = "The guarded Battle.net database stream could not be read (" + ex.GetType().Name + ").";
            return false;
        }
    }

    /// <summary>
    /// Reads EA's __Installer\installerdata.xml below a validated install root and extracts
    /// bounded Content IDs. No File.Exists/FileInfo/path-based FileStream probe is used.
    /// A valid XML document with no Content IDs succeeds with an empty result so the caller
    /// can still apply its known-executable fallback policy.
    /// </summary>
    public static bool TryReadEaInstallerContentIds(
        string? installDirectory,
        CancellationToken cancellationToken,
        out IReadOnlyList<string> contentIds,
        out string? failureReason)
    {
        contentIds = Array.Empty<string>();
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (!WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                installDirectory,
                @"__Installer\installerdata.xml",
                MaxEaInstallerDataBytes,
                out var stream,
                out var fileLength,
                out failureReason))
        {
            return false;
        }

        using (stream)
        {
            if (fileLength <= 0 || fileLength > MaxEaInstallerDataBytes)
            {
                failureReason = "The EA installer manifest has an empty or excessive size.";
                return false;
            }

            return TryParseEaInstallerData(stream!, cancellationToken, out contentIds, out failureReason);
        }
    }

    /// <summary>
    /// Opens EA installerdata.xml through the guarded install-root handle and parses it using
    /// cancellable, byte-bounded asynchronous stream reads. The opened handle is owned here.
    /// </summary>
    public static async Task<(bool Success, IReadOnlyList<string> ContentIds, string? FailureReason)>
        TryReadEaInstallerContentIdsAsync(string? installDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                installDirectory,
                @"__Installer\installerdata.xml",
                MaxEaInstallerDataBytes,
                out var stream,
                out var fileLength,
                out var failureReason))
        {
            return (false, Array.Empty<string>(), failureReason);
        }

        using (stream)
        {
            if (stream is null)
            {
                return (false, Array.Empty<string>(),
                    "The EA installer manifest handle did not provide a readable stream.");
            }

            if (fileLength <= 0 || fileLength > MaxEaInstallerDataBytes)
            {
                return (false, Array.Empty<string>(), "The EA installer manifest has an empty or excessive size.");
            }

            return await TryParseEaInstallerDataAsync(stream, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Parses an EA installer XML stream without owning it. DTDs and external resolution are
    /// disabled; document characters, depth, nodes, identifier length and result count are
    /// independently bounded. This method is portable and is exercised without Win32 APIs.
    /// </summary>
    public static bool TryParseEaInstallerData(
        Stream xmlStream,
        CancellationToken cancellationToken,
        out IReadOnlyList<string> contentIds,
        out string? failureReason)
    {
        contentIds = Array.Empty<string>();
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (xmlStream is null || !xmlStream.CanRead)
        {
            failureReason = "The EA installer XML stream is not readable.";
            return false;
        }

        var found = new List<string>(capacity: 4);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var nodeCount = 0;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxEaInstallerDataBytes,
            MaxCharactersFromEntities = 1024,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = false,
            ConformanceLevel = ConformanceLevel.Document
        };

        try
        {
            if (xmlStream.CanSeek)
            {
                var streamLength = xmlStream.Length;
                if (streamLength <= 0 || streamLength > MaxEaInstallerDataBytes)
                {
                    failureReason = "The EA installer XML stream has an empty or excessive size.";
                    return false;
                }
            }

            // MaxCharactersInDocument is a decoded-character limit, not a byte limit.
            // A non-seekable UTF-16/UTF-32 stream could otherwise exceed the on-disk
            // 4 MiB contract while remaining below the character limit. Wrap every input
            // so the byte cap applies regardless of seek support or encoding.
            using var boundedInput = new ByteBoundedReadStream(xmlStream, MaxEaInstallerDataBytes);
            using var reader = XmlReader.Create(boundedInput, settings);
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!TryCountXmlNode(reader, ref nodeCount, out failureReason))
                    return false;

                if (reader.NodeType != XmlNodeType.Element
                    || !reader.LocalName.Equals("contentID", StringComparison.OrdinalIgnoreCase)
                    || reader.IsEmptyElement)
                {
                    continue;
                }

                if (!TryReadSimpleElementText(reader, cancellationToken, ref nodeCount,
                        out var rawValue, out failureReason))
                    return false;

                var value = rawValue.Trim();
                if (value.Length == 0)
                    continue;

                if (!IsValidContentId(value))
                    continue;

                if (!unique.Add(value))
                    continue;

                if (found.Count >= MaxEaContentIds)
                {
                    failureReason = "The EA installer XML contains too many distinct Content IDs.";
                    return false;
                }

                found.Add(value);
            }

            // XmlReader may finish after the document element without consuming all
            // trailing bytes from an unusual stream implementation. Drain through the
            // same bounded wrapper so the physical byte cap is always checked.
            boundedInput.EnsureFullyWithinLimit(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            contentIds = found;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ByteLimitExceededException)
        {
            failureReason = "The EA installer XML exceeds the maximum byte limit.";
            return false;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or IOException
                                   or NotSupportedException or ArgumentException)
        {
            failureReason = "The EA installer XML is malformed or could not be parsed (" + ex.GetType().Name + ").";
            return false;
        }
    }

    /// <summary>
    /// Asynchronously copies a caller-owned EA XML stream through the same physical byte
    /// limiter before invoking the portable XML validator. The temporary buffer is bounded
    /// by MaxEaInstallerDataBytes; source reads observe the supplied cancellation token.
    /// The caller retains ownership of <paramref name="xmlStream"/>.
    /// </summary>
    public static async Task<(bool Success, IReadOnlyList<string> ContentIds, string? FailureReason)>
        TryParseEaInstallerDataAsync(Stream xmlStream, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (xmlStream is null || !xmlStream.CanRead)
        {
            return (false, Array.Empty<string>(), "The EA installer XML stream is not readable.");
        }

        try
        {
            // Buffering is intentionally bounded to 4 MiB. It gives the async entry point
            // cancellable source I/O while reusing the exact same XML policy and ID rules
            // as the synchronous parser instead of maintaining two parsers.
            using var boundedInput = new ByteBoundedReadStream(xmlStream, MaxEaInstallerDataBytes);
            using var bufferedInput = new MemoryStream();
            await boundedInput.CopyToAsync(bufferedInput, CopyBufferSize, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            bufferedInput.Position = 0;
            if (!TryParseEaInstallerData(
                    bufferedInput, cancellationToken, out var contentIds, out var parseFailure))
            {
                return (false, Array.Empty<string>(), parseFailure);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return (true, contentIds, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ByteLimitExceededException)
        {
            return (false, Array.Empty<string>(), "The EA installer XML exceeds the maximum byte limit.");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException
                                   or NotSupportedException or ArgumentException)
        {
            return (false, Array.Empty<string>(),
                "The EA installer XML could not be read asynchronously (" + ex.GetType().Name + ").");
        }
    }

    /// <summary>
    /// Validates a registry-provided installation directory by opening every component.
    /// The returned path is informational only; later file operations must use the guarded
    /// relative-open methods below instead of trusting this string as a security lease.
    /// </summary>
    public static bool TryValidateInstallDirectory(
        string? candidateDirectory,
        out string? normalizedDirectory,
        out string? failureReason,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var validated = WindowsHandleFileGuard.TryValidateDirectoryByPath(
            candidateDirectory, out normalizedDirectory, out failureReason);
        cancellationToken.ThrowIfCancellationRequested();
        return validated;
    }

    /// <summary>
    /// Opens a known game executable relative to its install root, checks its bounded MZ/PE
    /// header through a second guarded read handle, and returns a lease that holds the
    /// attribute-only executable and ancestor directory handles. This is not Authenticode
    /// verification and does not pin a later Process.Start(path) operation.
    /// </summary>
    public static bool TryOpenExecutableWithinDirectory(
        string? installDirectory,
        string? relativeExecutablePath,
        out GuardedExecutableLease? executable,
        out string? failureReason,
        CancellationToken cancellationToken = default)
    {
        executable = null;
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsSafeExecutableRelativePath(relativeExecutablePath))
        {
            failureReason = "The executable path must be a relative .exe path without traversal or stream syntax.";
            return false;
        }

        if (!WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
                installDirectory,
                relativeExecutablePath,
                out var handle,
                out var fileLength,
                out failureReason))
        {
            return false;
        }

        WindowsHandleFileGuard.GuardedFileHandle? candidateHandle = handle;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (fileLength < 64)
            {
                failureReason = "The executable is too small to contain a valid DOS header.";
                return false;
            }

            if (!TryValidatePeHeader(installDirectory!, relativeExecutablePath!, fileLength,
                    cancellationToken, out failureReason))
            {
                return false;
            }

            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDirectory!));
            var fullPath = Path.GetFullPath(Path.Combine(normalizedRoot, relativeExecutablePath!));
            var relativeToRoot = Path.GetRelativePath(normalizedRoot, fullPath);
            if (Path.IsPathRooted(relativeToRoot)
                || relativeToRoot.Equals("..", StringComparison.Ordinal)
                || relativeToRoot.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || relativeToRoot.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                failureReason = "The normalized executable path escaped the installation root.";
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            executable = new GuardedExecutableLease(fullPath, fileLength, candidateHandle!);
            candidateHandle = null; // ownership transferred to the returned lease
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            failureReason = "The executable path could not be represented safely (" + ex.GetType().Name + ").";
            return false;
        }
        finally
        {
            candidateHandle?.Dispose();
        }
    }

    /// <summary>Returns a guarded, bounded child-directory snapshot for an additional store.</summary>
    public static bool TryEnumerateInstallDirectory(
        string? installDirectory,
        string? relativeDirectoryPath,
        int maximumEntries,
        CancellationToken cancellationToken,
        out List<WindowsHandleFileGuard.GuardedDirectoryEntry>? entries,
        out int skippedEntryCount,
        out string? failureReason)
    {
        return WindowsHandleFileGuard.TryEnumerateDirectoryWithinDirectory(
            installDirectory,
            relativeDirectoryPath,
            maximumEntries,
            cancellationToken,
            out entries,
            out skippedEntryCount,
            out failureReason);
    }

    private static bool TryCountXmlNode(XmlReader reader, ref int nodeCount, out string? failureReason)
    {
        nodeCount++;
        if (nodeCount > MaxXmlNodes)
        {
            failureReason = "The EA installer XML contains too many nodes.";
            return false;
        }

        if (reader.Depth > MaxXmlDepth)
        {
            failureReason = "The EA installer XML exceeds the maximum nesting depth.";
            return false;
        }

        failureReason = null;
        return true;
    }

    private static bool TryReadSimpleElementText(
        XmlReader reader,
        CancellationToken cancellationToken,
        ref int nodeCount,
        out string value,
        out string? failureReason)
    {
        value = string.Empty;
        failureReason = null;
        var elementDepth = reader.Depth;
        var builder = new System.Text.StringBuilder(capacity: 32);

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryCountXmlNode(reader, ref nodeCount, out failureReason))
                return false;

            if (reader.Depth == elementDepth && reader.NodeType == XmlNodeType.EndElement)
            {
                value = builder.ToString();
                return true;
            }

            if (reader.Depth > elementDepth)
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    failureReason = "An EA Content ID element contains nested markup.";
                    return false;
                }

                if (reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA
                    or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    if (builder.Length + reader.Value.Length > MaxContentIdLength)
                    {
                        failureReason = "The EA installer XML contains an overlong Content ID.";
                        return false;
                    }
                    builder.Append(reader.Value);
                }
            }
        }

        failureReason = "An EA Content ID element is not properly terminated.";
        return false;
    }

    private static bool TryValidatePeHeader(
        string installDirectory,
        string relativeExecutablePath,
        long expectedLength,
        CancellationToken cancellationToken,
        out string? failureReason)
    {
        failureReason = null;
        cancellationToken.ThrowIfCancellationRequested();
        if (!WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                installDirectory,
                relativeExecutablePath,
                expectedLength,
                out var stream,
                out var readLength,
                out failureReason))
        {
            return false;
        }

        using (stream)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (readLength != expectedLength || readLength < 64)
            {
                failureReason = "The executable changed length while its guarded handle lease was being established.";
                return false;
            }

            var dosHeader = new byte[64];
            if (!ReadExactly(stream!, dosHeader, cancellationToken)
                || dosHeader[0] != (byte)'M'
                || dosHeader[1] != (byte)'Z')
            {
                failureReason = "The executable does not contain a valid MZ header.";
                return false;
            }

            var peHeaderOffset = dosHeader[0x3C]
                | (dosHeader[0x3D] << 8)
                | (dosHeader[0x3E] << 16)
                | (dosHeader[0x3F] << 24);
            const int PeCoffAndOptionalMagicBytes = 26;
            if (peHeaderOffset < dosHeader.Length
                || peHeaderOffset > 1024 * 1024
                || peHeaderOffset > readLength - PeCoffAndOptionalMagicBytes)
            {
                failureReason = "The executable PE header offset is outside the bounded header region.";
                return false;
            }

            stream!.Position = peHeaderOffset;
            var peHeader = new byte[PeCoffAndOptionalMagicBytes];
            if (!ReadExactly(stream, peHeader, cancellationToken)
                || peHeader[0] != (byte)'P'
                || peHeader[1] != (byte)'E'
                || peHeader[2] != 0
                || peHeader[3] != 0)
            {
                failureReason = "The executable does not contain a valid PE signature.";
                return false;
            }

            var machine = ReadUInt16(peHeader, 4);
            var sectionCount = ReadUInt16(peHeader, 6);
            var optionalHeaderSize = ReadUInt16(peHeader, 20);
            var characteristics = ReadUInt16(peHeader, 22);
            var optionalHeaderMagic = ReadUInt16(peHeader, 24);
            var minimumOptionalHeaderSize = optionalHeaderMagic switch
            {
                0x10B => 96,
                0x20B => 112,
                _ => int.MaxValue
            };
            var optionalHeaderEnd = (long)peHeaderOffset + 24 + optionalHeaderSize;

            if (machine == 0
                || sectionCount is 0 or > 96
                || (characteristics & 0x0002) == 0
                || optionalHeaderSize < minimumOptionalHeaderSize
                || optionalHeaderSize > 4096
                || optionalHeaderEnd > readLength)
            {
                failureReason = "The executable COFF/optional header fields are invalid or exceed file bounds.";
                return false;
            }

            return true;
        }
    }

    private static ushort ReadUInt16(byte[] buffer, int offset) =>
        (ushort)(buffer[offset] | (buffer[offset + 1] << 8));

    private static bool ReadExactly(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, offset, buffer.Length - offset);
            if (read <= 0)
                return false;
            offset += read;
        }
        return true;
    }

    private static bool TryCopyGuardedStream(
        Stream source,
        long fileLength,
        long maximumBytes,
        CancellationToken cancellationToken,
        out byte[]? bytes,
        out string? failureReason)
    {
        bytes = null;
        failureReason = null;

        if (fileLength <= 0 || fileLength > maximumBytes || fileLength > int.MaxValue)
        {
            failureReason = "The source database has an empty or excessive size.";
            return false;
        }

        var result = GC.AllocateUninitializedArray<byte>((int)fileLength);
        var offset = 0;
        while (offset < result.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requested = Math.Min(CopyBufferSize, result.Length - offset);
            var read = source.Read(result, offset, requested);
            if (read <= 0)
            {
                failureReason = "The guarded source stream ended before its declared length.";
                return false;
            }
            offset += read;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (source.ReadByte() != -1)
        {
            failureReason = "The guarded source stream exceeded its declared length.";
            return false;
        }

        bytes = result;
        return true;
    }

    private static bool IsValidContentId(string value)
    {
        if (value.Length < 2 || value.Length > MaxContentIdLength)
            return false;

        foreach (var character in value)
        {
            if (!(char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-'))
                return false;
        }

        return true;
    }

    private static bool IsSafeExecutableRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || relativePath.Length > 1024
            || Path.IsPathRooted(relativePath)
            || relativePath.Contains(':')
            || relativePath.IndexOf('\0') >= 0)
        {
            return false;
        }

        var normalized = relativePath.Replace('/', '\\');
        if (!normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return false;

        var components = normalized.Split('\\');
        if (components.Length == 0 || components.Any(component =>
                component.Length == 0
                || component is "." or ".."
                || component.EndsWith(' ') || component.EndsWith('.')))
        {
            return false;
        }

        return true;
    }

    private sealed class ByteBoundedReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _maximumBytes;
        private long _bytesRead;
        private bool _endChecked;
        private bool _disposed;

        public ByteBoundedReadStream(Stream inner, long maximumBytes)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            if (maximumBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(maximumBytes));
            _maximumBytes = maximumBytes;
        }

        public override bool CanRead => !_disposed && _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException("The bounded input stream is not seekable.");
        public override long Position
        {
            get => throw new NotSupportedException("The bounded input stream is not seekable.");
            set => throw new NotSupportedException("The bounded input stream is not seekable.");
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(count));
            ThrowIfDisposed();
            if (count == 0)
                return 0;
            if (_bytesRead >= _maximumBytes)
            {
                EnsureNoExtraByte();
                return 0;
            }

            var allowed = (int)Math.Min(count, _maximumBytes - _bytesRead);
            var read = _inner.Read(buffer, offset, allowed);
            if (read < 0 || read > allowed)
                throw new IOException("The source stream returned an invalid read count.");
            _bytesRead += read;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(count));
            return ReadAsyncCore(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
            => ReadAsyncCore(buffer, cancellationToken);

        private async ValueTask<int> ReadAsyncCore(
            Memory<byte> buffer, CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.Length == 0)
                return 0;

            if (_bytesRead >= _maximumBytes)
            {
                await EnsureNoExtraByteAsync(cancellationToken).ConfigureAwait(false);
                return 0;
            }

            var allowed = (int)Math.Min(buffer.Length, _maximumBytes - _bytesRead);
            var read = await _inner.ReadAsync(buffer[..allowed], cancellationToken).ConfigureAwait(false);
            if (read < 0 || read > allowed)
                throw new IOException("The source stream returned an invalid asynchronous read count.");

            _bytesRead += read;
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            ThrowIfDisposed();
            if (buffer.Length == 0)
                return 0;
            if (_bytesRead >= _maximumBytes)
            {
                EnsureNoExtraByte();
                return 0;
            }

            var allowed = (int)Math.Min(buffer.Length, _maximumBytes - _bytesRead);
            var read = _inner.Read(buffer[..allowed]);
            if (read < 0 || read > allowed)
                throw new IOException("The source stream returned an invalid read count.");
            _bytesRead += read;
            return read;
        }

        public override int ReadByte()
        {
            ThrowIfDisposed();
            if (_bytesRead >= _maximumBytes)
            {
                EnsureNoExtraByte();
                return -1;
            }

            var value = _inner.ReadByte();
            if (value >= 0)
                _bytesRead++;
            return value;
        }

        public void EnsureFullyWithinLimit(CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            Span<byte> buffer = stackalloc byte[4096];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Read(buffer) == 0)
                    return;
            }
        }

        private void EnsureNoExtraByte()
        {
            if (_endChecked)
                return;

            var extra = _inner.ReadByte();
            if (extra >= 0)
                throw new ByteLimitExceededException();

            _endChecked = true;
        }

        private async ValueTask EnsureNoExtraByteAsync(CancellationToken cancellationToken)
        {
            if (_endChecked)
                return;

            var probe = new byte[1];
            var read = await _inner.ReadAsync(probe.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read < 0 || read > 1)
                throw new IOException("The source stream returned an invalid boundary-probe count.");
            if (read > 0)
                throw new ByteLimitExceededException();

            _endChecked = true;
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ByteBoundedReadStream));
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException("The bounded input stream is not seekable.");
        public override void SetLength(long value) => throw new NotSupportedException("The bounded input stream is read-only.");
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("The bounded input stream is read-only.");

        protected override void Dispose(bool disposing)
        {
            // The caller owns the source stream; this wrapper must never close it.
            _disposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class ByteLimitExceededException : IOException
    {
    }

    /// <summary>A disposable lease for a validated regular executable beneath an install root.</summary>
    public sealed class GuardedExecutableLease : IDisposable
    {
        private WindowsHandleFileGuard.GuardedFileHandle? _handleLease;
        private int _disposed;

        internal GuardedExecutableLease(
            string fullPath,
            long length,
            WindowsHandleFileGuard.GuardedFileHandle handleLease)
        {
            FullPath = fullPath;
            Length = length;
            _handleLease = handleLease;
        }

        public string FullPath { get; }
        public long Length { get; }
        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            Interlocked.Exchange(ref _handleLease, null)?.Dispose();
        }
    }
}
