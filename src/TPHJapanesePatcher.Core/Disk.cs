using System.Security.Cryptography;

namespace TPHJapanesePatcher.Core;

/// <summary>Writes and deletes files, also if they are read-only or in use for a moment.</summary>
internal static class Disk
{
    /// <summary>A file with this ending is not complete yet. It is left behind if the patcher is stopped while it writes.</summary>
    public const string TemporarySuffix = ".tphjp-tmp";

    private const int SharingViolation = 32, LockViolation = 33;
    private const int Attempts = 10;

    /// <summary>Time between two attempts, in milliseconds.</summary>
    internal static int Pause { get; set; } = 100;

    /// <summary>A virus scanner, for example, opens each new file for a moment. Then it cannot be moved or deleted.</summary>
    public static T Retry<T>(Func<T> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return action();
            }
            catch (IOException e) when (attempt < Attempts && IsInUse(e))
            {
                Thread.Sleep(Pause);
            }
        }
    }

    public static void Retry(Action action) => Retry(() =>
    {
        action();
        return true;
    });

    public static bool IsInUse(Exception e) => ErrorCode(e) is SharingViolation or LockViolation;

    /// <summary>The error code of Windows, or 0 if the error does not come from Windows.</summary>
    public static int ErrorCode(Exception e) => (e.HResult & 0xFFFF0000) == 0x80070000 ? e.HResult & 0xFFFF : 0;

    public static void Delete(string path)
    {
        MakeWritable(path);
        Change(path, () => File.Delete(path));
    }

    /// <summary>Writes a file. Nobody finds a half-written one, not even after a power cut. If there is a
    /// link at this place, it is replaced; what it points to stays as it is.</summary>
    public static void Write(string path, byte[] content)
    {
        WriteTemporary(path, stream => stream.Write(content));
        MoveTemporary(path);
    }

    /// <summary>Writes the new content next to the file, which stays as it is until <see cref="MoveTemporary"/>.</summary>
    public static void WriteTemporary(string path, Action<Stream> write)
    {
        var temporary = path + TemporarySuffix;
        if (File.Exists(temporary)) Delete(temporary);
        using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        write(stream);
        stream.Flush(flushToDisk: true);
    }

    public static void MoveTemporary(string path)
    {
        if (File.Exists(path)) MakeWritable(path);
        Change(path, () => File.Move(path + TemporarySuffix, path, overwrite: true));
    }

    /// <summary>Deletes or replaces a file.</summary>
    internal static void Change(string path, Action change)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Retry(change);
                return;
            }
            catch (UnauthorizedAccessException) when (File.Exists(path))
            {
                // Windows also says "access denied" if a program uses the file. Opening it brings up the real reason.
                Retry(() => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose());
                if (attempt == Attempts) throw;
                Thread.Sleep(Pause); // it was in use a moment ago
            }
        }
    }

    public static string Hash(string path) => Retry(() =>
    {
        using var stream = OpenShared(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    });

    /// <summary>Opens a file for reading, also if another program has it open.</summary>
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static void MakeWritable(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReadOnly) != 0)
            File.SetAttributes(path, FileAttributes.Normal);
    }
}
