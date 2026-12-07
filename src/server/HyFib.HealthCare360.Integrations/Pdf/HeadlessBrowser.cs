using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.WindowsInterop;
using Microsoft.Extensions.Logging.Abstractions;

namespace HyFib.HealthCare360.Integrations.Pdf;

/// <summary>
/// One headless Edge process with its pipe, a private profile folder and a pool of tabs. Edge starts inside a job object
/// that ties all of its processes to the server, so none outlives the server even after a crash. Renders lease it; once
/// retired (it failed, sat idle or made enough PDFs) it closes when the last lease ends.
/// </summary>
internal sealed class HeadlessBrowser : IAsyncDisposable
{
    // Headless, nothing that phones home, no extensions, no crash uploads. The sandbox stays on.
    private static readonly string[] Switches =
    [
        "--headless",
        "--no-first-run",
        "--no-default-browser-check",
        "--disable-extensions",
        "--disable-component-extensions-with-background-pages",
        "--disable-background-networking",
        "--disable-sync",
        "--disable-default-apps",
        "--disable-breakpad",
        "--disable-domain-reliability",
        "--no-pings",
        "--mute-audio",
        "--disable-gpu",
        "--hide-scrollbars",
    ];

    private readonly Process _process;
    private readonly ProcessJob? _job;
    private readonly DevToolsPipe _pipe;
    private readonly BrowserProfile _profile;
    private readonly ILogger _logger;
    private readonly ConcurrentBag<EdgePdfRenderer.BrowserTab> _idleTabs = [];
    private readonly Lock _state = new();
    private int _leases;
    private bool _retired;
    private int _renders;
    private int _disposed;

    private HeadlessBrowser(Process process, ProcessJob? job, DevToolsPipe pipe, BrowserProfile profile, ILogger logger)
    {
        _process = process;
        _job = job;
        _pipe = pipe;
        _profile = profile;
        _logger = logger;
    }

    /// <summary>The browser's own name and version, for the log and the health report.</summary>
    public string? Product { get; private set; }

    /// <summary>The identity the browser gives web pages (it says "HeadlessChrome" when headless).</summary>
    public string? UserAgent { get; private set; }

    public int Renders => Volatile.Read(ref _renders);

    /// <summary>The DevTools connection, for a caller that drives pages of its own (the WhatsApp Web session).</summary>
    public DevToolsPipe Pipe => _pipe;

    /// <summary>Completes when the browser has gone (it exited or crashed).</summary>
    public Task Closed => _pipe.Closed;

    public static Task<HeadlessBrowser> StartAsync(string browserPath, string profileRoot, ILogger logger, CancellationToken cancellationToken)
    {
        // The process id in the name lets a later start tell a crashed run's folder from a live one.
        var profile = Path.Combine(profileRoot, $"{Environment.ProcessId}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4))}");
        return StartAsync(browserPath, new BrowserProfile(profile), logger, cancellationToken);
    }

