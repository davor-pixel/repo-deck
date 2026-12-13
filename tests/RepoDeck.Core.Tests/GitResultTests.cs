using RepoDeck.Core.Git;

namespace RepoDeck.Core.Tests;

public class GitResultTests
{
    [Fact]
    public void Summary_prefers_error_lines_and_drops_hints()
    {
        var result = new GitResult(1, string.Empty,
            "To github.com:me/repo.git\n ! [rejected]        main -> main (fetch first)\n"
            + "error: failed to push some refs to 'github.com:me/repo.git'\nhint: Updates were rejected\n");

        Assert.Equal("error: failed to push some refs to 'github.com:me/repo.git'", result.Summary);
    }

    [Fact]
    public void Summary_falls_back_to_output_when_stderr_is_empty()
    {
        var result = new GitResult(1, "nothing to commit, working tree clean\n", string.Empty);

        Assert.Equal("nothing to commit, working tree clean", result.Summary);
    }
}
