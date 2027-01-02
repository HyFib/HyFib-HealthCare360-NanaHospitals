using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using HyFib.HealthCare360.Desktop.Services;
using Microsoft.Web.WebView2.Core;
using Serilog;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>Error returned to the web app as <c>{ ok: false, error: { code, message } }</c>.</summary>
internal sealed class BridgeException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// JSON-RPC over <c>chrome.webview.postMessage</c> (wire format in packages/core/src/bridge/bridge.ts). Requests are
/// accepted only from the pinned server origin, so an external page shown in the view could not drive printers or
/// read the device identity.
/// </summary>
/// <param name="enrol">Opens the window that enrols this computer; null on a kiosk, which does not offer it.</param>
internal sealed class BridgeHost(
    CoreWebView2 webView,
    Uri serverOrigin,
    DesktopSettings settings,
    NetworkStatusService network,
    PrintService printing,
    PrinterSetupStore printers,
    ScannerSetupStore scannerSetup,
    SerialScannerService scanner,
    TrayNotifier tray,
    Action? enrol)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    private Action<NetworkStatus>? _networkChanged;
    private Action<string>? _scanned;

    public void Attach()
    {
        webView.WebMessageReceived += OnWebMessageReceived;

        // The device secret goes into the staff app's sign-in on its way to the server, never to the page (DeviceSignIn).
        webView.AddWebResourceRequestedFilter(SignInAddress, CoreWebView2WebResourceContext.All);
        webView.WebResourceRequested += OnWebResourceRequested;
        _networkChanged = status => PostEvent("network.changed", status);
        network.Changed += _networkChanged;

        // Every staff window hears each scan; the staff app types it into the focused field of the window in front.
        _scanned = text => PostEvent("scanner.scan", new { text });
        scanner.Scanned += _scanned;
    }

    /// <summary>
    /// Stops the bridge before its window closes (a second window, say), so no event goes to a closed view.
    /// </summary>
    public void Detach()
    {
        webView.WebMessageReceived -= OnWebMessageReceived;
        webView.WebResourceRequested -= OnWebResourceRequested;
        webView.RemoveWebResourceRequestedFilter(SignInAddress, CoreWebView2WebResourceContext.All);
        if (_networkChanged is not null)
        {
            network.Changed -= _networkChanged;
            _networkChanged = null;
        }

        if (_scanned is not null)
        {
            scanner.Scanned -= _scanned;
            _scanned = null;
        }
    }

    public void PostEvent(string name, object? payload)
    {
        var json = JsonSerializer.Serialize(new { type = "event", name, payload }, Json);
        // WebView2 must be called on the UI thread.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                webView.PostWebMessageAsJson(json);
            }
            catch (InvalidOperationException)
            {
                // The view is closing.
            }
        });
    }

    private bool IsTrustedSource(string source) => IsTrustedSource(source, serverOrigin);

    private string SignInAddress => new Uri(serverOrigin, DeviceSignIn.Path).AbsoluteUri;

    /// <summary>
    /// Adds the device secret to the staff app's sign-in when it names this workstation (<see cref="DeviceSignIn"/>): only
    /// from a page of the staff app (<see cref="IsTrustedSource(string)"/>), not the patient portal or the API docs, which
    /// share its address on a server from before they moved. Whatever goes wrong, the request goes as the page sent it.
    /// </summary>
    private void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        try
        {
            var request = e.Request;
            if (!Uri.TryCreate(request.Uri, UriKind.Absolute, out var uri)
                || !DeviceSignIn.IsSignIn(request.Method, uri, serverOrigin)
                || !IsTrustedSource(webView.Source))
            {
                return;
            }

            if (DeviceSignIn.Rewrite(request.Content, settings.DeviceId, settings.DeviceSecret) is { } body)
            {
                request.Content = body;
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "The sign-in request could not be given this workstation's device secret; it goes as the page sent it");
        }
    }

    /// <summary>
    /// Only the staff app's pages may use the bridge (printers, device identity, notifications). The patient portal and
    /// the API docs run third-party script (the payment checkout, the API explorer). They have addresses of their own, so
    /// the origin check refuses them; their paths are refused too, for a server from before they moved.
    /// </summary>
    internal static bool IsTrustedSource(string source, Uri serverOrigin) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri)
        && Uri.Compare(uri, serverOrigin, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0
        && !IsUnder(uri, "/portal")
        && !IsUnder(uri, "/docs");

    private static bool IsUnder(Uri uri, string path) =>
        uri.AbsolutePath.Equals(path, StringComparison.OrdinalIgnoreCase)
        || uri.AbsolutePath.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase);

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!IsTrustedSource(e.Source))
        {
            Log.Warning("Ignored a bridge message from untrusted origin {Source}", e.Source);
            return;
        }

        long id = 0;
        try
        {
            using var document = JsonDocument.Parse(e.WebMessageAsJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("type", out var type) || type.GetString() != "request")
            {
                return;
            }

            id = root.GetProperty("id").GetInt64();
            var method = root.GetProperty("method").GetString() ?? string.Empty;
            var parameters = root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object ? p.Clone() : (JsonElement?)null;

            var result = await DispatchAsync(method, parameters);
            Respond(new { type = "response", id, ok = true, result });
        }
        catch (BridgeException ex)
        {
            Respond(new { type = "response", id, ok = false, error = new { code = ex.Code, message = ex.Message } });
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            Log.Warning(ex, "Malformed bridge request");
            Respond(new { type = "response", id, ok = false, error = new { code = "bad_request", message = "The request was not understood." } });
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Bridge call failed");
            Respond(new { type = "response", id, ok = false, error = new { code = "failed", message = "The desktop could not complete the request." } });
        }
    }

    private void Respond(object message) => webView.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));

    private async Task<object?> DispatchAsync(string method, JsonElement? parameters)
    {
        switch (method)
        {
            case "device.info":
                return new
                {
                    deviceId = settings.DeviceId,
                    // Never the secret itself, which page script could take elsewhere: it goes into the sign-in on its way
                    // to the server (DeviceSignIn). Null keeps the answer's shape for the staff app.
                    deviceSecret = (string?)null,
                    deviceName = settings.DeviceName ?? Environment.MachineName,
                    machineName = Environment.MachineName,
                    appVersion = DesktopSettings.AppVersion,
                    osVersion = Environment.OSVersion.VersionString,
                    kiosk = settings.Kiosk,
                    // The staff app offers device.enrol by this: an HC360 Desktop from before it does not say.
                    canEnrol = enrol is not null,
                };

            case "device.enrol":
            {
                // Opens HC360 Desktop's own window and nothing else. The person types the code there, so the page neither gives
                // nor sees it, nor the enrolment. Opened after this call, not in it, as shell.openExternal's question is.
                var open = enrol ?? throw new BridgeException("not_allowed", "A kiosk or queue display cannot be enrolled from here. Ask IT.");
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(open);
                return null;
            }

            case "network.status":
                return network.Current;

            case "printer.list":
                return PrintService.ListPrinters();

            case "printer.getSetup":
                return printers.Load(PrintService.ListPrinters().Select(p => p.Name).ToList());

            case "printer.saveSetup":
            {
                // The staff app offers this only to staff allowed to set up printers, after the server approved the
                // change (and records it once saved). Nothing here can confirm that: the machine policy is what locks
                // the setup against local users and scripts (PrinterSetupStore).
                var setup = Required(parameters).TryGetProperty("setup", out var value) && value.ValueKind == JsonValueKind.Object
                    ? value.Deserialize<WorkstationPrinters>(Json)
                    : null;

                // The terminal the page showed the printers for (null: the computer's own screen), so that a session
                // taken up at another terminal since saves nothing for the wrong one. Older staff apps do not say.
                var shown = Required(parameters).TryGetProperty("terminal", out var terminal)
                    ? new ShownTerminal(terminal.ValueKind == JsonValueKind.String ? terminal.GetString() : null)
                    : null;
                return printers.Save(
                    setup ?? throw new BridgeException("bad_request", "No printers to save."),
                    PrintService.ListPrinters().Select(p => p.Name).ToList(),
                    DateTimeOffset.UtcNow,
                    shown);
            }

            case "printer.choose":
            {
                // Null when the person closed the dialog. Older HC360 Desktops answer method_not_found.
                var request = parameters?.Deserialize<ChoosePrinterRequest>(Json) ?? new ChoosePrinterRequest();
                return await printing.ChooseAsync(request);
            }

            case "printer.printHtml":
            {
                var request = Required(parameters).Deserialize<PrintHtmlRequest>(Json) ?? throw new BridgeException("bad_request", "Nothing to print.");
                // The outcome says whether the printer took the job or it is queued behind a paused or offline printer.
                return await printing.PrintHtmlAsync(request);
            }

            case "printer.printRaw":
            {
                // Only printers installed on this computer: never a queue on another computer the page names.
                var printer = PrintService.InstalledPrinter(
                    String(parameters, "printerName"),
                    PrintService.ListPrinters().Select(p => p.Name));
                var data = String(parameters, "data") ?? throw new BridgeException("bad_request", "Nothing to print.");
                RawPrinter.Send(printer, data);
                return null;
            }

            case "scanner.getSetup":
            {
                var (setup, locked, problems) = scannerSetup.Load();
                return new ScannerSetupInfo(setup, locked, Environment.MachineName, problems, scanner.Status, SerialScannerService.PortNames());
            }

            case "scanner.saveSetup":
            {
                // At a terminal the scanner's port would be the computer's, which every terminal's session shares, so its
                // scans could reach the wrong person's screen: HC360 does not listen to it there (MainWindow).
                if (printers.Terminal() is { } terminal)
                {
                    throw new BridgeException(
                        "not_allowed",
                        $"This session is at terminal '{terminal.Name}', where HC360 does not use a scanner on a COM port. Set the scanner to type like a keyboard: it then needs no setting up.");
                }

                // As printer.saveSetup: offered only to staff allowed to set up printers, after the server approved it.
                var setup = Required(parameters).TryGetProperty("setup", out var value) && value.ValueKind == JsonValueKind.Object
                    ? value.Deserialize<WorkstationScanner>(Json)
                    : null;
                var saved = scannerSetup.Save(
                    setup ?? throw new BridgeException("bad_request", "No scanner to save."),
                    DateTimeOffset.UtcNow);
                scanner.Use(saved);
                return saved;
            }

            case "shell.openExternal":
            {
                // Refused at once when it may not open (not a web, mail or phone link, or a kiosk); otherwise the question
                // is asked after this call, not in it, and the staff app waits for nothing: the person may say no.
                var url = String(parameters, "url");
                var kiosk = settings.Kiosk;
                ExternalLinks.Openable(url, kiosk);
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        OpenExternal(url, kiosk);
                    }
                    catch (BridgeException)
                    {
                        // Checked above.
                    }
                });
                return null;
            }

            case "notifications.show":
                tray.Show(String(parameters, "title") ?? "HealthCare360", String(parameters, "body") ?? string.Empty);
                return null;

            case "speech.dictate":
                return new { text = await DictationService.DictateAsync(String(parameters, "language") ?? "en-IN") };

            case "dsc.signPrescription":
                // Only the staff app reaches this (IsTrustedSource), and the doctor confirms in the Windows certificate
                // dialog and with the token's PIN; the server checks the signature again before it keeps it.
                return DscSigner.Sign(String(parameters, "content"));

            case "fingerprint.status":
                return await FingerprintReader.StatusAsync();

            case "fingerprint.capture":
                // The capture is encrypted for UIDAI by the device, and only the server's Aadhaar check can use it, for a
                // patient who agreed; the staff app asks only when staff press Capture.
                return await FingerprintReader.CaptureAsync(parameters);

            default:
                throw new BridgeException("method_not_found", $"'{method}' is not supported by this version of HC360 Desktop.");
        }
    }

    /// <summary>
    /// Opens a web, mail or phone link in the user's default apps once the person at the screen says yes, and says whether
    /// it did; anything else is refused, and everything on a kiosk (<see cref="ExternalLinks"/>).
    /// </summary>
    internal static bool OpenExternal(string? url, bool kiosk) =>
        ExternalLinks.Open(url, kiosk, AskToOpen, uri => Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }));

    private static bool _asking;

    // One question at a time: a page that asks again while one is shown gets no second, and no answer.
    private static bool AskToOpen(string question)
    {
        if (_asking)
        {
            return false;
        }

        _asking = true;
        try
        {
            return Ask(question);
        }
        finally
        {
            _asking = false;
        }
    }

    private static bool Ask(string question)
    {
        var owner = System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(w => w.IsActive)
            ?? System.Windows.Application.Current?.MainWindow;
        var answer = owner is null
            ? System.Windows.MessageBox.Show(question, "HealthCare360", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No)
            : System.Windows.MessageBox.Show(owner, question, "HealthCare360", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.No);
        return answer == System.Windows.MessageBoxResult.Yes;
    }

    private static JsonElement Required(JsonElement? parameters) =>
        parameters ?? throw new BridgeException("bad_request", "Missing parameters.");

    private static string? String(JsonElement? parameters, string name) =>
        parameters is { } p && p.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
