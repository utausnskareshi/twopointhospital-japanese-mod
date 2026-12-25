using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace TPHJapanesePatcher.Core;

/// <summary>An error with a message meant for the user (Japanese).</summary>
public sealed class PatchException : Exception
{
    public PatchException(string message, Exception? inner = null) : base(message, inner) { }
}

public enum PatchStatus
{
    NotInstalled,
    Installed,
    /// <summary>Some files of the patch are present but not all (interrupted install, files deleted, ...).</summary>
    Incomplete,
}

public sealed record PatchState(
    PatchStatus Status,
    string? InstalledVersion,
    bool HasManifest,
    bool LoaderActive,
    bool LoaderOwnedByPatch,
    string? BepInExVersion,
    bool LoaderDisabled = false);

public enum ForeignModsChoice
{
    /// <summary>Remove BepInEx together with the other mods found in it.</summary>
    RemoveEverything,
    /// <summary>Remove only the Japanese patch and leave BepInEx for the other mods.</summary>
    KeepBepInEx,
    Cancel,
}

/// <summary>Asks the user whether BepInEx is to be removed as well.</summary>
/// <param name="otherFiles">Files under BepInEx that belong neither to this patch nor to BepInEx (other mods).</param>
/// <param name="addedByPatch">False if the record of the installation is lost: perhaps BepInEx was there before the patch.</param>
public delegate ForeignModsChoice BepInExQuestion(IReadOnlyList<string> otherFiles, bool addedByPatch);

public enum UninstallOutcome { Removed, Cancelled }

/// <summary>
/// Installs and removes the Japanese patch. Game files are never modified: the patch only adds files.
/// Links to other folders are never followed to delete something there.
/// </summary>
public sealed class Patcher
{
    public const string PluginDll = PatchPayload.PluginFolder + "/TPHJapanese.dll";
    public const string PluginConfigFile = "BepInEx/config/com.github.utausnskareshi.tphjapanese.cfg";
    private const string BepInExDir = PatchPayload.BepInExFolder;
    private const string BepInExCoreDll = "BepInEx/core/BepInEx.dll";
    private const string BepInExPreloaderDll = "BepInEx/core/BepInEx.Preloader.dll";
    private const string BepInEx6CoreDll = "BepInEx/core/BepInEx.Core.dll";
    private const string BepInExConfigDir = "BepInEx/config";
    private const string BepInExConfigFile = BepInExConfigDir + "/BepInEx.cfg";
    private const string BepInExLogFile = "BepInEx/LogOutput.log";
    private const string BepInExErrorLogFile = "BepInEx/ErrorLog.log";
    /// <summary>BepInEx generates everything in this folder.</summary>
    private const string BepInExCacheDir = "BepInEx/cache";
    private const string DoorstopConfig = "doorstop_config.ini";
    private const string RecordFile = PatchPayload.PluginFolder + "/" + InstallManifest.FileName;
    private static readonly string[] DoorstopProxies = { "winhttp.dll", "version.dll", "winmm.dll" };

    /// <summary>BepInEx writes this log next to the game's program if it cannot start (for example because BepInEx.cfg is damaged).</summary>
    private static readonly Regex PreloaderLog = new(@"^preloader_\d{8}_\d{6}_\d{3}\.log$");

    /// <summary>Folders BepInEx creates; removed when they are empty, deepest first.</summary>
    private static readonly string[] LoaderDirs =
    {
        "BepInEx/plugins", "BepInEx/patchers", BepInExConfigDir, BepInExCacheDir, "BepInEx/core", "BepInEx/monomod", BepInExDir,
    };

    private readonly string _gameDir;
    private readonly PatchPayload _payload;
    private readonly Action<string> _log;

    /// <summary>With administrator rights, the patcher can write where the game cannot (see <see cref="LoaderAccess"/>).</summary>
    internal bool IsElevated { get; init; } = Environment.IsPrivilegedProcess;

    public Patcher(string gameDir, PatchPayload payload, Action<string>? log = null)
    {
        _gameDir = Path.GetFullPath(gameDir);
        _payload = payload;
        _log = log ?? (_ => { });
    }

    public string GameDirectory => _gameDir;

    // ---------------------------------------------------------------------------------------
    // State
    // ---------------------------------------------------------------------------------------

