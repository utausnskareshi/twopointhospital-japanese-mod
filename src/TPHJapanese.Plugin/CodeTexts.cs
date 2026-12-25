using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace TPHJapanese
{
    /// <summary>
    /// A few messages are written in the game's code instead of its localisation data, so they are
    /// English in every official language. So is the punctuation the code puts between names and
    /// numbers, for example "{0} ({1})". This class shows both in Japanese while Japanese is selected.
    ///
    /// Their translations are the terms "Code/&lt;class&gt;.&lt;method&gt;/&lt;description&gt;". In that method, the
    /// English text with the given source hash is exchanged; a text that is not there (another
    /// edition or version of the game) is simply skipped.
    /// </summary>
    internal static class CodeTexts
    {
        private const string Prefix = "Code/";

        /// <summary>For each method, the Japanese texts by the hash of the English text.</summary>
        private static readonly Dictionary<MethodBase, Dictionary<string, string>> Japanese =
            new Dictionary<MethodBase, Dictionary<string, string>>();

        /// <summary>Reads the translations and returns the methods of the game that contain the texts.</summary>
        internal static IEnumerable<MethodBase> Load()
        {
            Japanese.Clear();
            foreach (string term in Translations.Terms)
            {
                string[] parts = term.StartsWith(Prefix, StringComparison.Ordinal) ? term.Split('/') : null;
                int dot = parts != null && parts.Length == 3 ? parts[1].LastIndexOf('.') : -1;
                if (dot <= 0 || !Translations.TryGet(term, out TranslationEntry entry))
                {
                    continue;
                }
                Type type = typeof(TH20.App).Assembly.GetType("TH20." + parts[1].Substring(0, dot));
                if (type == null)
                {
                    continue;
                }
                string name = parts[1].Substring(dot + 1);
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
                {
                    if (method.Name != name)
                    {
                        continue;
                    }
                    if (!Japanese.TryGetValue(method, out Dictionary<string, string> texts))
                    {
                        texts = new Dictionary<string, string>(StringComparer.Ordinal);
                        Japanese.Add(method, texts);
                    }
                    texts[entry.SourceHash] = entry.Text;
                }
            }
            return Japanese.Keys;
        }

        /// <summary>Adds the Japanese text and a call of <see cref="Pick"/> after each known English text.</summary>
        internal static IEnumerable<CodeInstruction> Translate(IEnumerable<CodeInstruction> instructions, MethodBase method)
        {
            Dictionary<string, string> texts = Japanese[method];
            foreach (CodeInstruction instruction in instructions)
            {
                yield return instruction;
                if (instruction.opcode == OpCodes.Ldstr
                    && texts.TryGetValue(Translations.Hash((string)instruction.operand), out string japanese))
                {
                    yield return new CodeInstruction(OpCodes.Ldstr, japanese);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(CodeTexts), nameof(Pick)));
                }
            }
        }

        internal static string Pick(string english, string japanese) => JapaneseMode.Selected ? japanese : english;
    }
}
