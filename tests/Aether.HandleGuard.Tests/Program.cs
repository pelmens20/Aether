using System.Text;
using Aether.Launcher;

var portableFailures = AdditionalStoreHandleGuardPortableTests.Run();
var asyncPortableFailures = await AdditionalStoreHandleGuardPortableTests.RunAsync();
portableFailures.AddRange(asyncPortableFailures);
if (!OperatingSystem.IsWindows())
{
    Console.WriteLine("[SKIP] Native Windows handle tests require Windows; portable additional-store parser tests were executed.");
    return portableFailures.Count == 0 ? 0 : 1;
}

var failures = new List<string>(portableFailures);
var skipped = new List<string>();
var temporaryRoot = Path.Combine(Path.GetTempPath(), "AetherHandleGuard-" + Guid.NewGuid().ToString("N"));
var installRoot = Path.Combine(temporaryRoot, "Install");
var nestedDirectory = Path.Combine(installRoot, "Binaries");
var nestedChildDirectory = Path.Combine(nestedDirectory, "Nested");
var outsideDirectory = Path.Combine(temporaryRoot, "Outside");
var manifestPath = Path.Combine(nestedDirectory, "manifest.json");
var nestedPayloadPath = Path.Combine(nestedChildDirectory, "payload.dat");
var rootMarkerPath = Path.Combine(installRoot, "root-marker.txt");
var outsideFile = Path.Combine(outsideDirectory, "outside.txt");
var directoryLink = Path.Combine(installRoot, "LinkedBinaries");
var fileLink = Path.Combine(nestedDirectory, "linked-manifest.json");
var rootLink = Path.Combine(temporaryRoot, "InstallLink");
var parentLink = Path.Combine(temporaryRoot, "ParentLink");
var renamedDirectory = Path.Combine(installRoot, "Binaries-Renamed");
var renamedManifest = Path.Combine(nestedDirectory, "manifest-renamed.json");

void Check(bool condition, string message)
{
    if (condition)
        Console.WriteLine("[PASS] " + message);
    else
    {
        failures.Add(message);
        Console.WriteLine("[FAIL] " + message);
    }
}

