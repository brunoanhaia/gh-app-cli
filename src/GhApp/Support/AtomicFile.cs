using System.Text;

namespace GhApp.Support;

internal static class AtomicFile
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static void WriteText(string path, string content, UnixFileMode? newFileUnixMode = null)
    {
        WriteWithTempFile(
            path,
            stream =>
            {
                var bytes = Utf8NoBom.GetBytes(content);
                stream.Write(bytes);
            },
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
            stream =>
            {
                using var source = File.OpenRead(sourcePath);
                source.CopyTo(stream);
            },
            unixMode,
            preserveExistingMode: unixMode is null
        );
    }

    private static void WriteWithTempFile(
        string path,
        Action<FileStream> writeContent,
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
            var options = CreateTempStreamOptions(path, fallbackUnixMode, preserveExistingMode);
            using (var stream = new FileStream(tempPath, options))
            {
                writeContent(stream);
                stream.Flush(flushToDisk: true);
            }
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

    private static FileStreamOptions CreateTempStreamOptions(
        string targetPath,
        UnixFileMode? fallbackUnixMode,
        bool preserveExistingMode
    )
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };
        if (!OperatingSystem.IsWindows())
        {
            // Apply the target mode at file-creation time so secrets are never world-readable.
            options.UnixCreateMode =
                preserveExistingMode && File.Exists(targetPath)
                    ? File.GetUnixFileMode(targetPath)
                    : fallbackUnixMode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        return options;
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
