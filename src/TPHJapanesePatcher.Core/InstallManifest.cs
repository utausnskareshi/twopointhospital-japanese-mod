using System.Text.Json;

namespace TPHJapanesePatcher.Core;

/// <summary>
/// Record of what the patcher put into the game folder, kept at
/// BepInEx/plugins/TPHJapanese/install.json. "Restore" removes exactly these files.
/// </summary>
public sealed class InstallManifest
{
    public const string FileName = "install.json";
    public const string StateInstalling = "installing";
    public const string StateInstalled = "installed";
    private const int CurrentSchema = 1;

    public int Schema { get; set; } = CurrentSchema;
    public string State { get; set; } = StateInstalling;
    public string PatchVersion { get; set; } = "";
    public string BepInExVersion { get; set; } = "";
    public string? GameVersion { get; set; }
    /// <summary>When the patch (with BepInEx, if the patcher added it) was installed for the first time.</summary>
    public DateTime InstalledAtUtc { get; set; }

    /// <summary>True if BepInEx (the mod loader) was not in the game folder and the patcher added it.
    /// Null if nobody knows, because the record of an earlier install was lost.</summary>
    public bool? LoaderInstalledByPatch { get; set; }

    /// <summary>Files written by the patcher (relative paths with '/').</summary>
    public List<ManifestFile> Files { get; set; } = new();

    /// <summary>Folders created by the patcher, parents first.</summary>
    public List<string> Directories { get; set; } = new();

    /// <summary>What was in the BepInEx folder before the patcher added BepInEx; null if there was none.</summary>
    public FolderRecord? Before { get; set; }

    /// <summary>Files and folders that the patcher made writable for the users of the PC.</summary>
    public List<string> AccessGranted { get; set; } = new();

    public static string PathIn(string gameDir) =>
        Path.Combine(gameDir, PatchPayload.PluginFolder.Replace('/', Path.DirectorySeparatorChar), FileName);

    /// <summary>The record, or null if there is none or if its content is damaged.</summary>
    /// <exception cref="PatchException">The record is there but cannot be used now. To go on without it
    /// could delete files of the user.</exception>
    public static InstallManifest? Load(string gameDir)
    {
        var path = PathIn(gameDir);
        if (!File.Exists(path)) return null;
        string text;
        try
        {
            text = Disk.Retry(() =>
            {
                using var reader = new StreamReader(Disk.OpenShared(path));
                return reader.ReadToEnd();
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new PatchException("日本語化したときの記録（install.json）を読み込めません。\n" +
                                     "このファイルを使用しているソフトを終了してから、もう一度お試しください。\n\n" + e.Message, e);
        }

        InstallManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<InstallManifest>(text, JsonOptions.Default);
        }
        catch (Exception)
        {
            return null;
        }
        if (manifest is { Schema: > CurrentSchema })
            throw new PatchException("このゲームには、より新しいバージョンの日本語化パッチが導入されています。\n" +
                                     "そのバージョンのパッチツールをお使いください。");
        manifest?.RemoveInvalidEntries();
        return manifest;
    }

    /// <summary>A damaged file can hold null or paths of files that the patch never writes.</summary>
    private void RemoveInvalidEntries()
    {
        State ??= "";
        PatchVersion ??= "";
        BepInExVersion ??= "";
        Files = (Files ?? new()).Where(f => f != null && PatchPayload.IsPatchPath(f.Path)).ToList();
        Directories = Valid(Directories);
        AccessGranted = Valid(AccessGranted);
        if (Before != null)
        {
            Before.Files = Valid(Before.Files);
            Before.Directories = Valid(Before.Directories);
        }

        static List<string> Valid(List<string>? paths) => (paths ?? new()).Where(PatchPayload.IsPatchPath).ToList();
    }

    public void Save(string gameDir)
    {
        var path = PathIn(gameDir);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Disk.Write(path, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions.Default));
    }
}

public sealed class FolderRecord
{
    /// <summary>Files, and links to files or folders.</summary>
    public List<string> Files { get; set; } = new();
    public List<string> Directories { get; set; } = new();
    /// <summary>Content of BepInEx/config/BepInEx.cfg, or null if there was no such file.</summary>
    public byte[]? BepInExConfig { get; set; }

    /// <summary>What is behind a link belongs to the user as well, whenever it came there.</summary>
    public bool Contains(string path) =>
        Directories.Contains(path, StringComparer.OrdinalIgnoreCase)
        || Files.Any(f => path.Equals(f, StringComparison.OrdinalIgnoreCase) || path.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase));
}

public sealed class ManifestFile
{
    public string Path { get; set; } = "";
    public string Sha256 { get; set; } = "";
    /// <summary>The same file was already in the game folder before patching (left in place on restore).</summary>
    public bool Preexisting { get; set; }
}