    public PatchState GetState()
    {
        InstallManifest? manifest = null;
        try
        {
            manifest = InstallManifest.Load(_gameDir);
        }
        catch (PatchException)
        {
            // "Install" and "Uninstall" tell the user about it.
        }
        var loaderActive = IsLoaderActive();
        var expected = manifest is { Files.Count: > 0 } ? manifest.Files.Select(f => f.Path) : _payload.PluginFiles.Select(f => f.Path);
        var complete = (manifest == null || manifest.State == InstallManifest.StateInstalled)
                       && expected.All(path => new FileInfo(Full(path)) is { Exists: true, Length: > 0 });

        var status = !IsPatchPresent() ? PatchStatus.NotInstalled
            : File.Exists(Full(PluginDll)) && loaderActive && complete ? PatchStatus.Installed
            : PatchStatus.Incomplete;

        var version = manifest?.PatchVersion;
        if (string.IsNullOrEmpty(version) && File.Exists(Full(PluginDll)))
            version = ReadProductVersion(Full(PluginDll));

        return new PatchState(status, version, manifest != null, loaderActive, FindLoader(manifest).AddedByPatch == true,
            File.Exists(Full(BepInExCoreDll)) ? ReadProductVersion(Full(BepInExCoreDll)) : null,
            LoaderDisabled: IsLoaderDisabled());
    }

    /// <summary>Whether there is something to replace or to remove. Perhaps not all of it is there.</summary>
    private bool IsPatchPresent() => File.Exists(Full(PluginDll)) || File.Exists(Full(RecordFile));

    // ---------------------------------------------------------------------------------------
    // Install / update
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Installs the patch. An earlier version (or a damaged install) is replaced; the settings of
    /// the plugin and of BepInEx stay as they are. Everything is checked before anything is changed.
    /// </summary>
    public void Install()
    {
        try
        {
            var old = InstallManifest.Load(_gameDir);
            var isUpdate = IsPatchPresent();
            var plan = MakePlan(old, isUpdate);
            if (isUpdate)
                _log("既存の日本語化パッチを置き換えます。");
            _log(plan.LoaderNote);
            Apply(plan, old, isUpdate);
        }
        catch (Exception e) when (e is not PatchException)
        {
            throw new PatchException(Describe(e, "ファイルの追加に失敗しました。"), e);
        }
    }

    /// <param name="Files">The files to write.</param>
    /// <param name="Directories">The folders to create, parents first.</param>
    /// <param name="Preexisting">Loader files that are already there with the same content, but not from this patch.</param>
    /// <param name="Untouched">Loader files of an earlier install that stay as they are.</param>
    /// <param name="Obsolete">Files of an earlier version that this version does not have.</param>
    /// <param name="LoaderAddedByPatch">See <see cref="InstallManifest.LoaderInstalledByPatch"/>.</param>
    /// <param name="IsNewLoader">The patch adds BepInEx now.</param>
    private sealed record InstallPlan(
        IReadOnlyList<PayloadFile> Files,
        IReadOnlyList<string> Directories,
        HashSet<string> Preexisting,
        IReadOnlyList<ManifestFile> Untouched,
        IReadOnlyList<string> Obsolete,
        bool? LoaderAddedByPatch,
        bool IsNewLoader,
        string BepInExVersion,
        string LoaderNote);

