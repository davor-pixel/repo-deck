using System.Text.Json;
using RepoDeck.Cli;
using RepoDeck.Core.Bulk;

namespace RepoDeck.Core.Tests;

public sealed class CliArgumentTests
{
    [Theory]
    [InlineData("status", BulkCommand.Status)]
    [InlineData("fetch", BulkCommand.Fetch)]
    [InlineData("pull", BulkCommand.Pull)]
    [InlineData("PULL", BulkCommand.Pull)]
    public void Each_command_is_read(string word, BulkCommand expected)
    {
        var p = CliArguments.Parse([word]);
        Assert.Null(p.Error);
        Assert.Equal(expected, p.Options!.Command);
        Assert.False(p.Options.Json);
        Assert.Null(p.Options.SettingsPath);
        Assert.Empty(p.Options.Repos);
    }

    [Fact]
    public void Options_can_come_before_or_after_the_command()
    {
        var p = CliArguments.Parse(["--json", "pull", "--settings", "s.json", "--repo", "a", "--repo=b"]);
        Assert.Null(p.Error);
        Assert.True(p.Options!.Json);
        Assert.Equal("s.json", p.Options.SettingsPath);
        Assert.Equal(["a", "b"], p.Options.Repos);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Help_is_recognised_with_or_without_a_command(string flag)
    {
        Assert.True(CliArguments.Parse([flag]).ShowHelp);
        Assert.True(CliArguments.Parse(["pull", flag]).ShowHelp);
    }

    [Fact]
    public void Version_is_recognised()
    {
        Assert.True(CliArguments.Parse(["--version"]).ShowVersion);
    }

    [Theory]
    [InlineData("commit")]
    [InlineData("push")]
    [InlineData("clone")]
    public void Unknown_command_is_an_error(string word)
    {
        var p = CliArguments.Parse([word]);
        Assert.Null(p.Options);
        Assert.Contains("Unknown command", p.Error);
    }

    [Fact]
    public void Unknown_option_is_an_error()
    {
        var p = CliArguments.Parse(["status", "--force"]);
        Assert.Null(p.Options);
        Assert.Contains("Unknown option: --force", p.Error);
    }

    [Theory]
    [InlineData("--settings")]
    [InlineData("--repo")]
    public void Missing_value_is_an_error(string option)
    {
        Assert.Contains("needs a value", CliArguments.Parse(["status", option]).Error);
        Assert.Contains("needs a value", CliArguments.Parse(["status", option, "--json"]).Error);
    }

    [Fact]
    public void No_command_and_extra_arguments_are_errors()
    {
        Assert.Contains("No command", CliArguments.Parse(["--json"]).Error);
        Assert.Contains("No command", CliArguments.Parse([]).Error);
        Assert.Contains("Unexpected argument", CliArguments.Parse(["status", "pull"]).Error);
    }

    [Fact]
    public void Json_takes_no_value()
    {
        Assert.NotNull(CliArguments.Parse(["status", "--json=1"]).Error);
    }
}

/// <summary>The command line, run for real against sandbox repositories (real git, a bare remote).</summary>
public sealed class CliRunTests : IDisposable
{
    private readonly GitSandbox _sandbox = new();
    private readonly string _writer;
    private readonly string _settingsFile;

    public CliRunTests()
    {
        _writer = _sandbox.CloneWithFirstCommit("writer");
        _settingsFile = Path.Combine(_sandbox.Root, "settings", "settings.json");
    }

    public void Dispose() => _sandbox.Dispose();

    private string NewClone(string name) => _sandbox.Clone(name);

    /// <summary>Puts one new commit on the remote's main branch.</summary>
    private void PushNewCommit(string file = "remote.txt")
    {
        GitSandbox.CommitFile(_writer, file, "from the remote\n", "Remote commit " + file);
        GitSandbox.RunGit(_writer, "push", "origin", "main");
    }

    private string WriteSettings(params string[] repos)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
        File.WriteAllText(_settingsFile, JsonSerializer.Serialize(new { Repositories = repos }));
        return _settingsFile;
    }

    private static async Task<(int Exit, string Out, string Err)> RunAsync(CancellationToken ct, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        var exit = await CliApp.RunAsync(args, o, e, ct);
        return (exit, o.ToString(), e.ToString());
    }

    private static Task<(int Exit, string Out, string Err)> RunAsync(params string[] args) => RunAsync(CancellationToken.None, args);

