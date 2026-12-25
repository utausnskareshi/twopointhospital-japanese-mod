namespace TPHJapanesePatcher.Core;

/// <summary>Identifiers of Two Point Hospital in the stores, and of its files.</summary>
public static class GameIds
{
    // Epic Games Store catalog
    public const string Namespace = "0f4a572a3c1541319db70c3737d3a123";
    public const string ItemId = "b8d3e844044f4770a8167990b3ac3427";
    public const string AppName = "4ad17ed617f44a4dbf7e8a960484c619";

    public const string SteamAppId = "535930";

    public const string ExecutableName = "TPH.exe";
    public const string ProcessName = "TPH";
    public const string DataFolderName = "TPH_Data";

    public const string EpicLaunchUri =
        $"com.epicgames.launcher://apps/{Namespace}%3A{ItemId}%3A{AppName}?action=launch&silent=true";

    public const string SteamLaunchUri = $"steam://rungameid/{SteamAppId}";

    /// <summary>True if the identifiers of an Epic Games Store record belong to the game (not to a DLC).</summary>
    public static bool Matches(string? appName, string? catalogNamespace, string? catalogItemId)
    {
        if (!string.IsNullOrEmpty(appName))
            return string.Equals(appName, AppName, StringComparison.OrdinalIgnoreCase);
        return string.Equals(catalogNamespace, Namespace, StringComparison.OrdinalIgnoreCase)
            && string.Equals(catalogItemId, ItemId, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True if the folder contains the game executable and its data folder.</summary>
    public static bool LooksLikeGameFolder(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return false;
        try
        {
            return File.Exists(Path.Combine(dir, ExecutableName))
                && Directory.Exists(Path.Combine(dir, DataFolderName));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Version string from the game's version.txt (e.g. "1.30.0"), or null.</summary>
    public static string? ReadGameVersion(string dir)
    {
        try
        {
            var path = Path.Combine(dir, "version.txt");
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path).Trim();
            var dash = text.IndexOf('-');
            return dash > 0 ? text[..dash] : text;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
