using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using WsjtxUtils.Compare.Common;
using WsjtxUtils.Compare.Common.Settings;
using WsjtxUtils.Compare.ConsoleApp;

if (args is ["--help" or "-h"] or ["tui" or "report" or "compare" or "check", "--help" or "-h"])
{
    Console.WriteLine(ConsoleHelp.CommandLine);
    return 0;
}

var reportOnly = args.Length > 0 && args[0] == "report";
var compareOnly = args.Length > 0 && args[0] == "compare";
var checkOnly = args.Length > 0 && args[0] == "check";
var useTui = args.Length > 0 && args[0] == "tui";
if (useTui && (Console.IsInputRedirected || Console.IsOutputRedirected))
{
    Console.Error.WriteLine("The TUI requires an interactive terminal. Run without tui for unattended capture.");
    return 1;
}
using var stopCapture = new CancellationTokenSource();
using var stopReport = new CancellationTokenSource();
var stopRequests = 0;
ConsoleCancelEventHandler cancel = (_, e) =>
{
    e.Cancel = true;
    RequestStop();
};
Console.CancelKeyPress += cancel;
try
{
    using var terminate = OperatingSystem.IsWindows() ? null :
        PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            RequestStop();
        });

    if (compareOnly)
    {
        if (args.Length < 4)
            throw new ArgumentException("Usage: WsjtxUtils.Compare.Console compare <output.html> <session-directory> <session-directory> [...]");
        await RunComparisonReport.GenerateAsync(args[1], args[2..], stopReport.Token);
        Console.WriteLine($"Comparison written to {Path.GetFullPath(args[1])}");
        return 0;
    }

    if (reportOnly)
    {
        if (args.Length < 2)
            throw new ArgumentException("Usage: WsjtxUtils.Compare.Console report <session-directory> [--key=value ...]");
        var options = new ConfigurationBuilder().AddCommandLine(args[2..]).Build()
            .Get<ReportOptions>(binder => binder.ErrorOnUnknownConfiguration = true);
        await SessionReport.GenerateAsync(args[1], options, stopReport.Token);
        Console.WriteLine($"Report written to {Path.GetFullPath(Path.Combine(args[1], SessionReport.FileName))}");
        return 0;
    }

    var configurationBuilder = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("config.json", optional: true);
    if (useTui)
        configurationBuilder.AddJsonFile(TuiProfile.FilePath, optional: true);
    var configuration = configurationBuilder.AddCommandLine(useTui || checkOnly ? args[1..] : args).Build();
    var settings = configuration.Get<CompareSettings>() ?? new CompareSettings();
    if (useTui)
    {
        await TerminalDashboard.RunAsync(settings, stopCapture.Token, stopReport.Token);
        return 0;
    }
    using var loggerFactory = LoggerFactory.Create(logging =>
        logging.AddConfiguration(configuration.GetSection("Logging"))
            .AddConsole(options => options.LogToStandardErrorThreshold = LogLevel.Warning));

    if (checkOnly)
    {
        settings.Validate();
        using var socket = await CapturePreflight.OpenAsync(settings, loggerFactory.CreateLogger("Preflight"), stopCapture.Token);
        Console.WriteLine($"UDP {socket.LocalEndPoint} is available. Output folder is writable: {Path.GetFullPath(settings.OutputDirectory)}");
        return 0;
    }

    await new CompareServer(settings, loggerFactory).RunAsync(stopCapture.Token, stopReport.Token);
    return 0;
}
catch (OperationCanceledException) when (stopCapture.IsCancellationRequested || stopReport.IsCancellationRequested)
{
    Console.Error.WriteLine("Canceled.");
    return 130;
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
    or InvalidOperationException or FormatException or JsonException or SocketException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
finally
{
    Console.CancelKeyPress -= cancel;
}

void RequestStop()
{
    if (Interlocked.Increment(ref stopRequests) == 1 && !reportOnly && !compareOnly)
        stopCapture.Cancel();
    else
        stopReport.Cancel();
}
