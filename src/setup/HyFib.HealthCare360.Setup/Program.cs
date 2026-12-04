using HyFib.HealthCare360.Setup;

// Windows PowerShell 5.1, which every Windows the server runs on has, as the guided installer is tested in.
var powerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
return SetupProgram.Run(args, Console.Out, Console.Error, Console.In, AppContext.BaseDirectory, powerShell, BundleAccess.Problem);
