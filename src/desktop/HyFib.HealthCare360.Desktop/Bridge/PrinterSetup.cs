using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using HyFib.HealthCare360.WindowsInterop.Updates;
using Serilog;

namespace HyFib.HealthCare360.Desktop.Bridge;

/// <summary>
/// The printer for one kind of print. For labels and wristbands also how HC360 talks to it: <c>zpl</c> or <c>tspl</c>
/// (printer commands made by the server, sent raw) or <c>driver</c> (the page printed through the Windows driver), and for
/// the first two the resolution and the size of one label (or one band: width across it, length along it).
/// </summary>
/// <param name="Code">Wristbands only: <c>code128</c> (line scanners) or <c>qr</c> (2D scanners).</param>
internal sealed record RolePrinter(
    string Printer,
    string? Language = null,
    int? Dpi = null,
    decimal? WidthMm = null,
    decimal? HeightMm = null,
    string? Code = null);

/// <summary>Which printer this computer uses for each kind of print. A kind with no printer shows the print dialog.</summary>
internal sealed record WorkstationPrinters(
    RolePrinter? Labels = null,
    RolePrinter? Wristbands = null,
    RolePrinter? Receipts = null,
    RolePrinter? Documents = null,
    DateTimeOffset? UpdatedAt = null,
    string? UpdatedBy = null);

/// <summary>
/// What <c>printer.getSetup</c> answers: the printers HC360 uses, whether IT fixed them in the machine policy, and why
/// any printer that was set is not used (not installed any more, or not a valid setup): those kinds of print fall back
/// to the page and the print dialog until someone sets them again.
/// </summary>
/// <param name="Terminal">
/// The terminal the printers are for when HC360 runs in the session of one of the terminals a computer serves
/// (<see cref="TerminalSession"/>); null on the computer's own screen, where they are the computer's.
/// </param>
internal sealed record PrinterSetupInfo(
    WorkstationPrinters Setup,
    bool LockedByPolicy,
    string ComputerName,
    IReadOnlyList<string> Problems,
    TerminalInfo? Terminal = null)
{
    public PrinterSetupInfo(WorkstationPrinters setup, bool lockedByPolicy, string computerName)
        : this(setup, lockedByPolicy, computerName, [])
    {
    }
}

/// <summary>
/// The terminal a screen showed the printers for when they were chosen there: <see cref="Name"/> null for the computer's
/// own screen.
/// </summary>
internal sealed record ShownTerminal(string? Name);