    /// <summary>
    /// Starts a browser with the given profile: a PDF browser's throw-away folder, or one that stays with switches of its own
    /// (the WhatsApp Web session's, whose folder holds the linked device). On Windows the browser gets the pipe's handles;
    /// elsewhere a shell gives it its standard input and output as the descriptors 3 and 4 that
    /// <c>--remote-debugging-pipe</c> uses there.
    /// </summary>
    public static async Task<HeadlessBrowser> StartAsync(string browserPath, BrowserProfile profile, ILogger logger, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(profile.Directory);
        var posix = !OperatingSystem.IsWindows();
        var pipe = posix ? null : new DevToolsPipe(profile.Name);
        var job = ProcessJob.TryCreateKillOnClose();
        string[] arguments =
            [.. Switches, .. profile.Switches ?? [], $"--user-data-dir={profile.Directory}", .. pipe?.BrowserArguments ?? ["--remote-debugging-pipe"], "about:blank"];
        Process process;
        try
        {
            if (pipe is null)
            {
                process = StartWithStandardStreams(browserPath, arguments, profile, logger);
                pipe = new DevToolsPipe(process.StandardInput.BaseStream, process.StandardOutput.BaseStream, profile.Name);
            }
            else
            {
                // The output logger only logs the browser's diagnostics, which a browser like WhatsApp Web's must not have logged.
                var output = profile.LogOutput ? logger : NullLogger.Instance;
                process = job is null ? Start(browserPath, arguments, output) : StartInJob(job, browserPath, arguments, pipe, output);
            }
        }
        catch
        {
            pipe?.Dispose();
            job?.Dispose();
            if (!profile.Persistent)
            {
                TryDeleteDirectory(profile.Directory);
            }

            throw;
        }

        pipe.Start();

        var browser = new HeadlessBrowser(process, job, pipe, profile, logger);
        try
        {
            var version = await pipe.SendAsync("Browser.getVersion", null, null, cancellationToken);
            browser.Product = version.GetProperty("product").GetString();
            browser.UserAgent = version.TryGetProperty("userAgent", out var userAgent) ? userAgent.GetString() : null;
            return browser;
        }
        catch
        {
            await browser.DisposeAsync();
            throw;
        }
    }

    // Edge starts its crash handler first thing, so it has to start inside the job. On a busy machine, Process.Start can
    // return after the crash handler has started (one start in five on a loaded CI runner). A browser put in the job only
    // then leaves the crash handler outside, where it keeps running after the server and the browser have gone.
    private static Process StartInJob(ProcessJob job, string browserPath, IReadOnlyList<string> arguments, DevToolsPipe pipe, ILogger logger)
    {
        var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        Process? process = null;
        try
        {
            process = job.Start(browserPath, arguments, output.ClientSafePipeHandle, pipe.BrowserHandles);
            output.DisposeLocalCopyOfClientHandle();

            // Edge writes diagnostics to stderr. The pipe must be drained or Edge blocks once its buffer fills, and reads
            // block (anonymous pipes have no overlapped I/O on Windows), so they get a thread of their own.
            new Thread(() => LogOutput(output, logger)) { IsBackground = true, Name = "HC360 PDF browser output" }.Start();
            return process;
        }
        catch
        {
            process?.Dispose();
            output.Dispose();
            throw;
        }
    }

