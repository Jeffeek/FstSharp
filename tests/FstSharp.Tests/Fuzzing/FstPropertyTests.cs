using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using FsCheck;
using FsCheck.Xunit;
using Microsoft.FSharp.Core;
using FstSharp.Builder;
using FstSharp.Collections;
using FstSharp.Encoding;

namespace FstSharp.Tests.Fuzzing;

/// <summary>Property-based fuzzing with FsCheck: random inputs, invariants that must always hold.</summary>
public sealed class FstPropertyTests
{
    private static readonly Comparer<byte[]> _ordinal = Comparer<byte[]>.Create(static (x, y) => x.AsSpan().SequenceCompareTo(y));

    private static SortedDictionary<byte[], ulong> Entries(NonNull<byte[]>[] keys, ulong[] values)
    {
        var entries = new SortedDictionary<byte[], ulong>(_ordinal);
        for (int i = 0; i < keys.Length; i++)
        {
            entries[keys[i].Get] = values.Length == 0 ? 0 : values[i % values.Length];
        }

        return entries;
    }

    private static byte[] Build(SortedDictionary<byte[], ulong> entries)
    {
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, true))
        {
            foreach (KeyValuePair<byte[], ulong> entry in entries)
            {
                builder.Insert(entry.Key, entry.Value);
            }

            builder.Finish();
        }

        return stream.ToArray();
    }

    [Property(MaxTest = 300)]
    public void Map_RoundTripsArbitraryKeysAndValues(NonNull<byte[]>[] keys, ulong[] values)
    {
        SortedDictionary<byte[], ulong> entries = Entries(keys, values);
        using var map = FstMap.Open(Build(entries));
        map.Verify();
        Assert.Equal((ulong)entries.Count, map.Count);

        foreach ((byte[] key, ulong value) in entries)
        {
            Assert.True(map.TryGetValue(key, out ulong actual));
            Assert.Equal(value, actual);
        }

        using FstCursor<FstSharp.Automata.AlwaysMatch, FstSharp.Automata.AlwaysMatch> cursor = map.Stream();
        foreach ((byte[] key, ulong value) in entries)
        {
            Assert.True(cursor.MoveNext());
            Assert.True(cursor.Key.SequenceEqual(key));
            Assert.Equal(value, cursor.Value);
        }

        Assert.False(cursor.MoveNext());
    }

    [Property(MaxTest = 500)]
    public void Map_CorruptedFileOnlyThrowsInvalidData(NonNull<byte[]>[] keys, ulong[] values, NonNull<byte[]> probe, int position, byte mask)
    {
        byte[] file = Build(Entries(keys, values));
        // ReSharper disable once RedundantCast
        file[(int)((uint)position % (uint)file.Length)] ^= mask == 0 ? (byte)1 : mask;

        try
        {
            using var map = FstMap.Open(file);
            _ = map.ContainsKey(probe.Get);
            using FstCursor<FstSharp.Automata.AlwaysMatch, FstSharp.Automata.AlwaysMatch> cursor = map.Stream();
            // ponytail: iteration cap guards against corrupt cycles hanging the run; raise if real files get bigger.
            for (int i = 0; i < 10_000 && cursor.MoveNext(); i++)
            {
            }
        }
        catch (InvalidDataException)
        {
            // Expected: corruption must surface as InvalidDataException, never as anything else.
        }
    }

    [Property]
    public void PackedUInt_RoundTrips(ulong value)
    {
        int width = PackedUInt.PackSize(value);
        Span<byte> buffer = stackalloc byte[8];
        PackedUInt.Write(buffer, value, width);
        Assert.Equal(value, PackedUInt.Read(buffer, width));
    }

    /// <summary>Re-runs every [Property] above with fresh random seeds until FSTSHARP_FUZZ_SECONDS elapse.</summary>
    [Fact, Trait("Category", "Fuzz")]
    public void Fuzz_AllPropertiesForDuration()
    {
        string? raw = Environment.GetEnvironmentVariable("FSTSHARP_FUZZ_SECONDS");
        Assert.SkipUnless(int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) && seconds > 0, "Set FSTSHARP_FUZZ_SECONDS to run timed fuzzing.");

        MethodInfo[] properties = [.. typeof(FstPropertyTests).GetMethods().Where(static m => m.IsDefined(typeof(PropertyAttribute)))];
        Config config = Config.QuickThrowOnFailure.WithMaxTest(1000);
        var budget = TimeSpan.FromSeconds(seconds);
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < budget)
        {
            foreach (MethodInfo property in properties)
            {
                Check.Method(config, property, FSharpOption<object>.Some(this));
            }
        }
    }
}
