using System.Collections.Frozen;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

/// <summary>
/// Real corpora, each pinned to one commit and checked by SHA-256.
/// <c>words</c>: the dwyl/english-words list (370,105 lowercase a-z words).
/// <c>urls</c>: the URL column of faizann24/Using-machine-learning-to-detect-malicious-URLs (411,247 distinct URLs without a scheme, almost all with a path).
/// Measures resident size, lookups, and the time from a file on disk to the first answered lookup.
/// </summary>
/// <remarks>
/// Each corpus is downloaded once into the temp folder and normalized to distinct keys in byte order, one per line.
/// The baselines load that normalized file, so both sides start from the same keys.
/// The OS file cache is warm after the first iteration, so the load benchmarks exclude disk I/O on both sides.
/// </remarks>
[
    MemoryDiagnoser,
    ShortRunJob
]
// ReSharper disable once ClassCanBeSealed.Global
public class CorpusBenchmarks
{
    private const int _probeCount = 1024;

    private static readonly string _directory = Path.Combine(Path.GetTempPath(), "FstSharp.Benchmarks");

    private static readonly Dictionary<string, Source> _sources = new(StringComparer.Ordinal)
    {
        ["words"] = new(
            "https://raw.githubusercontent.com/dwyl/english-words/20f5cc9b3f0ccc8ce45d814c532b7c2031bba31c/words_alpha.txt",
            "3ed0c94610d8bcf7c11bbb49c56aa49c7234d32b66824df91f554169e572da48",
            SkipLines: 0,
            static line => line),
        ["urls"] = new(
            "https://raw.githubusercontent.com/faizann24/Using-machine-learning-to-detect-malicious-URLs/010248768a814190e3d2b69dc861b4c0a00f3d9b/data/data.csv",
            "3243f054f5205e352f7a9adc2d7b993d516acd4ad17cb032b91c989138e34808",
            SkipLines: 1,
            static line => line[..line.LastIndexOf(',')]), // "url,label"; the label never contains a comma
    };

    private static readonly HttpClient _http = new();

    private string _keysPath = "";
    private string _fstPath = "";
    private FstMap _fst = null!;
    private Dictionary<string, ulong> _dictionary = null!;
    private FrozenDictionary<string, ulong> _frozen = null!;
    private string[] _hitStrings = [];
    private byte[][] _hitBytes = [];
    private string _probe = "";
    private byte[] _probeBytes = [];

    [Params("words", "urls")]
    // ReSharper disable once AutoPropertyCanBeMadeGetOnly.Global
    public string Corpus { get; set; } = "words";

