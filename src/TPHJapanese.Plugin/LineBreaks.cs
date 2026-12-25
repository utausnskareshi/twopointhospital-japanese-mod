using System;
using System.Text;

namespace TPHJapanese
{
    /// <summary>
    /// A line of Japanese text can end after any character, so a name that is a little too long for
    /// its label is torn apart in the middle of a word, and the last line of a longer text is often
    /// a single syllable. This class marks the words which have to stay together. The label then
    /// starts a new line between two words, or uses smaller letters if that is not enough.
    ///
    /// The words are found by the change between hiragana, katakana and kanji. That is no real
    /// analysis of the language, but it is enough for this purpose.
    /// </summary>
    internal static class LineBreaks
    {
        private const string NeverFirst = "ーぁぃぅぇぉっゃゅょゎァィゥェォッャュョヮヵヶ々、。，．・：！？）」』】〉》”’";
        private const string EndsPart = "、。，．・：！？　 ";
        private const string ClosesPart = "）」』】〉》";
        private const string StartsPart = "（「『【〈《“‘";
        private const string Particles = "のなをにがはで"; // a new word follows, even if it is a single kanji
        private const string EndsWord = "いけてもとへ";
        private const string Prefixes = "大小新旧超全";

        private const string PluralMarker = "[i2p_";

        private const int LongParagraph = 24; // names, titles and buttons are shorter
        private const int LongSentence = 16; // they do not end with a full stop either
        private const int ShortestLastWord = 3;
        private const int ShortestLastLine = 4;
        private const int LongestLastWord = 11;

        /// <summary>Where the end of a sentence can be split if it is a long row of hiragana.</summary>
        private static readonly string[] SentenceEnds =
        {
            "|かもしれ", "|とのこと", "|そうです", "|ようです", "|でしょう", "|はずです", "|ところです", "|ことです", "|ものです", "|だけです", "|のです",
            "て|いま", "て|いる", "て|きま", "て|みま", "て|おき", "て|しま", "て|くだ", "て|くれ", "て|もら", "て|ほし", "て|あげ", "て|さし",
            "|なりま", "|ありま", "|できま", "|つなが", "|なければ", "|ございま", "|ください", "|ましょう",
            "て|いた", "|いたしま", "|しまし", "|します", "|しませ", "|わかりま", "|いけな", "|いけま", "|ならな", "|じゃな", "|んです", "|んだろ",
            "|わけで", "|ような", "|ですか", "|ありがと",
        };

        /// <summary>What a tag, a placeholder and an icon ("&lt;", "{", "[") cannot contain. A tag can
        /// have a placeholder in it: "&lt;color=#{0}&gt;".</summary>
        private static readonly char[][] NotInside = { new[] { '<' }, new[] { '{' }, new[] { '<', '{', '[' } };

        private enum Script
        {
            Other,
            Hiragana,
            Katakana,
            Kanji,
        }

        /// <summary>Puts every word into a &lt;nobr&gt; tag. A text that has tags already stays as it is.
        /// Only for texts that are shown as they are: the placeholders have to be replaced already.</summary>
        internal static string KeepWords(string text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf('<') >= 0)
            {
                return text;
            }
            var result = new StringBuilder(text.Length + 40);
            int start = 0;
            for (int i = 1; i <= text.Length; i++)
            {
                if (i < text.Length && !CanBreakBefore(text, i))
                {
                    continue;
                }
                // A line can end after a character outside of the tag, so the last one stays out.
                int end = i < text.Length ? StartOfCharacter(text, i - 1) : i;
                if (end - start > 0)
                {
                    result.Append("<nobr>").Append(text, start, end - start).Append("</nobr>");
                }
                result.Append(text, end, i - end);
                start = i;
            }
            return result.ToString();
        }

