using FstSharp.Automata;
using FstSharp.Encoding;
using FstSharp.Io;

namespace FstSharp.Collections;

/// <summary>A read-only set of byte-string keys backed by a serialized FST.</summary>
/// <remarks>
/// An instance from <see cref="OpenFile"/> owns a memory map and must be disposed. Do not dispose it while any member or cursor is still reading, including on other threads: a live cursor would read unmapped memory.
/// After <see cref="Dispose"/> every member except <see cref="Count"/> throws <see cref="ObjectDisposedException"/>.
/// </remarks>
public sealed class FstSet : IDisposable
{
    private readonly ReadOnlyMemory<byte> _data;
    private readonly MappedFile? _file;
    private readonly FstLayout _layout;
    private bool _disposed;

    private FstSet(ReadOnlyMemory<byte> data, FstLayout layout)
    {
        _data = data;
        _layout = layout;
    }

    private FstSet(MappedFile file, FstLayout layout)
    {
        _file = file;
        _layout = layout;
    }

    /// <summary>Gets the number of keys. It stays available after <see cref="Dispose"/> because it comes from the already parsed footer.</summary>
    public ulong Count => _layout.KeyCount;

    /// <summary>Opens a serialized FST in constant time. Files that carry outputs can be opened as a set too.</summary>
    /// <param name="data">The complete file. It must stay unchanged while the set is in use.</param>
    /// <exception cref="InvalidDataException">The header or footer is invalid.</exception>
    public static FstSet Open(ReadOnlyMemory<byte> data) => new(data, FstLayout.Parse(new FstBytes(data.Span)));

    /// <summary>Memory-maps a serialized FST read-only and opens it in constant time, without a checksum pass. Files of any size are supported.</summary>
    /// <param name="path">The file to map. It is opened with read sharing only and must stay unchanged while the set is in use.</param>
    /// <returns>A set that must be disposed to release the map.</returns>
    /// <exception cref="InvalidDataException">The file is shorter than the minimum size, or its header or footer is invalid.</exception>
    public static FstSet OpenFile(string path)
    {
        var file = MappedFile.Open(path);
        try
        {
            return new FstSet(file, FstLayout.Parse(file.Bytes));
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    /// <summary>Determines whether the set contains <paramref name="key"/>.</summary>
    /// <exception cref="InvalidDataException">The file is corrupt.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed.</exception>
    public bool Contains(ReadOnlySpan<byte> key) => Node.TryLookup(Bytes(), _layout.RootAddress, key, out _);

    /// <summary>Streams every key in ascending byte order. Dispose the stream when done.</summary>
    public FstCursor<AlwaysMatch, AlwaysMatch> Stream() => Search<AlwaysMatch, AlwaysMatch>(default);

    /// <summary>Streams the keys in <c>[from, infinity)</c>. The span need not outlive the call.</summary>
    // ReSharper disable once BadListLineBreaks
    public FstCursor<AlwaysMatch, AlwaysMatch> StreamFrom(ReadOnlySpan<byte> from) => new(Bytes(), _layout.RootAddress, default, from, default, hasEnd: false);

    /// <summary>Streams the keys in <c>[from, to)</c>. The range is empty when <paramref name="to"/> is not greater than <paramref name="from"/>.</summary>
    public FstCursor<AlwaysMatch, AlwaysMatch> StreamRange(ReadOnlySpan<byte> from, ReadOnlySpan<byte> to) => Search<AlwaysMatch, AlwaysMatch>(default, from, to);

    /// <summary>Streams the keys that start with <paramref name="prefix"/>, including the prefix itself when it is a key.</summary>
    public FstCursor<AlwaysMatch, AlwaysMatch> StreamPrefix(ReadOnlySpan<byte> prefix) => FstCursor<AlwaysMatch, AlwaysMatch>.ForPrefix(Bytes(), _layout.RootAddress, default, prefix);

    /// <summary>Streams the keys the automaton matches, in ascending byte order.</summary>
    /// <typeparam name="TAutomaton">The automaton type.</typeparam>
    /// <typeparam name="TState">The automaton state type.</typeparam>
    /// <param name="automaton">The automaton to run over the keys.</param>
    public FstCursor<TAutomaton, TState> Search<TAutomaton, TState>(TAutomaton automaton)
        where TAutomaton : struct, IAutomaton<TState>
        where TState : struct
    // ReSharper disable once BadListLineBreaks
        => new(Bytes(), _layout.RootAddress, automaton, default, default, hasEnd: false);

    /// <summary>Streams the keys in <c>[from, to)</c> that the automaton matches, in ascending byte order.</summary>
    /// <typeparam name="TAutomaton">The automaton type.</typeparam>
    /// <typeparam name="TState">The automaton state type.</typeparam>
    /// <param name="automaton">The automaton to run over the keys.</param>
    /// <param name="from">The inclusive lower bound.</param>
    /// <param name="to">The exclusive upper bound.</param>
    public FstCursor<TAutomaton, TState> Search<TAutomaton, TState>(TAutomaton automaton, ReadOnlySpan<byte> from, ReadOnlySpan<byte> to)
        where TAutomaton : struct, IAutomaton<TState>
        where TState : struct
    // ReSharper disable once BadListLineBreaks
        => new(Bytes(), _layout.RootAddress, automaton, from, to, hasEnd: true);

    /// <summary>Checks the whole file against its CRC32C checksum.</summary>
    /// <exception cref="InvalidDataException">The checksum does not match.</exception>
    /// <exception cref="ObjectDisposedException">The set is disposed.</exception>
    public void Verify() => FstFormat.VerifyChecksum(Bytes());

    /// <summary>Releases the memory map of an instance created by <see cref="OpenFile"/>; for a memory-backed instance it only marks the set disposed. Calling it more than once is allowed.</summary>
    /// <remarks>Dispose every cursor first and do not call this while another thread is reading.</remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _file?.Dispose();
    }

    internal ulong RootAddress => _layout.RootAddress;

    internal FstBytes Bytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _file is null ? new FstBytes(_data.Span) : _file.Bytes;
    }
}
