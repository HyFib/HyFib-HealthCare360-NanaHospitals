using HyFib.HealthCare360.LabAgent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.EventLog;

// HC360 lab agent.
//   HC360LabAgent.exe enrol --server https://HC360-SRV:7360/ --code ABCD-EFGH --ca-fingerprint "AB12 …" [--name "…"] [--config <file>]
//   HC360LabAgent.exe witness --synced-folder <folder> --vault <folder> [--quota-gb 120] [--database-only] [--config <file>]  |  witness --off
//   HC360LabAgent.exe vault-restore --to <empty folder> [--backup <id>|latest] [--vault <folder>]
//   HC360LabAgent.exe [--config <file>]      runs the agent (as the HC360LabAgent Windows service, or in a console to try it)
const string ServiceName = "HC360LabAgent";
const string EventSource = "HyFib HC360 Lab Agent";

if (args.Length > 0 && args[0] is "enrol" or "enroll")
{
    using var stopping = new CancellationTokenSource(TimeSpan.FromMinutes(2));
    return await EnrolCommand.RunAsync(args[1..], Console.Out, Console.Error, stopping.Token);
}

if (args.Length > 0 && args[0] is "witness")
{
    return WitnessCommand.Run(args[1..], Console.Out, Console.Error, new OneDriveWitnessFiles());
}

if (args.Length > 0 && args[0] is "vault-restore")
{
    return await WitnessCommand.RestoreAsync(args[1..], Console.Out, Console.Error, CancellationToken.None);
}

var options = EnrolCommand.Parse(args);
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(service => service.ServiceName = ServiceName);
builder.Services.Configure<EventLogSettings>(eventLog =>
{
    eventLog.SourceName = EventSource;
    eventLog.LogName = "Application";
});

// Only warnings and errors reach the Windows event log (the install script registers its source). No message content is
// ever logged: the agent logs ports, connections and byte counts.
builder.Logging.AddFilter<EventLogLoggerProvider>(level => level >= LogLevel.Warning);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new AgentPaths(options.GetValueOrDefault("config") ?? AgentConfiguration.DefaultPath));
builder.Services.AddSingleton<ISerialLineFactory, SerialPortLineFactory>();
// While it relays an analyser, the agent keeps the PC from sleeping when idle (KeepAwake).
builder.Services.AddSingleton<IPowerRequests, WindowsPowerRequests>();
builder.Services.AddHostedService<AgentWorker>();
// The backup witness (SRS BKS-04), once 'witness' set it up: checks the backups OneDrive brings to this PC, keeps them whole
// in its vault and reports to the server.
builder.Services.AddSingleton<IWitnessFiles, OneDriveWitnessFiles>();
builder.Services.AddHostedService<BackupWitnessWorker>();
await builder.Build().RunAsync();
return 0;
