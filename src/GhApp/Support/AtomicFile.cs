using System.Text;

namespace GhApp.Support;

internal static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteText(string path, string content, UnixFileMode? newFileUnixMode = null)
    {
        WriteWithTempFile(
            path,
            tempPath => File.WriteAllText(tempPath, content, Utf8NoBom),
            newFileUnixMode,
            preserveExistingMode: true
        );
    }

    public static void CopyFile(
        string sourcePath,
        string destinationPath,
        UnixFileMode? unixMode = null
    )
    {
        WriteWithTempFile(
            destinationPath,
            tempPath => File.Copy(sourcePath, tempPath, overwrite: true),
            unixMode,
            preserveExistingMode: unixMode is null
        );
    }

    private static void WriteWithTempFile(
        string path,
        Action<string> populateTempFile,
        UnixFileMode? fallbackUnixMode,
        bool preserveExistingMode
    )
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            directory = Directory.GetCurrentDirectory();
        }
        var tempPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            populateTempFile(tempPath);
            ApplyUnixMode(path, tempPath, fallbackUnixMode, preserveExistingMode);
            File.Move(tempPath, path, overwrite: true);
        }
        catch (Exception ex)
            when (ex
                    is IOException
                        or UnauthorizedAccessException
                        or ArgumentException
                        or NotSupportedException
            )
        {
            TryDelete(tempPath);
            throw new GhAppException($"could not write {path}: {ex.Message}", ex);
        }
    }

    private static void ApplyUnixMode(
        string targetPath,
        string tempPath,
        UnixFileMode? fallbackUnixMode,
        bool preserveExistingMode
    )
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        var mode =
            preserveExistingMode && File.Exists(targetPath)
                ? File.GetUnixFileMode(targetPath)
                : fallbackUnixMode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.SetUnixFileMode(tempPath, mode);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // best effort
        }
    }
}
