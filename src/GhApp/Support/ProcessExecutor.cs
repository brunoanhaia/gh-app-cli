using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using GhApp.Git;

namespace GhApp.Support;

internal static class ProcessExecutor
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<GitResult> RunAsync(
        string fileName,
        IReadOnlyList<string> args,
        string? standardInput = null,
        CancellationToken cancellationToken = default,
        string? notFoundMessage = null
    )
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = standardInput is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (standardInput is not null)
        {
            // A BOM would become part of the first protocol line and break parsing.
            startInfo.StandardInputEncoding = Utf8NoBom;
        }
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new GhAppException($"could not start {fileName}");
            }
        }
        catch (Win32Exception ex)
        {
            throw new GhAppException(notFoundMessage ?? $"{fileName} not found in PATH", ex);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

        if (standardInput is not null)
        {
            try
            {
                await process.StandardInput.WriteAsync(standardInput.AsMemory(), cancellationToken);
                await process.StandardInput.FlushAsync(cancellationToken);
            }
            catch (IOException)
            {
                // The child may exit early on error; surface its stderr below.
            }
            finally
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // best effort
                }
            }
        }

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // best effort
            }
            throw;
        }

        return new GitResult(process.ExitCode, await stdoutTask, await stderrTask);
    }
}
