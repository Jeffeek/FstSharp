namespace FstSharp.Collections;

/// <summary>Streaming set operations over any number of maps and sets. Keys come out in ascending byte order without materializing either input.</summary>
/// <remarks>Every input may be an <see cref="FstMap"/> or an <see cref="FstSet"/>. Inputs must stay open and unchanged until the cursor is disposed.</remarks>
public static class FstOp
{
    /// <summary>Streams the keys found in at least one input.</summary>
    /// <exception cref="ObjectDisposedException">An input is disposed.</exception>
    /// <exception cref="ArgumentException">An input is a default <see cref="FstSource"/>.</exception>
    public static FstOpCursor Union(params ReadOnlySpan<FstSource> inputs) => new(FstOpKind.Union, inputs);

    /// <summary>Streams the keys found in every input. No inputs give an empty stream.</summary>
    /// <exception cref="ObjectDisposedException">An input is disposed.</exception>
    /// <exception cref="ArgumentException">An input is a default <see cref="FstSource"/>.</exception>
    public static FstOpCursor Intersection(params ReadOnlySpan<FstSource> inputs) => new(FstOpKind.Intersection, inputs);

    /// <summary>Streams the keys of the first input that are in no other input.</summary>
    /// <exception cref="ObjectDisposedException">An input is disposed.</exception>
    /// <exception cref="ArgumentException">An input is a default <see cref="FstSource"/>.</exception>
    public static FstOpCursor Difference(params ReadOnlySpan<FstSource> inputs) => new(FstOpKind.Difference, inputs);

    /// <summary>Streams the keys found in an odd number of inputs.</summary>
    /// <exception cref="ObjectDisposedException">An input is disposed.</exception>
    /// <exception cref="ArgumentException">An input is a default <see cref="FstSource"/>.</exception>
    public static FstOpCursor SymmetricDifference(params ReadOnlySpan<FstSource> inputs) => new(FstOpKind.SymmetricDifference, inputs);
}

internal enum FstOpKind
{
    Union,
    Intersection,
    Difference,
    SymmetricDifference,
}
