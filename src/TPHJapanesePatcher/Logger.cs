using System.Globalization;
using System.Text;

namespace TPHJapanesePatcher;

/// <summary>Appends to %LOCALAPPDATA%\TPHJapanesePatch\patcher.log.</summary>
internal static class Logger
{
    private static readonly object Gate = new();

    public static string Directory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TPHJapanesePatch");

    public static string FilePath { get; } = Path.Combine(Directory, "patcher.log");

    public static event Action<string>? MessageLogged;

    public static void Write(string message)
    {
        // The culture matters: with the Japanese calendar "yyyy" would be the year of the era.
        var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " " + message;
        lock (Gate)
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 1024 * 1024)
                    File.Move(FilePath, FilePath + ".old", overwrite: true);
                File.AppendAllText(FilePath, line + Environment.NewLine, Encoding.UTF8);
            }
            catch (Exception)
            {
                // Logging must never break the patcher.
            }
        }
        MessageLogged?.Invoke(message);
    }
}
