using RepoDeck.Core.Bulk;

namespace RepoDeck.Cli;

internal sealed record CliOptions(BulkCommand Command, bool Json, string? SettingsPath, IReadOnlyList<string> Repos);

/// <summary>The result of reading the command line: options to run, a request to print help or the version, or an error.</summary>
internal sealed record ParsedArguments(CliOptions? Options, bool ShowHelp, bool ShowVersion, string? Error)
{
    public static ParsedArguments Run(CliOptions options) => new(options, false, false, null);
    public static ParsedArguments Help() => new(null, true, false, null);
    public static ParsedArguments Version() => new(null, false, true, null);
    public static ParsedArguments Fail(string error) => new(null, false, false, error);
}

internal static class CliArguments
{
    public static ParsedArguments Parse(IReadOnlyList<string> args)
    {
        BulkCommand? command = null;
        var json = false;
        string? settings = null;
        var repos = new List<string>();
        var help = false;
        var version = false;

        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            var name = arg;
            string? inline = null;
            var eq = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && eq > 2)
            {
                name = arg[..eq];
                inline = arg[(eq + 1)..];
            }

            switch (name)
            {
                case "--help" or "-h":
                    help = true;
                    break;
                case "--version":
                    version = true;
                    break;
                case "--json":
                    if (inline is not null)
                    {
                        return ParsedArguments.Fail("Option --json takes no value.");
                    }

                    json = true;
                    break;
                case "--settings" or "--repo":
                    var value = inline;
                    if (value is null)
                    {
                        if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        {
                            return ParsedArguments.Fail($"Option {name} needs a value.");
                        }

                        value = args[++i];
                    }

                    if (string.IsNullOrWhiteSpace(value))
                    {
                        return ParsedArguments.Fail($"Option {name} needs a value.");
                    }

                    if (name == "--settings")
                    {
                        settings = value;
                    }
                    else
                    {
                        repos.Add(value);
                    }

                    break;
                default:
                    if (arg.StartsWith('-') && arg.Length > 1)
                    {
                        return ParsedArguments.Fail($"Unknown option: {arg}");
                    }

                    if (command is not null)
                    {
                        return ParsedArguments.Fail($"Unexpected argument: {arg}");
                    }

                    command = arg.ToLowerInvariant() switch
                    {
                        "status" => BulkCommand.Status,
                        "fetch" => BulkCommand.Fetch,
                        "pull" => BulkCommand.Pull,
                        _ => null,
                    };
                    if (command is null)
                    {
                        return ParsedArguments.Fail($"Unknown command: {arg}");
                    }

                    break;
            }
        }

        if (help)
        {
            return ParsedArguments.Help();
        }

        if (version)
        {
            return ParsedArguments.Version();
        }

        return command is null
            ? ParsedArguments.Fail("No command given. Use status, fetch or pull.")
            : ParsedArguments.Run(new CliOptions(command.Value, json, settings, repos));
    }
}
