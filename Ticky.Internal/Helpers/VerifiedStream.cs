using System.IO.Compression;

namespace Ticky.Internal.Helpers;

/// <summary>
/// Reads another stream, fails once more than <c>limit</c> bytes came out of it, and keeps their checksum. For unpacking
/// untrusted archives: .NET checks neither the size an entry states nor its checksum. The other stream stays open.
/// </summary>
public sealed class VerifiedStream(Stream inner, long limit) : Stream
{
    /// <summary>More than the limit was read.</summary>
    public sealed class LimitExceededException(long limit) : IOException($"The data is larger than {limit} bytes.");

    private static readonly uint[] CrcTable = CreateCrcTable();

    private long _read;
    private uint _crc = uint.MaxValue;

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _read;
        set => throw new NotSupportedException();
    }

    /// <summary>Checks that what was read is all of the entry, undamaged.</summary>
    /// <exception cref="InvalidDataException">The entry is shorter than it says, or its checksum is wrong.</exception>
    public void Verify(ZipArchiveEntry entry)
    {
        if (_read != entry.Length || ~_crc != entry.Crc32)
            throw new InvalidDataException($"{entry.FullName} is damaged.");
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var count = inner.Read(buffer);
        Add(buffer[..count]);
        return count;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = await inner.ReadAsync(buffer, cancellationToken);
        Add(buffer.Span[..count]);
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    private void Add(ReadOnlySpan<byte> bytes)
    {
        _read += bytes.Length;

        if (_read > limit)
            throw new LimitExceededException(limit);

        foreach (var value in bytes)
            _crc = CrcTable[(byte)(_crc ^ value)] ^ (_crc >> 8);
    }

    /// <summary>The CRC-32 table of the ZIP format.</summary>
    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];

        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;

            for (var bit = 0; bit < 8; bit++)
                value = (value & 1) == 1 ? 0xEDB88320 ^ (value >> 1) : value >> 1;

            table[i] = value;
        }

        return table;
    }

    public override void Flush() { }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