/// <summary>
/// The workstation's printers, kept for the computer rather than the Windows account, so they are the same for everyone
/// who uses HC360 on it (shared logons and personal logons alike): <c>%ProgramData%\HyFib\HC360Desktop\Workstation\printers.json</c>.
/// On a computer that serves several terminals at once (a vCloudPoint, Remote Desktop, Citrix or VMware Horizon host),
/// each terminal keeps printers of its own beside the computer's, in <c>Workstation\Terminals</c>: a session at a
/// terminal uses only that terminal's, and shows the print dialog for any kind of print the terminal has no printer for,
/// never the computer's or another terminal's (<see cref="TerminalSession"/>).
/// The folder lets every Windows user on the computer change the file, because HC360 Desktop saves it for whoever is
/// signed in to Windows. The staff app offers the change only to staff with the "set up printers" permission, after
/// the server approved it, and the server records each change; HC360 Desktop cannot check either itself (it holds no
/// user's sign-in and nothing the server signs), so it saves what the staff app sends, and anyone signed in to Windows
/// here could edit the file. Where that matters, IT fixes the printers with a <c>printers</c> entry in the read-only
/// machine policy (<c>policy.json</c>), and a terminal's in its <c>terminals</c> entry; then HC360 shows them and
/// refuses changes. Whatever is read, saved file or policy, is checked as a save is: a printer that is not valid or not
/// installed is not used.
/// </summary>
/// <param name="findTerminal">
/// The terminal this session is on, given the policy's <c>terminals</c> entry (null: the computer's own screen). None is
/// looked for when this is null: then the printers are always the computer's.
/// </param>
/// <param name="session">
/// The Windows session HC360 runs in, which the printers a terminal brings into it are named after (<see cref="PrinterNames"/>).
/// </param>
internal sealed class PrinterSetupStore(
    string folder,
    string? policyPath,
    Func<string, byte[]?>? readItsPolicy = null,
    Func<TerminalPolicy?, TerminalInfo?>? findTerminal = null,
    int? session = null)
{
    public const int MaxNameLength = 260;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly string[] LabelLanguages = ["zpl", "tspl", "driver"];

    // Label rolls and wristband bands: width from, to; length from, to (mm).
    private static readonly (decimal MinWidth, decimal MaxWidth, decimal MinHeight, decimal MaxHeight) LabelSizes =
        (25m, 110m, 15m, 100m);

    private static readonly (decimal MinWidth, decimal MaxWidth, decimal MinHeight, decimal MaxHeight) BandSizes =
        (15m, 40m, 80m, 350m);

    public string FilePath => Path.Combine(folder, "printers.json");

    /// <summary>The folder the terminals' printers are kept in, a file for each terminal.</summary>
    public string TerminalsFolder => Path.Combine(folder, "Terminals");

    public static PrinterSetupStore ForThisComputer() =>
        new(WorkstationFiles.Folder, WorkstationFiles.PolicyPath, findTerminal: TerminalSession.Current, session: TerminalSession.SessionId);

    /// <summary>The file the terminal's printers are kept in.</summary>
    public string FilePathFor(TerminalInfo terminal) => Path.Combine(TerminalsFolder, TerminalSession.FileName(terminal));

    /// <summary>The terminal this session is on now; null on the computer's own screen.</summary>
    public TerminalInfo? Terminal() => findTerminal?.Invoke(ReadTerminalPolicy());

    /// <summary>
    /// The policy's printers when IT set them, else the saved ones; nothing set when neither can be read. A kind of
    /// print whose printer is not valid or not installed is left unset, with the reason in the problems. At a terminal
    /// these are the terminal's own, and nothing is set while another session has the same terminal name, as HC360
    /// cannot tell which of the two terminals is which.
    /// </summary>
    /// <param name="installed">The printers this session can print to.</param>
    public PrinterSetupInfo Load(IReadOnlyCollection<string> installed)
    {
        var policy = ReadTerminalPolicy();
        var terminal = findTerminal?.Invoke(policy);
        if (terminal is { NameShared: true })
        {
            Log.Warning("Another session uses the terminal name {Terminal} too: its printers are not used", terminal.Name);
            return new PrinterSetupInfo(new WorkstationPrinters(), false, Environment.MachineName, [Shared(terminal)], terminal);
        }

        if ((terminal is null ? ReadPolicy() : policy?.PrintersOf(terminal)) is { } fixedByIt)
        {
            var (usable, problems) = Usable(fixedByIt, installed, session);
            LogProblems(problems, "machine policy");
            return new PrinterSetupInfo(usable, true, Environment.MachineName, problems, terminal);
        }

        var path = terminal is null ? FilePath : FilePathFor(terminal);
        try
        {
            if (terminal is not null && WorkstationFiles.IsLink(TerminalsFolder))
            {
                throw new IOException($"{TerminalsFolder} is a junction or a link.");
            }

            var saved = File.Exists(path) ? JsonSerializer.Deserialize<WorkstationPrinters>(File.ReadAllText(path), Json) : null;
            var (usable, problems) = Usable(saved ?? new WorkstationPrinters(), installed, session);
            LogProblems(problems, path);
            return new PrinterSetupInfo(usable, false, Environment.MachineName, problems, terminal);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable: print with the dialog until someone sets the printers again.
            Log.Warning(ex, "The printers of {Owner} could not be read from {Path}", Owner(terminal), path);
            return new PrinterSetupInfo(
                new WorkstationPrinters(),
                false,
                Environment.MachineName,
                ["The saved printers could not be read. Set the printers again."],
                terminal);
        }
    }

    /// <summary>
    /// The setup with every kind of print whose printer breaks the rules of <see cref="Validate"/> left unset, and why
    /// each was left out (in words staff understand). A wristband code other than Code 128 or QR leaves the wristband
    /// printer unset too, rather than guessing the code.
    /// </summary>
    /// <param name="session">The session the printers are for, whose own printers are found by their names (<see cref="PrinterNames"/>).</param>
    internal static (WorkstationPrinters Usable, IReadOnlyList<string> Problems) Usable(
        WorkstationPrinters setup,
        IReadOnlyCollection<string> installed,
        int? session = null)
    {
        var problems = new List<string>();
        RolePrinter? Keep(
            RolePrinter? role, string what, (decimal, decimal, decimal, decimal)? stockSizes, bool band = false)
        {
            try
            {
                var printer = CheckRole(role, what, installed, stockSizes, session);
                if (band)
                {
                    CheckCode(role);
                }

                // As Windows names the printer now: a terminal's printers are named after the session they are in.
                return role is null ? null : role with { Printer = printer ?? role.Printer };
            }
            catch (BridgeException ex)
            {
                problems.Add($"The {what} is not used: {ex.Message}");
                return null;
            }
        }

        var usable = setup with
        {
            Labels = Keep(setup.Labels, "label printer", LabelSizes),
            Wristbands = Keep(setup.Wristbands, "wristband printer", BandSizes, band: true),
            Receipts = Keep(setup.Receipts, "receipt printer", null),
            Documents = Keep(setup.Documents, "document printer", null),
        };
        return (usable, problems);
    }

    private static void LogProblems(IReadOnlyList<string> problems, string source)
    {
        foreach (var problem in problems)
        {
            Log.Warning("Printer setup from {Source}: {Problem}", source, problem);
        }
    }

    /// <summary>
    /// Checks and saves the printers for everyone on this computer, or at a terminal for that terminal, and returns what
    /// was saved.
    /// </summary>
    /// <param name="installed">The printers this session can print to.</param>
    /// <param name="shown">
    /// The terminal the screen showed the printers for, when the staff app says (older ones do not): nothing is saved
    /// when the session is on another terminal now, taken up there since.
    /// </param>
    /// <exception cref="BridgeException">
    /// IT fixed the printers, the setup is not valid, the session is on another terminal now or on one HC360 cannot tell
    /// apart from another, or Windows refused the write.
    /// </exception>
    public WorkstationPrinters Save(
        WorkstationPrinters setup,
        IReadOnlyCollection<string> installed,
        DateTimeOffset now,
        ShownTerminal? shown = null)
    {
        var policy = ReadTerminalPolicy();
        var terminal = findTerminal?.Invoke(policy);
        if (shown is not null)
        {
            TerminalSession.CheckStillOn(shown.Name, terminal);
        }

        if (terminal is { NameShared: true })
        {
            throw new BridgeException("terminal_shared", Shared(terminal));
        }

        if (terminal is null ? ReadPolicy() is not null : policy?.PrintersOf(terminal) is not null)
        {
            throw new BridgeException(
                "not_allowed",
                terminal is null
                    ? "IT set the printers of this computer in the HC360 Desktop policy. Ask IT to change them."
                    : $"IT set the printers of terminal '{terminal.Name}' in the HC360 Desktop policy. Ask IT to change them.");
        }

        Validate(setup, installed, session);

        // UpdatedBy is the name the server gave the staff app when it approved the change; HC360 Desktop cannot check
        // it, so it is shown as a note, and the server's audit trail is the record of who changed the printers.
        var saved = setup with { UpdatedAt = now, UpdatedBy = WorkstationFiles.Clean(setup.UpdatedBy, 128) };
        var path = terminal is null ? FilePath : FilePathFor(terminal);
        try
        {
            if (terminal is null)
            {
                WorkstationFiles.Write(folder, path, JsonSerializer.Serialize(saved, Json));
            }
            else
            {
                WorkstationFiles.WriteInside(folder, TerminalsFolder, path, JsonSerializer.Serialize(saved, Json));
            }

            Log.Information("Printers of {Owner} saved by {User}", Owner(terminal), saved.UpdatedBy ?? "(unknown)");
            return saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error(ex, "The printers of {Owner} could not be saved to {Path}", Owner(terminal), path);
            throw new BridgeException(
                "not_saved",
                $"Windows did not let HC360 save the printers for this {(terminal is null ? "computer" : "terminal")}. Ask IT to run Install-HC360Desktop.ps1 again: it sets up the folder for every user.");
        }
    }

    /// <summary>The rules the staff app's form follows too; the first problem is reported in words staff understand.</summary>
    /// <param name="session">The session the printers are for, whose own printers are found by their names (<see cref="PrinterNames"/>).</param>
    internal static void Validate(WorkstationPrinters setup, IReadOnlyCollection<string> installed, int? session = null)
    {
        CheckRole(setup.Labels, "label printer", installed, LabelSizes, session);
        CheckRole(setup.Wristbands, "wristband printer", installed, BandSizes, session);
        CheckRole(setup.Receipts, "receipt printer", installed, stockSizes: null, session);
        CheckRole(setup.Documents, "document printer", installed, stockSizes: null, session);
        CheckCode(setup.Wristbands);
    }

    private static void CheckCode(RolePrinter? wristbands)
    {
        if (wristbands?.Code is { } code && code is not ("code128" or "qr"))
        {
            throw Invalid("Choose Code 128 or QR code for wristbands.");
        }
    }

    /// <returns>The printer as Windows names it now; null when the kind of print has none.</returns>
    private static string? CheckRole(
        RolePrinter? role,
        string what,
        IReadOnlyCollection<string> installed,
        (decimal MinWidth, decimal MaxWidth, decimal MinHeight, decimal MaxHeight)? stockSizes,
        int? session)
    {
        if (role is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(role.Printer) || role.Printer.Length > MaxNameLength || role.Printer.Any(char.IsControl))
        {
            throw Invalid($"Choose the {what}.");
        }

        var printer = PrinterNames.Resolve(role.Printer, installed, session)
            ?? throw new BridgeException(
                "printer_not_found",
                PrinterNames.Split(role.Printer) is (var brought, not null)
                    ? $"The terminal's printer '{brought}' is not connected now. Check that it is switched on and connected to the terminal."
                    : $"The printer '{role.Printer}' is not installed on this computer.");

        if (stockSizes is not { } sizes)
        {
            return printer;
        }

        if (role.Language is null || !LabelLanguages.Contains(role.Language))
        {
            throw Invalid($"Choose how HC360 prints to the {what}: ZPL, TSPL or the Windows driver.");
        }

        if (role.Language == "driver")
        {
            return printer;
        }

        if (role.Dpi is not (203 or 300))
        {
            throw Invalid($"Choose the resolution of the {what}: 203 or 300 dpi.");
        }

        if (!Within(role.WidthMm, sizes.MinWidth, sizes.MaxWidth) || !Within(role.HeightMm, sizes.MinHeight, sizes.MaxHeight))
        {
            throw Invalid($"The {what}'s labels must be {sizes.MinWidth:0} to {sizes.MaxWidth:0} mm wide and {sizes.MinHeight:0} to {sizes.MaxHeight:0} mm long.");
        }

        return printer;
    }

    private static bool Within(decimal? value, decimal min, decimal max) =>
        value is { } v && v >= min && v <= max && decimal.Round(v, 1) == v;

    private static BridgeException Invalid(string message) => new("bad_request", message);

    private static string Owner(TerminalInfo? terminal) => terminal is null ? "this computer" : $"terminal '{terminal.Name}'";

    private static string Shared(TerminalInfo terminal) =>
        terminal.IdentifiedBy == TerminalInfo.ByAccount
            ? $"The Windows account '{terminal.Name}' is signed in at another terminal too, so HC360 cannot tell the two terminals apart and shows the print dialog. Sign in to Windows with an account of its own at each terminal."
            : $"Another terminal has the name '{terminal.Name}' too, so HC360 cannot tell the two apart and shows the print dialog. Ask IT to give each terminal a name of its own.";

    /// <summary>The <c>printers</c> entry of the machine policy, when IT set one.</summary>
    private WorkstationPrinters? ReadPolicy() =>
        WorkstationFiles.ReadPolicy<WorkstationPrinters>(policyPath, "printers", Json, readItsPolicy ?? MachinePolicy.ReadIfTrusted);

    /// <summary>The <c>terminals</c> entry of the machine policy, when IT set one.</summary>
    private TerminalPolicy? ReadTerminalPolicy() =>
        WorkstationFiles.ReadPolicy<TerminalPolicy>(policyPath, "terminals", Json, readItsPolicy ?? MachinePolicy.ReadIfTrusted);
}
