using FstSharp.Automata;
using FstSharp.Builder;
using FstSharp.Collections;

using var stream = new MemoryStream();
using (var builder = new FstBuilder(stream, hasOutputs: true))
{
    builder.Insert("apple"u8, 1);
    builder.Insert("banana"u8, 2);
    builder.Insert("cherry"u8, 3);
    builder.Finish();
}

var map = FstMap.Open(stream.ToArray());
if (!map.TryGetValue([.. "banana"u8], out ulong value) || value != 2 || map.ContainsKey([.. "date"u8]))
{
    Console.Error.WriteLine("FAIL");
    return 1;
}

FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.StreamPrefix("b"u8);
try
{
    if (!cursor.MoveNext() || !cursor.Key.SequenceEqual("banana"u8) || cursor.Value != 2 || cursor.MoveNext())
    {
        Console.Error.WriteLine("FAIL");
        return 1;
    }
}
finally
{
    cursor.Dispose();
}

string path = Path.Combine(Path.GetTempPath(), $"fstsharp-aot-{Guid.NewGuid():N}.fst");
try
{
    File.WriteAllBytes(path, stream.ToArray());
    using var mapped = FstMap.OpenFile(path);
    if (!mapped.TryGetValue("cherry"u8, out ulong mappedValue) || mappedValue != 3 || mapped.ContainsKey("date"u8))
    {
        Console.Error.WriteLine("FAIL mapped");
        return 1;
    }
}
finally
{
    File.Delete(path);
}

Console.WriteLine("OK");
return 0;
