namespace Ticky.Internal.Helpers;

/// <summary>
/// Passes another seekable stream through, failing once more bytes were read than <see cref="Budget"/> allows. For
/// listing an untrusted archive's files, which .NET holds in memory, whatever the archive says about how many there are.
/// </summary>
public sealed class ReadBudgetStream(Stream inner) : Stream
{
    /// <summary>The list of files is too long.</summary>
    public sealed class BudgetExceededException() : IOException("More was read than allowed.");

    /// <summary>How many more bytes may be read; null for any number.</summary>
    public long? Budget { get; set; }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => inner.Length;

    public override long Position
    {
        get => inner.Position;
        set => inner.Position = value;
    }

    public override int Read(byte[] buffer, int offset, int count) => Spend(inner.Read(buffer, offset, count));

    public override int Read(Span<byte> buffer) => Spend(inner.Read(buffer));

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        Spend(await inner.ReadAsync(buffer, cancellationToken));

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

    private int Spend(int read)
    {
        Budget -= read;

        if (Budget < 0)
            throw new BudgetExceededException();

        return read;
    }

    public override void Flush() { }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
