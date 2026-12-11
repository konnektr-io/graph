using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace AgeDigitalTwins.Storage;

/// <summary>
/// Write-only stream that appends whole blocks to a sink through a caller-supplied
/// delegate.
/// </summary>
/// <remarks>
/// <para>
/// This exists because <c>AppendBlobClient.OpenWrite(write: false)</c> binds the
/// append position to the blob's ETag *at open* and sends <c>If-Match</c> on every
/// block. A resumed import that opens the output log while the previous writer is
/// still appending therefore fails its first <c>AppendBlock</c> with Azure's
/// <c>412 ConditionNotMet</c> — and, because the SDK never refreshes the ETag after a
/// failed append, every subsequent append fails too (#137).
/// </para>
/// <para>
/// Appending without a position precondition removes that failure mode: the sink
/// always appends at its current end, so a stale writer can no longer poison a fresh
/// one. Ordering between competing writers is the job lock's business, not the log
/// stream's.
/// </para>
/// <para>
/// Writes are serialized (the import heartbeat timer logs at the same time as the
/// processing loop), buffered, and flushed as blocks no larger than
/// <see cref="MaxBlockSize"/>. A failed append keeps the buffered bytes so a retry is
/// possible instead of silently dropping log lines.
/// </para>
/// </remarks>
public sealed class BufferedAppendStream : Stream
{
    /// <summary>
    /// Default maximum block size, matching Azure's pre-2022-11-02 append-block limit.
    /// </summary>
    public const int DefaultMaxBlockSize = 4 * 1024 * 1024;

    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task> _appendBlock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int _maxBlockSize;

    private byte[] _buffer;
    private int _count;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="BufferedAppendStream"/> class.
    /// </summary>
    /// <param name="appendBlock">
    /// Appends one non-empty block to the sink. Must complete only after the sink has
    /// durably accepted the block.
    /// </param>
    /// <param name="maxBlockSize">
    /// Largest block the sink accepts. The stream splits larger writes.
    /// </param>
    public BufferedAppendStream(
        Func<ReadOnlyMemory<byte>, CancellationToken, Task> appendBlock,
        int maxBlockSize = DefaultMaxBlockSize
    )
    {
        _appendBlock = appendBlock ?? throw new ArgumentNullException(nameof(appendBlock));

        if (maxBlockSize < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxBlockSize),
                maxBlockSize,
                "Block size must be positive."
            );
        }

        _maxBlockSize = maxBlockSize;
        _buffer = new byte[Math.Min(maxBlockSize, 16 * 1024)];
    }

    /// <summary>
    /// Gets the largest block this stream sends, in bytes.
    /// </summary>
    public int MaxBlockSize => _maxBlockSize;

    /// <summary>
    /// Gets the number of bytes waiting to be appended.
    /// </summary>
    public int PendingBytes => Volatile.Read(ref _count);

    /// <inheritdoc />
    public override bool CanRead => false;

    /// <inheritdoc />
    public override bool CanSeek => false;

    /// <inheritdoc />
    public override bool CanWrite => true;

    /// <inheritdoc />
    public override long Length => throw new NotSupportedException();

    /// <inheritdoc />
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    /// <inheritdoc />
    public override void Flush() => FlushAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc />
    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await AppendBufferedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) =>
        WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None)
            .AsTask()
            .GetAwaiter()
            .GetResult();

    /// <inheritdoc />
    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        ThrowIfDisposed();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (buffer.Length > 0)
            {
                var take = Math.Min(_maxBlockSize - _count, buffer.Length);
                EnsureCapacity(_count + take);
                buffer[..take].CopyTo(_buffer.AsMemory(_count));
                _count += take;
                buffer = buffer[take..];

                if (_count == _maxBlockSize)
                {
                    await AppendBufferedAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException("Stream is write-only.");

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin) =>
        throw new NotSupportedException("Stream is append-only.");

    /// <inheritdoc />
    public override void SetLength(long value) =>
        throw new NotSupportedException("Stream is append-only.");

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            try
            {
                Flush();
            }
            finally
            {
                _disposed = true;
                _gate.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            try
            {
                await FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _disposed = true;
                _gate.Dispose();
            }
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    private async Task AppendBufferedAsync(CancellationToken cancellationToken)
    {
        if (_count == 0)
        {
            return;
        }

        // Copy so a concurrently appended block cannot alias the pending buffer, and
        // clear the buffer only after the sink accepted the copy: a failed append keeps
        // the lines for the next flush instead of losing them.
        var block = new byte[_count];
        Array.Copy(_buffer, block, _count);

        await _appendBlock(block, cancellationToken).ConfigureAwait(false);

        _count = 0;
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _buffer.Length)
        {
            return;
        }

        var grown = (int)Math.Min(_maxBlockSize, (long)Math.Max(required, _buffer.Length * 2L));
        Array.Resize(ref _buffer, grown);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
