using FstSharp.Automata;
using FstSharp.Collections;
using FstSharp.Encoding;

namespace FstSharp.Tests.Encoding;

public sealed class CorruptReadTests
{
    [Fact]
    public void ReadsOutsideTheFileThrow()
    {
        byte[] data = new byte[4];
        Assert.Equal(0, new FstBytes(data)[3]);
        Assert.Throws<InvalidDataException>(() => new FstBytes(data)[4]);
        Assert.Equal(0, new FstBytes(data).Slice(4, 0).Length);
        Assert.Throws<InvalidDataException>(() => _ = new FstBytes(data).Slice(5, 0).Length);
        Assert.Throws<InvalidDataException>(() => _ = new FstBytes(data).Slice(2, 3).Length);
    }

    [Fact]
    public void OneTransNextWithoutPrecedingNodeThrows()
    {
        // Header, a OneTransNext state byte (common input index 1) as the only body byte, footer pointing the root at it.
        byte[] file = new byte[FstFormat.MinFileSize + 1];
        FstFormat.WriteHeader(file, hasOutputs: true);
        file[FstFormat.HeaderSize] = 0xC1;
        FstFormat.WriteFooter(file.AsSpan(FstFormat.HeaderSize + 1), 1, FstFormat.HeaderSize, 0);
        var map = FstMap.Open(file);
        Assert.Throws<InvalidDataException>(() => map.ContainsKey([0x00]));

        // Cursors decode through the Node constructor, not the lookup step.
        Assert.Throws<InvalidDataException>(() =>
        {
            using FstCursor<AlwaysMatch, AlwaysMatch> cursor = map.Stream();
            cursor.MoveNext();
        });
    }
}
