using System.Diagnostics;

namespace RepoDeck.Core.Tests;

/// <summary>
/// A temporary folder with a bare "remote" repository and clones of it, made with the real git.
/// Deleted again when the test ends.
/// </summary>
public sealed class GitSandbox : IDisposable
{
    public GitSandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "repodeck-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        RemotePath = Path.Combine(Root, "remote.git");
        RunGit(Root, "init", "--bare", "-b", "main", RemotePath);
    }

    public string Root { get; }
    public string RemotePath { get; }

    /// <summary>Clones the remote into a new folder with a test identity configured.</summary>
    public string Clone(string name)
    {
        var path = Path.Combine(Root, name);
        RunGit(Root, "clone", RemotePath, path);
        Configure(path);
        return path;
    }

    /// <summary>Makes a first clone, commits a README and pushes it, so the remote has a main branch.</summary>
    public string CloneWithFirstCommit(string name)
    {
        var path = Clone(name);
        RunGit(path, "switch", "-c", "main");
        WriteFile(path, "README.md", "hello\n");
        RunGit(path, "add", "--all");
        RunGit(path, "commit", "-m", "First commit");
        RunGit(path, "push", "-u", "origin", "main");
        return path;
    }

    public static void Configure(string repo)
    {
        RunGit(repo, "config", "user.name", "RepoDeck Test");
        RunGit(repo, "config", "user.email", "test@example.invalid");
        RunGit(repo, "config", "commit.gpgsign", "false");
    }

    public static void WriteFile(string repo, string relativePath, string content)
    {
        var full = Path.Combine(repo, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public static void CommitFile(string repo, string relativePath, string content, string message)
    {
        WriteFile(repo, relativePath, content);
        RunGit(repo, "add", "--all");
        RunGit(repo, "commit", "-m", message);
    }

    public static string Head(string repo) => RunGit(repo, "rev-parse", "HEAD").Trim();

    public string RemoteHead(string branch = "main") => RunGit(RemotePath, "rev-parse", branch).Trim();

    public static string RunGit(string workingDirectory, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        using var p = Process.Start(psi)!;
        var stdErrTask = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        var stdErr = stdErrTask.Result;
        if (p.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed: {stdErr}");
        }

        return output;
    }

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git marks objects read-only on Windows
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
