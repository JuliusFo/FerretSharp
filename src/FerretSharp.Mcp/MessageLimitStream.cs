namespace FerretSharp.Mcp;

/// <summary>
/// What an agent sends, up to <paramref name="most"/> bytes a message: MCP over streams is one JSON message per line, and the SDK
/// collects a line of any length in memory. A longer one reads as the end of the stream, which ends the session.
/// </summary>
/// <param name="ended">The agent is gone, or its session ends: nothing more is read. May be called more than once.</param>
internal sealed class MessageLimitStream(Stream inner, int most, Action exceeded, Action ended) : Stream
{
    private int _line;
    private bool _ended;

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_ended)
        {
            return 0;
        }

        int count;
        try
        {
            count = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ended(); // the pipe broke: the relay's process is gone
            throw;
        }

        return Checked(buffer.Span, count);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(Span<byte> buffer) => _ended ? 0 : Checked(buffer, inner.Read(buffer));

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    private int Checked(ReadOnlySpan<byte> buffer, int count)
    {
        if (count == 0 && buffer.Length > 0)
        {
            ended();
            return 0;
        }

        var read = buffer[..count];
        var end = read.LastIndexOf((byte)'\n');
        _line = end < 0 ? _line + count : count - end - 1;
        if (_line <= most)
        {
            return count;
        }

        _ended = true;
        exceeded();
        ended();
        return 0;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
