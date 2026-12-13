using System.Buffers;
using FstSharp.Encoding;

namespace FstSharp.Builder;

internal sealed class FstWriter : IDisposable
{
    private const int _bufferSize = 1 << 16;

    private readonly Stream _stream;
    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(_bufferSize);
    private int _used;
    private long _flushed;
    private uint _crc = 0xFFFFFFFFu;

    public FstWriter(Stream stream)
    {
        _stream = stream;
    }

    public long Position => _flushed + _used;

    public Span<byte> GetSpan(int size)
    {
        if (_buffer.Length - _used < size)
        {
            Flush();
        }

        return _buffer.AsSpan(_used, size);
    }

    public void Advance(int count)
    {
        _used += count;
    }

    public void Complete(ulong keyCount, ulong rootAddress)
    {
        Flush();
        Span<byte> footer = stackalloc byte[FstFormat.FooterSize];
        FstFormat.WriteFooter(footer, keyCount, rootAddress, 0);
        uint crc = ~Crc32C.Append(_crc, footer[..(FstFormat.FooterSize - 4)]);
        FstFormat.WriteFooter(footer, keyCount, rootAddress, crc);
        _stream.Write(footer);
        _flushed += footer.Length;
        _stream.Flush();
    }

    public void Dispose()
    {
        if (_buffer.Length == 0)
        {
            return;
        }

        ArrayPool<byte>.Shared.Return(_buffer);
        _buffer = [];
    }

    private void Flush()
    {
        ReadOnlySpan<byte> pending = _buffer.AsSpan(0, _used);
        _crc = Crc32C.Append(_crc, pending);
        _stream.Write(pending);
        _flushed += _used;
        _used = 0;
    }
}
