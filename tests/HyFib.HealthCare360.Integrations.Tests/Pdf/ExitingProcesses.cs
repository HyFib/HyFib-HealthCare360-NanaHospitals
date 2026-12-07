using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace HyFib.HealthCare360.Integrations.Tests.Pdf;

/// <summary>
/// Processes opened while they run, to wait until each has finished exiting and so has closed the files it had open.
/// Process.HasExited can't tell: on Windows it takes a process as exited once it has an exit code, which an ended process
/// has while it is still closing its files, and Process.GetProcessById then finds no such process. Windows signals the
/// process itself only once it has finished, which on a busy machine can be minutes after it was ended. Held open from
/// the start, a process can't be mistaken for another that has since been given its id. Opens none except on Windows.
/// </summary>
internal sealed class ExitingProcesses : IDisposable
{
    // The access the PDF browser's job object opens its processes with, which Edge's sandboxed processes allow.
    private const uint Synchronize = 0x0010_0000;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint WaitObject0 = 0;

    private readonly List<SafeProcessHandle> _processes;

    private ExitingProcesses(List<SafeProcessHandle> processes) => _processes = processes;

    /// <summary>How many of the processes were still running, and so opened.</summary>
    public int Count => _processes.Count;

    public static ExitingProcesses Open(IEnumerable<int> processIds)
    {
        var processes = new List<SafeProcessHandle>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var id in processIds)
            {
                var process = OpenProcess(Synchronize | ProcessQueryLimitedInformation, false, id);
                if (process.IsInvalid)
                {
                    process.Dispose();
                }
                else
                {
                    processes.Add(process);
                }
            }
        }

        return new ExitingProcesses(processes);
    }

    /// <summary>Waits until every process has finished exiting. False when some had not by the end of <paramref name="timeout"/>.</summary>
    public async Task<bool> FinishedExitingAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        while (!_processes.TrueForAll(process => WaitForSingleObject(process, 0) == WaitObject0))
        {
            if (Stopwatch.GetElapsedTime(started) >= timeout)
            {
                return false;
            }

            await Task.Delay(100, cancellationToken);
        }

        return true;
    }

    public void Dispose() => _processes.ForEach(process => process.Dispose());

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
}
