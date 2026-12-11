using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AgeDigitalTwins.Storage;

namespace AgeDigitalTwins.Test.Storage;

/// <summary>
/// Tests for <see cref="BufferedAppendStream"/>, the append sink used for import-job
/// output logs.
///
/// The point of the class is that appends carry no position/ETag precondition: the
/// Azure SDK's <c>AppendBlobClient.OpenWrite(overwrite: false)</c> stream binds the
/// blob ETag at open and then fails every append with 412 ConditionNotMet once any
/// other writer has appended (that is the #137 resume failure). These tests pin the
/// stream's contract instead: whole-block appends, ordering, no lost bytes, no lost
/// buffer on a failed append.
/// </summary>
public class BufferedAppendStreamTests
{
    private sealed class RecordingSink
    {
        private readonly List<byte[]> _blocks = new();
        public int FailuresRemaining { get; set; }
        public Exception? Failure { get; set; } = new InvalidOperationException("append failed");

        public List<byte[]> Blocks
        {
            get
            {
                lock (_blocks)
                {
                    return _blocks.Select(block => block.ToArray()).ToList();
                }
            }
        }

        public Task AppendAsync(ReadOnlyMemory<byte> block, CancellationToken cancellationToken)
        {
            lock (_blocks)
            {
                if (FailuresRemaining > 0)
                {
                    FailuresRemaining--;
                    throw Failure!;
                }

                _blocks.Add(block.ToArray());
            }

            return Task.CompletedTask;
        }

        public string Text => string.Concat(Blocks.Select(Encoding.UTF8.GetString));
    }

    [Fact]
    public async Task FlushAsync_AppendsBufferedBytesExactlyOnce()
    {
        var sink = new RecordingSink();
        await using var stream = new BufferedAppendStream(sink.AppendAsync);

        await stream.WriteAsync(Encoding.UTF8.GetBytes("first line\n"));
        Assert.Empty(sink.Blocks);
        Assert.Equal(11, stream.PendingBytes);

        await stream.FlushAsync();
        Assert.Single(sink.Blocks);
        Assert.Equal("first line\n", sink.Text);
        Assert.Equal(0, stream.PendingBytes);

        // Nothing buffered: a second flush must not append an empty block.
        await stream.FlushAsync();
        Assert.Single(sink.Blocks);
    }

    [Fact]
    public async Task DisposeAsync_FlushesRemainingBytes()
    {
        var sink = new RecordingSink();
        var stream = new BufferedAppendStream(sink.AppendAsync);
        await stream.WriteAsync(Encoding.UTF8.GetBytes("tail"));

        await stream.DisposeAsync();

        Assert.Single(sink.Blocks);
        Assert.Equal("tail", sink.Text);
    }

    [Fact]
    public async Task WriteAsync_SplitsWritesIntoSinkSizedBlocks()
    {
        var sink = new RecordingSink();
        await using var stream = new BufferedAppendStream(sink.AppendAsync, maxBlockSize: 8);

        await stream.WriteAsync(Encoding.UTF8.GetBytes("0123456789abcdefGH"));
        await stream.FlushAsync();

        var blocks = sink.Blocks;
        Assert.Equal(3, blocks.Count);
        Assert.Equal(8, blocks[0].Length);
        Assert.Equal(8, blocks[1].Length);
        Assert.Equal(2, blocks[2].Length);
        Assert.Equal("0123456789abcdefGH", sink.Text);
    }

    [Fact]
    public async Task FlushAsync_KeepsBytesWhenAppendFails_AndRetriesThem()
    {
        var sink = new RecordingSink { FailuresRemaining = 1 };
        await using var stream = new BufferedAppendStream(sink.AppendAsync);

        await stream.WriteAsync(Encoding.UTF8.GetBytes("payload"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => stream.FlushAsync());
        Assert.Equal(7, stream.PendingBytes);
        Assert.Empty(sink.Blocks);

        // A later flush retries the same bytes instead of dropping them.
        await stream.FlushAsync();
        Assert.Equal("payload", sink.Text);
    }

    [Fact]
    public async Task ConcurrentWriters_LoseNoBytesAndKeepRecordsIntact()
    {
        var sink = new RecordingSink();
        await using var stream = new BufferedAppendStream(sink.AppendAsync);

        var records = Enumerable.Range(0, 200).Select(i => $"record-{i:D4}|").ToArray();

        await Task.WhenAll(
            records.Select(record =>
                Task.Run(async () =>
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(record));
                    await stream.FlushAsync();
                })
            )
        );

        var text = sink.Text;
        Assert.Equal(records.Sum(record => record.Length), text.Length);
        foreach (var record in records)
        {
            Assert.Equal(1, CountOccurrences(text, record));
        }
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
