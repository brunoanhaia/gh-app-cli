using GhApp.Git;

namespace GhApp.Tests;

internal static class InstallTestSupport
{
    public static string CreateFakeBinary(string root)
    {
        var path = Path.Combine(
            root,
            OperatingSystem.IsWindows() ? "src-gh-app.exe" : "src-gh-app"
        );
        File.WriteAllText(path, "fake-binary");
        return path;
    }

    public static string NewTempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"gh-app-cs-install-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal sealed class RecordingGitRunner : IGitRunner
    {
        public List<(string? Repository, string[] Args)> Calls { get; } = [];

        public Task<GitResult> RunAsync(
            string? repository,
            IReadOnlyList<string> args,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((repository, args.ToArray()));
            return Task.FromResult(new GitResult(0, "", ""));
        }

        public Task<string> RunCheckedAsync(
            string? repository,
            IReadOnlyList<string> args,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            Calls.Add((repository, args.ToArray()));
            return Task.FromResult("");
        }

        public Task<string> PrepareRepoAsync(
            string path,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<string> GetRemoteUrlAsync(
            string repository,
            string name,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task SetConfigAsync(
            string repository,
            string key,
            string value,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task ReplaceAllConfigAsync(
            string repository,
            string key,
            string value,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task AddConfigAsync(
            string repository,
            string key,
            string value,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> GetAllConfigAsync(
            string repository,
            string key,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }
}
