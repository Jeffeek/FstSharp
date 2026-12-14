namespace FstSharp.Collections;

/// <summary>The value one input of a set operation holds for the current key.</summary>
/// <param name="Index">The position of the input in the operation's argument list.</param>
/// <param name="Value">The value that input stores for the key, the same as its own <c>Stream()</c> would report.</param>
public readonly record struct IndexedValue(int Index, ulong Value);
