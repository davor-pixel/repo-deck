using System.Text;
using System.Text.Json;
using RepoDeck.Core.Bulk;

namespace RepoDeck.Cli;

/// <summary>Turns outcomes into the text or JSON the command prints.</summary>
internal static class ReportFormatter
{
    public static string CommandName(BulkCommand command) => command switch
    {
        BulkCommand.Status => "status",
        BulkCommand.Fetch => "fetch",
        _ => "pull",
    };

    public static string ActionName(RepoAction action) => action switch
    {
        RepoAction.None => "none",
        RepoAction.Fetched => "fetched",
        RepoAction.Pulled => "pulled",
        RepoAction.UpToDate => "up_to_date",
        RepoAction.Skipped => "skipped",
        _ => "failed",
    };

    /// <summary>The counts for the summary, in the order they are printed.</summary>
    public static IReadOnlyDictionary<string, int> Summarise(BulkCommand command, IReadOnlyList<RepoOutcome> outcomes)
    {
        int Count(RepoAction a) => outcomes.Count(o => o.Action == a);
        var summary = new Dictionary<string, int> { ["total"] = outcomes.Count };
        switch (command)
        {
            case BulkCommand.Status:
                summary["behind"] = outcomes.Count(o => o.Behind > 0);
                summary["ahead"] = outcomes.Count(o => o.Ahead > 0);
                summary["changed"] = outcomes.Count(o => o.Changed > 0);
                break;
            case BulkCommand.Fetch:
                summary["fetched"] = Count(RepoAction.Fetched);
                break;
            default:
                summary["pulled"] = Count(RepoAction.Pulled);
                summary["up_to_date"] = Count(RepoAction.UpToDate);
                summary["skipped"] = Count(RepoAction.Skipped);
                break;
        }

        summary["failed"] = Count(RepoAction.Failed);
        return summary;
    }

    public static string ToJson(BulkCommand command, IReadOnlyList<RepoOutcome> outcomes)
    {
        var repos = outcomes
            .Select(o => new RepoJson(o.Path, o.Name, o.Branch, o.Upstream, o.Behind, o.Ahead, o.Changed, ActionName(o.Action), o.Message))
            .ToList();
        return JsonSerializer.Serialize(new ReportJson(CommandName(command), repos, Summarise(command, outcomes)), CliJsonContext.Default.ReportJson);
    }

    public static string ToText(BulkCommand command, IReadOnlyList<RepoOutcome> outcomes)
    {
        var text = new StringBuilder();
        if (outcomes.Count == 0)
        {
            return "No repositories.\n";
        }

        var nameWidth = Math.Min(40, outcomes.Max(o => o.Name.Length));
        var branchWidth = Math.Min(24, outcomes.Max(o => (o.Branch ?? "(detached)").Length));
        foreach (var o in outcomes)
        {
            var label = command == BulkCommand.Status
                ? (o.Action == RepoAction.Failed ? "failed" : "ok")
                : ActionName(o.Action);
            text.Append(label.PadRight(10)).Append("  ")
                .Append(Fit(o.Name, nameWidth).PadRight(nameWidth)).Append("  ")
                .Append(Fit(o.Branch ?? (o.Action == RepoAction.Failed && o.Behind is null ? "-" : "(detached)"), branchWidth).PadRight(branchWidth)).Append("  ")
                .Append("behind ").Append(Number(o.Behind).PadRight(2))
                .Append(" ahead ").Append(Number(o.Ahead).PadRight(2))
                .Append(" changed ").Append(Number(o.Changed));
            if (o.Message is not null)
            {
                text.Append("  ").Append(SingleLine(o.Message));
            }

            text.Append('\n');
        }

        var s = Summarise(command, outcomes);
        var parts = command switch
        {
            BulkCommand.Status => $"{s["behind"]} behind, {s["ahead"]} ahead, {s["changed"]} with changes",
            BulkCommand.Fetch => $"{s["fetched"]} fetched",
            _ => $"{s["pulled"]} pulled, {s["up_to_date"]} up to date, {s["skipped"]} skipped",
        };
        text.Append($"{s["total"]} {(s["total"] == 1 ? "repository" : "repositories")}: {parts}, {s["failed"]} failed.\n");
        return text.ToString();
    }

    private static string Number(int? n) => n?.ToString() ?? "-";

    private static string Fit(string text, int width) =>
        text.Length <= width ? text : text[..(width - 1)] + "…";

    private static string SingleLine(string text) => text.Replace("\r", string.Empty).Replace('\n', ' ');
}
