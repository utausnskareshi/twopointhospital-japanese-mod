using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using TMPro;
using UnityEngine;

namespace TPHJapanese
{
    /// <summary>
    /// A line of Japanese text can end after any character, so the lists would tear a long name
    /// apart or cut it off. While Japanese is selected, the labels that show the names of patients
    /// and staff stay on one line and use smaller letters for a long name instead.
    /// </summary>
    internal static class NameLabels
    {
        private const float SmallestLetters = 8f;

        /// <summary>Two of the staff lists let a name go beyond its label, up to the stars next to it.</summary>
        private const float GapBeforeStars = 5f;

        /// <summary>The labels by their object names. The title of the information window has a
        /// general name, so its parent has to match as well.</summary>
        private static readonly HashSet<string> Names = new HashSet<string>(StringComparer.Ordinal)
        {
            "Patient Name", "Staff Name", "PatientNameLabel",
        };

        private const string TitleName = "TitleText";
        private const string TitleParent = "InspectorHeader";

        private sealed class GameSettings
        {
            public bool WordWrapping;
            public float SmallestLetters;
            public Vector4 Margin;
        }

        /// <summary>The game's own settings of the labels that were changed.</summary>
        private static readonly ConditionalWeakTable<TextMeshProUGUI, GameSettings> Changed =
            new ConditionalWeakTable<TextMeshProUGUI, GameSettings>();

        private static bool _failed;

        /// <summary>Called every time a text object of the user interface appears.</summary>
        internal static void OnEnabled(TextMeshProUGUI label, string name)
        {
            if (_failed)
            {
                return;
            }
            try
            {
                Adjust(label, name);
            }
            catch (Exception e)
            {
                _failed = true;
                Plugin.Log.LogError("Could not adjust the labels for names: " + e);
            }
        }

        private static void Adjust(TextMeshProUGUI label, string name)
        {
            if (!Names.Contains(name) && !(name == TitleName && IsChildOf(label.transform, TitleParent)))
            {
                return;
            }
            bool isChanged = Changed.TryGetValue(label, out GameSettings settings);
            if (JapaneseMode.Selected && !isChanged && label.enableAutoSizing)
            {
                Vector4 margin = label.margin;
                Changed.Add(label, new GameSettings
                {
                    WordWrapping = label.enableWordWrapping,
                    SmallestLetters = label.fontSizeMin,
                    Margin = margin,
                });
                label.enableWordWrapping = false;
                label.fontSizeMin = Mathf.Min(label.fontSizeMin, SmallestLetters);
                if (margin.z < 0)
                {
                    margin.z += GapBeforeStars;
                    label.margin = margin;
                }
            }
            else if (!JapaneseMode.Selected && isChanged)
            {
                Changed.Remove(label);
                label.enableWordWrapping = settings.WordWrapping;
                label.fontSizeMin = settings.SmallestLetters;
                label.margin = settings.Margin;
            }
        }

        private static bool IsChildOf(Transform child, string parentName)
        {
            return child.parent != null && child.parent.name == parentName;
        }
    }
}
