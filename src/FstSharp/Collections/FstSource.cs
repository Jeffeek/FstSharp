using FstSharp.Encoding;

namespace FstSharp.Collections;

/// <summary>An input to a set operation: an <see cref="FstMap"/> or an <see cref="FstSet"/>. Both convert to it implicitly.</summary>
public readonly struct FstSource
{
    private readonly FstMap? _map;
    private readonly FstSet? _set;

    private FstSource(FstMap? map, FstSet? set)
    {
        _map = map;
        _set = set;
    }

    internal ulong RootAddress => _map?.RootAddress ?? _set!.RootAddress;

    /// <summary>Wraps a map.</summary>
    public static implicit operator FstSource(FstMap map) => FromFstMap(map);

    /// <summary>Wraps a set.</summary>
    public static implicit operator FstSource(FstSet set) => FromFstSet(set);

    /// <summary>Wraps a map.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="map"/> is null.</exception>
    public static FstSource FromFstMap(FstMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new FstSource(map, null);
    }

    /// <summary>Wraps a set.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="set"/> is null.</exception>
    public static FstSource FromFstSet(FstSet set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return new FstSource(null, set);
    }

    internal FstBytes Bytes()
    {
        if (_map is not null)
        {
            return _map.Bytes();
        }

        if (_set is null)
        {
            throw new ArgumentException("The source is default; wrap an FstMap or an FstSet.");
        }

        return _set.Bytes();
    }
}