        /// <summary>
        /// Keeps the last word of every long paragraph together, so that its last line is not just
        /// "す。". All other lines may still end after any character, as usual in Japanese.
        /// </summary>
        internal static string KeepLastWords(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length < LongSentence)
            {
                return text;
            }
            var result = new StringBuilder(text.Length + 40);
            int start = 0;
            while (start < text.Length)
            {
                int end = start;
                while (end < text.Length && SeparatorLength(text, end) == 0)
                {
                    end++;
                }
                int word = StartOfLastWord(text, start, end);
                result.Append(text, start, word - start);
                if (word < end)
                {
                    result.Append("<nobr>").Append(text, word, end - word).Append("</nobr>");
                }
                start = end < text.Length ? end + SeparatorLength(text, end) : end;
                result.Append(text, end, start - end);
            }
            return result.ToString();
        }

        /// <summary>
        /// Length of the line break or plural marker at this position, or 0. The game writes some of
        /// its line breaks as "\\n" and replaces them later. A marker like "[i2p_One]" separates the
        /// forms of a text, of which the game shows only one.
        /// </summary>
        private static int SeparatorLength(string text, int i)
        {
            switch (text[i])
            {
                case '\n':
                case '\r':
                    return 1;
                case '\\':
                    return i + 1 < text.Length && text[i + 1] == 'n' ? 2 : 0;
                case '[':
                    return string.CompareOrdinal(text, i, PluralMarker, 0, PluralMarker.Length) == 0
                        ? Math.Max(0, text.IndexOf(']', i) - i + 1)
                        : 0;
                default:
                    return 0;
            }
        }

        /// <summary>The end of the tag or placeholder that starts here: "&lt;b&gt;", "{0}", "{[NAME]}",
        /// "[sprite]". -1 if there is none.</summary>
        private static int EndOfMarkup(string text, int i, int end)
        {
            int kind = "<{[".IndexOf(text[i]);
            int close = kind < 0 ? -1 : text.IndexOf(">}]"[kind], i, end - i);
            // "[ {[NAME]}": this one is just a character, and the next one has to stay complete.
            return close >= 0 && text.IndexOfAny(NotInside[kind], i + 1, close - i - 1) >= 0 ? -1 : close;
        }

        /// <summary>A character outside of the basic plane has two parts, which must stay together.</summary>
        private static int StartOfCharacter(string text, int i)
        {
            return i > 0 && char.IsSurrogatePair(text[i - 1], text[i]) ? i - 1 : i;
        }

        /// <summary>Returns the end of the paragraph if there is nothing to keep together.</summary>
        private static int StartOfLastWord(string text, int start, int end)
        {
            int plain = start; // the text after the last tag or placeholder
            int length = 0;
            for (int i = start; i < end; i++)
            {
                int close = EndOfMarkup(text, i, end);
                if (close < 0)
                {
                    length++;
                    continue;
                }
                if (text[i] == '{')
                {
                    length++; // a name or a number, at least one letter
                }
                i = close;
                plain = close + 1;
            }
            bool isSentence = end - start > 1 && text.IndexOf('。', end - 2, 2) >= 0;
            if (length < (isSentence ? LongSentence : LongParagraph) || end - plain < ShortestLastLine)
            {
                return end;
            }

            int first = Math.Max(plain, end - LongestLastWord);
            for (int i = end - ShortestLastWord; i > first; i--)
            {
                Script script = ScriptOf(text[i]);
                if (script == Script.Hiragana && end - i < ShortestLastLine)
                {
                    continue; // "です。" is no word of its own
                }
                if (CanBreakBefore(text, i) || (script == Script.Kanji && "てともへく".IndexOf(text[i - 1]) >= 0))
                {
                    return i;
                }
            }
            if (first == plain)
            {
                return plain;
            }
            foreach (string words in SentenceEnds)
            {
                int split = words.IndexOf('|');
                int i = text.IndexOf(words.Remove(split, 1), first, end - first, StringComparison.Ordinal);
                if (i >= 0 && end - i - split >= ShortestLastLine)
                {
                    return i + split;
                }
            }
            for (int i = end - ShortestLastLine; i > first; i--)
            {
                // "ぎっしり|詰まった袋。", but not "読み|込みます。"
                if (ScriptOf(text[i]) == Script.Kanji && ScriptOf(text[i - 1]) == Script.Hiragana && ScriptOf(text[i - 2]) == Script.Hiragana)
                {
                    return IsPolitePrefix(text[i - 1]) ? i - 1 : i;
                }
            }
            int few = end - ShortestLastLine;
            while (few > plain && (NeverFirst.IndexOf(text[few]) >= 0 || (IsLatin(text[few]) && IsLatin(text[few - 1]))))
            {
                few--;
            }
            return StartOfCharacter(text, few);
        }

        private static bool CanBreakBefore(string text, int i)
        {
            char before = text[i - 1];
            char after = text[i];
            if (NeverFirst.IndexOf(after) >= 0 || StartsPart.IndexOf(before) >= 0)
            {
                return false;
            }
            if (before == 'か' && after == '月')
            {
                return false; // "3か月間"
            }
            Script left = ScriptOf(before);
            Script right = ScriptOf(after);
            if (ClosesPart.IndexOf(before) >= 0)
            {
                return right != Script.Hiragana; // "『ビューロキャッツ』の" stays together
            }
            if (EndsPart.IndexOf(before) >= 0 || StartsPart.IndexOf(after) >= 0)
            {
                return true;
            }
            if (IsPolitePrefix(before))
            {
                return false;
            }
            bool isParticle = Particles.IndexOf(before) >= 0;
            if (IsPolitePrefix(after) && i + 1 < text.Length && ScriptOf(text[i + 1]) == Script.Kanji)
            {
                return isParticle || EndsWord.IndexOf(before) >= 0; // "オンラインで|お金を|稼ぐ", but not "たま|ご料理"
            }
            if (left == Script.Hiragana && IsNumberOrLatin(after))
            {
                return true; // "患者を|100人"
            }
            if (left == right || left == Script.Other || right == Script.Other || right == Script.Hiragana)
            {
                return false;
            }
            // A single kanji belongs to its neighbour: "ゲーム機", "カド取り室", "銀メダル".
            bool isSingleKanji = right == Script.Kanji && Length(text, i, 1) == 1;
            switch (left)
            {
                case Script.Hiragana:
                    return isParticle || !isSingleKanji;
                case Script.Katakana:
                    return !isSingleKanji || (Prefixes.IndexOf(after) >= 0 && i + 1 < text.Length && ScriptOf(text[i + 1]) == Script.Katakana);
                default:
                    // "アーケード版|ペリスコープ", but "銀メダル" and "マフラー|大セール"
                    return Length(text, i - 1, -1) > 1
                        || (i > 1 && ScriptOf(text[i - 2]) == Script.Katakana && Prefixes.IndexOf(before) < 0);
            }
        }

        /// <summary>The "お" of "お金", the "ご" of "ご案内".</summary>
        private static bool IsPolitePrefix(char c)
        {
            return c == 'お' || c == 'ご';
        }

        private static bool IsNumberOrLatin(char c)
        {
            return c == '$' || (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        }

        /// <summary>For example a part of "support.example.com".</summary>
        private static bool IsLatin(char c)
        {
            return c > ' ' && c <= '~';
        }

        /// <summary>Number of characters of the same script from this position on, in one direction.</summary>
        private static int Length(string text, int start, int step)
        {
            Script script = ScriptOf(text[start]);
            int length = 0;
            for (int i = start; i >= 0 && i < text.Length && ScriptOf(text[i]) == script; i += step)
            {
                length++;
            }
            return length;
        }

        private static Script ScriptOf(char c)
        {
            if (c >= '\u3041' && c <= '\u309F')
            {
                return Script.Hiragana;
            }
            if (c >= '\u30A1' && c <= '\u30FF')
            {
                return Script.Katakana;
            }
            return (c >= '\u4E00' && c <= '\u9FFF') || c == '々' ? Script.Kanji : Script.Other;
        }
    }
}
