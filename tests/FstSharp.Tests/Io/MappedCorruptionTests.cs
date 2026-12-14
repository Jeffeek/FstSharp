using FstSharp.Collections;
using FstSharp.Tests.Collections;

namespace FstSharp.Tests.Io;

public sealed class MappedCorruptionTests
{
    private const int _keyCount = 200;
    private const int _cap = _keyCount * 4 + 16;

    private static FstMap? TryOpen(string path)
    {
        try
        {
            return FstMap.OpenFile(path);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    [Fact]
    public void RandomBitFlipsOnMappedFilesThrowOnlyInvalidData()
    {
        SortedDictionary<byte[], ulong> entries = MappedFileTests.RandomEntries(_keyCount, 21);
        byte[] file = MappedFileTests.Build(entries, hasOutputs: true);
        byte[][] keys = [.. entries.Keys];
        string directory = Directory.CreateTempSubdirectory("fstsharp-").FullName;
        try
        {
            string path = Path.Combine(directory, "flipped.fst");
            var random = new Random(77);
            for (int flip = 0; flip < 300; flip++)
            {
                int bit = random.Next(file.Length * 8);
                byte[] damaged = (byte[])file.Clone();
                damaged[bit / 8] ^= (byte)(1 << (bit % 8));
                File.WriteAllBytes(path, damaged);
                using FstMap? map = TryOpen(path);
                if (map is null)
                {
                    continue;
                }

                try
                {
                    for (int i = 0; i < 50; i++)
                    {
                        map.TryGetValue(keys[random.Next(keys.Length)], out _);
                    }

                    FstCursorTests.CountCapped(map.Stream(), _cap);
                    FstCursorTests.CountCapped(map.StreamPrefix([0x41]), _cap);
                }
                catch (InvalidDataException)
                {
                    // ignored
                }

                Assert.Throws<InvalidDataException>(map.Verify);
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void TruncatedMappedFilesAreRejected()
    {
        byte[] file = MappedFileTests.Build(MappedFileTests.RandomEntries(_keyCount, 21), hasOutputs: true);
        int[] lengths = [.. Enumerable.Range(0, 65), file.Length - 1, file.Length - 20, file.Length - 21];
        string directory = Directory.CreateTempSubdirectory("fstsharp-").FullName;
        try
        {
            string path = Path.Combine(directory, "truncated.fst");
            foreach (int length in lengths)
            {
                File.WriteAllBytes(path, file[..length]);
                using FstMap? map = TryOpen(path);
                if (map is not null)
                {
                    Assert.Throws<InvalidDataException>(map.Verify);
                }
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void UniformFilesAreRejected()
    {
        string directory = Directory.CreateTempSubdirectory("fstsharp-").FullName;
        try
        {
            string path = Path.Combine(directory, "uniform.fst");
            foreach (byte fill in new byte[] { 0x00, 0xFF })
            {
                byte[] data = new byte[4096];
                Array.Fill(data, fill);
                File.WriteAllBytes(path, data);
                Assert.Throws<InvalidDataException>(() => FstMap.OpenFile(path).Dispose());
            }
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
