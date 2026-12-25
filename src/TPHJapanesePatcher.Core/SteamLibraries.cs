using Microsoft.Win32;

namespace TPHJapanesePatcher.Core;

/// <summary>Where Steam keeps its installation records.</summary>
public sealed class SteamEnvironment
{
    /// <summary>Folders in which Steam itself is installed.</summary>
    public List<string> SteamDirs { get; } = new();
    /// <summary>InstallLocation values of the game's Uninstall registry entries.</summary>
    public List<string> UninstallLocations { get; } = new();

    public static SteamEnvironment FromSystem() => From(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), RegistryReader.ReadString);

    internal static SteamEnvironment From(string programFiles, RegistryValue registry)
    {
        var env = new SteamEnvironment();

        void AddSteamDir(string? dir)
        {
            // SteamPath is written with forward slashes.
            if (!string.IsNullOrWhiteSpace(dir)) env.SteamDirs.Add(dir.Replace('/', '\\'));
        }

        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            AddSteamDir(registry(RegistryHive.LocalMachine, view, @"SOFTWARE\Valve\Steam", "InstallPath"));
        AddSteamDir(registry(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Valve\Steam", "SteamPath"));
        if (!string.IsNullOrEmpty(programFiles))
            AddSteamDir(Path.Combine(programFiles, "Steam"));

        env.UninstallLocations.AddRange(RegistryReader.ReadUninstallLocations(registry, "Steam App " + GameIds.SteamAppId));
        return env;
    }
}

/// <summary>
/// Finds the game in Steam's libraries. A library is a folder (often one per drive) that holds a
/// steamapps\appmanifest_[app id].acf for every game installed in it. libraryfolders.vdf lists the
/// libraries. It also has an "apps" list, but Steam updates that late: a game that was installed
/// a moment ago can be missing. The manifests are therefore checked in every library.
/// </summary>
internal static class SteamLibraries
{
    // Bits of an app manifest's "StateFlags". Not listed because they do not matter here:
    // 1 << 1 (an update is available but has not started) and 1 << 6 (the game is running).
    private const uint FullyInstalled = 1 << 2;
    private const uint Unfinished =
        1 << 5      // files missing
        | 1 << 7    // files corrupt
        | 1 << 8    // update running
        | 1 << 9    // update paused
        | 1 << 10   // update started
        | 1 << 11   // uninstalling
        | 1 << 16   // reconfiguring
        | 1 << 17   // validating
        | 1 << 18   // adding files
        | 1 << 19   // preallocating
        | 1 << 20   // downloading
        | 1 << 21   // staging
        | 1 << 22   // committing
        | 1 << 23;  // update stopping

    internal static IEnumerable<string> ReadLibraryFolders(string steamDir, Action<string>? log)
    {
        foreach (var folder in new[] { "steamapps", "config" })
        {
            var list = TryRead(Path.Combine(steamDir, folder, "libraryfolders.vdf"), log)?["libraryfolders"];
            if (list == null) continue;
            foreach (var entry in list.Children)
            {
                if (!uint.TryParse(entry.Key, out _)) continue; // "contentstatsid" and the like
                // An entry is a block with a "path"; until 2021 it was the path itself.
                var path = entry.Value ?? entry.GetString("path");
                if (!string.IsNullOrWhiteSpace(path)) yield return path;
            }
        }
        // Steam's own folder is always a library.
        yield return steamDir;
    }

    /// <summary>Reads the game's manifest in a library, or returns null if the library has none.</summary>
    internal static GameLocator.Record? ReadGameManifest(string library, Action<string>? log)
    {
        var steamApps = Path.Combine(library, "steamapps");
        var state = TryRead(Path.Combine(steamApps, $"appmanifest_{GameIds.SteamAppId}.acf"), log)?["AppState"];
        var installDir = state?.GetString("installdir");
        if (string.IsNullOrWhiteSpace(installDir)) return null;
        return new GameLocator.Record(
            Path.Combine(steamApps, "common", installDir),
            IsUnfinished(state!.GetString("StateFlags")));
    }

    internal static bool IsUnfinished(string? stateFlags) =>
        uint.TryParse(stateFlags, out var flags) && ((flags & FullyInstalled) == 0 || (flags & Unfinished) != 0);

    private static KeyValues? TryRead(string path, Action<string>? log)
    {
        try
        {
            return File.Exists(path) ? KeyValues.Parse(GameLocator.ReadText(path)) : null;
        }
        catch (Exception e)
        {
            log?.Invoke($"{path} を読み込めません: {e.Message}");
            return null;
        }
    }
}
