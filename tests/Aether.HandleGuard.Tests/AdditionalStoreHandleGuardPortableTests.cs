using System.Text;
using System.Threading.Tasks;
using Aether.Launcher;

internal static class AdditionalStoreHandleGuardPortableTests
{
    public static List<string> Run()
    {
        var failures = new List<string>();
        var passed = 0;

        void Check(bool condition, string message)
        {
            if (condition)
            {
                passed++;
                Console.WriteLine("[PASS] " + message);
            }
            else
            {
                failures.Add(message);
                Console.WriteLine("[FAIL] " + message);
            }
        }

        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-EAST-123456</contentID><contentID>ofb-east-123456</contentID><contentID>bad/id</contentID><contentID>OFB-EAST-654321</contentID></installer>")))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                stream, CancellationToken.None, out var ids, out _);
            Check(parsed && ids.Count == 2
                && ids[0] == "OFB-EAST-123456"
                && ids[1] == "OFB-EAST-654321",
                "EA streaming parser extracts bounded Content IDs, deduplicates case-insensitively and ignores invalid identifiers");
            Check(stream.CanRead, "EA streaming parser does not take ownership of the caller's input stream");
        }

        using (var seekableSource = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-NONSEEK-123</contentID></installer>")))
        using (var nonSeekable = new NonSeekableReadStream(seekableSource))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                nonSeekable, CancellationToken.None, out var ids, out _);
            Check(parsed && ids.Count == 1 && ids[0] == "OFB-NONSEEK-123",
                "EA streaming parser accepts valid non-seekable input without requiring Length or Position");
            Check(nonSeekable.CanRead && seekableSource.CanRead,
                "EA parser leaves caller-owned non-seekable input open after parsing");
        }

        var overLimitUtf16Text = "<installer><contentID>OFB-BYTE-LIMIT-123</contentID>"
            + new string(' ', (int)(AdditionalStoreHandleGuard.MaxEaInstallerDataBytes / 2))
            + "</installer>";
        var overLimitUtf16Bytes = Encoding.Unicode.GetPreamble()
            .Concat(Encoding.Unicode.GetBytes(overLimitUtf16Text)).ToArray();
        Check(overLimitUtf16Bytes.LongLength > AdditionalStoreHandleGuard.MaxEaInstallerDataBytes
            && overLimitUtf16Text.Length < AdditionalStoreHandleGuard.MaxEaInstallerDataBytes,
            "UTF-16 regression fixture exceeds the byte limit while remaining below the decoded-character limit");
        using (var overLimitSource = new MemoryStream(overLimitUtf16Bytes, writable: false))
        using (var nonSeekableOverLimit = new NonSeekableReadStream(overLimitSource))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                nonSeekableOverLimit, CancellationToken.None, out var ids, out var failure);
            Check(!parsed && ids.Count == 0
                && failure?.Contains("byte limit", StringComparison.OrdinalIgnoreCase) == true,
                "EA parser enforces the physical byte cap on non-seekable UTF-16 streams and returns no partial IDs");
        }

        using (var cancelAfterRead = new CancellationTokenSource())
        using (var cancelSource = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-CANCEL-123</contentID></installer>")))
        using (var cancelStream = new NonSeekableReadStream(cancelSource, cancelAfterFirstRead: cancelAfterRead.Cancel))
        {
            var cancellationObserved = false;
            try
            {
                _ = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                    cancelStream, cancelAfterRead.Token, out _, out _);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
            }
            Check(cancellationObserved, "EA streaming parser propagates cancellation during non-seekable input consumption");
        }

        using (var dtdStream = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<!DOCTYPE installer [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><installer><contentID>&x;</contentID></installer>")))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                dtdStream, CancellationToken.None, out _, out _);
            Check(!parsed, "EA streaming parser rejects DTDs and external entity declarations");
        }

        using (var malformedStream = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-EAST-123456</installer>")))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                malformedStream, CancellationToken.None, out _, out _);
            Check(!parsed, "EA streaming parser rejects malformed XML rather than returning partial IDs");
        }

        using (var nestedContentStream = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-<part>EAST</part>-123456</contentID></installer>")))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                nestedContentStream, CancellationToken.None, out _, out var failure);
            Check(!parsed && failure?.Contains("nested markup", StringComparison.OrdinalIgnoreCase) == true,
                "EA streaming parser rejects nested markup inside Content ID elements");
        }

        var deepXml = "<n>" + string.Concat(Enumerable.Repeat("<n>", AdditionalStoreHandleGuard.MaxXmlDepth + 2))
            + "x" + string.Concat(Enumerable.Repeat("</n>", AdditionalStoreHandleGuard.MaxXmlDepth + 3));
        using (var deepStream = new MemoryStream(Encoding.UTF8.GetBytes(deepXml)))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                deepStream, CancellationToken.None, out _, out var failure);
            Check(!parsed && failure?.Contains("nesting depth", StringComparison.OrdinalIgnoreCase) == true,
                "EA streaming parser enforces its independent XML nesting-depth limit");
        }

        var tooManyIds = "<installer>" + string.Concat(Enumerable.Range(0, AdditionalStoreHandleGuard.MaxEaContentIds + 1)
            .Select(index => "<contentID>CONTENT-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "</contentID>"))
            + "</installer>";
        using (var tooManyStream = new MemoryStream(Encoding.UTF8.GetBytes(tooManyIds)))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                tooManyStream, CancellationToken.None, out _, out var failure);
            Check(!parsed && failure?.Contains("too many distinct", StringComparison.OrdinalIgnoreCase) == true,
                "EA streaming parser fails closed when the distinct Content ID cap is exceeded");
        }

        var overlongId = "<installer><contentID>" + new string('A', 101) + "</contentID></installer>";
        using (var overlongStream = new MemoryStream(Encoding.UTF8.GetBytes(overlongId)))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                overlongStream, CancellationToken.None, out _, out var failure);
            Check(!parsed && failure?.Contains("overlong", StringComparison.OrdinalIgnoreCase) == true,
                "EA streaming parser rejects overlong Content IDs instead of allocating unbounded results");
        }

        var excessiveNodes = "<installer>" + string.Concat(Enumerable.Repeat(
            "<x/>", AdditionalStoreHandleGuard.MaxXmlNodes + 1)) + "</installer>";
        using (var excessiveNodeStream = new MemoryStream(Encoding.UTF8.GetBytes(excessiveNodes)))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                excessiveNodeStream, CancellationToken.None, out _, out var failure);
            Check(!parsed && failure?.Contains("too many nodes", StringComparison.OrdinalIgnoreCase) == true,
                "EA streaming parser enforces the maximum XML node count");
        }

        using (var oversizedXmlStream = new MemoryStream(new byte[AdditionalStoreHandleGuard.MaxEaInstallerDataBytes + 1]))
        {
            var parsed = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                oversizedXmlStream, CancellationToken.None, out _, out var failure);
            Check(!parsed && failure?.Contains("excessive size", StringComparison.OrdinalIgnoreCase) == true,
                "EA streaming parser rejects oversized seekable streams before XML parsing");
        }

        using (var canceled = new CancellationTokenSource())
        using (var canceledStream = new MemoryStream(Encoding.UTF8.GetBytes("<installer />")))
        {
            canceled.Cancel();
            var cancellationObserved = false;
            try
            {
                _ = AdditionalStoreHandleGuard.TryParseEaInstallerData(
                    canceledStream, canceled.Token, out _, out _);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
            }
            Check(cancellationObserved, "EA streaming parser propagates cancellation before parsing begins");
        }

        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            var battleNetReadCanceled = false;
            var eaReadCanceled = false;
            try
            {
                _ = AdditionalStoreHandleGuard.TryReadBattleNetProductDatabase(
                    null, canceled.Token, out _, out _);
            }
            catch (OperationCanceledException)
            {
                battleNetReadCanceled = true;
            }
            try
            {
                _ = AdditionalStoreHandleGuard.TryReadEaInstallerContentIds(
                    null, canceled.Token, out _, out _);
            }
            catch (OperationCanceledException)
            {
                eaReadCanceled = true;
            }
            Check(battleNetReadCanceled && eaReadCanceled,
                "Battle.net and EA file readers propagate cancellation before path construction or native opens");
        }

        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            var installValidationCanceled = false;
            var executableOpenCanceled = false;
            try
            {
                _ = AdditionalStoreHandleGuard.TryValidateInstallDirectory(
                    null, out _, out _, canceled.Token);
            }
            catch (OperationCanceledException)
            {
                installValidationCanceled = true;
            }
            try
            {
                _ = AdditionalStoreHandleGuard.TryOpenExecutableWithinDirectory(
                    null, null, out _, out _, canceled.Token);
            }
            catch (OperationCanceledException)
            {
                executableOpenCanceled = true;
            }
            Check(installValidationCanceled && executableOpenCanceled,
                "Additional-store path helpers propagate cancellation before native filesystem opens");
        }

        Console.WriteLine($"PORTABLE RESULT: {passed} PASS, {failures.Count} FAIL");
        return failures;
    }

    public static async Task<List<string>> RunAsync()
    {
        var failures = new List<string>();
        var passed = 0;

        void Check(bool condition, string message)
        {
            if (condition)
            {
                passed++;
                Console.WriteLine("[PASS] " + message);
            }
            else
            {
                failures.Add(message);
                Console.WriteLine("[FAIL] " + message);
            }
        }

        using (var backing = new MemoryStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-ASYNC-123</contentID></installer>")))
        using (var shortReadSource = new NonSeekableReadStream(backing, maxBytesPerRead: 7))
        {
            var result = await AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(
                shortReadSource, CancellationToken.None).ConfigureAwait(false);
            Check(result.Success && result.ContentIds.Count == 1 && result.ContentIds[0] == "OFB-ASYNC-123",
                "EA async parser accepts non-seekable sources that return short reads");
            Check(shortReadSource.CanRead && backing.CanRead,
                "EA async parser preserves caller ownership of non-seekable input");
        }

        var exactPrefix = "<installer><contentID>OFB-ASYNC-EXACT-123</contentID></installer>";
        var exactPadding = checked((int)(AdditionalStoreHandleGuard.MaxEaInstallerDataBytes
            - Encoding.UTF8.GetByteCount(exactPrefix)));
        var exactLimitXml = exactPrefix + new string(' ', exactPadding);
        using (var exactBacking = new MemoryStream(Encoding.UTF8.GetBytes(exactLimitXml), writable: false))
        using (var exactSource = new NonSeekableReadStream(exactBacking))
        {
            var result = await AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(
                exactSource, CancellationToken.None).ConfigureAwait(false);
            Check(Encoding.UTF8.GetByteCount(exactLimitXml) == AdditionalStoreHandleGuard.MaxEaInstallerDataBytes
                && result.Success && result.ContentIds.Count == 1
                && result.ContentIds[0] == "OFB-ASYNC-EXACT-123",
                "EA async parser accepts a valid non-seekable document exactly at the physical byte cap");
        }

        using (var boundarySource = new BoundaryProbeCancellationStream(Encoding.UTF8.GetBytes(exactLimitXml)))
        using (var boundaryCancellation = new CancellationTokenSource())
        {
            var boundaryTask = AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(
                boundarySource, boundaryCancellation.Token);
            await boundarySource.BoundaryProbeStarted.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            boundaryCancellation.Cancel();
            var cancellationObserved = false;
            try
            {
                _ = await boundaryTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
            }

            Check(cancellationObserved && boundarySource.CanRead,
                "EA async parser forwards cancellation during the one-byte EOF probe at the exact byte cap");
        }

        using (var overLimitBacking = new MemoryStream(Encoding.UTF8.GetBytes(exactLimitXml + " "), writable: false))
        using (var overLimitSource = new NonSeekableReadStream(overLimitBacking))
        {
            var result = await AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(
                overLimitSource, CancellationToken.None).ConfigureAwait(false);
            Check(!result.Success && result.ContentIds.Count == 0
                && result.FailureReason?.Contains("byte limit", StringComparison.OrdinalIgnoreCase) == true,
                "EA async parser detects the first byte beyond the limit and suppresses all IDs");
        }

        using (var blockingSource = new BlockingCancellationStream())
        using (var cancellation = new CancellationTokenSource())
        {
            var parseTask = AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(
                blockingSource, cancellation.Token);
            await blockingSource.ReadStarted.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            cancellation.Cancel();
            var cancellationObserved = false;
            try
            {
                _ = await parseTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
            }
            Check(cancellationObserved && blockingSource.CanRead,
                "EA async parser forwards cancellation to an in-progress source read without taking ownership");
        }

        using (var failingSource = new FailAfterFirstReadStream(Encoding.UTF8.GetBytes(
                   "<installer><contentID>OFB-PARTIAL-123</contentID>")))
        {
            var result = await AdditionalStoreHandleGuard.TryParseEaInstallerDataAsync(
                failingSource, CancellationToken.None).ConfigureAwait(false);
            Check(!result.Success && result.ContentIds.Count == 0
                && result.FailureReason?.Contains("could not be read", StringComparison.OrdinalIgnoreCase) == true,
                "EA async parser fails closed and exposes no IDs when the source fails mid-stream");
        }

        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            var cancellationObserved = false;
            try
            {
                _ = await AdditionalStoreHandleGuard.TryReadEaInstallerContentIdsAsync(
                    null, canceled.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
            }
            Check(cancellationObserved,
                "EA async handle reader propagates cancellation before attempting a guarded file open");
        }

        Console.WriteLine($"ASYNC PORTABLE RESULT: {passed} PASS, {failures.Count} FAIL");
        return failures;
    }

    private sealed class NonSeekableReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly Action? _cancelAfterFirstRead;
        private readonly int _maxBytesPerRead;
        private int _readObserved;

        public NonSeekableReadStream(
            Stream inner, Action? cancelAfterFirstRead = null, int maxBytesPerRead = int.MaxValue)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _cancelAfterFirstRead = cancelAfterFirstRead;
            if (maxBytesPerRead <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxBytesPerRead));
            _maxBytesPerRead = maxBytesPerRead;
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = _inner.Read(buffer, offset, Math.Min(count, _maxBytesPerRead));
            ObserveRead();
            return read;
        }

        public override int Read(Span<byte> buffer)
        {
            var allowed = buffer[..Math.Min(buffer.Length, _maxBytesPerRead)];
            var read = _inner.Read(allowed);
            ObserveRead();
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(count));
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var allowed = buffer[..Math.Min(buffer.Length, _maxBytesPerRead)];
            var read = await _inner.ReadAsync(allowed, cancellationToken).ConfigureAwait(false);
            ObserveRead();
            return read;
        }

        private void ObserveRead()
        {
            if (Interlocked.Exchange(ref _readObserved, 1) == 0)
                _cancelAfterFirstRead?.Invoke();
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    private sealed class BoundaryProbeCancellationStream : Stream
    {
        private readonly byte[] _payload;
        private readonly TaskCompletionSource<bool> _boundaryProbeStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _position;

        public BoundaryProbeCancellationStream(byte[] payload)
        {
            _payload = payload ?? throw new ArgumentNullException(nameof(payload));
            if (_payload.Length != AdditionalStoreHandleGuard.MaxEaInstallerDataBytes)
                throw new ArgumentException("The fixture must end exactly at the physical byte cap.", nameof(payload));
        }

        public Task BoundaryProbeStarted => _boundaryProbeStarted.Task;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("This fixture only supports asynchronous reads.");
        public override int Read(Span<byte> buffer) =>
            throw new NotSupportedException("This fixture only supports asynchronous reads.");

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(buffer);
            if (offset < 0 || count < 0 || offset > buffer.Length - count)
                throw new ArgumentOutOfRangeException(offset < 0 ? nameof(offset) : nameof(count));
            return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_position < _payload.Length)
            {
                var count = Math.Min(buffer.Length, _payload.Length - _position);
                _payload.AsMemory(_position, count).CopyTo(buffer);
                _position += count;
                return count;
            }

            _boundaryProbeStarted.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class BlockingCancellationStream : Stream
    {
        private readonly TaskCompletionSource<bool> _readStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStarted => _readStarted.Task;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("This fixture only supports asynchronous reads.");
        public override int Read(Span<byte> buffer) =>
            throw new NotSupportedException("This fixture only supports asynchronous reads.");
        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _readStarted.TrySetResult(true);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FailAfterFirstReadStream : Stream
    {
        private readonly byte[] _payload;
        private bool _sent;

        public FailAfterFirstReadStream(byte[] payload) => _payload = payload;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("This fixture only supports asynchronous reads.");
        public override int Read(Span<byte> buffer) =>
            throw new NotSupportedException("This fixture only supports asynchronous reads.");
        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_sent)
                throw new IOException("Intentional fixture failure after the first read.");

            var read = Math.Min(buffer.Length, _payload.Length);
            _payload.AsMemory(0, read).CopyTo(buffer);
            _sent = true;
            return ValueTask.FromResult(read);
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
