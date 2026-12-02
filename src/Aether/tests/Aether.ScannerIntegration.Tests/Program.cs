using System.Text;
using System.Diagnostics;
using Aether.Launcher;

var tests = new (string Name, Action Run)[]
{
    ("Battle.net protobuf parses a complete product record", TestBattleNetValid),
    ("Battle.net protobuf rejects malformed trailing bytes without partial records", TestBattleNetMalformedTail),
    ("Battle.net protobuf rejects malformed nested records without partial products", TestBattleNetMalformedNestedRecord),
    ("Battle.net protobuf rejects excessive product records", TestBattleNetTooManyProducts),
    ("Battle.net protobuf rejects invalid UTF-8", TestBattleNetInvalidUtf8),
    ("Battle.net protobuf ignores excluded agent products", TestBattleNetExcludedProducts),
    ("EA DisplayIcon parsing accepts quoted paths and numeric indexes", TestEaDisplayIconValid),
    ("EA DisplayIcon parsing rejects relative and non-executable paths", TestEaDisplayIconRejectsUnsafeValues),
    ("EA XML parser returns distinct Content IDs and leaves source open", TestEaValidOwnership),
    ("EA XML parser rejects DTD and external entity declarations", TestEaRejectsDtd),
    ("EA XML parser accepts exactly the physical byte limit", TestEaExactByteLimit),
    ("EA XML parser rejects UTF-16 byte overflow without partial IDs", TestEaUtf16ByteOverflow),
    ("EA async parser propagates cancellation at the boundary probe", TestEaAsyncBoundaryCancellation),
    ("EA async parser handles arbitrarily short source reads", TestEaAsyncShortReads),
    ("EA async parser suppresses partial IDs when the source fails", TestEaAsyncReadFailureNoPartialResults),
    ("EA async parser leaves the caller-owned stream open", TestEaAsyncOwnership)
};

var passed = 0;
var failed = 0;
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine("[PASS] " + test.Name);
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine("[FAIL] " + test.Name + ": " + ex.GetType().Name + ": " + ex.Message);
        failed++;
    }
}

if (OperatingSystem.IsWindows())
{
    Run("EA installer manifest is read through the guarded install-root handle", TestEaGuardedFileIntegration,
        ref passed, ref failed);
    Run("Battle.net product.db is read through one guarded absolute handle", TestBattleNetGuardedFileIntegration,
        ref passed, ref failed);
    Run("Install directory and executable validation return a disposable handle lease", TestGuardedExecutableLease,
        ref passed, ref failed);
    Run("Guarded executable launch holds the file identity through CreateProcess", TestGuardedExecutableLaunch,
        ref passed, ref failed);
}
else
{
    Console.WriteLine("[SKIP] Windows native-handle integration fixtures require Windows.");
}

Console.WriteLine($"RESULT: {passed} PASS / {failed} FAIL");
return failed == 0 ? 0 : 1;

static void Run(string name, Action action, ref int passed, ref int failed)
{
    try
    {
        action();
        Console.WriteLine("[PASS] " + name);
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine("[FAIL] " + name + ": " + ex.GetType().Name + ": " + ex.Message);
        failed++;
    }
}

static void TestBattleNetValid()
{
    var bytes = BuildBattleNetDatabase(("wow", @"C:\Games\World of Warcraft"));
    Assert(AdditionalStoreScanner.TryParseBattleNetProductDatabase(
        bytes, CancellationToken.None, out var products, out var failure), failure ?? "parser failed");
    Assert(products.Count == 1, "Expected one parsed product.");
    Assert(products[0].ProductCode == "wow", "Unexpected product code.");
    Assert(products[0].InstallPath == @"C:\Games\World of Warcraft", "Unexpected installation path.");
}