    /// <summary>Decides what to do. Throws if the patch cannot be installed; changes nothing.</summary>
    private InstallPlan MakePlan(InstallManifest? old, bool isUpdate)
    {
        if (File.Exists(Full(BepInEx6CoreDll)))
            throw new PatchException(
                "このゲームには BepInEx 6 が導入されています。\n" +
                "日本語化パッチは BepInEx 5 用のため、このままでは導入できません。");

        // Without an earlier install, a BepInEx that is there belongs to somebody else.
        var (addedByPatch, ownFiles) = isUpdate ? FindLoader(old) : (false, Array.Empty<string>());
        if (addedByPatch != true) ownFiles = Array.Empty<string>();

        bool writeLoader;
        string version, note;
        if (addedByPatch == true)
        {
            // Other mods may need this BepInEx, perhaps in a version that was updated by hand.
            var inUse = FindForeignContent(old, ownFiles).Count > 0;
            writeLoader = !(inUse && IsLoaderActive() && IsLoaderComplete(old));
            version = writeLoader || string.IsNullOrEmpty(old?.BepInExVersion) ? _payload.Info.BepInExVersion : old.BepInExVersion;
            note = writeLoader ? $"BepInEx {version} を入れ直します。" : "他のMODが使用しているため、BepInEx はそのまま残します。";
        }
        else if (IsBepInEx5Present())
        {
            if (!File.Exists(Full(DoorstopConfig)) || !DoorstopProxies.Any(p => File.Exists(Full(p))))
                throw new PatchException(
                    "BepInEx フォルダーはありますが、BepInEx を起動するためのファイル（winhttp.dll など）が見つかりません。\n" +
                    "BepInEx を入れ直すか、BepInEx フォルダーを削除してから、もう一度お試しください。");
            if (IsLoaderDisabled())
                throw new PatchException(
                    "導入済みの BepInEx が無効になっているため、このままでは日本語化できません。\n" +
                    "ゲームのフォルダーにある doorstop_config.ini をメモ帳で開き、「enabled = false」を「enabled = true」に変更してから、もう一度お試しください。\n" +
                    "（BepInEx を使用するほかのMODも有効になります）");
            writeLoader = false;
            version = ReadProductVersion(Full(BepInExCoreDll)) ?? "5";
            note = $"既存の BepInEx {version} を使用します（日本語化プラグインだけを追加します）。";
        }
        else
        {
            writeLoader = true;
            version = _payload.Info.BepInExVersion;
            note = $"BepInEx {version} を追加します。";
        }

        var files = _payload.Files.Where(f => writeLoader || f.IsPluginFile).ToList();
        var own = new HashSet<string>(ownFiles, StringComparer.OrdinalIgnoreCase);
        var preexisting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new List<string>();
        foreach (var f in files)
        {
            var full = Full(f.Path);
            if (Directory.Exists(full))
            {
                conflicts.Add(f.Path);
                continue;
            }
            if (!File.Exists(full) || f.IsPluginFile || own.Contains(f.Path)) continue; // our own files are replaced
            if (string.Equals(HashFileOrEmpty(full), f.Sha256, StringComparison.OrdinalIgnoreCase))
                preexisting.Add(f.Path);
            else
                conflicts.Add(f.Path);
        }
        var folders = files.SelectMany(f => ParentsOf(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(Depth).ToList();
        conflicts.AddRange(folders.Where(d => File.Exists(Full(d))));
        if (IsLink(PatchPayload.PluginFolder)) conflicts.Add(PatchPayload.PluginFolder); // to a folder of the user
        if (conflicts.Count > 0)
            throw new PatchException(
                "次のファイルがすでにあるため、日本語化を中止しました。\n" +
                "他のMODやツールと競合している可能性があります。\n\n" +
                string.Join("\n", conflicts.Take(10).Select(c => "・" + c.Replace('/', '\\'))) +
                (conflicts.Count > 10 ? $"\n…ほか {conflicts.Count - 10} 件" : ""));

        var isInPayload = new HashSet<string>(files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
        var earlier = (old?.Files ?? new()).Select(f => f.Path).Where(IsInPluginFolder);
        if (writeLoader) earlier = earlier.Concat(ownFiles);
        return new InstallPlan(files, folders.Where(d => !Directory.Exists(Full(d))).ToList(), preexisting,
            writeLoader
                ? new List<ManifestFile>()
                : (old?.Files ?? new()).Where(f => !IsInPluginFolder(f.Path) && File.Exists(Full(f.Path)))
                    .Select(f => new ManifestFile { Path = f.Path, Sha256 = HashFileOrEmpty(Full(f.Path)), Preexisting = f.Preexisting }).ToList(),
            earlier.Where(p => !isInPayload.Contains(p)).ToList(),
            LoaderAddedByPatch: writeLoader ? true : addedByPatch, IsNewLoader: writeLoader && addedByPatch != true, version, note);
    }

    /// <summary>Whether the files of the patch's BepInEx are all there. An update that was interrupted
    /// has already recorded the new files, but some of them can still be the old ones.</summary>
    private bool IsLoaderComplete(InstallManifest? manifest) =>
        (manifest?.Files ?? new()).Where(f => !IsInPluginFolder(f.Path)).All(f =>
            f.Preexisting || manifest!.State == InstallManifest.StateInstalled
                ? File.Exists(Full(f.Path))
                : HashFileOrEmpty(Full(f.Path)) == f.Sha256);

    private void Apply(InstallPlan plan, InstallManifest? old, bool isUpdate)
    {
        var manifest = new InstallManifest
        {
            State = InstallManifest.StateInstalling,
            PatchVersion = _payload.Info.PatchVersion,
            BepInExVersion = plan.BepInExVersion,
            GameVersion = GameIds.ReadGameVersion(_gameDir),
            InstalledAtUtc = old == null || plan.IsNewLoader ? DateTime.UtcNow : old.InstalledAtUtc,
            LoaderInstalledByPatch = plan.LoaderAddedByPatch,
            Before = plan.IsNewLoader ? RecordBepInExFolder() : old?.Before,
            AccessGranted = old?.AccessGranted ?? new List<string>(),
            Directories = (old?.Directories ?? new List<string>()).Union(plan.Directories, StringComparer.OrdinalIgnoreCase).ToList(),
        };
        manifest.Files.AddRange(plan.Untouched);
        manifest.Files.AddRange(plan.Files.Select(f => new ManifestFile
        {
            Path = f.Path,
            Sha256 = f.Sha256,
            Preexisting = plan.Preexisting.Contains(f.Path),
        }));
        // Until they are deleted, the files of the earlier version are listed as well.
        var obsolete = plan.Obsolete.Select(p => new ManifestFile { Path = p }).ToList();
        manifest.Files.AddRange(obsolete);

        var files = plan.Files.Where(f => !plan.Preexisting.Contains(f.Path)).ToList();
        var isReplacing = false;
        try
        {
            // Written first, so that an interrupted install can still be removed. An earlier version
            // keeps its own record (and keeps working) until all new files are on the disk.
            if (!isUpdate) manifest.Save(_gameDir);
            foreach (var dir in plan.Directories)
                Directory.CreateDirectory(Full(dir));
            foreach (var f in files)
                WriteTemporaryFile(f);

            if (isUpdate) manifest.Save(_gameDir);
            isReplacing = true;
            foreach (var f in files)
                Disk.MoveTemporary(Full(f.Path));
            foreach (var path in plan.Obsolete)
                DeleteFile(path);
            _log($"{files.Count} 個のファイルを追加しました。");

            if (plan.LoaderAddedByPatch == true && IsElevated)
                LoaderAccess.Allow(_gameDir, manifest, _log);

            manifest.Files.RemoveAll(obsolete.Contains);
            manifest.State = InstallManifest.StateInstalled;
            manifest.Save(_gameDir);
            TryDeleteTemporaryFiles(); // of an earlier attempt
        }
        catch (Exception)
        {
            if (!isUpdate)
            {
                _log("エラーが発生したため、追加したファイルを削除しています…");
                Rollback(manifest);
            }
            else if (!isReplacing)
            {
                _log("エラーが発生したため、元の日本語化パッチをそのまま残しました。");
                TryDeleteTemporaryFiles();
                foreach (var d in plan.Directories.Reverse())
                    TryDeleteEmptyDirectory(Full(d));
            }
            else
            {
                _log("エラーが発生したため、置き換えが途中で止まりました。もう一度実行すると続けられます。");
                TryDeleteTemporaryFiles();
            }
            throw;
        }
    }

    /// <summary>What is in the BepInEx folder before the patch adds its own BepInEx (usually nothing).
    /// It comes from another BepInEx that was removed only partly.</summary>
    private FolderRecord? RecordBepInExFolder()
    {
        if (!Directory.Exists(Full(BepInExDir))) return null;
        var record = new FolderRecord { Directories = { BepInExDir } };
        foreach (var entry in EntriesBelow(Full(BepInExDir)))
        {
            var rel = Rel(entry.FullName);
            if (IsInPluginFolder(rel) || IsPluginConfig(rel) || IsTemporary(rel)) continue;
            if (IsFolder(entry)) record.Directories.Add(rel);
            else record.Files.Add(rel);
        }
        // BepInEx writes this file again each time the game starts. (If "config" is a link, it is not in the list.)
        if (File.Exists(Full(BepInExConfigFile)))
            record.BepInExConfig = File.ReadAllBytes(Full(BepInExConfigFile));
        return record;
    }

    private void WriteTemporaryFile(PayloadFile f)
    {
        var full = Full(f.Path);
        using (var input = _payload.OpenFile(f))
            Disk.WriteTemporary(full, input.CopyTo);
        if (HashFileOrEmpty(full + Disk.TemporarySuffix) != f.Sha256)
            throw new PatchException($"ファイルを正しく書き込めませんでした: {f.Path}\n" +
                                     "ウイルス対策ソフトがファイルを止めている可能性があります。");
    }

    /// <summary>Removes a new installation that has failed. If this is not possible completely, its record
    /// stays, and "Uninstall" can do the rest later.</summary>
    private void Rollback(InstallManifest manifest)
    {
        try
        {
            Remove(manifest, FindLoader(manifest).Files, removeLoader: manifest.LoaderInstalledByPatch == true, removeForeign: false);
        }
        catch (Exception e)
        {
            _log("追加したファイルの一部を削除できませんでした。「元に戻す」を押すと、残りを削除します。\n" + e.Message);
        }
    }

    /// <summary>Temporary files are left behind if the patcher is stopped while it writes.</summary>
    private List<string> FindTemporaryFiles()
    {
        var files = Directory.GetFiles(_gameDir, "*" + Disk.TemporarySuffix).Select(Rel).ToList();
        if (Directory.Exists(Full(BepInExDir)))
            files.AddRange(EntriesBelow(Full(BepInExDir)).Select(entry => Rel(entry.FullName)).Where(IsTemporary));
        return files;
    }

    private void TryDeleteTemporaryFiles()
    {
        try
        {
            foreach (var path in FindTemporaryFiles())
                DeleteFile(path);
        }
        catch (Exception)
        {
            // They do no harm, and the next install or uninstall deletes them.
        }
    }

    // ---------------------------------------------------------------------------------------
    // Uninstall
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Removes everything the patch added (and the files BepInEx generated), restoring the folder to
    /// its state before patching. If other mods were added to a BepInEx that the patch installed, or
    /// if nobody knows who installed it, <paramref name="askAboutBepInEx"/> decides what happens to it.
    /// </summary>
    public UninstallOutcome Uninstall(BepInExQuestion askAboutBepInEx)
    {
        try
        {
            var manifest = InstallManifest.Load(_gameDir);
            var (addedByPatch, loaderFiles) = IsPatchPresent() ? FindLoader(manifest) : (false, Array.Empty<string>());
            var removeLoader = addedByPatch != false;
            var removeForeign = false;
            if (removeLoader)
            {
                var foreign = FindForeignContent(manifest, loaderFiles);
                if (foreign.Count > 0 || addedByPatch == null)
                {
                    switch (askAboutBepInEx(foreign, addedByPatch == true))
                    {
                        case ForeignModsChoice.Cancel:
                            _log("キャンセルしました。");
                            return UninstallOutcome.Cancelled;
                        case ForeignModsChoice.KeepBepInEx:
                            removeLoader = false;
                            break;
                        case ForeignModsChoice.RemoveEverything:
                            removeForeign = true;
                            break;
                    }
                }
            }
            Remove(manifest, loaderFiles, removeLoader, removeForeign);
            return UninstallOutcome.Removed;
        }
        catch (Exception e) when (e is not PatchException)
        {
            throw new PatchException(Describe(e, "ファイルの削除に失敗しました。"), e);
        }
    }

    private void Remove(InstallManifest? manifest, IReadOnlyList<string> loaderFiles, bool removeLoader, bool removeForeign)
    {
        var removed = 0;
        var before = manifest?.Before ?? new FolderRecord();

        // First of all. With this permission, somebody could put a link into a folder while it is deleted.
        if (removeLoader && manifest != null)
            LoaderAccess.Revoke(_gameDir, manifest, _log);

        foreach (var p in FindTemporaryFiles().Append(PluginConfigFile))
            if (DeleteFile(p)) removed++;

        if (removeLoader)
        {
            var logs = FindLogs(manifest).Where(p => !before.Contains(p));
            foreach (var p in loaderFiles.Where(p => !ParentsOf(p).Any(d => IsNewLink(d, before))).Concat(logs))
                if (DeleteFile(p)) removed++;
            removed += DeleteTree(BepInExCacheDir, before.Contains);
            if (RestoreBepInExConfig(before)) removed++;
            if (removeForeign)
                removed += DeleteContent(Full(BepInExDir), rel => IsInPluginFolder(rel) || before.Contains(rel));
        }

        // Only empty folders are deleted. A BepInEx that stays creates its own folders again.
        var folders = (manifest?.Directories ?? new List<string>()).Append(PatchPayload.PluginFolder);
        if (removeLoader) folders = folders.Concat(LoaderDirs.Where(d => !before.Contains(d)));
        folders = folders.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(Depth).ToList();

        // The record of the installation goes last: if something above fails, "restore" works again.
        removed += DeleteTree(PatchPayload.PluginFolder, rel => rel.Equals(RecordFile, StringComparison.OrdinalIgnoreCase));
        DeleteEmptyFolders();
        if (DeleteFile(RecordFile)) removed++;
        DeleteEmptyFolders();
        _log($"{removed} 個のファイルを削除しました。");

        void DeleteEmptyFolders()
        {
            foreach (var d in folders) TryDeleteEmptyDirectory(Full(d));
        }
    }

    /// <summary>Logs that BepInEx has written.</summary>
    private IEnumerable<string> FindLogs(InstallManifest? manifest)
    {
        var logs = new List<string> { BepInExLogFile, BepInExErrorLogFile };
        if (Directory.Exists(Full(BepInExDir)))
            logs.AddRange(Directory.GetFiles(Full(BepInExDir), "LogOutput.log.*").Select(Rel));
        if (manifest != null)
            logs.AddRange(Directory.GetFiles(_gameDir, "preloader_*.log")
                .Where(f => PreloaderLog.IsMatch(Path.GetFileName(f)) && File.GetCreationTimeUtc(f) >= manifest.InstalledAtUtc).Select(Rel));
        return logs;
    }

    /// <summary>Brings back the settings of BepInEx from before the patch, or deletes the file if there was none.
    /// Returns whether it was deleted.</summary>
    private bool RestoreBepInExConfig(FolderRecord before)
    {
        if (IsNewLink(BepInExConfigDir, before)) return false;
        if (before.BepInExConfig == null) return DeleteFile(BepInExConfigFile);
        var full = Full(BepInExConfigFile);
        if (!File.Exists(full) || !File.ReadAllBytes(full).AsSpan().SequenceEqual(before.BepInExConfig))
        {
            Directory.CreateDirectory(Full(BepInExConfigDir));
            Disk.Write(full, before.BepInExConfig);
        }
        return false;
    }

    /// <summary>
    /// Whether the patch has added BepInEx, and the files of BepInEx that it has written. Without a
    /// record nobody knows (null): the user can have installed the same BepInEx before the patch.
    /// </summary>
    internal (bool? AddedByPatch, IReadOnlyList<string> Files) FindLoader(InstallManifest? manifest)
    {
        var addedByPatch = manifest?.LoaderInstalledByPatch;
        if (addedByPatch == false) return (false, Array.Empty<string>());

        var recorded = (manifest?.Files ?? new()).Where(f => !IsInPluginFolder(f.Path)).ToList();
        var files = recorded.Count > 0
            ? recorded.Where(f => !f.Preexisting).Select(f => f.Path).ToList()
            : _payload.LoaderFiles.Select(f => f.Path).Where(p => File.Exists(Full(p))).ToList();
        return (addedByPatch ?? (files.Count == 0 ? false : null), files);
    }

    /// <summary>Files under BepInEx that belong neither to this patch nor to BepInEx itself (other mods).
    /// Files from before the patch do not count: they stay in any case. A link counts, but not what is behind it.</summary>
    internal List<string> FindForeignContent(InstallManifest? manifest, IReadOnlyList<string> loaderFiles)
    {
        var root = Full(BepInExDir);
        if (!Directory.Exists(root)) return new List<string>();
        var known = new HashSet<string>(loaderFiles, StringComparer.OrdinalIgnoreCase) { BepInExConfigFile, BepInExErrorLogFile };
        if (manifest?.Before != null)
            known.UnionWith(manifest.Before.Files);
        return EntriesBelow(root).Where(entry => !IsFolder(entry)).Select(entry => Rel(entry.FullName))
            .Where(rel => !known.Contains(rel) && !IsInPluginFolder(rel) && !IsPluginConfig(rel) && !IsTemporary(rel)
                && !rel.StartsWith(BepInExLogFile, StringComparison.OrdinalIgnoreCase)
                && !rel.StartsWith(BepInExCacheDir + "/", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private bool IsBepInEx5Present() =>
        File.Exists(Full(BepInExCoreDll)) && File.Exists(Full(BepInExPreloaderDll)) && !File.Exists(Full(BepInEx6CoreDll));

    private bool IsLoaderActive() =>
        IsBepInEx5Present() && File.Exists(Full(DoorstopConfig)) && DoorstopProxies.Any(p => File.Exists(Full(p))) && !IsLoaderDisabled();

    /// <summary>True if "enabled = false" in doorstop_config.ini switches BepInEx off.</summary>
    private bool IsLoaderDisabled()
    {
        try
        {
            foreach (var line in File.ReadLines(Full(DoorstopConfig)))
            {
                var parts = line.Split('=', 2);
                if (parts.Length == 2 && parts[0].Trim().Equals("enabled", StringComparison.OrdinalIgnoreCase))
                    return parts[1].Trim().Equals("false", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not readable at the moment: nothing suggests that it is switched off.
        }
        return false;
    }

    private static bool IsPluginConfig(string rel) => rel.Equals(PluginConfigFile, StringComparison.OrdinalIgnoreCase);

    private static bool IsTemporary(string rel) => rel.EndsWith(Disk.TemporarySuffix, StringComparison.OrdinalIgnoreCase);

    private static int Depth(string rel) => rel.Count(c => c == '/');

    private static bool IsInPluginFolder(string rel) =>
        rel.Equals(PatchPayload.PluginFolder, StringComparison.OrdinalIgnoreCase)
        || rel.StartsWith(PatchPayload.PluginFolder + "/", StringComparison.OrdinalIgnoreCase);

    private string Full(string rel) => Path.Combine(_gameDir, rel.Replace('/', Path.DirectorySeparatorChar));

    private string Rel(string full) =>
        Path.GetRelativePath(_gameDir, full).Replace(Path.DirectorySeparatorChar, '/');

    /// <summary>"a/b" and "a" for "a/b/c.txt".</summary>
    private static IEnumerable<string> ParentsOf(string rel)
    {
        for (var i = rel.LastIndexOf('/'); i > 0; i = rel.LastIndexOf('/', i - 1))
            yield return rel[..i];
    }

    private bool DeleteFile(string rel)
    {
        var full = Full(rel);
        if (!File.Exists(full)) return false;
        Disk.Delete(full);
        return true;
    }

    /// <summary>Deletes the content of a folder, except for what has to be kept. If the folder is a link,
    /// only the link is deleted. Returns the number of files deleted.</summary>
    private int DeleteTree(string rel, Func<string, bool> keep)
    {
        var folder = new DirectoryInfo(Full(rel));
        if (!folder.Exists) return 0;
        if (IsFolder(folder)) return DeleteContent(folder.FullName, keep);
        if (keep(rel)) return 0;
        Disk.Retry(folder.Delete);
        return 1;
    }

    private int DeleteContent(string full, Func<string, bool> keep)
    {
        var count = 0;
        if (!Directory.Exists(full)) return count;
        foreach (var entry in new DirectoryInfo(full).GetFileSystemInfos())
        {
            if (IsFolder(entry))
            {
                count += DeleteContent(entry.FullName, keep);
                if (!keep(Rel(entry.FullName))) TryDeleteEmptyDirectory(entry.FullName);
            }
            else if (!keep(Rel(entry.FullName)))
            {
                if (entry is DirectoryInfo) Disk.Retry(entry.Delete); // the link only
                else Disk.Delete(entry.FullName);
                count++;
            }
        }
        return count;
    }

    /// <summary>All files and folders in a folder, parents first. Links to other folders are not followed.</summary>
    private static List<FileSystemInfo> EntriesBelow(string full)
    {
        var result = new List<FileSystemInfo>();
        foreach (var entry in new DirectoryInfo(full).EnumerateFileSystemInfos())
        {
            result.Add(entry);
            if (IsFolder(entry))
                result.AddRange(EntriesBelow(entry.FullName));
        }
        return result;
    }

    /// <summary>A real folder, not a link to one (junction or symbolic link).</summary>
    private static bool IsFolder(FileSystemInfo entry) =>
        entry is DirectoryInfo && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

    private bool IsLink(string rel) => new DirectoryInfo(Full(rel)) is { Exists: true } dir && !IsFolder(dir);

    /// <summary>Whether somebody has replaced a folder in the BepInEx folder by a link after the patch was
    /// installed. Then the files in it belong to another place, even if they have the names of ours.</summary>
    private bool IsNewLink(string rel, FolderRecord before) =>
        !rel.Equals(BepInExDir, StringComparison.OrdinalIgnoreCase) && IsLink(rel) && !before.Contains(rel);

    private static void TryDeleteEmptyDirectory(string full)
    {
        try
        {
            if (!Directory.Exists(full) || Directory.EnumerateFileSystemEntries(full).Any()) return;
            new DirectoryInfo(full).Attributes &= ~FileAttributes.ReadOnly;
            Disk.Retry(() => Directory.Delete(full));
        }
        catch (Exception)
        {
            // In use: leave it.
        }
    }

    internal static string HashFileOrEmpty(string full)
    {
        try
        {
            return Disk.Hash(full);
        }
        catch (Exception)
        {
            return "";
        }
    }

    private static string? ReadProductVersion(string full)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(full);
            var v = info.ProductVersion ?? info.FileVersion;
            if (string.IsNullOrWhiteSpace(v)) return null;
            var plus = v.IndexOf('+');
            return plus > 0 ? v[..plus] : v;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>What has failed, what the user can do about it, and the message of the system.</summary>
    private static string Describe(Exception e, string failure)
    {
        const int diskFull = 112, handleDiskFull = 39, virusInfected = 225, virusDeleted = 226;
        var advice = e switch
        {
            _ when Disk.ErrorCode(e) is diskFull or handleDiskFull =>
                "ディスクの空き容量が足りません。空き容量を増やしてから、もう一度お試しください。\n",
            _ when Disk.ErrorCode(e) is virusInfected or virusDeleted =>
                "ウイルス対策ソフトがファイルを止めました。README.txt の「よくある質問」をご覧ください。\n",
            _ when Disk.IsInUse(e) =>
                "ファイルが使用中です。ゲームを終了し、ランチャー（Epic Games Launcher や Steam）の処理が終わってから、もう一度お試しください。\n",
            UnauthorizedAccessException =>
                "ゲームのフォルダーに書き込む権限がありません。管理者として実行するか、ウイルス対策ソフトの「フォルダーへのアクセスの制御」を確認してください。\n",
            DirectoryNotFoundException or FileNotFoundException =>
                "必要なフォルダーやファイルが見つかりません。ゲームのあるドライブが接続されているか、ウイルス対策ソフトがファイルを削除していないか確認してください。\n",
            _ => "",
        };
        return $"{failure}\n{advice}\n{e.Message}";
    }
}

public static class GameFolder
{
    /// <summary>
    /// True if Two Point Hospital is running from anywhere but the given other installations.
    /// A process whose location cannot be read counts, to be on the safe side.
    /// </summary>
    public static bool IsGameRunning(IEnumerable<string> otherInstallations) =>
        IsRunning(GameIds.ProcessName, otherInstallations);

    internal static bool IsRunning(string processName, IEnumerable<string> otherInstallations)
    {
        var others = otherInstallations.ToList();
        var running = false;
        foreach (var process in Process.GetProcessesByName(processName))
            using (process)
                running |= !IsFromAny(ReadExecutablePath(process.Id), others);
        return running;
    }

    internal static bool IsFromAny(string? executable, IEnumerable<string> installations)
    {
        var folder = Path.GetDirectoryName(executable);
        return folder != null && installations.Contains(folder, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Unlike Process.MainModule, this also works for a process with administrator rights.</summary>
    internal static string? ReadExecutablePath(int processId)
    {
        const uint queryLimitedInformation = 0x1000;
        using var process = OpenProcess(queryLimitedInformation, false, processId);
        if (process.IsInvalid) return null;
        var path = new char[32768];
        var length = (uint)path.Length;
        return QueryFullProcessImageName(process, 0, path, ref length) ? new string(path, 0, (int)length) : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, [Out] char[] path, ref uint length);

    /// <summary>True if the current process can create files in the folder.</summary>
    public static bool CanWrite(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".tphjp-write-test-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
            }
            var bepinex = Path.Combine(dir, "BepInEx");
            if (Directory.Exists(bepinex))
            {
                probe = Path.Combine(bepinex, $".tphjp-write-test-{Guid.NewGuid():N}.tmp");
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
                {
                }
            }
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }
}
