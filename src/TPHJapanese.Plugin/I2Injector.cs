using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using I2.Loc;

namespace TPHJapanese
{
    /// <summary>
    /// Fills the (almost empty) Japanese column of the game's I2 Localization source
    /// in memory. Nothing is written back to the game's files.
    /// </summary>
    internal static class I2Injector
    {
        internal const string JapaneseCode = "ja";
        internal const string MenuTerm = "Menu/Preferences/Language/ja";

        private static readonly HashSet<LanguageSourceData> Done = new HashSet<LanguageSourceData>();

        /// <summary>Display names for the language menu entry, per UI language.</summary>
        private static readonly Dictionary<string, string> MenuNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "en", "Japanese (日本語)" },
            { "fr", "Japonais (日本語)" },
            { "it", "Giapponese (日本語)" },
            { "de", "Japanisch (日本語)" },
            { "es", "Japonés (日本語)" },
            { "pl", "Japoński (日本語)" },
            { "ru", "Японский (日本語)" },
            { "zh-CN", "日语 (日本語)" },
            { "zh-TW", "日語 (日本語)" },
            { "pt-BR", "Japonês (日本語)" },
            { "ko", "일본어 (日本語)" },
            { "ja", "日本語 (日本語)" },
        };

        internal static void InjectRegisteredSources()
        {
            foreach (LanguageSourceData source in LocalizationManager.Sources.ToArray())
            {
                Inject(source);
            }
        }

        internal static void Inject(LanguageSourceData source)
        {
            if (source == null || Plugin.Disabled || Done.Contains(source))
            {
                return;
            }
            Done.Add(source);

            try
            {
                int en = source.GetLanguageIndexFromCode("en");
                if (en < 0 || source.mTerms == null)
                {
                    return;
                }

                int ja = source.GetLanguageIndexFromCode(JapaneseCode);
                if (ja < 0)
                {
                    source.AddLanguage("Japanese", JapaneseCode);
                    ja = source.GetLanguageIndexFromCode(JapaneseCode);
                    if (ja < 0)
                    {
                        Plugin.Log.LogWarning("Could not add a Japanese column to source " + SourceName(source));
                        return;
                    }
                }
                LanguageData lang = source.mLanguages[ja];
                if (!lang.IsEnabled())
                {
                    lang.SetEnabled(true);
                }
                lang.SetLoaded(true);

                int languageCount = source.mLanguages.Count;
                int translated = 0, stale = 0, kept = 0, english = 0, failed = 0;
                StringBuilder dump = Plugin.DumpEnglish.Value ? new StringBuilder() : null;

                foreach (TermData term in source.mTerms)
                {
                    if (term == null)
                    {
                        continue;
                    }
                    EnsureSize(term, languageCount);
                    string[] langs = term.Languages;
                    string englishText = langs[en];

                    if (term.TermType != eTermType.Text)
                    {
                        // Fonts, materials and other assets: use the same assets as English.
                        // Japanese glyphs are supplied through the TextMeshPro fallback font.
                        if (string.IsNullOrEmpty(langs[ja]))
                        {
                            langs[ja] = englishText;
                        }
                        continue;
                    }

                    if (dump != null && !string.IsNullOrEmpty(englishText))
                    {
                        dump.Append(term.Term).Append('\t').Append(Translations.Hash(englishText)).Append('\t')
                            .Append(Translations.Escape(englishText)).Append('\t')
                            .Append(Translations.Escape(langs[ja])).Append('\n');
                    }

                    if (Translations.TryGet(term.Term, out TranslationEntry entry)
                        && Translations.IsUsable(entry, englishText, out bool isStale))
                    {
                        try
                        {
                            langs[ja] = LineBreaks.KeepLastWords(entry.Text);
                        }
                        catch (Exception e)
                        {
                            // The line breaks are not worth a missing translation.
                            langs[ja] = entry.Text;
                            if (failed++ == 0)
                            {
                                Plugin.Log.LogError($"Line breaks of {term.Term}: {e}");
                            }
                        }
                        translated++;
                        if (isStale)
                        {
                            stale++;
                        }
                    }
                    else if (!string.IsNullOrEmpty(langs[ja]))
                    {
                        kept++;
                    }
                    else
                    {
                        langs[ja] = englishText;
                        english++;
                    }
                }

                AddMenuTerm(source);

                Plugin.Log.LogInfo($"Source {SourceName(source)}: {translated} translated ({stale} from an older English text), {kept} kept, {english} left in English"
                    + (failed > 0 ? $"; line breaks of {failed} texts failed" : string.Empty));

                if (dump != null)
                {
                    WriteDump(dump.ToString());
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogError("Failed to inject Japanese text into source " + SourceName(source) + "\n" + e);
            }
        }

        private static void WriteDump(string text)
        {
            string path = Path.Combine(Plugin.PluginDir, "dump_en.tsv");
            try
            {
                File.WriteAllText(path, text, new UTF8Encoding(false));
                Plugin.Log.LogInfo("English source written to " + path);
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"The English source cannot be written to {path}: {e.Message}");
            }
        }

        internal static string GetJapaneseLanguageName()
        {
            foreach (LanguageSourceData source in LocalizationManager.Sources)
            {
                int ja = source.GetLanguageIndexFromCode(JapaneseCode);
                if (ja >= 0)
                {
                    return source.mLanguages[ja].Name;
                }
            }
            return "Japanese";
        }

        private static void AddMenuTerm(LanguageSourceData source)
        {
            TermData term = source.GetTermData(MenuTerm) ?? source.AddTerm(MenuTerm, eTermType.Text, false);
            EnsureSize(term, source.mLanguages.Count);
            for (int i = 0; i < source.mLanguages.Count; i++)
            {
                string code = source.mLanguages[i].Code ?? string.Empty;
                term.Languages[i] = MenuNames.TryGetValue(code, out string name) ? name : MenuNames["en"];
            }
        }

        private static void EnsureSize(TermData term, int count)
        {
            if (term.Languages == null)
            {
                term.Languages = new string[count];
            }
            else if (term.Languages.Length < count)
            {
                Array.Resize(ref term.Languages, count);
            }
            if (term.Flags == null)
            {
                term.Flags = new byte[count];
            }
            else if (term.Flags.Length < count)
            {
                Array.Resize(ref term.Flags, count);
            }
        }

        private static string SourceName(LanguageSourceData source)
        {
            try
            {
                return source.owner is UnityEngine.Object o && o != null ? o.name : "(unnamed)";
            }
            catch
            {
                return "(unnamed)";
            }
        }
    }
}
