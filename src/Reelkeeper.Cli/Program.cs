// reelkeeper: the command-line tool (Joseph). Same Core services as the App (ARCH-N-001).
// Exit codes (SDD 4.12/4.13): 0 ok, 2 usage, 3 not found, 4 partial, 5 catalog locked, 130 cancelled.
using System.Text;
using Reelkeeper.Cli;

var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
using var stderr = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true, NewLine = "\n" };

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };   // Ctrl+C: cancel cleanly, exit 130

// --help and usage errors need no services; everything else wires Core on first use.
IServiceProvider services = new LazyServices(Composition.Build);
return await CliApp.RunAsync(args, stdout, stderr, services, Environment.GetEnvironmentVariable, cts.Token);
