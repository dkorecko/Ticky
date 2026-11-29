using System.IO.Compression;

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

    /// <summary>
    /// Opens an archive whose list of files is at most this large. What an archive says about its list can be a lie, so
    /// what's read for it is what's limited. The archive's stream stays open.
    /// </summary>
    /// <exception cref="BudgetExceededException">The list is larger.</exception>
    public static ZipArchive OpenArchive(Stream stream, long maxListSize)
    {
        var listing = new ReadBudgetStream(stream) { Budget = maxListSize };
        ZipArchive? archive = null;

        try
        {
            archive = new ZipArchive(listing, ZipArchiveMode.Read, leaveOpen: true);
            _ = archive.Entries;
            listing.Budget = null;
            return archive;
        }
        catch (Exception ex)
        {
            archive?.Dispose();

            // .NET wraps it as a damaged archive while it looks for the list.
            if (ex.InnerException is BudgetExceededException)
                throw new BudgetExceededException();

            throw;
        }
    }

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
