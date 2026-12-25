namespace TPHJapanesePatcher.Core;

/// <summary>The store an installed copy of the game comes from.</summary>
public enum GameStore
{
    Unknown,
    EpicGames,
    Steam,
}

/// <summary>Which record led to an installation.</summary>
public enum InstallSource
{
    /// <summary>The current Epic Games Launcher (com.epicgames.eglv2, installations.jsonl).</summary>
    EpicLauncher,
    /// <summary>The previous Epic Games Launcher (Manifests\*.item, *.egi, LauncherInstalled.dat).</summary>
    EpicLegacyLauncher,
    /// <summary>Windows "Installed apps" (Uninstall) registry entry written by an Epic Games launcher.</summary>
    EpicUninstallRegistry,
    /// <summary>A Steam library (steamapps\appmanifest_*.acf).</summary>
    SteamLibrary,
    /// <summary>Windows "Installed apps" (Uninstall) registry entry written by Steam.</summary>
    SteamUninstallRegistry,
    /// <summary>Given on the command line (--game-dir).</summary>
    CommandLine,
}

public sealed record GameInstallation(string Directory, InstallSource Source, string Detail, bool IsBusy)
{
    public string? GameVersion => GameIds.ReadGameVersion(Directory);

    public GameStore Store => Source switch
    {
        InstallSource.EpicLauncher or InstallSource.EpicLegacyLauncher or InstallSource.EpicUninstallRegistry => GameStore.EpicGames,
        InstallSource.SteamLibrary or InstallSource.SteamUninstallRegistry => GameStore.Steam,
        _ => GameStore.Unknown,
    };

    public string EditionName => Store switch
    {
        GameStore.EpicGames => "Epic Games 版",
        GameStore.Steam => "Steam 版",
        _ => "指定したフォルダー",
    };

    public string LauncherName => Store switch
    {
        GameStore.EpicGames => "Epic Games Launcher",
        GameStore.Steam => "Steam",
        _ => "ランチャー",
    };

    public string SourceDisplayName => Source switch
    {
        InstallSource.EpicLauncher => "Epic Games Launcher（新しいランチャー）",
        InstallSource.EpicLegacyLauncher => "Epic Games Launcher（旧ランチャー）",
        InstallSource.EpicUninstallRegistry => "Epic Games Launcher（Windowsのアプリ一覧）",
        InstallSource.SteamLibrary => "Steam",
        InstallSource.SteamUninstallRegistry => "Steam（Windowsのアプリ一覧）",
        InstallSource.CommandLine => "コマンドラインで指定",
        _ => Source.ToString(),
    };

    /// <summary>Link that starts this copy through its launcher, or null if the store is not known.</summary>
    public string? LaunchUri => Store switch
    {
        GameStore.EpicGames => GameIds.EpicLaunchUri,
        GameStore.Steam => GameIds.SteamLaunchUri,
        _ => null,
    };

    /// <summary>
    /// Which installation to show first: one that is not (completely) patched, else one patched
    /// with another version of the patch, else the first.
    /// </summary>
    public static int PickDefault(IReadOnlyList<PatchState> states, string patchVersion)
    {
        for (var i = 0; i < states.Count; i++)
            if (states[i].Status != PatchStatus.Installed) return i;
        for (var i = 0; i < states.Count; i++)
            if (states[i].InstalledVersion != patchVersion) return i;
        return 0;
    }
}