static void TestBattleNetMalformedTail()
{
    var valid = BuildBattleNetDatabase(("wow", @"C:\Games\World of Warcraft"));
    var malformed = valid.Concat(new byte[] { 0x80 }).ToArray();
    var success = AdditionalStoreScanner.TryParseBattleNetProductDatabase(
        malformed, CancellationToken.None, out var products, out var failure);
    Assert(!success, "Malformed trailing varint was accepted.");
    Assert(products.Count == 0, "Parser exposed partial product records after failure.");
    Assert(!string.IsNullOrWhiteSpace(failure), "Failure reason was not supplied.");
}

static void TestBattleNetMalformedNestedRecord()
{
    var valid = BuildBattleNetDatabase(("wow", @"C:\Games\World of Warcraft"));
    var malformedProduct = EncodeLengthDelimited(1, new byte[] { 0x12, 0x80 });
    var malformedDatabase = Concat(valid, malformedProduct);
    var success = AdditionalStoreScanner.TryParseBattleNetProductDatabase(
        malformedDatabase, CancellationToken.None, out var products, out _);
    Assert(!success, "Malformed nested product record was accepted.");
    Assert(products.Count == 0, "Parser exposed an earlier valid record after a later nested failure.");
}

static void TestBattleNetTooManyProducts()
{
    var product = EncodeLengthDelimited(1, Array.Empty<byte>());
    using var stream = new MemoryStream();
    for (var index = 0; index <= 2048; index++)
        stream.Write(product);

    var success = AdditionalStoreScanner.TryParseBattleNetProductDatabase(
        stream.ToArray(), CancellationToken.None, out var products, out _);
    Assert(!success, "More than 2048 product records were accepted.");
    Assert(products.Count == 0, "Parser exposed a partial product list after count overflow.");
}

static void TestBattleNetInvalidUtf8()
{
    var settings = EncodeLengthDelimited(1, Encoding.UTF8.GetBytes(@"C:\Games\Example"));
    var product = Concat(
        EncodeLengthDelimited(2, new byte[] { 0xC3, 0x28 }),
        EncodeLengthDelimited(3, settings));
    var database = EncodeLengthDelimited(1, product);
    var success = AdditionalStoreScanner.TryParseBattleNetProductDatabase(
        database, CancellationToken.None, out var products, out _);
    Assert(!success, "Invalid UTF-8 product code was accepted.");
    Assert(products.Count == 0, "Parser exposed a partial product list after invalid UTF-8.");
}

static void TestBattleNetExcludedProducts()
{
    var bytes = BuildBattleNetDatabase(("agent", @"C:\ProgramData\Battle.net\Agent"));
    Assert(AdditionalStoreScanner.TryParseBattleNetProductDatabase(
        bytes, CancellationToken.None, out var products, out var failure), failure ?? "parser failed");
    Assert(products.Count == 0, "Battle.net agent record must not be imported as a game.");
}

static void TestEaDisplayIconValid()
{
    Assert(AdditionalStoreScanner.TryParseDisplayIconExecutable(
        "\"C:\\Games\\EA Title\\Game.exe\",0", out var directory, out var executable),
        "Quoted EA DisplayIcon path with an icon index was rejected.");
    Assert(string.Equals(directory, @"C:\Games\EA Title", StringComparison.OrdinalIgnoreCase),
        "DisplayIcon parsing returned an unexpected install directory.");
    Assert(string.Equals(executable, "Game.exe", StringComparison.OrdinalIgnoreCase),
        "DisplayIcon parsing returned an unexpected executable name.");

    Assert(AdditionalStoreScanner.TryParseDisplayIconExecutable(
        @"C:\Games\EA Title\Game.exe,-1", out directory, out executable),
        "Unquoted EA DisplayIcon path with a negative icon index was rejected.");
}

