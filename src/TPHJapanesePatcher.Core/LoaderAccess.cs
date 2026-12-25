using System.Security.AccessControl;
using System.Security.Principal;

namespace TPHJapanesePatcher.Core;

/// <summary>
/// BepInEx writes its settings, a cache and a log when the game starts, and stops if it cannot. In
/// a game folder that only administrators can change, the patcher (running as administrator) works,
/// but the game (running as a normal user) would stay English. For BepInEx, only these places are
/// made writable: no program files, and nothing that belongs to the game.
/// </summary>
internal static class LoaderAccess
{
    private static readonly string[] Folders = { "BepInEx/config", "BepInEx/cache" };
    private const string LogFile = "BepInEx/LogOutput.log";

    /// <summary>BepInEx creates these folders if they are missing.</summary>
    private static readonly string[] EmptyFolders = { "BepInEx/patchers" };

    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    private const FileSystemRights Read = FileSystemRights.ListDirectory;
    private const FileSystemRights Write = FileSystemRights.CreateFiles | FileSystemRights.AppendData;

    /// <summary>The groups that every user of the PC belongs to.</summary>
    private static readonly SecurityIdentifier[] Everybody =
    {
        Users,
        new(WellKnownSidType.AuthenticatedUserSid, null),
        new(WellKnownSidType.WorldSid, null),
        new(WellKnownSidType.InteractiveSid, null),
    };

    internal static void Allow(string gameDir, InstallManifest manifest, Action<string> log)
    {
        try
        {
            // Where the users cannot even read, the game is only for somebody who has all rights there.
            var bepinex = new DirectoryInfo(PathOf(gameDir, "BepInEx")).GetAccessControl();
            if (!MayUsers(Read, bepinex) || MayUsers(Write, bepinex)) return;

            foreach (var rel in Folders.Concat(EmptyFolders))
                Directory.CreateDirectory(PathOf(gameDir, rel));
            if (!File.Exists(PathOf(gameDir, LogFile)))
                File.WriteAllBytes(PathOf(gameDir, LogFile), Array.Empty<byte>());

            // The record comes first, so that the permission can be taken back whatever happens.
            var places = Folders.Append(LogFile).Where(rel => !MayUsers(Write, SecurityOf(gameDir, rel))).ToList();
            manifest.AccessGranted = manifest.AccessGranted.Union(places, StringComparer.OrdinalIgnoreCase).ToList();
            manifest.Save(gameDir);
            foreach (var rel in places)
                Change(gameDir, rel, (security, rule) => security.AddAccessRule(rule));
            log("ゲームの起動時に BepInEx が設定とログを保存できるようにしました。");
        }
        catch (Exception e)
        {
            log("警告: BepInEx の設定を保存する場所を用意できませんでした。日本語にならない場合は、ゲームのフォルダーへの書き込みを許可してください。" + e.Message);
        }
    }

    /// <summary>Takes back the permission.</summary>
    internal static void Revoke(string gameDir, InstallManifest manifest, Action<string> log)
    {
        foreach (var rel in manifest.AccessGranted)
        {
            try
            {
                var path = PathOf(gameDir, rel);
                if (Directory.Exists(path) || File.Exists(path))
                    Change(gameDir, rel, (security, rule) => security.RemoveAccessRuleSpecific(rule));
            }
            catch (Exception e)
            {
                log($"警告: {rel} のアクセス許可を元に戻せませんでした。{e.Message}");
            }
        }
    }

    private static bool MayUsers(FileSystemRights needed, FileSystemSecurity security)
    {
        FileSystemRights allowed = 0, denied = 0;
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (!Everybody.Contains(rule.IdentityReference) || (rule.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            if (rule.AccessControlType == AccessControlType.Allow) allowed |= rule.FileSystemRights;
            else denied |= rule.FileSystemRights;
        }
        return (allowed & ~denied & needed) == needed;
    }

    private static FileSystemSecurity SecurityOf(string gameDir, string rel) => IsFile(rel)
        ? new FileInfo(PathOf(gameDir, rel)).GetAccessControl(AccessControlSections.Access)
        : new DirectoryInfo(PathOf(gameDir, rel)).GetAccessControl(AccessControlSections.Access);

    private static void Change(string gameDir, string rel, Action<FileSystemSecurity, FileSystemAccessRule> change)
    {
        var security = SecurityOf(gameDir, rel);
        change(security, new FileSystemAccessRule(Users, FileSystemRights.Modify,
            IsFile(rel) ? InheritanceFlags.None : InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        if (security is FileSecurity file) new FileInfo(PathOf(gameDir, rel)).SetAccessControl(file);
        else new DirectoryInfo(PathOf(gameDir, rel)).SetAccessControl((DirectorySecurity)security);
    }

    private static bool IsFile(string rel) => rel.Equals(LogFile, StringComparison.OrdinalIgnoreCase);

    private static string PathOf(string gameDir, string rel) => Path.Combine(gameDir, rel.Replace('/', Path.DirectorySeparatorChar));
}
