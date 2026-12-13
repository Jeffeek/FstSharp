using System.IO.MemoryMappedFiles;
using FstSharp.Encoding;

namespace FstSharp.Io;

internal sealed unsafe class MappedFile : IDisposable
{
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _pointer;
    private readonly ulong _length;
    private bool _disposed;

    // ReSharper disable once BadListLineBreaks
    private MappedFile(MemoryMappedFile map, MemoryMappedViewAccessor view, byte* pointer, ulong length)
    {
        _map = map;
        _view = view;
        _pointer = pointer;
        _length = length;
    }

    public FstBytes Bytes => new(_pointer, _length);

    public static MappedFile Open(string path)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        MemoryMappedFile? map = null;
        MemoryMappedViewAccessor? view = null;
        try
        {
            long length = stream.Length;
            if (length < FstFormat.MinFileSize)
            {
                throw new InvalidDataException("File is too short.");
            }

            // ReSharper disable once BadListLineBreaks
            map = MemoryMappedFile.CreateFromFile(stream, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, leaveOpen: false);
            view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            byte* pointer = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            return new MappedFile(map, view, pointer + view.PointerOffset, (ulong)length);
        }
        catch
        {
            view?.Dispose();
            map?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    // ponytail: no per-read handle ref counting; add SafeHandle AddRef/Release around reads if concurrent dispose must be safe
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _map.Dispose();
    }
}
