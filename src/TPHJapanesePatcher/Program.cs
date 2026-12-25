using System.Reflection;
using System.Security.Principal;
using TPHJapanesePatcher.Core;

namespace TPHJapanesePatcher;

internal static class Program
{
    public const string AppTitle = "Two Point Hospital 日本語化パッチ";

    public static string Version =>
        (typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // Otherwise .NET shows its own English message for errors in the window.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => ReportUnexpected(e.Exception);

        var options = Options.Parse(args);
        Logger.Write($"--- 起動 v{Version}（管理者: {(IsElevated ? "はい" : "いいえ")}）");

        // An instance restarted with administrator rights waits for the old one to exit.
        using var mutex = AcquireMutex(options.Action != null ? 15_000 : 0);
        if (mutex == null)
        {
            MessageBox.Show("日本語化パッチはすでに起動しています。", AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return 1;
        }

        try
        {
            using var payload = PatchPayload.FromAssembly(typeof(Program).Assembly);
            if (payload == null)
            {
                MessageBox.Show("パッチのデータが見つかりません。\n配布されている ZIP ファイルの TPHJapanesePatcher.exe を使用してください。",
                    AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }

            GameInstallation? selected = null;
            if (options.GameDir != null)
            {
                if (!GameIds.LooksLikeGameFolder(options.GameDir))
                {
                    MessageBox.Show($"指定されたフォルダーに Two Point Hospital が見つかりません。\n\n{options.GameDir}",
                        AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 2;
                }
                selected = new GameInstallation(Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.GameDir)),
                    options.Source ?? InstallSource.CommandLine, "--game-dir", false);
            }

            var installs = new List<GameInstallation>();
            // A folder given by hand is used alone. After a restart with administrator rights
            // (Action is set) the other installations are listed as before.
            if (selected == null || options.Action != null)
                installs = GameLocator.FindAll(EpicEnvironment.FromSystem(), SteamEnvironment.FromSystem(), Logger.Write);
            if (selected != null)
            {
                var known = installs.Find(i => i.Directory.Equals(selected.Directory, StringComparison.OrdinalIgnoreCase));
                if (known != null)
                    selected = known;
                else
                    installs.Insert(0, selected);
            }

            foreach (var i in installs)
                Logger.Write($"検出: {i.Directory}（{i.SourceDisplayName}, {i.Detail}{(i.IsBusy ? ", 処理中" : "")}）");

            if (installs.Count == 0)
            {
                Logger.Write("ゲームが見つかりませんでした。");
                MessageBox.Show(
                    "Two Point Hospital がインストールされていません。\n\n" +
                    "Epic Games Launcher または Steam でゲームをインストールしてから、もう一度起動してください。",
                    AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 2;
            }

            Application.Run(new MainForm(installs, selected, payload, options.Action));
            return 0;
        }
        catch (Exception e)
        {
            ReportUnexpected(e);
            return 1;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static void ReportUnexpected(Exception e)
    {
        Logger.Write("予期しないエラー: " + e);
        MessageBox.Show("予期しないエラーが発生しました。\n\n" + e.Message + $"\n\nログ: {Logger.FilePath}",
            AppTitle, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    /// <summary>Makes sure that the patcher runs only once. Returns null if it is running already.</summary>
    private static Mutex? AcquireMutex(int patience)
    {
        var end = Environment.TickCount64 + patience;
        while (true)
        {
            var left = (int)Math.Max(0, end - Environment.TickCount64);
            try
            {
                var mutex = new Mutex(false, @"Local\TPHJapanesePatcher");
                try
                {
                    if (mutex.WaitOne(left)) return mutex;
                }
                catch (AbandonedMutexException)
                {
                    return mutex;
                }
                mutex.Dispose();
                return null;
            }
            catch (UnauthorizedAccessException)
            {
                // The other instance belongs to another user (administrator rights of another account).
                if (left == 0) return null;
                Thread.Sleep(200);
            }
        }
    }
}

internal sealed class Options
{
    public string? GameDir { get; private set; }
    public InstallSource? Source { get; private set; }
    /// <summary>"install" or "uninstall": run right after start (used after elevation).</summary>
    public string? Action { get; private set; }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var next = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i].ToLowerInvariant())
            {
                case "--game-dir" when next != null:
                    o.GameDir = next;
                    i++;
                    break;
                case "--source" when next != null:
                    if (Enum.TryParse<InstallSource>(next, true, out var s)) o.Source = s;
                    i++;
                    break;
                case "--action" when next is "install" or "uninstall":
                    o.Action = next;
                    i++;
                    break;
            }
        }
        return o;
    }

    public static string Quote(string arg) =>
        arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0 ? arg : "\"" + arg.Replace("\"", "\\\"").TrimEnd('\\') + "\"";
}
