using System;
using System.Collections.Generic;
using I2.Loc;
using TMPro;
using UnityEngine;

namespace TPHJapanese
{
    /// <summary>
    /// A few labels are typed straight into the game's menus instead of its localisation data, so
    /// they are English in every official language. This class shows them in Japanese while
    /// Japanese is selected.
    ///
    /// Their translations are the terms "Labels/&lt;parent object&gt;/&lt;object&gt;". The source hash has to
    /// match the text on the label, so a label that the game fills in itself is never changed.
    /// </summary>
    internal static class MenuLabels
    {
        private const string Prefix = "Labels/";
        private const string CloneSuffix = "(Clone)";

        /// <summary>Object names of all known labels. Any other text is skipped right away.</summary>
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>The game's own text of the labels that were changed, by term.</summary>
        private static readonly Dictionary<string, string> Originals = new Dictionary<string, string>(StringComparer.Ordinal);

        internal static void Load()
        {
            Names.Clear();
            foreach (string term in Translations.Terms)
            {
                if (term.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    // The object's own name can contain a "/", its parent's name does not.
                    Names.Add(term.Substring(term.IndexOf('/', Prefix.Length) + 1));
                }
            }
        }

        /// <summary>Called every time a text object of the user interface appears.</summary>
        internal static void OnEnabled(TextMeshProUGUI label, string name)
        {
            try
            {
                if (!Names.Contains(name))
                {
                    return;
                }
                Transform parent = label.transform.parent;
                if (parent == null)
                {
                    return;
                }
                string parentName = parent.name;
                if (parentName.EndsWith(CloneSuffix, StringComparison.Ordinal))
                {
                    parentName = parentName.Substring(0, parentName.Length - CloneSuffix.Length);
                }
                string term = Prefix + parentName + "/" + name;
                if (!Translations.TryGet(term, out TranslationEntry entry) || IsTranslatedByGame(label))
                {
                    return;
                }

                string text = label.text;
                if (JapaneseMode.Selected)
                {
                    if (Translations.Hash(text) == entry.SourceHash)
                    {
                        Originals[term] = text;
                        label.text = entry.Text;
                    }
                }
                else if (text == entry.Text && Originals.TryGetValue(term, out string original))
                {
                    label.text = original;
                }
            }
            catch (Exception e)
            {
                // Do not try again (and log again) for every text that appears.
                Names.Clear();
                Plugin.Log.LogError("Could not translate the fixed menu labels: " + e);
            }
        }

        /// <summary>
        /// The game's own system looks after a label whose Localize component names a term of the
        /// localisation data. Some components have the term "-" instead, which leaves the text as it is.
        /// </summary>
        private static bool IsTranslatedByGame(TextMeshProUGUI label)
        {
            Localize localize = label.GetComponent<Localize>();
            return localize != null && LocalizationManager.GetTermData(localize.Term) != null;
        }
    }
}
