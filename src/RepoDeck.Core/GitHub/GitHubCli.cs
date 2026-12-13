using System.Text.Json;
using System.Text.Json.Serialization;
using RepoDeck.Core.Git;

namespace RepoDeck.Core.GitHub;

/// <param name="Url">The address to clone: the HTTPS or the SSH one, whichever gh is set to use.</param>
public sealed record GitHubRepo(string NameWithOwner, string Url, bool IsPrivate, string? Description, DateTimeOffset? PushedAt)
{
    public string Label => IsPrivate ? $"{NameWithOwner}  (private)" : NameWithOwner;

    /// <summary>"(private)" for a private repository, otherwise empty.</summary>
    public string PrivateNote => IsPrivate ? "(private)" : string.Empty;

    /// <summary>The account or organisation the repository belongs to.</summary>
    public string Owner => NameWithOwner.Contains('/') ? NameWithOwner[..NameWithOwner.IndexOf('/')] : string.Empty;

    /// <summary>The repository name without its owner.</summary>
    public string Name => NameWithOwner.Contains('/') ? NameWithOwner[(NameWithOwner.IndexOf('/') + 1)..] : NameWithOwner;
}

/// <summary>Your GitHub repositories, or why they couldn't be listed.</summary>
public sealed record GitHubListResult(IReadOnlyList<GitHubRepo> Repositories, string? Problem)
{
    public static GitHubListResult NotAvailable { get; } = new([], GitHubCli.NotInstalledMessage);

    /// <summary>When the list was fetched from GitHub. Null when there is no list.</summary>
    public DateTimeOffset? LoadedAt { get; init; }
}

/// <summary>
/// Lists your GitHub repositories through the GitHub CLI (gh). RepoDeck never sees or stores a token:
/// gh keeps its own sign-in, which you set up once with "gh auth login".
/// </summary>
public sealed class GitHubCli(IGitRunner gh)
{
    public const string NotInstalledMessage =
        "The GitHub CLI isn't installed. Install it from cli.github.com and run \"gh auth login\" once to pick from your repositories here. You can still paste an address below.";

    public const string SignInMessage =
        "The GitHub CLI isn't signed in. Run \"gh auth login\" once in a terminal, then open this window again. You can still paste an address below.";

    public static GitHubCli CreateDefault() => new(new GitRunner(
        "gh",
        TimeSpan.FromMinutes(1),
        new Dictionary<string, string>
        {
            ["GH_PROMPT_DISABLED"] = "1",
            ["GH_NO_UPDATE_NOTIFIER"] = "1",
            ["NO_COLOR"] = "1",
        },
        NotInstalledMessage));

    public async Task<GitHubListResult> ListRepositoriesAsync(CancellationToken cancellationToken = default)
    {
        // Every repository you can reach (your own, organisations', ones you collaborate on). With --paginate
        // and --jq, gh prints one JSON object per line. If any page fails, gh exits with an error and the whole
        // call counts as failed: a half list must not look complete. Many pages take longer than the runner's
        // usual minute, so this call gets three.
        var result = await gh.RunAsync(Path.GetTempPath(),
            ["api", "--paginate", "user/repos?per_page=100&sort=pushed&affiliation=owner,collaborator,organization_member",
             "--jq", ".[] | {full_name, clone_url, ssh_url, private, description, pushed_at}"],
            cancellationToken, ListTimeout).ConfigureAwait(false);
        if (!result.Success)
        {
            return new GitHubListResult([], Explain(result));
        }

        var useSsh = await UsesSshAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return new GitHubListResult(Parse(result.StdOut, useSsh), null) { LoadedAt = DateTimeOffset.Now };
        }
        catch (JsonException)
        {
            return new GitHubListResult([], "The GitHub CLI gave an answer RepoDeck couldn't read. Try updating gh.");
        }
    }

    private static readonly TimeSpan ListTimeout = TimeSpan.FromMinutes(3);

    /// <summary>True when gh is set to use SSH for GitHub. Any failure or other answer means HTTPS.</summary>
    private async Task<bool> UsesSshAsync(CancellationToken cancellationToken)
    {
        var config = await gh.RunAsync(Path.GetTempPath(),
            ["config", "get", "git_protocol", "--host", "github.com"], cancellationToken).ConfigureAwait(false);
        return config.Success && string.Equals(config.StdOut.Trim(), "ssh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Reads gh's output: one JSON object per line, blank lines skipped. Newest push first.</summary>
    internal static IReadOnlyList<GitHubRepo> Parse(string output, bool useSsh)
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var repos = new List<GitHubRepo>();
        foreach (var line in output.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var item = JsonSerializer.Deserialize<Item>(line, options) ?? throw new JsonException("Empty object.");
            var url = useSsh ? item.SshUrl : item.CloneUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                url = useSsh ? item.CloneUrl : item.SshUrl;
            }

            if (string.IsNullOrWhiteSpace(item.FullName) || string.IsNullOrWhiteSpace(url))
            {
                continue;
            }

            repos.Add(new GitHubRepo(item.FullName, url, item.Private,
                string.IsNullOrWhiteSpace(item.Description) ? null : item.Description, item.PushedAt));
        }

        return repos.OrderByDescending(r => r.PushedAt ?? DateTimeOffset.MinValue).ToList();
    }

    internal static string Explain(GitResult result)
    {
        var text = result.StdErr + result.StdOut;
        if (text.Contains(NotInstalledMessage, StringComparison.Ordinal))
        {
            return NotInstalledMessage;
        }

        if (text.Contains("gh auth login", StringComparison.OrdinalIgnoreCase)
            || text.Contains("not logged in", StringComparison.OrdinalIgnoreCase)
            || result.ExitCode == 4)
        {
            return SignInMessage;
        }

        return $"The GitHub CLI couldn't list your repositories: {result.Summary}";
    }

    private sealed class Item
    {
        [JsonPropertyName("full_name")] public string? FullName { get; set; }
        [JsonPropertyName("clone_url")] public string? CloneUrl { get; set; }
        [JsonPropertyName("ssh_url")] public string? SshUrl { get; set; }
        [JsonPropertyName("private")] public bool Private { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("pushed_at")] public DateTimeOffset? PushedAt { get; set; }
    }
}