    private static JsonElement Repo(JsonDocument doc, int index) => doc.RootElement.GetProperty("repositories")[index];

    [Fact]
    public async Task Pull_updates_the_clean_repo_and_skips_the_dirty_one()
    {
        var clean = NewClone("clean");
        var dirty = NewClone("dirty");
        PushNewCommit();
        File.WriteAllText(Path.Combine(dirty, "README.md"), "my edit\n");
        var dirtyHead = GitSandbox.Head(dirty);
        var settings = WriteSettings(clean, dirty);

        var (exit, output, err) = await RunAsync("pull", "--json", "--settings", settings);

        Assert.Equal(0, exit);
        Assert.Equal("", err);
        Assert.Equal(_sandbox.RemoteHead(), GitSandbox.Head(clean));
        Assert.Equal(dirtyHead, GitSandbox.Head(dirty));
        Assert.Equal("my edit\n", File.ReadAllText(Path.Combine(dirty, "README.md")));
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("pulled", Repo(doc, 0).GetProperty("action").GetString());
        Assert.Equal(0, Repo(doc, 0).GetProperty("behind").GetInt32());
        Assert.Equal("skipped", Repo(doc, 1).GetProperty("action").GetString());
        Assert.Equal("1 uncommitted change.", Repo(doc, 1).GetProperty("message").GetString());
        Assert.Equal(1, Repo(doc, 1).GetProperty("behind").GetInt32());
        var summary = doc.RootElement.GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("total").GetInt32());
        Assert.Equal(1, summary.GetProperty("pulled").GetInt32());
        Assert.Equal(1, summary.GetProperty("skipped").GetInt32());
        Assert.Equal(0, summary.GetProperty("failed").GetInt32());
    }

    [Fact]
    public async Task A_missing_folder_fails_without_stopping_the_others_and_exits_with_1()
    {
        var clean = NewClone("clean");
        var last = NewClone("last");
        PushNewCommit();
        var gone = Path.Combine(_sandbox.Root, "gone");
        var notRepo = Path.Combine(_sandbox.Root, "plain");
        Directory.CreateDirectory(notRepo);
        var settings = WriteSettings(gone, clean, notRepo, last);

        var (exit, output, _) = await RunAsync("pull", "--json", "--settings", settings);

        Assert.Equal(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(["failed", "pulled", "failed", "pulled"],
            Enumerable.Range(0, 4).Select(i => Repo(doc, i).GetProperty("action").GetString()));
        Assert.Contains("no longer exists", Repo(doc, 0).GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, Repo(doc, 0).GetProperty("branch").ValueKind);
        Assert.Equal(JsonValueKind.Null, Repo(doc, 0).GetProperty("changed").ValueKind);
        Assert.Contains("not a git repository", Repo(doc, 2).GetProperty("message").GetString());
        Assert.Equal(_sandbox.RemoteHead(), GitSandbox.Head(clean));
        Assert.Equal(_sandbox.RemoteHead(), GitSandbox.Head(last));
        Assert.Equal(2, doc.RootElement.GetProperty("summary").GetProperty("failed").GetInt32());
    }

    [Fact]
    public async Task Output_order_is_the_saved_order()
    {
        var names = Enumerable.Range(0, 7).Select(i => NewClone($"r{i}")).Reverse().ToArray();
        var (_, output, _) = await RunAsync("status", "--json", "--settings", WriteSettings(names));
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(names.Select(Path.GetFileName),
            Enumerable.Range(0, names.Length).Select(i => Repo(doc, i).GetProperty("name").GetString()));
    }

    [Fact]
    public async Task Pull_reports_up_to_date_when_nothing_is_behind()
    {
        var a = NewClone("a");
        var (exit, output, _) = await RunAsync("pull", "--json", "--repo", a);
        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("up_to_date", Repo(doc, 0).GetProperty("action").GetString());
        Assert.Equal(JsonValueKind.Null, Repo(doc, 0).GetProperty("message").ValueKind);
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("up_to_date").GetInt32());
    }

    [Fact]
    public async Task Pull_skips_local_commits_diverged_detached_and_unpublished_branches()
    {
        var ahead = NewClone("ahead");
        GitSandbox.CommitFile(ahead, "mine.txt", "x\n", "Mine");
        var diverged = NewClone("diverged");
        GitSandbox.CommitFile(diverged, "mine.txt", "x\n", "Mine");
        var detached = NewClone("detached");
        GitSandbox.RunGit(detached, "checkout", "--detach");
        var unpublished = NewClone("unpublished");
        GitSandbox.RunGit(unpublished, "switch", "-c", "feature");
        PushNewCommit();
        var all = new[] { ahead, diverged, detached, unpublished };
        var before = all.Select(GitSandbox.Head).ToArray();

        var (exit, output, _) = await RunAsync("pull", "--json", "--repo", ahead, "--repo", diverged, "--repo", detached, "--repo", unpublished);

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal("skipped", Repo(doc, i).GetProperty("action").GetString());
        }

        Assert.Contains("local commits", Repo(doc, 0).GetProperty("message").GetString());
        Assert.Contains("local commits", Repo(doc, 1).GetProperty("message").GetString());
        Assert.Equal("Not on a branch with an upstream.", Repo(doc, 2).GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, Repo(doc, 2).GetProperty("branch").ValueKind);
        Assert.Equal("Not on a branch with an upstream.", Repo(doc, 3).GetProperty("message").GetString());
        Assert.Equal(JsonValueKind.Null, Repo(doc, 3).GetProperty("upstream").ValueKind);
        Assert.Equal(before, all.Select(GitSandbox.Head));
    }

    [Fact]
    public async Task Status_makes_no_network_call()
    {
        var a = NewClone("a");
        GitSandbox.RunGit(a, "remote", "set-url", "origin", Path.Combine(_sandbox.Root, "does-not-exist.git"));
        PushNewCommit(); // the remote moves, but status must not notice

        var (exit, output, _) = await RunAsync("status", "--json", "--repo", a);

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("none", Repo(doc, 0).GetProperty("action").GetString());
        Assert.Equal(0, Repo(doc, 0).GetProperty("behind").GetInt32());
        Assert.Equal("main", Repo(doc, 0).GetProperty("branch").GetString());
        Assert.Equal("origin/main", Repo(doc, 0).GetProperty("upstream").GetString());
    }

    [Fact]
    public async Task Fetch_updates_the_behind_count_but_not_the_branch()
    {
        var a = NewClone("a");
        var head = GitSandbox.Head(a);
        PushNewCommit();

        var (exit, output, _) = await RunAsync("fetch", "--json", "--repo", a);

        Assert.Equal(0, exit);
        Assert.Equal(head, GitSandbox.Head(a));
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("fetched", Repo(doc, 0).GetProperty("action").GetString());
        Assert.Equal(1, Repo(doc, 0).GetProperty("behind").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("summary").GetProperty("fetched").GetInt32());
    }

    [Fact]
    public async Task A_remote_that_cannot_be_reached_fails_that_repo_with_its_message()
    {
        var a = NewClone("a");
        var b = NewClone("b");
        GitSandbox.RunGit(a, "remote", "set-url", "origin", Path.Combine(_sandbox.Root, "does-not-exist.git"));

        var (exit, output, _) = await RunAsync("pull", "--json", "--repo", a, "--repo", b);

        Assert.Equal(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("failed", Repo(doc, 0).GetProperty("action").GetString());
        Assert.False(string.IsNullOrWhiteSpace(Repo(doc, 0).GetProperty("message").GetString()));
        Assert.Equal("main", Repo(doc, 0).GetProperty("branch").GetString());
        Assert.Equal("up_to_date", Repo(doc, 1).GetProperty("action").GetString());
    }

    [Fact]
    public async Task Json_has_the_documented_shape()
    {
        var a = NewClone("a");
        var (_, output, _) = await RunAsync("status", "--json", "--repo", a);

        Assert.False(output.StartsWith('\uFEFF'));
        Assert.Contains("\n  \"command\"", output); // indented
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(["command", "repositories", "summary"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("status", doc.RootElement.GetProperty("command").GetString());
        Assert.Equal(["path", "name", "branch", "upstream", "behind", "ahead", "changed", "action", "message"],
            Repo(doc, 0).EnumerateObject().Select(p => p.Name));
        Assert.Equal(["total", "behind", "ahead", "changed", "failed"],
            doc.RootElement.GetProperty("summary").EnumerateObject().Select(p => p.Name));
        Assert.Equal(a, Repo(doc, 0).GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("fetch", new[] { "total", "fetched", "failed" })]
    [InlineData("pull", new[] { "total", "pulled", "up_to_date", "skipped", "failed" })]
    public async Task Json_summary_names_match_the_command(string command, string[] names)
    {
        var a = NewClone("a");
        var (_, output, _) = await RunAsync(command, "--json", "--repo", a);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(command, doc.RootElement.GetProperty("command").GetString());
        Assert.Equal(names, doc.RootElement.GetProperty("summary").EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task Status_counts_behind_ahead_and_changed()
    {
        var behind = NewClone("behind");
        var ahead = NewClone("ahead");
        GitSandbox.CommitFile(ahead, "x.txt", "x\n", "Local");
        var dirty = NewClone("dirty");
        File.WriteAllText(Path.Combine(dirty, "new.txt"), "n\n");
        PushNewCommit();
        GitSandbox.RunGit(behind, "fetch");

        var (exit, output, _) = await RunAsync("status", "--json", "--repo", behind, "--repo", ahead, "--repo", dirty);

        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        var s = doc.RootElement.GetProperty("summary");
        Assert.Equal(3, s.GetProperty("total").GetInt32());
        Assert.Equal(1, s.GetProperty("behind").GetInt32());
        Assert.Equal(1, s.GetProperty("ahead").GetInt32());
        Assert.Equal(1, s.GetProperty("changed").GetInt32());
        Assert.Equal(1, Repo(doc, 2).GetProperty("changed").GetInt32());
    }

    [Fact]
    public async Task Text_output_has_one_line_per_repository_and_a_summary_and_nothing_on_stderr()
    {
        var a = NewClone("alpha");
        var b = NewClone("beta");
        PushNewCommit();
        File.WriteAllText(Path.Combine(b, "README.md"), "edit\n");

        var (exit, output, err) = await RunAsync("pull", "--repo", a, "--repo", b);

        Assert.Equal(0, exit);
        Assert.Equal("", err);
        var lines = output.TrimEnd('\n').Split('\n');
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("pulled", lines[0]);
        Assert.Contains("alpha", lines[0]);
        Assert.StartsWith("skipped", lines[1]);
        Assert.Contains("1 uncommitted change.", lines[1]);
        Assert.Equal("2 repositories: 1 pulled, 0 up to date, 1 skipped, 0 failed.", lines[2]);
    }

    [Fact]
    public async Task Missing_settings_file_exits_with_2_and_creates_nothing()
    {
        var missing = Path.Combine(_sandbox.Root, "nope", "settings.json");

        foreach (var command in new[] { "status", "fetch", "pull" })
        {
            var (exit, output, err) = await RunAsync(command, "--settings", missing);
            Assert.Equal(2, exit);
            Assert.Equal("", output);
            Assert.Contains("Settings file not found", err);
        }

        Assert.False(File.Exists(missing));
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)));
    }

    [Fact]
    public async Task Unreadable_settings_exit_with_2_and_the_file_is_left_alone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
        File.WriteAllText(_settingsFile, "{ not json");

        var (exit, _, err) = await RunAsync("status", "--settings", _settingsFile);

        Assert.Equal(2, exit);
        Assert.Contains("not valid JSON", err);
        Assert.Equal("{ not json", File.ReadAllText(_settingsFile));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_settingsFile)!, "settings.bad.json")));
    }

    [Fact]
    public async Task An_empty_list_is_not_an_error()
    {
        var settings = WriteSettings();
        var (exit, output, _) = await RunAsync("pull", "--settings", settings);
        Assert.Equal(0, exit);
        Assert.Equal("No repositories.\n", output);

        var (jsonExit, json, _) = await RunAsync("pull", "--json", "--settings", settings);
        Assert.Equal(0, jsonExit);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(0, doc.RootElement.GetProperty("repositories").GetArrayLength());
        Assert.Equal(0, doc.RootElement.GetProperty("summary").GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_settings_file_that_never_listed_repositories_is_an_empty_list()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_settingsFile)!);
        File.WriteAllText(_settingsFile, "{}");
        var (exit, output, _) = await RunAsync("status", "--settings", _settingsFile);
        Assert.Equal(0, exit);
        Assert.Equal("No repositories.\n", output);
    }

    [Fact]
    public async Task Repo_option_replaces_the_saved_list_and_the_settings_file_is_not_needed()
    {
        var saved = Path.Combine(_sandbox.Root, "saved-but-missing");
        var a = NewClone("a");
        var settings = WriteSettings(saved);

        var (exit, output, _) = await RunAsync("status", "--json", "--settings", settings, "--repo", a);
        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal(1, doc.RootElement.GetProperty("repositories").GetArrayLength());
        Assert.Equal(a, Repo(doc, 0).GetProperty("path").GetString());

        var missingSettings = Path.Combine(_sandbox.Root, "none.json");
        var (exit2, _, _) = await RunAsync("status", "--settings", missingSettings, "--repo", a);
        Assert.Equal(0, exit2);
    }

    [Fact]
    public async Task Repo_option_with_a_folder_that_is_not_a_repository_fails_it()
    {
        var plain = Path.Combine(_sandbox.Root, "plain");
        Directory.CreateDirectory(plain);
        var (exit, output, _) = await RunAsync("status", "--json", "--repo", plain);
        Assert.Equal(1, exit);
        using var doc = JsonDocument.Parse(output);
        Assert.Equal("failed", Repo(doc, 0).GetProperty("action").GetString());
    }

    [Theory]
    [InlineData("status")]
    [InlineData("fetch")]
    [InlineData("pull")]
    public async Task The_settings_file_is_byte_identical_after_every_command(string command)
    {
        var a = NewClone("a");
        var gone = Path.Combine(_sandbox.Root, "gone");
        PushNewCommit();
        var settings = WriteSettings(a, gone);
        // Another file next to it must not appear either.
        var folder = Path.GetDirectoryName(settings)!;
        var before = File.ReadAllBytes(settings);
        var timeBefore = File.GetLastWriteTimeUtc(settings);
        var filesBefore = Directory.GetFileSystemEntries(folder);

        await RunAsync(command, "--settings", settings);

        Assert.Equal(before, File.ReadAllBytes(settings));
        Assert.Equal(timeBefore, File.GetLastWriteTimeUtc(settings));
        Assert.Equal(filesBefore, Directory.GetFileSystemEntries(folder));
    }

    [Fact]
    public async Task Usage_errors_exit_with_2_and_write_to_stderr_only()
    {
        foreach (var args in new[] { new[] { "commit" }, ["status", "--nope"], ["status", "--repo"], [] })
        {
            var (exit, output, err) = await RunAsync(args);
            Assert.Equal(2, exit);
            Assert.Equal("", output);
            Assert.StartsWith("repodeck-cli:", err);
        }
    }

    [Fact]
    public async Task Help_and_version_print_to_stdout_and_exit_with_0()
    {
        var (exit, output, err) = await RunAsync("--help");
        Assert.Equal(0, exit);
        Assert.Contains("Usage: repodeck-cli", output);
        Assert.Equal("", err);

        var (vExit, version, _) = await RunAsync("--version");
        Assert.Equal(0, vExit);
        Assert.Matches(@"^repodeck-cli \d+\.\d+\.\d+", version);
    }

    [Fact]
    public async Task A_cancelled_run_exits_with_130_and_prints_no_report()
    {
        var a = NewClone("a");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var (exit, output, err) = await RunAsync(cts.Token, "pull", "--json", "--repo", a);

        Assert.Equal(130, exit);
        Assert.Equal("", output);
        Assert.Contains("cancelled", err);
    }

    [Fact]
    public async Task Parallel_runs_never_exceed_four_git_calls_at_once()
    {
        var runner = new CountingRunner();
        var repos = Enumerable.Range(0, 10).Select(i => NewClone($"r{i}")).ToArray();
        var o = new StringWriter();
        var exit = await CliApp.RunAsync(["fetch", ..repos.SelectMany(r => new[] { "--repo", r })], o, new StringWriter(),
            CancellationToken.None, runner);
        Assert.Equal(0, exit);
        Assert.InRange(runner.MaxActive, 2, 4);
    }

    private sealed class CountingRunner : RepoDeck.Core.Git.IGitRunner
    {
        private readonly RepoDeck.Core.Git.GitRunner _real = new();
        private int _active;
        public int MaxActive;

        public async Task<RepoDeck.Core.Git.GitResult> RunAsync(string workingDirectory, IReadOnlyList<string> args,
            CancellationToken cancellationToken = default, TimeSpan? timeout = null)
        {
            var now = Interlocked.Increment(ref _active);
            lock (this)
            {
                MaxActive = Math.Max(MaxActive, now);
            }

            try
            {
                if (args[0] == "fetch")
                {
                    await Task.Delay(100, cancellationToken);
                }

                return await _real.RunAsync(workingDirectory, args, cancellationToken, timeout);
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }
    }
}
