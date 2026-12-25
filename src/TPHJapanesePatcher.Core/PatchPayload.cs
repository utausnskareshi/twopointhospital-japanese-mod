using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace TPHJapanesePatcher.Core;

/// <summary>One file that the patch puts into the game folder.</summary>
/// <param name="Path">Relative path with forward slashes, e.g. "BepInEx/core/BepInEx.dll".</param>
public sealed record PayloadFile(string Path, long Length, string Sha256)
{
    /// <summary>True for files of the Japanese plugin itself (as opposed to the BepInEx loader).</summary>
    public bool IsPluginFile => Path.StartsWith(PatchPayload.PluginFolder + "/", StringComparison.OrdinalIgnoreCase);
}

public sealed class PayloadInfo
{
    public string PatchVersion { get; set; } = "0.0.0";
    public string BepInExVersion { get; set; } = "";
    public int TranslationEntries { get; set; }
    public string TestedGameVersion { get; set; } = "";
}

/// <summary>
/// The files to install, packed in a zip archive (embedded in the patcher executable).
/// Paths in the archive mirror the game folder. "payload.json" describes the archive.
/// </summary>
public sealed class PatchPayload : IDisposable
{
    public const string BepInExFolder = "BepInEx";
    public const string PluginFolder = BepInExFolder + "/plugins/TPHJapanese";
    public const string InfoEntryName = "payload.json";
    public const string ResourceName = "payload.zip";

    /// <summary>Files next to the game's program. Everything else is in the BepInEx folder.</summary>
    private static readonly string[] RootFiles = { "winhttp.dll", "doorstop_config.ini", ".doorstop_version" };

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public PayloadInfo Info { get; }
    public IReadOnlyList<PayloadFile> Files { get; }
    public IEnumerable<PayloadFile> LoaderFiles => Files.Where(f => !f.IsPluginFile);
    public IEnumerable<PayloadFile> PluginFiles => Files.Where(f => f.IsPluginFile);

    private PatchPayload(ZipArchive zip)
    {
        _zip = zip;
        var files = new List<PayloadFile>();
        PayloadInfo? info = null;
        foreach (var entry in zip.Entries)
        {
            if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) continue; // directory entry
            var path = NormalizePath(entry.FullName);
            if (path.Equals(InfoEntryName, StringComparison.OrdinalIgnoreCase))
            {
                using var s = entry.Open();
                info = JsonSerializer.Deserialize<PayloadInfo>(s, JsonOptions.Default);
                continue;
            }
            if (!IsPatchPath(path)) throw new InvalidDataException("Invalid path: " + path);
            string hash;
            using (var s = entry.Open())
                hash = Convert.ToHexString(SHA256.HashData(s));
            files.Add(new PayloadFile(path, entry.Length, hash));
            _entries[path] = entry;
        }
        Info = info ?? new PayloadInfo();
        Files = files;
    }

    public static PatchPayload Open(Stream zipStream) =>
        new(new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false));

    /// <summary>Opens the payload embedded in the given assembly, or null if it has none.</summary>
    public static PatchPayload? FromAssembly(Assembly assembly) =>
        assembly.GetManifestResourceStream(ResourceName) is { } stream ? Open(stream) : null;

    public Stream OpenFile(PayloadFile file) => _entries[file.Path].Open();

    public void Dispose() => _zip.Dispose();

    internal static string NormalizePath(string path) => path.Replace('\\', '/').TrimStart('/');

    /// <summary>Whether the patch may write, and delete, something with this relative path. Nothing
    /// outside of the game folder, and nothing that belongs to the game.</summary>
    internal static bool IsPatchPath(string? path) =>
        path != null
        && (path.Equals(BepInExFolder, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(BepInExFolder + "/", StringComparison.OrdinalIgnoreCase)
            || RootFiles.Contains(path, StringComparer.OrdinalIgnoreCase))
        && !path.Contains(':')
        && !path.Split('/', '\\').Any(part => part.Trim('.', ' ') == "");
}

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Default = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };
}
