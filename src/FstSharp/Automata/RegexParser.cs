namespace FstSharp.Automata;

internal enum RegexKind
{
    Empty,
    Set,
    Concat,
    Alternate,
    Star,
    Plus,
    Optional
}

internal sealed class RegexNode(RegexKind kind, int[]? ranges = null, List<RegexNode>? children = null)
{
    public RegexKind Kind { get; } = kind;

    public int[] Ranges { get; } = ranges ?? [];

    public List<RegexNode> Children { get; } = children ?? [];
}

internal sealed class RegexParser
{
    private const int _maxDepth = 256;
    private const int _maxScalar = 0x10FFFF;
    private static readonly int[] _digit = ['0', '9'];
    private static readonly int[] _word = ['0', '9', 'A', 'Z', '_', '_', 'a', 'z'];
    private static readonly int[] _space = [9, 13, ' ', ' '];
    private static readonly int[] _any = [0, _maxScalar];

    private readonly string _pattern;
    private int _pos;
    private int _depth;

    private RegexParser(string pattern)
    {
        _pattern = pattern;
    }

    public static RegexNode Parse(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        for (int i = 0; i < pattern.Length; i++)
        {
            if (char.IsHighSurrogate(pattern[i]) && i + 1 < pattern.Length && char.IsLowSurrogate(pattern[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(pattern[i]))
            {
                throw Error("Invalid UTF-16: unpaired surrogate", i);
            }
        }

        var parser = new RegexParser(pattern);
        RegexNode node = parser.ParseAlternation();
        if (parser._pos < pattern.Length)
        {
            throw Error("Unbalanced ')'", parser._pos);
        }

        return node;
    }

    private static ArgumentException Error(string message, int position) => new($"{message} at position {position}.");

    private static string EscapeName(int escape) => escape switch
    {
        'b' or 'B' => "word boundary",
        'p' or 'P' => "Unicode property",
        >= '1' and <= '9' => "backreference",
        'k' => "named backreference",
        'A' or 'z' or 'Z' or 'G' => "anchor",
        _ => "escape"
    };

    private static void AddSet(List<(int Lo, int Hi)> ranges, int[] set)
    {
        for (int i = 0; i < set.Length; i += 2)
        {
            ranges.Add((set[i], set[i + 1]));
        }
    }

    private static int[] Normalize(List<(int Lo, int Hi)> ranges, bool negate)
    {
        ranges.Sort();
        var merged = new List<int>();
        foreach ((int lo, int hi) in ranges)
        {
            if (merged.Count > 0 && lo <= merged[^1] + 1)
            {
                merged[^1] = Math.Max(merged[^1], hi);
            }
            else
            {
                merged.Add(lo);
                merged.Add(hi);
            }
        }

        if (!negate)
        {
            return [.. merged];
        }

        var complement = new List<int>();
        int next = 0;
        for (int i = 0; i < merged.Count; i += 2)
        {
            if (merged[i] > next)
            {
                complement.Add(next);
                complement.Add(merged[i] - 1);
            }

            next = merged[i + 1] + 1;
        }

        if (next <= _maxScalar)
        {
            complement.Add(next);
            complement.Add(_maxScalar);
        }

        return [.. complement];
    }

    private int Read()
    {
        char c = _pattern[_pos++];
        return char.IsHighSurrogate(c) ? char.ConvertToUtf32(c, _pattern[_pos++]) : c;
    }

    private RegexNode ParseAlternation()
    {
        if (++_depth > _maxDepth)
        {
            throw Error("Pattern is nested too deeply", _pos);
        }

        var branches = new List<RegexNode> { ParseConcat() };
        while (_pos < _pattern.Length && _pattern[_pos] == '|')
        {
            _pos++;
            branches.Add(ParseConcat());
        }

        _depth--;
        return branches.Count == 1 ? branches[0] : new RegexNode(RegexKind.Alternate, null, branches);
    }

    private RegexNode ParseConcat()
    {
        var items = new List<RegexNode>();
        while (_pos < _pattern.Length && _pattern[_pos] is not ('|' or ')'))
        {
            items.Add(ParseQuantifier(ParseAtom()));
        }

        return items.Count switch
        {
            0 => new RegexNode(RegexKind.Empty),
            1 => items[0],
            _ => new RegexNode(RegexKind.Concat, null, items)
        };
    }

    private RegexNode ParseQuantifier(RegexNode atom)
    {
        if (_pos >= _pattern.Length || _pattern[_pos] is not ('*' or '+' or '?'))
        {
            return atom;
        }

        char c = _pattern[_pos++];
        if (_pos < _pattern.Length)
        {
            char following = _pattern[_pos];
            if (following == '?')
            {
                throw Error("Unsupported lazy quantifier", _pos);
            }

            if (following is '*' or '+')
            {
                throw Error($"Unsupported nested or possessive quantifier '{following}'", _pos);
            }
        }

        RegexKind kind = c == '*' ? RegexKind.Star : c == '+' ? RegexKind.Plus : RegexKind.Optional;
        return new RegexNode(kind, null, [atom]);
    }

    private RegexNode ParseAtom()
    {
        int start = _pos;
        int c = Read();
        switch (c)
        {
            case '(':
                return ParseGroup(start);
            case '[':
                return ParseClass(start);
            case '.':
                return new RegexNode(RegexKind.Set, _any);
            case '\\':
            {
                int[]? set = ReadEscape(start, out int scalar);
                return new RegexNode(RegexKind.Set, set ?? new[] { scalar, scalar });
            }

            case '*' or '+' or '?':
                throw Error($"Dangling quantifier '{(char)c}'", start);
            case '^' or '$':
                throw Error($"Unsupported anchor '{(char)c}'", start);
            case '{':
                throw Error("Unsupported counted repetition '{'", start);
            default:
                return new RegexNode(RegexKind.Set, [c, c]);
        }
    }

    private RegexNode ParseGroup(int start)
    {
        if (_pos < _pattern.Length && _pattern[_pos] == '?')
        {
            if (_pos + 1 < _pattern.Length && _pattern[_pos + 1] == ':')
            {
                _pos += 2;
            }
            else
            {
                throw Error(DescribeGroup(), start);
            }
        }

        RegexNode inner = ParseAlternation();
        if (_pos >= _pattern.Length || _pattern[_pos] != ')')
        {
            throw Error("Unbalanced '('", start);
        }

        _pos++;
        return inner;
    }

    private string DescribeGroup()
    {
        char first = _pos + 1 < _pattern.Length ? _pattern[_pos + 1] : '\0';
        char second = _pos + 2 < _pattern.Length ? _pattern[_pos + 2] : '\0';
        return first switch
        {
            '=' or '!' => $"Unsupported lookahead '(?{first}'",
            '<' when second is '=' or '!' => $"Unsupported lookbehind '(?<{second}'",
            '<' or '\'' or 'P' => "Unsupported named group",
            _ => "Unsupported group construct '(?' (inline flags, atomic groups or conditionals)"
        };
    }

    private int[]? ReadEscape(int start, out int scalar)
    {
        scalar = 0;
        if (_pos >= _pattern.Length)
        {
            throw Error("Trailing backslash", start);
        }

        int escape = Read();
        switch (escape)
        {
            case 'd':
                return _digit;
            case 'w':
                return _word;
            case 's':
                return _space;
            case 'n':
                scalar = '\n';
                return null;
            case 't':
                scalar = '\t';
                return null;
            case 'r':
                scalar = '\r';
                return null;
            case '\\' or '.' or '*' or '+' or '?' or '|' or '(' or ')' or '[' or ']' or '{' or '}' or '^' or '$' or '-':
                scalar = escape;
                return null;
            default:
                throw Error($"Unsupported {EscapeName(escape)} '\\{char.ConvertFromUtf32(escape)}'", start);
        }
    }

    private RegexNode ParseClass(int start)
    {
        bool negate = _pos < _pattern.Length && _pattern[_pos] == '^';
        if (negate)
        {
            _pos++;
        }

        var ranges = new List<(int Lo, int Hi)>();
        bool first = true;
        while (true)
        {
            if (_pos >= _pattern.Length)
            {
                throw Error("Unterminated character class '['", start);
            }

            int itemStart = _pos;
            int lo = Read();
            if (lo == ']' && !first)
            {
                break;
            }

            first = false;
            if (lo == '\\')
            {
                int[]? set = ReadEscape(itemStart, out lo);
                if (set is not null)
                {
                    AddSet(ranges, set);
                    continue;
                }
            }

            if (_pos + 1 < _pattern.Length && _pattern[_pos] == '-' && _pattern[_pos + 1] != ']')
            {
                _pos++;
                int hiStart = _pos;
                int hi = Read();
                if (hi == '\\' && ReadEscape(hiStart, out hi) is not null)
                {
                    throw Error("A character class escape cannot end a range", hiStart);
                }

                if (hi < lo)
                {
                    throw Error("Reversed range in character class", itemStart);
                }

                ranges.Add((lo, hi));
            }
            else
            {
                ranges.Add((lo, lo));
            }
        }

        return new RegexNode(RegexKind.Set, Normalize(ranges, negate));
    }
}
