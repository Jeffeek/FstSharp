using System.Collections.Frozen;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using FstSharp.Builder;
using FstSharp.Collections;

namespace FstSharp.Benchmarks;

/// <summary>
/// A real corpus: the dwyl/english-words list (370,105 lowercase a-z words), pinned to one commit and checked by SHA-256.
/// Measures resident size, lookups, and the time from a file on disk to the first answered lookup.
/// </summary>
/// <remarks>The list is downloaded once into the temp folder. The OS file cache is warm after the first iteration, so the load benchmarks exclude disk I/O on both sides.</remarks>
[
    MemoryDiagnoser,
    ShortRunJob
]
// ReSharper disable once ClassCanBeSealed.Global
public class CorpusBenchmarks
{
    private const string _url = "https://raw.githubusercontent.com/dwyl/english-words/20f5cc9b3f0ccc8ce45d814c532b7c2031bba31c/words_alpha.txt";
    private const string _sha256 = "3ed0c94610d8bcf7c11bbb49c56aa49c7234d32b66824df91f554169e572da48";
    private const int _probeCount = 1024;

    private static readonly string _directory = Path.Combine(Path.GetTempPath(), "FstSharp.Benchmarks");
    private static readonly string _wordsPath = Path.Combine(_directory, "words_alpha.txt");
    private static readonly string _fstPath = Path.Combine(_directory, "words_alpha.fst");
    private static readonly HttpClient _http = new();

    private FstMap _fst = null!;
    private Dictionary<string, ulong> _dictionary = null!;
    private FrozenDictionary<string, ulong> _frozen = null!;
    private string[] _hitStrings = [];
    private byte[][] _hitBytes = [];
    private string _probe = "";
    private byte[] _probeBytes = [];

    [GlobalSetup]
    public void Setup()
    {
        EnsureCorpus();

        long baseline = GC.GetTotalMemory(true);
        string[] keys = File.ReadAllLines(_wordsPath);
        long stringsBytes = GC.GetTotalMemory(true) - baseline;
        Array.Sort(keys, StringComparer.Ordinal); // ASCII only, so ordinal order equals byte order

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
            for (int i = 0; i < keys.Length; i++)
            {
                byte[] key = System.Text.Encoding.UTF8.GetBytes(keys[i]);
                rawBytes += key.Length;
                builder.Insert(key, (ulong)i);
            }

            builder.Finish();
        }

        byte[] file = stream.ToArray();
        File.WriteAllBytes(_fstPath, file);
        _fst = FstMap.Open(file);
        Console.WriteLine(
            $"// Corpus words={keys.Length:N0}: raw key bytes={rawBytes:N0} B, text file={new FileInfo(_wordsPath).Length:N0} B, FST file={file.Length:N0} B, "
            + $"string[]={stringsBytes:N0} B, Dictionary={stringsBytes + dictionaryBytes:N0} B, FrozenDictionary={stringsBytes + frozenBytes:N0} B (string-based sizes include the keys)");

        var random = new Random(42);
        _hitStrings = new string[_probeCount];
        for (int i = 0; i < _probeCount; i++)
        {
            _hitStrings[i] = keys[random.Next(keys.Length)];
        }

        _hitBytes = [.. _hitStrings.Select(static k => System.Text.Encoding.UTF8.GetBytes(k))];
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

    /// <summary>Reads the word list and rebuilds a Dictionary, then answers one lookup.</summary>
    [Benchmark]
    public ulong DictionaryLoadFirstLookup()
    {
        Dictionary<string, ulong> dictionary = LoadDictionary();
        dictionary.TryGetValue(_probe, out ulong value);
        return value;
    }

    /// <summary>Reads the word list, rebuilds a Dictionary and freezes it, then answers one lookup.</summary>
    [Benchmark]
    public ulong FrozenLoadFirstLookup()
    {
        var frozen = LoadDictionary().ToFrozenDictionary(StringComparer.Ordinal);
        frozen.TryGetValue(_probe, out ulong value);
        return value;
    }

    private static Dictionary<string, ulong> LoadDictionary()
    {
        var dictionary = new Dictionary<string, ulong>(StringComparer.Ordinal);
        ulong index = 0;
        foreach (string line in File.ReadLines(_wordsPath))
        {
            dictionary.Add(line, index++);
        }

        return dictionary;
    }

    private static void EnsureCorpus()
    {
        if (File.Exists(_wordsPath) && HasExpectedHash(File.ReadAllBytes(_wordsPath)))
        {
            return;
        }

        Directory.CreateDirectory(_directory);
        byte[] data = _http.GetByteArrayAsync(new Uri(_url)).GetAwaiter().GetResult();
        if (!HasExpectedHash(data))
        {
            throw new InvalidDataException($"Downloaded corpus does not match SHA-256 {_sha256}: {_url}");
        }

        File.WriteAllBytes(_wordsPath, data);
    }

    private static bool HasExpectedHash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data)) == _sha256;
}
