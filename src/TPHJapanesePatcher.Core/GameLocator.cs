using System.Text.Json;
using Microsoft.Win32;

namespace TPHJapanesePatcher.Core;

/// <summary>Where the Epic Games launchers keep their installation records.</summary>
public sealed class EpicEnvironment
{
    /// <summary>Data folders of the current launcher (contain installations.jsonl).</summary>
    public List<string> LauncherDataDirs { get; } = new();
    /// <summary>Data folders of the legacy launcher (contain Manifests\*.item).</summary>
    public List<string> LegacyDataDirs { get; } = new();
    /// <summary>Folders with *.egi install records (late legacy launcher).</summary>
    public List<string> InstallHelperDirs { get; } = new();
    /// <summary>LauncherInstalled.dat files (legacy launcher).</summary>
    public List<string> LauncherInstalledFiles { get; } = new();
    /// <summary>InstallLocation values of the game's Uninstall registry entries.</summary>
    public List<string> UninstallLocations { get; } = new();

    public static EpicEnvironment FromSystem() => From(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        RegistryReader.ReadString);

    internal static EpicEnvironment From(string localAppData, string programData, RegistryValue registry)
    {
        var env = new EpicEnvironment();
        if (!string.IsNullOrEmpty(localAppData))
            env.LauncherDataDirs.Add(Path.Combine(localAppData, "com.epicgames.eglv2"));

        // HKCU AppDataPath is written by the current launcher (points to the eglv2 folder).
        AddAppDataPath(env, registry(RegistryHive.CurrentUser, RegistryView.Default,
            @"Software\Epic Games\EpicGamesLauncher", "AppDataPath"));
        // HKLM AppDataPath is written by the legacy launcher (…\EpicGamesLauncher\Data).
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            AddAppDataPath(env, registry(RegistryHive.LocalMachine, view,
                @"SOFTWARE\Epic Games\EpicGamesLauncher", "AppDataPath"));

        if (!string.IsNullOrEmpty(programData))
        {
            env.LegacyDataDirs.Add(Path.Combine(programData, "Epic", "EpicGamesLauncher", "Data"));
            env.InstallHelperDirs.Add(Path.Combine(programData, "Epic", "EpicOnlineServicesShared", "InstallHelper", "InstalledItems"));
            env.LauncherInstalledFiles.Add(Path.Combine(programData, "Epic", "UnrealEngineLauncher", "LauncherInstalled.dat"));
        }

        env.UninstallLocations.AddRange(RegistryReader.ReadUninstallLocations(registry, "EpicGames-" + GameIds.AppName));
        return env;
    }

    private static void AddAppDataPath(EpicEnvironment env, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        path = Environment.ExpandEnvironmentVariables(path.Trim());
        try
        {
            if (File.Exists(Path.Combine(path, "installations.jsonl"))
                || File.Exists(Path.Combine(path, "installations.jsonl.prev"))
                || path.TrimEnd('\\', '/').EndsWith("eglv2", StringComparison.OrdinalIgnoreCase))
                env.LauncherDataDirs.Add(path);
            else
                env.LegacyDataDirs.Add(path);
        }
        catch (Exception)
        {
            // Ignore malformed paths.
        }
    }
}