    // Without a job (not on Windows, or Windows would not make one): as any other program.
    private static Process Start(string browserPath, IReadOnlyList<string> arguments, ILogger logger)
    {
        var start = new ProcessStartInfo(browserPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException($"{browserPath} did not start.");

        // Edge writes diagnostics to stderr. The pipes must be drained or it blocks once their buffers fill.
        process.OutputDataReceived += (_, _) => { };
        process.ErrorDataReceived += (_, line) =>
        {
            if (!string.IsNullOrWhiteSpace(line.Data))
            {
                logger.LogTrace("PDF browser: {Line}", line.Data);
            }
        };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    // Chromium on Linux and macOS reads DevTools commands from descriptor 3 and answers on 4, and takes no handles on its
    // command line. .NET cannot give a child descriptors by number, so a shell moves the browser's standard input and output
    // there and becomes the browser (exec); the browser's own standard output goes to its standard error.
    private static Process StartWithStandardStreams(string browserPath, IReadOnlyList<string> arguments, BrowserProfile profile, ILogger logger)
    {
        var start = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("exec \"$0\" \"$@\" 3<&0 4>&1 </dev/null >&2");
        start.ArgumentList.Add(browserPath);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        var process = Process.Start(start) ?? throw new InvalidOperationException($"{browserPath} did not start.");

        // The diagnostics must be drained or the browser blocks once the buffer fills. A browser whose pages carry what must
        // not be logged (WhatsApp Web's addresses hold the message) has them dropped.
        process.ErrorDataReceived += (_, line) =>
        {
            if (profile.LogOutput && !string.IsNullOrWhiteSpace(line.Data))
            {
                logger.LogTrace("{Browser}: {Line}", profile.Name, line.Data);
            }
        };
        process.BeginErrorReadLine();
        return process;
    }

    private static void LogOutput(AnonymousPipeServerStream output, ILogger logger)
    {
        using var lines = new StreamReader(output);
        try
        {
            while (lines.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    logger.LogTrace("PDF browser: {Line}", line);
                }
            }
        }
        catch (IOException)
        {
            // The pipe broke: the browser has gone.
        }
    }

    /// <summary>Takes a lease, unless the browser is retired or has stopped.</summary>
    public bool TryLease()
    {
        lock (_state)
        {
            if (_retired || _pipe.Closed.IsCompleted)
            {
                return false;
            }

            _leases++;
            return true;
        }
    }

    /// <summary>Ends a lease. True when the browser is retired and this was its last lease: dispose it now.</summary>
    public bool Release()
    {
        lock (_state)
        {
            _leases--;
            return _retired && _leases == 0;
        }
    }

    /// <summary>No new leases from now on. True when nothing holds a lease (and this call retired it): dispose it now.</summary>
    public bool Retire()
    {
        lock (_state)
        {
            if (_retired)
            {
                return false;
            }

            _retired = true;
            return _leases == 0;
        }
    }

    public async Task<byte[]> PrintAsync(PdfSource source, CancellationToken cancellationToken)
    {
        var tab = _idleTabs.TryTake(out var idle) ? idle : await EdgePdfRenderer.BrowserTab.OpenAsync(_pipe, cancellationToken);
        try
        {
            var pdf = await tab.PrintAsync(source, cancellationToken);
            Interlocked.Increment(ref _renders);
            if (tab.Reusable)
            {
                _idleTabs.Add(tab);
            }
            else
            {
                _ = CloseTabAsync(tab);
            }

            return pdf;
        }
        catch
        {
            _ = CloseTabAsync(tab);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            if (!_pipe.Closed.IsCompleted)
            {
                // The browser may close the pipe before it answers; either way it is on its way out.
                await _pipe.SendAsync("Browser.close", null, null, wait.Token);
            }

            await _process.WaitForExitAsync(wait.Token);
        }
        catch (Exception ex) when (ex is DevToolsException or OperationCanceledException or InvalidOperationException)
        {
            _logger.LogDebug(ex, "The {Browser} did not close on request", _profile.Name);
        }

        _pipe.Dispose();
        if (_job is not null)
        {
            // Every process of the browser is in the job, which ends whatever is left of it. A process closes its files
            // only once it has finished exiting, and on a busy machine that takes many seconds after it is ended.
            if (!await _job.TerminateAndWaitAsync(TimeSpan.FromSeconds(30)))
            {
                _logger.LogWarning("Some {Browser} processes were still exiting 30 seconds after they were ended", _profile.Name);
            }

            _job.Dispose();
        }
        else
        {
            // The browser and every process it started, including any still running after the browser exited.
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
            {
                _logger.LogDebug(ex, "The {Browser} could not be stopped", _profile.Name);
            }
        }

        // The browser itself may still be exiting: it may have ended on its own just before the job's processes were
        // listed, or have been killed just now. Until it has finished exiting, it holds its files.
        for (var waited = 0; !FinishedExiting() && waited < 10_000; waited += 50)
        {
            await Task.Delay(50);
        }

        _process.Dispose();

        // A profile that stays (WhatsApp Web's linked device) is kept, and its folder is never named in the log.
        if (_profile.Persistent)
        {
            return;
        }

        // Edge's processes have all exited by now; a virus scanner or the search indexer may still hold a file a moment.
        for (var attempt = 0; attempt < 8 && Directory.Exists(_profile.Directory); attempt++)
        {
            if (TryDeleteDirectory(_profile.Directory))
            {
                break;
            }

            await Task.Delay(250 * (attempt + 1));
        }

        if (Directory.Exists(_profile.Directory))
        {
            // A process still exiting after the waits above (a busy machine can take minutes) holds the folder until it has
            // finished. Closing goes on without it; the folder is removed once it is free.
            _logger.LogDebug("The PDF browser's folder {Folder} is still in use; it is removed once it is free", _profile.Directory);
            _ = RemoveWhenFreeAsync(_profile.Directory, _logger);
        }
    }

    /// <summary>
    /// Deletes a closed browser's folder once nothing holds it, trying again with longer pauses (up to 15 seconds) for up to
    /// <paramref name="giveUpAfter"/> (ten minutes by default). True when the folder has gone; when it is still there, a
    /// warning says so and the next start removes it.
    /// </summary>
    internal static async Task<bool> RemoveWhenFreeAsync(string folder, ILogger logger, TimeSpan? giveUpAfter = null)
    {
        var started = Stopwatch.GetTimestamp();
        var pause = TimeSpan.FromSeconds(1);
        while (Stopwatch.GetElapsedTime(started) < (giveUpAfter ?? TimeSpan.FromMinutes(10)))
        {
            await Task.Delay(pause);
            if (TryDeleteDirectory(folder))
            {
                return true;
            }

            pause = TimeSpan.FromSeconds(Math.Min(pause.TotalSeconds * 2, 15));
        }

        logger.LogWarning("The PDF browser's folder {Folder} could not be deleted; the next start removes it", folder);
        return false;
    }

    /// <summary>
    /// Removes profile folders left behind by a server that stopped without closing its browser. A folder whose server
    /// process is still running is left alone.
    /// </summary>
    public static void DeleteLeftoverProfiles(string profileRoot, ILogger logger)
    {
        if (!Directory.Exists(profileRoot))
        {
            return;
        }

        foreach (var folder in Directory.EnumerateDirectories(profileRoot))
        {
            var name = Path.GetFileName(folder);
            var dash = name.IndexOf('-', StringComparison.Ordinal);
            if (dash > 0 && int.TryParse(name.AsSpan(0, dash), NumberStyles.None, CultureInfo.InvariantCulture, out var processId) && IsRunning(processId))
            {
                continue;
            }

            if (!TryDeleteDirectory(folder))
            {
                logger.LogDebug("Could not delete the old PDF browser folder {Folder}", folder);
            }
        }
    }

    private static bool IsRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // Not Process.HasExited, nor WaitForExitAsync, which goes by it: on Windows they take a process as exited once it has an
    // exit code, which it can have while it is still closing its files. WaitForExit waits on the process itself, which
    // Windows signals only once it has finished exiting.
    private bool FinishedExiting()
    {
        try
        {
            return _process.WaitForExit(0);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return true;
        }
    }

    private async Task CloseTabAsync(EdgePdfRenderer.BrowserTab tab)
    {
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await tab.CloseAsync(wait.Token);
        }
        catch (Exception ex) when (ex is DevToolsException or OperationCanceledException)
        {
            _logger.LogDebug(ex, "A PDF browser tab did not close");
        }
    }
}

/// <summary>
/// A browser's profile folder and what goes with it. A PDF browser's folder is its own, thrown away when it closes; a
/// <see cref="Persistent"/> one stays (WhatsApp Web keeps its linked device there) and is never named in the log.
/// </summary>
/// <param name="Directory">The profile folder.</param>
/// <param name="Name">What the browser is called in the log and in errors.</param>
/// <param name="Persistent">Whether the folder stays when the browser closes.</param>
/// <param name="Switches">Command-line switches besides the headless ones every browser gets.</param>
/// <param name="LogOutput">Whether the browser's own diagnostics may be logged (at trace level).</param>
internal sealed record BrowserProfile(
    string Directory, string Name = "PDF browser", bool Persistent = false, IReadOnlyList<string>? Switches = null, bool LogOutput = true);
