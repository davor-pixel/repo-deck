using System.Text.Json.Serialization;

namespace RepoDeck.Cli;

internal sealed record RepoJson(
    string Path,
    string Name,
    string? Branch,
    string? Upstream,
    int? Behind,
    int? Ahead,
    int? Changed,
    string Action,
    string? Message);

/// <param name="Summary">Counts for the command that ran, in a fixed order. Counts that don't apply to it are left out.</param>
internal sealed record ReportJson(string Command, IReadOnlyList<RepoJson> Repositories, IReadOnlyDictionary<string, int> Summary);

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(ReportJson))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