static void TestEaDisplayIconRejectsUnsafeValues()
{
    foreach (var value in new[]
    {
        @"..\Game.exe",
        @"C:\Games\Game.dll",
        "\"C:\\Games\\Game.exe\",not-an-index",
        "\"C:\\Games\\Game.exe",
        @"C:\Game.exe"
    })
    {
        Assert(!AdditionalStoreScanner.TryParseDisplayIconExecutable(
            value, out var directory, out var executable), "Unsafe DisplayIcon value was accepted: " + value);
        Assert(directory is null && executable is null, "Rejected DisplayIcon value leaked parsed output.");
    }
}

static void TestEaValidOwnership()
{
    const string xml = "<root><contentID>ABC-123</contentID><contentID>abc-123</contentID><contentID>SECOND_45</contentID></root>";
    using var stream = new NonSeekableStream(new MemoryStream(Encoding.UTF8.GetBytes(xml)));
    Assert(AdditionalStoreHandleGuard.TryParseEaInstallerData(
        stream, CancellationToken.None, out var ids, out var failure), failure ?? "EA parser failed");
    Assert(ids.Count == 2, "Expected duplicate Content IDs to be removed case-insensitively.");
    Assert(ids[0] == "ABC-123" && ids[1] == "SECOND_45", "Unexpected Content ID results.");
    Assert(stream.CanRead, "Parser closed the caller-owned stream.");
}

static void TestEaRejectsDtd()
{
    const string xml = "<!DOCTYPE root [<!ENTITY x SYSTEM 'file:///C:/Windows/win.ini'>]><root><contentID>&x;</contentID></root>";
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    var success = AdditionalStoreHandleGuard.TryParseEaInstallerData(
        stream, CancellationToken.None, out var ids, out _);
    Assert(!success, "DTD or external entity declaration was accepted.");
    Assert(ids.Count == 0, "Parser exposed Content IDs from a rejected document.");
}

static void TestEaExactByteLimit()
{
    var maximum = checked((int)AdditionalStoreHandleGuard.MaxEaInstallerDataBytes);
    const string prefix = "<root><!--";
    const string suffix = "--></root>";
    var xml = prefix + new string('x', maximum - prefix.Length - suffix.Length) + suffix;
    var bytes = Encoding.UTF8.GetBytes(xml);
    Assert(bytes.Length == maximum, $"Fixture is {bytes.Length} bytes, expected {maximum}.");
    using var stream = new MemoryStream(bytes, writable: false);
    Assert(AdditionalStoreHandleGuard.TryParseEaInstallerData(
        stream, CancellationToken.None, out var ids, out var failure), failure ?? "exact-limit XML rejected");
    Assert(ids.Count == 0, "Comment-only fixture unexpectedly produced Content IDs.");
}

static void TestEaUtf16ByteOverflow()
{
    const string prefix = "<root><contentID>EARLY-123</contentID><!--";
    const string suffix = "--></root>";
    var xml = prefix + new string('x', 2_100_000) + suffix;
    var bytes = Encoding.Unicode.GetBytes(xml);
    Assert(xml.Length < AdditionalStoreHandleGuard.MaxEaInstallerDataBytes,
        "Decoded character count should stay below the character limit.");
    Assert(bytes.LongLength > AdditionalStoreHandleGuard.MaxEaInstallerDataBytes,
        "UTF-16 fixture must exceed the physical byte limit.");
    using var stream = new NonSeekableStream(new MemoryStream(bytes, writable: false));
    var success = AdditionalStoreHandleGuard.TryParseEaInstallerData(
        stream, CancellationToken.None, out var ids, out var failure);
    Assert(!success, "UTF-16 physical byte overflow was accepted.");
    Assert(ids.Count == 0, "Parser exposed partial Content IDs after physical byte overflow.");
    Assert(failure?.Contains("byte limit", StringComparison.OrdinalIgnoreCase) == true,
        "Expected a physical byte-limit failure.");
}