    [GlobalSetup]
    public void Setup()
    {
        Source source = _sources[Corpus];
        string rawPath = Path.Combine(_directory, $"{Corpus}.raw.txt");
        _keysPath = Path.Combine(_directory, $"{Corpus}.keys.txt");
        _fstPath = Path.Combine(_directory, $"{Corpus}.fst");
        EnsureDownloaded(source, rawPath);

        byte[][] sorted = NormalizedKeys(source, rawPath);
        using (FileStream output = File.Create(_keysPath))
        {
            foreach (byte[] key in sorted)
            {
                output.Write(key);
                output.WriteByte((byte)'\n');
            }
        }

        long baseline = GC.GetTotalMemory(true);
        string[] keys = File.ReadAllLines(_keysPath);
        long stringsBytes = GC.GetTotalMemory(true) - baseline;

        long before = GC.GetTotalMemory(true);
        _dictionary = new Dictionary<string, ulong>(keys.Length, StringComparer.Ordinal);
        for (int i = 0; i < keys.Length; i++)
        {
            _dictionary.Add(keys[i], (ulong)i);
        }

        long dictionaryBytes = GC.GetTotalMemory(true) - before;
        before = GC.GetTotalMemory(true);
        _frozen = _dictionary.ToFrozenDictionary(StringComparer.Ordinal);
        long frozenBytes = GC.GetTotalMemory(true) - before;

        long rawBytes = 0;
        using var stream = new MemoryStream();
        using (var builder = new FstBuilder(stream, hasOutputs: true))
        {
            for (int i = 0; i < sorted.Length; i++)
            {
                rawBytes += sorted[i].Length;
                builder.Insert(sorted[i], (ulong)i);
            }

            builder.Finish();
        }

        byte[] file = stream.ToArray();
        File.WriteAllBytes(_fstPath, file);
        _fst = FstMap.Open(file);
        Console.WriteLine(
            $"// Corpus {Corpus} keys={sorted.Length:N0}: raw key bytes={rawBytes:N0} B, keys file={new FileInfo(_keysPath).Length:N0} B, FST file={file.Length:N0} B, "
            + $"string[]={stringsBytes:N0} B, Dictionary={stringsBytes + dictionaryBytes:N0} B, FrozenDictionary={stringsBytes + frozenBytes:N0} B (string-based sizes include the keys)");

        var random = new Random(42);
        _hitStrings = new string[_probeCount];
        _hitBytes = new byte[_probeCount][];
        for (int i = 0; i < _probeCount; i++)
        {
            int index = random.Next(keys.Length);
            _hitStrings[i] = keys[index];
            _hitBytes[i] = sorted[index];
        }

        _probe = _hitStrings[0];
        _probeBytes = _hitBytes[0];
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong FstHit()
    {
        ulong sum = 0;
        foreach (byte[] key in _hitBytes)
        {
            _fst.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong DictionaryHit()
    {
        ulong sum = 0;
        foreach (string key in _hitStrings)
        {
            _dictionary.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    [Benchmark(OperationsPerInvoke = _probeCount)]
    public ulong FrozenHit()
    {
        ulong sum = 0;
        foreach (string key in _hitStrings)
        {
            _frozen.TryGetValue(key, out ulong value);
            sum += value;
        }

        return sum;
    }

    /// <summary>Memory-maps the prebuilt FST file and answers one lookup.</summary>
    [Benchmark]
    public ulong FstOpenFirstLookup()
    {
        using var map = FstMap.OpenFile(_fstPath);
        map.TryGetValue(_probeBytes, out ulong value);
        return value;
    }

    /// <summary>Reads the keys file and rebuilds a Dictionary, then answers one lookup.</summary>
    [Benchmark]
    public ulong DictionaryLoadFirstLookup()
    {
        Dictionary<string, ulong> dictionary = LoadDictionary();
        dictionary.TryGetValue(_probe, out ulong value);
        return value;
    }

    /// <summary>Reads the keys file, rebuilds a Dictionary and freezes it, then answers one lookup.</summary>
    [Benchmark]
    public ulong FrozenLoadFirstLookup()
    {
        var frozen = LoadDictionary().ToFrozenDictionary(StringComparer.Ordinal);
        frozen.TryGetValue(_probe, out ulong value);
        return value;
    }

    private Dictionary<string, ulong> LoadDictionary()
    {
        var dictionary = new Dictionary<string, ulong>(StringComparer.Ordinal);
        ulong index = 0;
        foreach (string line in File.ReadLines(_keysPath))
        {
            dictionary.Add(line, index++);
        }

        return dictionary;
    }

    /// <summary>Distinct non-empty UTF-8 keys in ascending byte order.</summary>
    private static byte[][] NormalizedKeys(Source source, string rawPath)
    {
        byte[][] keys =
        [
            .. File.ReadLines(rawPath)
                .Skip(source.SkipLines)
                .Select(source.KeyOf)
                .Where(static key => key.Length > 0)
                .Select(static key => System.Text.Encoding.UTF8.GetBytes(key)),
        ];
        Array.Sort(keys, static (a, b) => a.AsSpan().SequenceCompareTo(b));

        int count = 0;
        foreach (byte[] key in keys)
        {
            if (count == 0 || !key.AsSpan().SequenceEqual(keys[count - 1]))
            {
                keys[count++] = key;
            }
        }

        return keys[..count];
    }

    private static void EnsureDownloaded(Source source, string path)
    {
        if (File.Exists(path) && HasHash(File.ReadAllBytes(path), source.Sha256))
        {
            return;
        }

        Directory.CreateDirectory(_directory);
        byte[] data = _http.GetByteArrayAsync(new Uri(source.Url)).GetAwaiter().GetResult();
        if (!HasHash(data, source.Sha256))
        {
            throw new InvalidDataException($"Downloaded corpus does not match SHA-256 {source.Sha256}: {source.Url}");
        }

        File.WriteAllBytes(path, data);
    }

    private static bool HasHash(byte[] data, string sha256) => Convert.ToHexStringLower(SHA256.HashData(data)) == sha256;

    private sealed record Source(string Url, string Sha256, int SkipLines, Func<string, string> KeyOf);
}
