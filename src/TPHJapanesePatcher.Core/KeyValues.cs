using System.Text;

namespace TPHJapanesePatcher.Core;

/// <summary>
/// Reader for Valve's text "KeyValues" format, in which Steam writes libraryfolders.vdf and
/// appmanifest_*.acf. Supports what those files use: quoted and bare words, escapes, nested
/// blocks and // comments. Keys are not case-sensitive.
/// </summary>
internal sealed class KeyValues
{
    private const int MaxDepth = 32;

    private readonly List<KeyValues> _children = new();

    private KeyValues(string key, string? value)
    {
        Key = key;
        Value = value;
    }

    public string Key { get; }

    /// <summary>The text of a "key" "value" pair, or null if this is a { block }.</summary>
    public string? Value { get; }

    public IReadOnlyList<KeyValues> Children => _children;

    public KeyValues? this[string key] =>
        _children.Find(c => c.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

    public string? GetString(string key) => this[key]?.Value;

    /// <summary>Returns an unnamed block that holds the top-level entries.</summary>
    /// <exception cref="FormatException">The text is not complete, valid KeyValues text.</exception>
    public static KeyValues Parse(string text)
    {
        var root = new KeyValues("", null);
        var position = 0;
        ReadBlock(text, ref position, root, depth: 0);
        return root;
    }

    private enum Token { End, Open, Close, Word }

    private static void ReadBlock(string text, ref int position, KeyValues block, int depth)
    {
        if (depth > MaxDepth) throw new FormatException("Blocks are nested too deeply.");
        while (true)
        {
            var token = Next(text, ref position, out var key);
            if (token == (depth == 0 ? Token.End : Token.Close)) return;
            if (token != Token.Word) throw new FormatException($"Key expected at position {position}.");

            switch (Next(text, ref position, out var value))
            {
                case Token.Word:
                    block._children.Add(new KeyValues(key, value));
                    break;
                case Token.Open:
                    var child = new KeyValues(key, null);
                    ReadBlock(text, ref position, child, depth + 1);
                    block._children.Add(child);
                    break;
                default:
                    throw new FormatException($"Value of \"{key}\" expected at position {position}.");
            }
        }
    }

    private static Token Next(string text, ref int position, out string word)
    {
        word = "";
        SkipBlanksAndComments(text, ref position);
        if (position >= text.Length) return Token.End;

        switch (text[position])
        {
            case '{':
                position++;
                return Token.Open;
            case '}':
                position++;
                return Token.Close;
            case '"':
                position++;
                word = ReadQuoted(text, ref position);
                return Token.Word;
        }

        var start = position;
        while (position < text.Length && !char.IsWhiteSpace(text[position]) && text[position] is not ('{' or '}' or '"'))
            position++;
        word = text[start..position];
        return Token.Word;
    }

    private static void SkipBlanksAndComments(string text, ref int position)
    {
        while (position < text.Length)
        {
            if (char.IsWhiteSpace(text[position]))
                position++;
            else if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
                while (position < text.Length && text[position] != '\n') position++;
            else
                return;
        }
    }

    private static string ReadQuoted(string text, ref int position)
    {
        var word = new StringBuilder();
        while (position < text.Length)
        {
            var c = text[position++];
            if (c == '"') return word.ToString();
            if (c != '\\' || position >= text.Length)
            {
                word.Append(c);
                continue;
            }
            var escaped = text[position++];
            switch (escaped)
            {
                case '\\' or '"': word.Append(escaped); break;
                case 'n': word.Append('\n'); break;
                case 't': word.Append('\t'); break;
                default: word.Append('\\').Append(escaped); break;
            }
        }
        throw new FormatException("The closing quotation mark is missing.");
    }
}