try
{
    Directory.CreateDirectory(nestedChildDirectory);
    Directory.CreateDirectory(outsideDirectory);
    File.WriteAllText(manifestPath, "{\"source\":\"inside\"}", new UTF8Encoding(false));
    File.WriteAllText(nestedPayloadPath, "payload", new UTF8Encoding(false));
    File.WriteAllText(rootMarkerPath, "root", new UTF8Encoding(false));
    File.WriteAllText(outsideFile, "OUTSIDE", new UTF8Encoding(false));

    var commonDataFixture = Path.Combine(temporaryRoot, "CommonData");
    var battleNetDatabase = Path.Combine(commonDataFixture, "Battle.net", "Agent", "product.db");
    Directory.CreateDirectory(Path.GetDirectoryName(battleNetDatabase)!);
    var battleNetBytes = new byte[] { 0x0A, 0x03, 0x12, 0x01, 0x78 };
    File.WriteAllBytes(battleNetDatabase, battleNetBytes);
    var battleNetRead = AdditionalStoreHandleGuard.TryReadBattleNetProductDatabase(
        commonDataFixture, CancellationToken.None, out var guardedDatabase, out _);
    Check(battleNetRead && battleNetBytes.SequenceEqual(guardedDatabase ?? Array.Empty<byte>()),
        "Battle.net product.db is read through one size-bounded absolute handle path");

    var oversizedCommonData = Path.Combine(temporaryRoot, "OversizedCommonData");
    var oversizedBattleNet = Path.Combine(oversizedCommonData, "Battle.net", "Agent", "product.db");
    Directory.CreateDirectory(Path.GetDirectoryName(oversizedBattleNet)!);
    using (var oversizedFile = new FileStream(oversizedBattleNet, FileMode.Create, FileAccess.Write, FileShare.None))
        oversizedFile.SetLength(AdditionalStoreHandleGuard.MaxBattleNetDatabaseBytes + 1);
    Check(!AdditionalStoreHandleGuard.TryReadBattleNetProductDatabase(
            oversizedCommonData, CancellationToken.None, out var oversizedDatabase, out _)
        && oversizedDatabase is null,
        "oversized Battle.net product.db is rejected by the production helper before content allocation");

    var eaInstallRoot = Path.Combine(temporaryRoot, "EaInstall");
    var eaInstallerDirectory = Path.Combine(eaInstallRoot, "__Installer");
    Directory.CreateDirectory(eaInstallerDirectory);
    File.WriteAllText(Path.Combine(eaInstallerDirectory, "installerdata.xml"),
        "<installer><contentID>OFB-EAST-123456</contentID></installer>", new UTF8Encoding(false));
    var eaRead = AdditionalStoreHandleGuard.TryReadEaInstallerContentIds(
        eaInstallRoot, CancellationToken.None, out var eaIds, out _);
    Check(eaRead && eaIds.Count == 1 && eaIds[0] == "OFB-EAST-123456",
        "EA installerdata.xml is opened relative to the install-root handle and parsed with a bounded reader");
    var eaAsyncRead = await AdditionalStoreHandleGuard.TryReadEaInstallerContentIdsAsync(
        eaInstallRoot, CancellationToken.None);
    Check(eaAsyncRead.Success && eaAsyncRead.ContentIds.Count == 1
        && eaAsyncRead.ContentIds[0] == "OFB-EAST-123456",
        "EA installerdata.xml async reader uses the guarded install-root handle and bounded async parser");

    var rejectedDtdManifest = Path.Combine(eaInstallerDirectory, "installerdata.dtd.xml");
    File.WriteAllText(rejectedDtdManifest,
        "<!DOCTYPE installer [<!ENTITY x SYSTEM 'file:///does-not-exist'>]><installer><contentID>&x;</contentID></installer>",
        new UTF8Encoding(false));
    using (var dtdStream = File.OpenRead(rejectedDtdManifest))
        Check(!AdditionalStoreHandleGuard.TryParseEaInstallerData(
                dtdStream, CancellationToken.None, out _, out _),
            "EA manifest parser refuses DTD/entity payloads even when supplied as a stream");

    var executableDirectory = Path.Combine(temporaryRoot, "ExecutableInstall");
    Directory.CreateDirectory(executableDirectory);
    var executablePath = Path.Combine(executableDirectory, "Game.exe");
    var minimalPe = new byte[0x200];
    minimalPe[0] = (byte)'M';
    minimalPe[1] = (byte)'Z';
    minimalPe[0x3C] = 0x80;
    minimalPe[0x80] = (byte)'P';
    minimalPe[0x81] = (byte)'E';
    minimalPe[0x84] = 0x64; // IMAGE_FILE_MACHINE_AMD64
    minimalPe[0x85] = 0x86;
    minimalPe[0x86] = 1; // one section
    minimalPe[0x94] = 0xF0; // 240-byte PE32+ optional header
    minimalPe[0x96] = 0x02; // IMAGE_FILE_EXECUTABLE_IMAGE
    minimalPe[0x98] = 0x0B; // PE32+ optional header magic 0x20B
    minimalPe[0x99] = 0x02;
    File.WriteAllBytes(executablePath, minimalPe);
    var executableOpened = AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
        executableDirectory, "Game.exe", out var executableLease, out _);
    Check(executableOpened && executableLease is not null && executableLease.Length == minimalPe.Length
        && string.Equals(executableLease.FullPath, Path.GetFullPath(executablePath), StringComparison.OrdinalIgnoreCase),
        "known executable candidate is returned only with a live handle lease and verified install-root containment");
    if (executableLease is not null)
    {
        var renameBlockedWhileLeased = false;
        try { File.Move(executablePath, Path.Combine(executableDirectory, "Game-renamed.exe")); }
        catch (IOException) { renameBlockedWhileLeased = true; }
        Check(renameBlockedWhileLeased, "guarded executable lease denies delete/rename sharing while the caller relies on validation");
        executableLease.Dispose();
        Check(executableLease.IsDisposed, "guarded executable lease releases its file and ancestor directory handles");
    }

    var pe32Path = Path.Combine(executableDirectory, "Game32.exe");
    var minimalPe32 = new byte[0x200];
    minimalPe32[0] = (byte)'M';
    minimalPe32[1] = (byte)'Z';
    minimalPe32[0x3C] = 0x80;
    minimalPe32[0x80] = (byte)'P';
    minimalPe32[0x81] = (byte)'E';
    minimalPe32[0x84] = 0x4C; // IMAGE_FILE_MACHINE_I386
    minimalPe32[0x85] = 0x01;
    minimalPe32[0x86] = 1;
    minimalPe32[0x94] = 0xE0; // 224-byte PE32 optional header
    minimalPe32[0x96] = 0x02; // IMAGE_FILE_EXECUTABLE_IMAGE
    minimalPe32[0x98] = 0x0B; // PE32 optional header magic 0x10B
    minimalPe32[0x99] = 0x01;
    File.WriteAllBytes(pe32Path, minimalPe32);
    var pe32Opened = AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
        executableDirectory, "Game32.exe", out var pe32Lease, out _);
    Check(pe32Opened && pe32Lease is not null && pe32Lease.Length == minimalPe32.Length,
        "known executable helper accepts a bounded PE32 image with a valid COFF and optional header");
    pe32Lease?.Dispose();

    var invalidOptionalHeaderPath = Path.Combine(executableDirectory, "InvalidOptionalHeader.exe");
    var invalidOptionalHeader = (byte[])minimalPe.Clone();
    invalidOptionalHeader[0x94] = 0x10; // smaller than the PE32+ minimum optional-header size
    invalidOptionalHeader[0x95] = 0;
    File.WriteAllBytes(invalidOptionalHeaderPath, invalidOptionalHeader);
    Check(!AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
            executableDirectory, "InvalidOptionalHeader.exe", out var invalidOptionalLease, out _)
        && invalidOptionalLease is null,
        "known executable helper rejects undersized optional headers despite a valid PE signature");

    var invalidPePath = Path.Combine(executableDirectory, "Invalid.exe");
    File.WriteAllBytes(invalidPePath, new byte[128]);
    Check(!AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
            executableDirectory, "Invalid.exe", out var invalidPeLease, out _)
        && invalidPeLease is null,
        "known executable helper rejects an .exe-named ordinary file without MZ/PE headers");

    var malformedPePath = Path.Combine(executableDirectory, "MalformedPe.exe");
    var malformedPe = (byte[])minimalPe.Clone();
    malformedPe[0x86] = 0; // PE files require at least one section.
    File.WriteAllBytes(malformedPePath, malformedPe);
    Check(!AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
            executableDirectory, "MalformedPe.exe", out var malformedPeLease, out _)
        && malformedPeLease is null,
        "known executable helper rejects invalid COFF section-count fields after a valid PE signature");

    Check(!AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
            executableDirectory, @"..\Outside.exe", out var traversalExecutable, out _)
        && traversalExecutable is null,
        "known executable helper rejects relative traversal before native open");

    var rootEnumerationSucceeded = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
        installRoot, 100, CancellationToken.None,
        out var rootEntries, out _, out _);
    var rootNames = rootEntries?.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase)
        ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    Check(rootEnumerationSucceeded && rootEntries is not null
        && rootNames.Contains("Binaries") && rootNames.Contains("root-marker.txt"),
        "absolute directory enumeration returns ordinary child names from the opened directory handle");
    Check(rootEntries?.Any(entry => entry.Name == "Binaries" && entry.IsDirectory) == true
        && rootEntries?.Any(entry => entry.Name == "root-marker.txt" && !entry.IsDirectory && entry.Length == 4) == true,
        "directory snapshots classify child types and report file length from opened handles");

    var nestedEnumerationSucceeded = WindowsHandleFileGuard.TryEnumerateDirectoryWithinDirectory(
        installRoot, "Binaries", 100, CancellationToken.None,
        out var nestedEntries, out _, out _);
    Check(nestedEnumerationSucceeded && nestedEntries?.Any(entry => entry.Name == "manifest.json" && !entry.IsDirectory) == true
        && nestedEntries?.Any(entry => entry.Name == "Nested" && entry.IsDirectory) == true,
        "root-relative directory enumeration safely resolves nested directories");

    var rootRelativeEnumerationSucceeded = WindowsHandleFileGuard.TryEnumerateDirectoryWithinDirectory(
        installRoot, string.Empty, 100, CancellationToken.None,
        out var rootRelativeEntries, out _, out _);
    Check(rootRelativeEnumerationSucceeded && rootRelativeEntries?.Count > 0,
        "an empty relative directory path enumerates the guarded root itself");

    var invalidDirectoryTraversalAccepted = WindowsHandleFileGuard.TryEnumerateDirectoryWithinDirectory(
        installRoot, @"Binaries\..\Outside", 100, CancellationToken.None,
        out var invalidDirectoryEntries, out _, out _);
    Check(!invalidDirectoryTraversalAccepted && invalidDirectoryEntries is null,
        "directory enumeration rejects dot-segment traversal without returning partial results");

    var directoryLimitAccepted = WindowsHandleFileGuard.TryEnumerateDirectoryWithinDirectory(
        installRoot, "Binaries", 1, CancellationToken.None,
        out var overLimitEntries, out _, out _);
    Check(!directoryLimitAccepted && overLimitEntries is null,
        "directory enumeration fails closed rather than returning a truncated snapshot above the entry cap");

    var invalidDirectoryLimitAccepted = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
        Path.Combine(installRoot, "missing-directory"), 50001, CancellationToken.None,
        out var invalidLimitEntries, out _, out var invalidLimitFailure);
    Check(!invalidDirectoryLimitAccepted && invalidLimitEntries is null
        && invalidLimitFailure?.Contains("between 1 and 50000", StringComparison.Ordinal) == true,
        "invalid directory entry limits are rejected before opening a directory handle");

    var fileAsDirectoryAccepted = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
        manifestPath, 100, CancellationToken.None,
        out var fileAsDirectoryEntries, out _, out _);
    Check(!fileAsDirectoryAccepted && fileAsDirectoryEntries is null,
        "an ordinary file cannot be enumerated as a directory");

    var absoluteRelativeAccepted = WindowsHandleFileGuard.TryEnumerateDirectoryWithinDirectory(
        installRoot, nestedDirectory, 100, CancellationToken.None,
        out var absoluteRelativeEntries, out _, out _);
    Check(!absoluteRelativeAccepted && absoluteRelativeEntries is null,
        "root-relative directory enumeration rejects an absolute child path");

    var canceledEnumerationObserved = false;
    using (var canceledEnumeration = new CancellationTokenSource())
    {
        canceledEnumeration.Cancel();
        try
        {
            _ = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
                Path.Combine(installRoot, "missing-directory"), 100, canceledEnumeration.Token,
                out _, out _, out _);
        }
        catch (OperationCanceledException)
        {
            canceledEnumerationObserved = true;
        }
    }
    Check(canceledEnumerationObserved,
        "directory enumeration propagates cancellation instead of converting it into an empty snapshot");

    var normalizedDirectoryAccepted = WindowsHandleFileGuard.TryValidateDirectoryByPath(
        installRoot, out var normalizedDirectory, out _);
    Check(normalizedDirectoryAccepted && string.Equals(
        normalizedDirectory, Path.GetFullPath(installRoot), StringComparison.OrdinalIgnoreCase),
        "absolute directory validation returns a normalized path only after handle-based validation");

    var traversalDirectoryAccepted = WindowsHandleFileGuard.TryValidateDirectoryByPath(
        Path.Combine(installRoot, "..", "Install"), out _, out _);
    Check(!traversalDirectoryAccepted,
        "absolute directory validation rejects dot-segments before normalization");

    var opened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        installRoot, @"Binaries\manifest.json", 1024, out var stream, out var length, out var reason);
    Check(opened && stream is not null && length > 0, "ordinary nested file opens through directory handles");
    if (stream is not null)
    {
        using (stream)
        {
            var boundedLengthMatches = stream.Length == length;
            stream.Position = Math.Max(0, length - 1);
            var tailBuffer = new byte[8];
            var syncTailRead = stream.Read(tailBuffer, 0, tailBuffer.Length);
            boundedLengthMatches &= length == 0 ? syncTailRead == 0 : syncTailRead == 1;
            stream.Position = 0;
            Check(boundedLengthMatches, "stream length and synchronous reads stay within the opened-handle size");

            var asyncOpen = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
                installRoot, @"Binaries\manifest.json", 1024, out var asyncStream, out var asyncLength, out _);
            var asyncBounded = false;
            if (asyncOpen && asyncStream is not null)
            {
                using (asyncStream)
                {
                    asyncStream.Position = Math.Max(0, asyncLength - 1);
                    var asyncTailRead = await asyncStream.ReadAsync(new byte[8].AsMemory());
                    asyncBounded = asyncLength == 0 ? asyncTailRead == 0 : asyncTailRead == 1;
                }
            }
            Check(asyncOpen && asyncBounded, "asynchronous reads stay within the opened-handle size");

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            Check(reader.ReadToEnd().Contains("inside", StringComparison.Ordinal), "returned stream reads the opened file");
        }

        var disposedLengthThrows = false;
        try
        {
            _ = stream.Length;
        }
        catch (ObjectDisposedException)
        {
            disposedLengthThrows = true;
        }
        Check(disposedLengthThrows, "disposed guarded stream rejects Length access");
    }
    else if (!opened)
    {
        Console.WriteLine("[INFO] ordinary open failure: " + reason);
    }

    var absoluteOpen = WindowsHandleFileGuard.TryOpenReadFileByPath(
        manifestPath, 1024, out var absoluteStream, out var absoluteLength, out var absoluteFailure);
    Check(absoluteOpen && absoluteStream is not null && absoluteLength > 0,
        "absolute Windows path opens through volume-root handle traversal");
    absoluteStream?.Dispose();

    var absoluteDotSegmentPath = Path.Combine(installRoot, "Binaries", "..", "Binaries", "manifest.json");
    var absoluteDotSegmentOpen = WindowsHandleFileGuard.TryOpenReadFileByPath(
        absoluteDotSegmentPath, 1024, out var absoluteDotSegmentStream, out _, out _);
    absoluteDotSegmentStream?.Dispose();
    Check(!absoluteDotSegmentOpen, "absolute path traversal is rejected before normalization");

    var relativeAbsoluteOpen = WindowsHandleFileGuard.TryOpenReadFileByPath(
        @"Binaries\manifest.json", 1024, out var relativeAbsoluteStream, out _, out _);
    relativeAbsoluteStream?.Dispose();
    Check(!relativeAbsoluteOpen, "relative paths are rejected by the absolute-path entry point");

    var dotSegmentRootOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        installRoot + @"\..\Install", @"Binaries\manifest.json", 1024, out var dotSegmentStream, out _, out _);
    dotSegmentStream?.Dispose();
    Check(!dotSegmentRootOpened, "root path dot-segments are rejected before normalization");

    var trailingDotRootOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        Path.Combine(temporaryRoot, "Install."), @"Binaries\manifest.json", 1024, out var trailingDotStream, out _, out _);
    trailingDotStream?.Dispose();
    Check(!trailingDotRootOpened, "root path trailing-dot aliases are rejected before normalization");

    var lockOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        installRoot, @"Binaries\manifest.json", 1024, out var lockStream, out _, out _);
    var fileRenameSucceededWhileOpen = false;
    var directoryRenameSucceededWhileOpen = false;
    if (lockOpened && lockStream is not null)
    {
        try
        {
            File.Move(manifestPath, renamedManifest);
            fileRenameSucceededWhileOpen = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Expected: the final file handle does not grant FILE_SHARE_DELETE.
        }

        try
        {
            Directory.Move(nestedDirectory, renamedDirectory);
            directoryRenameSucceededWhileOpen = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Expected: active directory handles do not grant FILE_SHARE_DELETE.
        }
        finally
        {
            lockStream.Dispose();
        }

        if (directoryRenameSucceededWhileOpen && Directory.Exists(renamedDirectory))
            Directory.Move(renamedDirectory, nestedDirectory);
        if (fileRenameSucceededWhileOpen && File.Exists(renamedManifest))
            File.Move(renamedManifest, manifestPath);
    }
    Check(lockOpened && lockStream is not null && !fileRenameSucceededWhileOpen,
        "final file cannot be renamed while the guarded stream is alive");
    Check(lockOpened && lockStream is not null && !directoryRenameSucceededWhileOpen,
        "ancestor directory cannot be renamed while the guarded stream is alive");

    var absoluteHandleOpened = WindowsHandleFileGuard.TryOpenFileHandleByPath(
        manifestPath, out var absoluteFileHandle, out var absoluteHandleLength, out _);
    Check(absoluteHandleOpened && absoluteFileHandle is not null && absoluteHandleLength > 0,
        "absolute path opens through an attribute-only handle lease");
    absoluteFileHandle?.Dispose();

    var absoluteHandleDotSegmentOpened = WindowsHandleFileGuard.TryOpenFileHandleByPath(
        Path.Combine(installRoot, "Binaries", "..", "Binaries", "manifest.json"),
        out var absoluteDotSegmentHandle, out _, out _);
    absoluteDotSegmentHandle?.Dispose();
    Check(!absoluteHandleDotSegmentOpened,
        "attribute-only absolute path entry point rejects dot-segments before normalization");

    var relativeHandleOpened = WindowsHandleFileGuard.TryOpenFileHandleByPath(
        @"Binaries\manifest.json", out var relativeFileHandle, out _, out _);
    relativeFileHandle?.Dispose();
    Check(!relativeHandleOpened,
        "attribute-only absolute path entry point rejects relative paths");

    var attributeLeaseOpened = WindowsHandleFileGuard.TryOpenFileHandleByPath(
        manifestPath, out var attributeLease, out _, out _);
    var fileRenameSucceededWithAttributeLease = false;
    if (attributeLeaseOpened && attributeLease is not null)
    {
        try
        {
            File.Move(manifestPath, renamedManifest);
            fileRenameSucceededWithAttributeLease = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Expected: the attribute-only lease pins the file name against deletion/rename.
        }
        finally
        {
            attributeLease.Dispose();
        }

        if (fileRenameSucceededWithAttributeLease && File.Exists(renamedManifest))
            File.Move(renamedManifest, manifestPath);
    }
    Check(attributeLeaseOpened && attributeLease is not null && !fileRenameSucceededWithAttributeLease,
        "absolute attribute-only lease prevents the validated file from being renamed");

    var handleOpened = WindowsHandleFileGuard.TryOpenFileHandleWithinDirectory(
        installRoot, @"Binaries\manifest.json", out var fileHandle, out var handleLength, out _);
    Check(handleOpened && fileHandle is not null && handleLength > 0, "attribute-only file handle opens for scanner validation");
    fileHandle?.Dispose();

    var tooSmall = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        installRoot, @"Binaries\manifest.json", 1, out var oversizedStream, out _, out _);
    oversizedStream?.Dispose();
    Check(!tooSmall, "file size cap is enforced on the opened handle");

    var directoryAsFileOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        installRoot, "Binaries", 4096, out var directoryAsFileStream, out _, out _);
    directoryAsFileStream?.Dispose();
    Check(!directoryAsFileOpened, "a directory cannot be returned as a file read stream");

    var concurrentDisposeOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
        installRoot, @"Binaries\manifest.json", 4096, out var concurrentDisposeStream, out _, out _);
    var concurrentDisposeSucceeded = false;
    if (concurrentDisposeOpened && concurrentDisposeStream is not null)
    {
        try
        {
            Parallel.For(0, 8, _ => concurrentDisposeStream.Dispose());
            concurrentDisposeSucceeded = true;
        }
        catch
        {
            concurrentDisposeSucceeded = false;
        }
    }
    Check(concurrentDisposeOpened && concurrentDisposeSucceeded,
        "concurrent repeated stream disposal is safe");

    foreach (var traversal in new[]
    {
        @"..\outside.txt",
        @"Binaries\..\manifest.json",
        @"C:\outside.txt",
        @"Binaries\manifest.json:stream",
        @"Binaries\\manifest.json",
        @"Binaries\CON.txt",
        @"Binaries\NUL",
        "Binaries\\COM¹.log",
        @"Binaries\manifest.json.",
        @"Binaries\manifest.json ",
        "",
        new string('a', 256),
        new string('a', 32761),
        string.Join("\\", Enumerable.Repeat("x", 257))
    })
    {
        var accepted = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
            installRoot, traversal, 4096, out var rejectedStream, out _, out _);
        rejectedStream?.Dispose();
        Check(!accepted, "unsafe relative path is rejected: " + traversal);
    }

    try
    {
        Directory.CreateSymbolicLink(directoryLink, outsideDirectory);
        var directoryLinkOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
            installRoot, @"LinkedBinaries\outside.txt", 4096, out var linkedDirectoryStream, out _, out _);
        linkedDirectoryStream?.Dispose();
        Check(!directoryLinkOpened, "intermediate directory symbolic link is rejected");
        var linkChildEnumerationSucceeded = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
            installRoot, 100, CancellationToken.None,
            out var entriesWithDirectoryLink, out var directoryLinkSkipped, out _);
        Check(linkChildEnumerationSucceeded && entriesWithDirectoryLink is not null
            && !entriesWithDirectoryLink.Any(entry => entry.Name.Equals("LinkedBinaries", StringComparison.OrdinalIgnoreCase))
            && directoryLinkSkipped > 0,
            "directory enumeration skips reparse-point child directories instead of following them");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
    {
        skipped.Add("intermediate directory symbolic link: " + ex.GetType().Name);
    }

    try
    {
        File.CreateSymbolicLink(fileLink, outsideFile);
        var fileLinkOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
            installRoot, @"Binaries\linked-manifest.json", 4096, out var linkedFileStream, out _, out _);
        linkedFileStream?.Dispose();
        Check(!fileLinkOpened, "final file symbolic link is rejected");
        var absoluteFileLinkOpened = WindowsHandleFileGuard.TryOpenFileHandleByPath(
            fileLink, out var linkedFileHandle, out _, out _);
        linkedFileHandle?.Dispose();
        Check(!absoluteFileLinkOpened, "absolute attribute-only open rejects a symbolic-link file");
        var linkFileEnumerationSucceeded = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
            nestedDirectory, 100, CancellationToken.None,
            out var entriesWithFileLink, out var fileLinkSkipped, out _);
        Check(linkFileEnumerationSucceeded && entriesWithFileLink is not null
            && !entriesWithFileLink.Any(entry => entry.Name.Equals("linked-manifest.json", StringComparison.OrdinalIgnoreCase))
            && fileLinkSkipped > 0,
            "directory enumeration skips reparse-point child files instead of exposing their targets");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
    {
        skipped.Add("final file symbolic link: " + ex.GetType().Name);
    }

    try
    {
        Directory.CreateSymbolicLink(rootLink, installRoot);
        var rootLinkOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
            rootLink, @"Binaries\manifest.json", 4096, out var linkedRootStream, out _, out _);
        linkedRootStream?.Dispose();
        Check(!rootLinkOpened, "reparse-point installation root is rejected");
        var rootLinkEnumerationOpened = WindowsHandleFileGuard.TryEnumerateDirectoryByPath(
            rootLink, 100, CancellationToken.None, out var rootLinkEntries, out _, out _);
        Check(!rootLinkEnumerationOpened && rootLinkEntries is null,
            "absolute directory enumeration rejects a reparse-point root");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
    {
        skipped.Add("installation-root symbolic link: " + ex.GetType().Name);
    }

    try
    {
        Directory.CreateSymbolicLink(parentLink, temporaryRoot);
        var parentLinkRoot = Path.Combine(parentLink, "Install");
        var parentLinkOpened = WindowsHandleFileGuard.TryOpenReadFileWithinDirectory(
            parentLinkRoot, @"Binaries\manifest.json", 4096, out var linkedParentStream, out _, out _);
        linkedParentStream?.Dispose();
        Check(!parentLinkOpened, "reparse point in an installation-root ancestor is rejected");
    }
    catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
    {
        skipped.Add("installation-root ancestor symbolic link: " + ex.GetType().Name);
    }
}
catch (Exception ex)
{
    failures.Add("unexpected test exception: " + ex);
}
finally
{
    TryDeleteFileLink(fileLink);
    TryDeleteDirectoryLink(directoryLink);
    TryDeleteDirectoryLink(rootLink);
    TryDeleteDirectoryLink(parentLink);
    try
    {
        if (Directory.Exists(temporaryRoot))
            Directory.Delete(temporaryRoot, recursive: true);
    }
    catch (Exception ex)
    {
        Console.WriteLine("[INFO] fixture cleanup was incomplete: " + ex.GetType().Name);
    }
}

foreach (var item in skipped)
    Console.WriteLine("[SKIP] " + item + " (symlink privileges may be unavailable)");

Console.WriteLine($"RESULT: {failures.Count} FAIL, {skipped.Count} SKIP");
if (failures.Count != 0)
{
    foreach (var failure in failures)
        Console.Error.WriteLine(" - " + failure);
    return 1;
}

return 0;

static void TryDeleteFileLink(string path)
{
    try
    {
        if (File.Exists(path)) File.Delete(path);
    }
    catch { }
}

static void TryDeleteDirectoryLink(string path)
{
    try
    {
        if (Directory.Exists(path)) Directory.Delete(path);
    }
    catch { }
}
