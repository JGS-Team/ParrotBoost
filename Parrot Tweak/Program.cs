using System.Text;
using ParrotTweak.Cli;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

var router = new CommandLineRouter();
return await router.ExecuteAsync(args, cts.Token);