/// <summary>Finds Two Point Hospital installations made by the Epic Games launchers and by Steam.</summary>
public static class GameLocator
{
    public static List<GameInstallation> FindAll(EpicEnvironment epic, SteamEnvironment steam, Action<string>? log = null)
    {
        var found = new List<GameInstallation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? dir, InstallSource source, string detail, bool busy)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            string full;
            try
            {
                // Some programs write the path into the registry with quotation marks.
                full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir.Trim().Trim('"')));
            }
            catch (Exception)
            {
                return;
            }
            if (!GameIds.LooksLikeGameFolder(full))
            {
                log?.Invoke($"{detail}: {full} にゲーム本体がありません（無視します）");
                return;
            }
            if (seen.Add(full))
                found.Add(new GameInstallation(full, source, detail, busy));
        }

        foreach (var dataDir in Distinct(epic.LauncherDataDirs))
            foreach (var r in ReadInstallationsJournal(dataDir, log))
                Add(r.Dir, InstallSource.EpicLauncher, "installations.jsonl", r.Busy);

        foreach (var dataDir in Distinct(epic.LegacyDataDirs))
            foreach (var r in ReadItemManifests(Path.Combine(dataDir, "Manifests"), log))
                Add(r.Dir, InstallSource.EpicLegacyLauncher, "Manifests\\*.item", r.Busy);

        foreach (var dir in Distinct(epic.InstallHelperDirs))
            foreach (var r in ReadInstallHelperItems(dir, log))
                Add(r.Dir, InstallSource.EpicLegacyLauncher, "InstalledItems\\*.egi", r.Busy);

        foreach (var file in Distinct(epic.LauncherInstalledFiles))
            foreach (var r in ReadLauncherInstalled(file, log))
                Add(r.Dir, InstallSource.EpicLegacyLauncher, "LauncherInstalled.dat", r.Busy);

        foreach (var location in Distinct(epic.UninstallLocations))
            Add(location, InstallSource.EpicUninstallRegistry, "Uninstall registry", false);

        foreach (var library in Distinct(Distinct(steam.SteamDirs).SelectMany(d => SteamLibraries.ReadLibraryFolders(d, log))))
        {
            if (SteamLibraries.ReadGameManifest(library, log) is { } r)
                Add(r.Dir, InstallSource.SteamLibrary, $"appmanifest_{GameIds.SteamAppId}.acf", r.Busy);
        }

        foreach (var location in Distinct(steam.UninstallLocations))
            Add(location, InstallSource.SteamUninstallRegistry, "Uninstall registry", false);

        return found;
    }

    internal readonly record struct Record(string Dir, bool Busy);

    // ---- Current launcher: installations.jsonl -------------------------------------------
    // A JSON-lines journal. The first line is a header ({"version":1,...}). Each later line is
    // the full state of one installation; the last line for an installationId wins. A line
    // with "deleted": true removes the installation. "complete": false means an install,
    // update or repair is in progress. DLC records carry a parentInstallationId.
    // installations.jsonl.prev is the journal from before the launcher last rewrote it.

    internal static IEnumerable<Record> ReadInstallationsJournal(string dataDir, Action<string>? log)
    {
        var path = Path.Combine(dataDir, "installations.jsonl");
        var lines = ReadJsonLines(path, log);
        if (lines.Count == 0) lines = ReadJsonLines(path + ".prev", log); // missing, or damaged (a power cut, for example)

        var states = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var obj in lines)
        {
            var id = GetString(obj, "installationId");
            if (string.IsNullOrEmpty(id)) continue; // header line
            if (GetBool(obj, "deleted") == true)
            {
                states.Remove(id);
                continue;
            }
            if (!states.ContainsKey(id)) order.Add(id);
            states[id] = obj;
        }

        foreach (var id in order)
        {
            if (!states.TryGetValue(id, out var s)) continue;
            if (!string.IsNullOrEmpty(GetString(s, "parentInstallationId"))) continue; // DLC
            if (!GameIds.Matches(GetString(s, "artifactId"), GetString(s, "namespace"), GetString(s, "itemId"))) continue;
            var dir = GetString(s, "dir");
            if (string.IsNullOrEmpty(dir)) continue;
            var busy = GetBool(s, "complete") == false;
            yield return new Record(dir, busy);
        }
    }

    // ---- Legacy launcher: Manifests\<InstallationGuid>.item --------------------------------

    internal static IEnumerable<Record> ReadItemManifests(string manifestsDir, Action<string>? log)
    {
        foreach (var file in SafeGetFiles(manifestsDir, "*.item"))
        {
            // Skip <guid>.pending.item / <guid>.returned.item variants.
            if (Path.GetFileNameWithoutExtension(file).Contains('.')) continue;
            JsonElement obj;
            if (!TryReadJson(file, log, out obj)) continue;
            if (!GameIds.Matches(GetString(obj, "AppName"), GetString(obj, "CatalogNamespace"), GetString(obj, "CatalogItemId"))) continue;
            var main = GetString(obj, "MainGameAppName");
            if (!string.IsNullOrEmpty(main) && !string.Equals(main, GameIds.AppName, StringComparison.OrdinalIgnoreCase)) continue;
            var dir = GetString(obj, "InstallLocation");
            if (string.IsNullOrEmpty(dir)) continue;
            yield return new Record(dir, GetBool(obj, "bIsIncompleteInstall") == true);
        }
    }

    // ---- Legacy launcher (20.3.x): InstallHelper\InstalledItems\*.egi ---------------------

    internal static IEnumerable<Record> ReadInstallHelperItems(string dir, Action<string>? log)
    {
        foreach (var file in SafeGetFiles(dir, "*.egi"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Equals("overlay", StringComparison.OrdinalIgnoreCase)
                || name.Equals("service", StringComparison.OrdinalIgnoreCase)
                || name.Equals("support", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!TryReadJson(file, log, out var root)) continue;
            var obj = TryGet(root, "v4", out var v4) ? v4 : root;
            if (!GameIds.Matches(GetString(obj, "artifactId"), GetString(obj, "namespace") ?? GetString(obj, "sandboxId"), GetString(obj, "itemId"))) continue;
            var installDir = GetString(obj, "dir");
            if (string.IsNullOrEmpty(installDir)) continue;
            var state = GetString(obj, "state");
            var busy = !string.IsNullOrEmpty(state) && !state.Equals("Installed", StringComparison.OrdinalIgnoreCase);
            yield return new Record(installDir, busy);
        }
    }

    // ---- Legacy launcher: UnrealEngineLauncher\LauncherInstalled.dat ----------------------

    internal static IEnumerable<Record> ReadLauncherInstalled(string file, Action<string>? log)
    {
        if (!File.Exists(file)) yield break;
        if (!TryReadJson(file, log, out var root)) yield break;
        if (!TryGet(root, "InstallationList", out var list) || list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) continue;
            var appName = GetString(e, "AppName") ?? GetString(e, "ArtifactId");
            if (!GameIds.Matches(appName, GetString(e, "NamespaceId"), GetString(e, "ItemId"))) continue;
            var dir = GetString(e, "InstallLocation");
            if (!string.IsNullOrEmpty(dir))
                yield return new Record(dir, false);
        }
    }

    // ---- helpers ----------------------------------------------------------------------------

    private static IEnumerable<string> Distinct(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths)
        {
            if (string.IsNullOrWhiteSpace(p)) continue;
            var key = p.Trim().TrimEnd('\\', '/');
            if (seen.Add(key)) yield return p.Trim();
        }
    }

    private static string[] SafeGetFiles(string dir, string pattern)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : Array.Empty<string>();
        }
        catch (Exception)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Reads a text file that a launcher may hold open. The encoding is taken from the byte order mark:
    /// the legacy launcher (an Unreal Engine program) writes UTF-16 if a path is not plain ASCII.</summary>
    internal static string ReadText(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(fs);
        return reader.ReadToEnd();
    }

    /// <summary>Returns the JSON objects of a file that has one in each line. Other lines are left out.</summary>
    private static List<JsonElement> ReadJsonLines(string path, Action<string>? log)
    {
        var objects = new List<JsonElement>();
        if (!File.Exists(path)) return objects;
        try
        {
            foreach (var line in ReadText(path).Split('\n'))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object) objects.Add(doc.RootElement.Clone());
                }
                catch (JsonException)
                {
                    // A partially written last line, for example.
                }
            }
        }
        catch (Exception e)
        {
            log?.Invoke($"{path} を読み込めません: {e.Message}");
        }
        return objects;
    }

    private static bool TryReadJson(string file, Action<string>? log, out JsonElement root)
    {
        try
        {
            using var doc = JsonDocument.Parse(ReadText(file), new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });
            root = doc.RootElement.Clone();
            return true;
        }
        catch (Exception e)
        {
            log?.Invoke($"{file} を読み込めません: {e.Message}");
            root = default;
            return false;
        }
    }

    private static bool TryGet(JsonElement obj, string name, out JsonElement value)
    {
        value = default;
        try
        {
            return obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out value);
        }
        catch (InvalidOperationException)
        {
            return false; // the object has a name that is not valid Unicode text
        }
    }

    private static string? GetString(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v) || v.ValueKind != JsonValueKind.String) return null;
        try
        {
            return v.GetString();
        }
        catch (InvalidOperationException)
        {
            return null; // not valid Unicode text, for example "\ud800"
        }
    }

    private static bool? GetBool(JsonElement obj, string name)
    {
        if (!TryGet(obj, name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        };
    }
}