static void TestEaAsyncBoundaryCancellation()
{
    using var cancellation = new CancellationTokenSource();
    using var stream = new CancellingBoundaryStream(
        checked((int)AdditionalStoreHandleGuard.MaxEaInstallerDataBytes), cancellation);
    var cancelled = false;
    try
    {
        _ = AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(stream, cancellation.Token)
            .GetAwaiter().GetResult();
    }
    catch (OperationCanceledException)
    {
        cancelled = true;
    }
    Assert(cancelled, "Cancellation at the EOF boundary probe was not propagated.");
    Assert(stream.CanRead, "Async parser closed the caller-owned stream after cancellation.");
}

static void TestEaAsyncShortReads()
{
    const string xml = "<root><contentID>SHORT-READ-123</contentID></root>";
    using var stream = new ChunkedAsyncStream(Encoding.UTF8.GetBytes(xml), maximumChunkSize: 3);
    var result = AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(stream, CancellationToken.None)
        .GetAwaiter().GetResult();
    Assert(result.Success, result.FailureReason ?? "EA parser rejected a valid short-read stream.");
    Assert(result.ContentIds.Count == 1 && result.ContentIds[0] == "SHORT-READ-123",
        "The parser did not reconstruct XML across short reads.");
    Assert(stream.CanRead, "Async parser closed the caller-owned short-read stream.");
}

static void TestEaAsyncReadFailureNoPartialResults()
{
    const string partialXml = "<root><contentID>PARTIAL-123</contentID>";
    using var stream = new ThrowingAsyncStream(Encoding.UTF8.GetBytes(partialXml));
    var result = AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(stream, CancellationToken.None)
        .GetAwaiter().GetResult();
    Assert(!result.Success, "A source read failure was accepted as a valid EA document.");
    Assert(result.ContentIds.Count == 0, "Partial Content IDs escaped after a source read failure.");
    Assert(!string.IsNullOrWhiteSpace(result.FailureReason), "The source read failure was not described.");
    Assert(stream.CanRead, "Async parser closed the caller-owned failing stream.");
}

static void TestEaAsyncOwnership()
{
    const string xml = "<root><contentID>ASYNC-123</contentID></root>";
    using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    var result = AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(stream, CancellationToken.None)
        .GetAwaiter().GetResult();
    Assert(result.Success, result.FailureReason ?? "Async EA parser failed.");
    Assert(result.ContentIds.Count == 1 && result.ContentIds[0] == "ASYNC-123",
        "Unexpected async Content ID results.");
    Assert(stream.CanRead, "Async parser closed the caller-owned stream.");
}

