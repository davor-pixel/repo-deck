using System.Text;
using RepoDeck.Cli;

// UTF-8 without a byte order mark, whatever the console's code page is.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
using var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true, NewLine = "\n" };

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    // Let the run end by itself: downloads are stopped through the token, but a repository whose files are
    // being updated is finished first. A second Ctrl+C doesn't wait for that.
    e.Cancel = !cts.IsCancellationRequested;
    cts.Cancel();
};

return await CliApp.RunAsync(args, stdout, stderr, cts.Token);
