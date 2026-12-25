using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;

namespace TPHJapanese
{
    internal static class PluginInfo
    {
        public const string Guid = "com.github.utausnskareshi.tphjapanese";
        public const string Name = "TPH Japanese Patch";
        public const string Version = BuildInfo.Version; // from Directory.Build.props
    }

    /// <summary>
    /// Entry point. Adds an unofficial Japanese language to Two Point Hospital at runtime.
    /// Nothing in the game installation is modified: translations are injected into the
    /// game's in-memory localisation data, and a Japanese font is created from the bundled
    /// font file. If anything goes wrong the game simply stays in its original language.
    /// </summary>
    [BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
    [BepInProcess("TPH.exe")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal static ManualLogSource Log;
        internal static string PluginDir;

        internal static ConfigEntry<bool> JapaneseSelected;
        internal static ConfigEntry<string> FontFile;
        internal static ConfigEntry<int> FontSamplingSize;
        internal static ConfigEntry<int> FontPadding;
        internal static ConfigEntry<bool> DumpEnglish;
        internal static ConfigEntry<bool> VerboseLog;

        internal static bool Disabled;

        private void Awake()
        {
            Log = Logger;
            var harmony = new Harmony(PluginInfo.Guid);
            try
            {
                PluginDir = Path.GetDirectoryName(Info.Location);
                LoadSettings(Config ?? ReplaceUnreadableSettings());

                if (GameSupportsJapaneseOfficially())
                {
                    Disabled = true;
                    Log.LogWarning("The game now lists Japanese as an official language. The unofficial patch stays inactive.");
                    return;
                }

                Translations.Load(Path.Combine(PluginDir, "translation_ja.tsv"));
                MenuLabels.Load();
                Patches.ApplyFirst(harmony);
                I2Injector.InjectRegisteredSources();
                Log.LogInfo($"Ready. Japanese selected: {JapaneseSelected.Value}");
            }
            catch (Exception e)
            {
                Disabled = true;
                Log.LogError("Initialisation failed; the game will run without the Japanese patch.\n" + e);
                harmony.UnpatchSelf();
            }
        }

        private static void LoadSettings(ConfigFile config)
        {
            config.SaveOnConfigSet = false; // one write instead of one for each setting
            JapaneseSelected = config.Bind("General", "JapaneseSelected", true,
                "True while Japanese is the selected language. Changed automatically when you pick a language in the game's options.");
            FontFile = config.Bind("Font", "FontFile", JapaneseFont.BundledFile,
                "Font file (in the plugin's fonts folder) used for Japanese characters.");
            FontSamplingSize = config.Bind("Font", "SamplingPointSize", 36,
                "Point size used to rasterise Japanese glyphs into the dynamic font atlas.");
            FontPadding = config.Bind("Font", "AtlasPadding", 6,
                "Padding (in pixels) around each glyph in the dynamic font atlas.");
            DumpEnglish = config.Bind("Debug", "DumpEnglishSource", false,
                "Write the game's English text to dump_en.tsv in the plugin folder (for updating the translation). Stays on your PC.");
            VerboseLog = config.Bind("Debug", "VerboseLog", false,
                "Log extra diagnostic information.");
            config.SaveOnConfigSet = true;
            try
            {
                config.Save();
            }
            catch (Exception e)
            {
                Log.LogWarning("The settings of the patch cannot be saved: " + e.Message);
            }
        }

        /// <summary>
        /// The constructor of BepInEx's base class reads the settings. It fails if the file is damaged,
        /// for example after a power cut, but Unity uses the object nevertheless, without any settings.
        /// </summary>
        private ConfigFile ReplaceUnreadableSettings()
        {
            string path = Path.Combine(Paths.ConfigPath, PluginInfo.Guid + ".cfg");
            Log.LogWarning("The settings of the patch cannot be read and are replaced by new ones: " + path);
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return new ConfigFile(path, false, Info.Metadata);
        }

        private static bool GameSupportsJapaneseOfficially()
        {
            foreach (string code in TH20.Preferences.LanguagePreferences.LanguageCode)
            {
                if (string.Equals(code, "ja", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
