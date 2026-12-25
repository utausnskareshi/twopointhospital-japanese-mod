#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace TPHJapanese
{
    /// <summary>One translated term.</summary>
    internal sealed class TranslationEntry
    {
        public string SourceHash;
        public string Text;
    }

    /// <summary>
    /// Loads translation_ja.tsv. Format (UTF-8, one entry per line):
    ///   term &lt;TAB&gt; sourceHash &lt;TAB&gt; text
    /// where text escapes backslash, tab, CR and LF as \\ \t \r \n.
    /// Lines starting with '#' are comments. sourceHash is the first 10 hex digits of the
    /// MD5 of the English source text the translation was made from.
    /// </summary>
    internal static class Translations
    {
        private static readonly Dictionary<string, TranslationEntry> Entries =
            new Dictionary<string, TranslationEntry>(StringComparer.Ordinal);

        /// <summary>A name, a number, or a brace that does not belong to any of them.</summary>
        private static readonly Regex PlaceholderRx = new Regex(@"\{\[[^\]\}]+\]\}|\{(\d+)[^{}]*\}|[{}]", RegexOptions.Compiled);

        private static readonly char[] Braces = { '{', '}' };

        public static int Count => Entries.Count;

        public static IEnumerable<string> Terms => Entries.Keys;

        /// <summary>Throws if there are no translations: a "Japanese" full of English texts would be
        /// worse than the game's own languages.</summary>
        public static void Load(string path)
        {
            Entries.Clear();

            int bad = 0;
            foreach (string line in File.ReadAllLines(path, new UTF8Encoding(false)))
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }
                int t1 = line.IndexOf('\t');
                int t2 = line.IndexOf('\t', t1 + 1);
                if (t1 <= 0 || t2 < 0)
                {
                    bad++;
                    continue;
                }
                string term = line.Substring(0, t1);
                Entries[term] = new TranslationEntry
                {
                    SourceHash = line.Substring(t1 + 1, t2 - t1 - 1),
                    Text = Unescape(line.Substring(t2 + 1)),
                };
            }
            Plugin.Log.LogInfo($"Loaded {Entries.Count} translations" + (bad > 0 ? $" ({bad} malformed lines skipped)" : ""));
            if (Entries.Count == 0)
            {
                throw new InvalidDataException("No translations in " + path);
            }
        }

        public static bool TryGet(string term, out TranslationEntry entry) => Entries.TryGetValue(term, out entry);

        /// <summary>
        /// Decides whether a translation can be used for the current English text.
        /// It needs the same placeholders, or the game's string formatting could fail: the
        /// text can be from an older English one, or somebody has edited the file by hand.
        /// </summary>
        public static bool IsUsable(TranslationEntry entry, string english, out bool stale)
        {
            stale = false;
            if (entry == null || string.IsNullOrEmpty(entry.Text))
            {
                return false;
            }
            if (english == null)
            {
                return true;
            }
            stale = entry.SourceHash != Hash(english);
            return SamePlaceholders(english, entry.Text);
        }

        public static string Hash(string text)
        {
            using (MD5 md5 = MD5.Create())
            {
                byte[] digest = md5.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                var sb = new StringBuilder(10);
                for (int i = 0; i < 5; i++)
                {
                    sb.Append(digest[i].ToString("x2"));
                }
                return sb.ToString();
            }
        }

        private static bool SamePlaceholders(string a, string b) =>
            (a.IndexOfAny(Braces) < 0 && b.IndexOfAny(Braces) < 0) || Placeholders(a).SetEquals(Placeholders(b));

        /// <summary>Names and numbers of the placeholders. "{0:N0}" is the same as "{0}".</summary>
        private static HashSet<string> Placeholders(string text)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in PlaceholderRx.Matches(text))
            {
                found.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Value);
            }
            return found;
        }

        public static string Escape(string s)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        private static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0)
            {
                return s;
            }
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c != '\\' || i + 1 >= s.Length)
                {
                    sb.Append(c);
                    continue;
                }
                char n = s[++i];
                switch (n)
                {
                    case '\\': sb.Append('\\'); break;
                    case 't': sb.Append('\t'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'n': sb.Append('\n'); break;
                    default: sb.Append('\\').Append(n); break;
                }
            }
            return sb.ToString();
        }
    }
}
