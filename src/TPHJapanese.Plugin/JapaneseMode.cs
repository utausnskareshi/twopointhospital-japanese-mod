using System;
using I2.Loc;

namespace TPHJapanese
{
    /// <summary>
    /// Keeps track of whether Japanese is selected. The game's own preferences file is
    /// never set to Japanese (the game does not know that language); the choice lives in
    /// the plugin's config, so removing the patch leaves the game's settings valid.
    /// </summary>
    internal static class JapaneseMode
    {
        internal static bool Selected
        {
            get => Plugin.JapaneseSelected != null && Plugin.JapaneseSelected.Value && !Plugin.Disabled;
            set
            {
                if (Plugin.JapaneseSelected != null && Plugin.JapaneseSelected.Value != value)
                {
                    try
                    {
                        Plugin.JapaneseSelected.Value = value;
                    }
                    catch (Exception e)
                    {
                        // The value has changed, only the file could not be written.
                        Plugin.Log.LogWarning("The selected language is not remembered: " + e.Message);
                    }
                    Plugin.Log.LogInfo("Japanese selected: " + value);
                }
            }
        }

        /// <summary>Index of the Japanese entry in the game's language dropdown.</summary>
        internal static int DropdownIndex => TH20.Preferences.LanguagePreferences.LanguageCode.Length;

        /// <summary>Switches the game to Japanese without touching the game's saved settings.</summary>
        internal static void Activate()
        {
            LocalizationManager.InitializeIfNeeded();
            I2Injector.InjectRegisteredSources();
            // RememberLanguage: false keeps the game's "I2 Language" PlayerPrefs value as it was.
            LocalizationManager.SetLanguageAndCode(I2Injector.GetJapaneseLanguageName(), I2Injector.JapaneseCode, false, false);
        }
    }
}