static void TestEaGuardedFileIntegration()
{
    var root = Path.Combine(Path.GetTempPath(), "Aether-EA-Guard-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(root, "__Installer"));
    try
    {
        File.WriteAllText(Path.Combine(root, "__Installer", "installerdata.xml"),
            "<root><contentID>HANDLE-EA-123</contentID></root>", new UTF8Encoding(false));
        Assert(AdditionalStoreHandleGuard.TryReadEaInstallerContentIds(
            root, CancellationToken.None, out var ids, out var failure), failure ?? "Guarded EA read failed.");
        Assert(ids.Count == 1 && ids[0] == "HANDLE-EA-123", "Guarded EA read returned unexpected IDs.");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void TestBattleNetGuardedFileIntegration()
{
    var commonData = Path.Combine(Path.GetTempPath(), "Aether-BN-Guard-" + Guid.NewGuid().ToString("N"));
    var databaseDirectory = Path.Combine(commonData, "Battle.net", "Agent");
    Directory.CreateDirectory(databaseDirectory);
    try
    {
        var database = BuildBattleNetDatabase(("wow", @"C:\Games\World of Warcraft"));
        File.WriteAllBytes(Path.Combine(databaseDirectory, "product.db"), database);
        Assert(AdditionalStoreHandleGuard.TryReadBattleNetProductDatabase(
            commonData, CancellationToken.None, out var guardedBytes, out var failure),
            failure ?? "Guarded Battle.net read failed.");
        Assert(guardedBytes is not null && guardedBytes.SequenceEqual(database),
            "Guarded Battle.net read did not return the exact database bytes.");
        Assert(AdditionalStoreScanner.TryParseBattleNetProductDatabase(
            guardedBytes!, CancellationToken.None, out var products, out failure),
            failure ?? "Battle.net parser rejected guarded bytes.");
        Assert(products.Count == 1 && products[0].ProductCode == "wow",
            "Guarded Battle.net read and parser did not preserve the product record.");
    }
    finally
    {
        Directory.Delete(commonData, recursive: true);
    }
}

static void TestGuardedExecutableLease()
{
    var root = Path.Combine(Path.GetTempPath(), "Aether-PE-Guard-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    try
    {
        Assert(AdditionalStoreHandleGuard.TryValidateInstallDirectory(
            root, out var normalizedRoot, out var directoryFailure),
            directoryFailure ?? "A valid temporary directory was rejected.");
        Assert(!string.IsNullOrWhiteSpace(normalizedRoot), "Validated directory path was empty.");

        var hostPath = Environment.ProcessPath;
        Assert(!string.IsNullOrWhiteSpace(hostPath) &&
               Path.GetExtension(hostPath).Equals(".exe", StringComparison.OrdinalIgnoreCase),
            "The Windows test process path is not an executable.");
        File.Copy(hostPath!, Path.Combine(root, "ValidationHost.exe"));

        Assert(AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
            normalizedRoot, "ValidationHost.exe", out var lease, out var executableFailure),
            executableFailure ?? "A valid PE executable was rejected.");
        using (lease)
        {
            Assert(lease is not null && !lease.IsDisposed, "Executable lease was not returned as an active lease.");
            Assert(lease!.FullPath.EndsWith("ValidationHost.exe", StringComparison.OrdinalIgnoreCase),
                "Executable lease returned an unexpected path.");
        }
        Assert(lease!.IsDisposed, "Executable lease did not report disposal.");
    }
    finally
    {
        Directory.Delete(root, recursive: true);
    }
}

static void TestGuardedExecutableLaunch()
{
    var root = Path.Combine(Path.GetTempPath(), "Aether-Guarded-Launch-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    Process? launched = null;
    try
    {
        var systemExecutable = Path.Combine(Environment.SystemDirectory, "whoami.exe");
        Assert(File.Exists(systemExecutable), "Windows whoami.exe fixture is unavailable.");
        var target = Path.Combine(root, "GuardedWhoAmI.exe");
        var movedTarget = target + ".moved";
        File.Copy(systemExecutable, target);

        var started = ProcessLaunchService.TryStartGuardedExecutableCore(
            target,
            false,
            startInfo =>
            {
                startInfo.ArgumentList.Add("/user");
                startInfo.RedirectStandardOutput = true;
                startInfo.RedirectStandardError = true;
                startInfo.CreateNoWindow = true;
            },
            startInfo =>
            {
                Assert(!startInfo.UseShellExecute,
                    "Guarded EXE launch must use direct CreateProcess rather than ShellExecute.");
                Assert(string.Equals(Path.GetFullPath(startInfo.FileName), target,
                    StringComparison.OrdinalIgnoreCase), "CreateProcess received an unexpected executable path.");

                var writeWasBlocked = false;
                try
                {
                    using var writer = new FileStream(target, FileMode.Open, FileAccess.Write,
                        FileShare.ReadWrite | FileShare.Delete);
                }
                catch (IOException)
                {
                    writeWasBlocked = true;
                }
                catch (UnauthorizedAccessException)
                {
                    writeWasBlocked = true;
                }
                Assert(writeWasBlocked,
                    "The guarded executable remained writable while CreateProcess was being invoked.");

                var renameWasBlocked = false;
                try
                {
                    File.Move(target, movedTarget);
                }
                catch (IOException)
                {
                    renameWasBlocked = true;
                }
                catch (UnauthorizedAccessException)
                {
                    renameWasBlocked = true;
                }
                Assert(renameWasBlocked,
                    "The guarded executable could be renamed while CreateProcess was being invoked.");

                return Process.Start(startInfo);
            },
            out launched,
            out var failureReason);

        Assert(started, failureReason ?? "Guarded CreateProcess invocation failed.");
        Assert(launched is not null, "Guarded launch did not return a process object.");
        Assert(launched!.WaitForExit(15_000), "The guarded whoami child did not exit within 15 seconds.");
        var childOutput = launched.StandardOutput.ReadToEnd();
        Assert(!string.IsNullOrWhiteSpace(childOutput), "The guarded whoami fixture returned no output.");
        Assert(launched.ExitCode == 0, "The guarded whoami child returned a non-zero exit code.");
        Assert(File.Exists(target), "The original executable path changed during guarded process creation.");
        Assert(!File.Exists(movedTarget), "The executable was unexpectedly renamed during guarded process creation.");

        var bypassStarterCalled = false;
        var bypassAccepted = ProcessLaunchService.TryStartGuardedExecutableCore(
            target,
            false,
            startInfo => startInfo.FileName = target + ".unvalidated",
            startInfo =>
            {
                bypassStarterCalled = true;
                return Process.Start(startInfo);
            },
            out var bypassProcess,
            out var bypassFailure);
        bypassProcess?.Dispose();
        Assert(!bypassAccepted && !bypassStarterCalled && bypassProcess is null,
            "The guarded launcher allowed process configuration to replace the validated image path.");
        Assert(bypassFailure?.Contains("bypass", StringComparison.OrdinalIgnoreCase) == true,
            "The altered process target did not return a useful rejection reason.");

        var shellRoot = Path.Combine(Path.GetTempPath(), "Aether-Guarded-Shell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shellRoot);
        try
        {
            var shellTarget = Path.Combine(shellRoot, "GuardedCmd.exe");
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), shellTarget);
            var shellStarted = ProcessLaunchService.TryStartGuardedExecutableCore(
                shellTarget,
                true,
                startInfo =>
                {
                    startInfo.Arguments = "/c exit 0";
                    startInfo.WindowStyle = ProcessWindowStyle.Hidden;
                },
                startInfo =>
                {
                    Assert(startInfo.UseShellExecute,
                        "The WPF compatibility launch path must preserve shell/UAC execution mode.");
                    var renameWasBlocked = false;
                    try
                    {
                        File.Move(shellTarget, shellTarget + ".moved");
                    }
                    catch (IOException)
                    {
                        renameWasBlocked = true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        renameWasBlocked = true;
                    }
                    Assert(renameWasBlocked,
                        "ShellExecute was invoked without the guarded executable path being pinned.");
                    return Process.Start(startInfo);
                },
                out var shellChild,
                out var shellFailure);
            Assert(shellStarted, shellFailure ?? "Guarded ShellExecute invocation failed.");
            var shellProcess = shellChild ?? throw new InvalidOperationException(
                "Guarded ShellExecute did not return a process object.");
            using (shellProcess)
            {
                Assert(shellProcess.WaitForExit(15_000), "The guarded cmd child did not exit within 15 seconds.");
                Assert(shellProcess.ExitCode == 0, "The guarded cmd child returned a non-zero exit code.");
            }
            Assert(File.Exists(shellTarget), "The ShellExecute fixture path changed during guarded startup.");
        }
        finally
        {
            if (Directory.Exists(shellRoot)) Directory.Delete(shellRoot, recursive: true);
        }
    }
    finally
    {
        launched?.Dispose();
        try
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
            // A Windows CI cleanup retry is preferable to masking the original launch assertion.
            Thread.Sleep(100);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}

static byte[] BuildBattleNetDatabase(params (string Code, string InstallPath)[] products)
{
    using var database = new MemoryStream();
    foreach (var product in products)
    {
        var settings = EncodeLengthDelimited(1, Encoding.UTF8.GetBytes(product.InstallPath));
        var productMessage = Concat(
            EncodeLengthDelimited(2, Encoding.UTF8.GetBytes(product.Code)),
            EncodeLengthDelimited(3, settings));
        database.Write(EncodeLengthDelimited(1, productMessage));
    }
    return database.ToArray();
}

static byte[] EncodeLengthDelimited(int fieldNumber, byte[] payload)
{
    using var stream = new MemoryStream();
    WriteVarint(stream, checked((ulong)((fieldNumber << 3) | 2)));
    WriteVarint(stream, checked((ulong)payload.Length));
    stream.Write(payload);
    return stream.ToArray();
}

static byte[] Concat(params byte[][] arrays)
{
    using var stream = new MemoryStream();
    foreach (var array in arrays) stream.Write(array);
    return stream.ToArray();
}

static void WriteVarint(Stream stream, ulong value)
{
    while (value >= 0x80)
    {
        stream.WriteByte((byte)((value & 0x7F) | 0x80));
        value >>= 7;
    }
    stream.WriteByte((byte)value);
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

sealed class NonSeekableStream : Stream
{
    private readonly Stream _inner;
    public NonSeekableStream(Stream inner) => _inner = inner;
    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
    public override int Read(Span<byte> buffer) => _inner.Read(buffer);
    public override int ReadByte() => _inner.ReadByte();
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _inner.ReadAsync(buffer, cancellationToken);
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        _inner.ReadAsync(buffer, offset, count, cancellationToken);
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}

sealed class ChunkedAsyncStream : Stream
{
    private readonly MemoryStream _inner;
    private readonly int _maximumChunkSize;

    public ChunkedAsyncStream(byte[] payload, int maximumChunkSize)
    {
        _inner = new MemoryStream(payload, writable: false);
        _maximumChunkSize = maximumChunkSize > 0 ? maximumChunkSize : throw new ArgumentOutOfRangeException(nameof(maximumChunkSize));
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Async test stream only.");
    public override int Read(Span<byte> buffer) => throw new NotSupportedException("Async test stream only.");
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.Length == 0) return 0;
        return await _inner.ReadAsync(buffer[..Math.Min(buffer.Length, _maximumChunkSize)], cancellationToken)
            .ConfigureAwait(false);
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) _inner.Dispose();
        base.Dispose(disposing);
    }
}

sealed class ThrowingAsyncStream : Stream
{
    private readonly byte[] _prefix;
    private int _position;
    private bool _disposed;

    public ThrowingAsyncStream(byte[] prefix) => _prefix = prefix;
    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Async test stream only.");
    public override int Read(Span<byte> buffer) => throw new NotSupportedException("Async test stream only.");
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_disposed) throw new ObjectDisposedException(nameof(ThrowingAsyncStream));
        if (_position >= _prefix.Length)
            throw new IOException("Synthetic source failure after a partial XML document.");
        var count = Math.Min(buffer.Length, _prefix.Length - _position);
        _prefix.AsMemory(_position, count).CopyTo(buffer);
        _position += count;
        return ValueTask.FromResult(count);
    }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) _disposed = true;
        base.Dispose(disposing);
    }
}

sealed class CancellingBoundaryStream : Stream
{
    private readonly byte[] _payload;
    private readonly CancellationTokenSource _cancellation;
    private int _position;

    public CancellingBoundaryStream(int byteCount, CancellationTokenSource cancellation)
    {
        _payload = new byte[byteCount];
        _cancellation = cancellation;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("Async test stream only.");
    public override int Read(Span<byte> buffer) => throw new NotSupportedException("Async test stream only.");
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_position >= _payload.Length)
        {
            _cancellation.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
        }

        var count = Math.Min(buffer.Length, _payload.Length - _position);
        _payload.AsMemory(_position, count).CopyTo(buffer);
        _position += count;
        return ValueTask.FromResult(count);
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
