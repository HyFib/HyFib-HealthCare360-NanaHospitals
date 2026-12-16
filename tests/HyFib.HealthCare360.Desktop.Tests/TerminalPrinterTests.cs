using System.IO;
using HyFib.HealthCare360.Desktop.Bridge;

namespace HyFib.HealthCare360.Desktop.Tests;

public sealed class TerminalPrinterTests : IDisposable
{
    private static readonly string[] Installed = ["EPSON TM-T82 Counter 1", "EPSON TM-T82 Counter 2", "HP LaserJet M404"];
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 4, 30, 0, TimeSpan.Zero);
    private static readonly TerminalInfo Counter1 = new("Counter 1", TerminalInfo.ByClient);
    private static readonly TerminalInfo Counter2 = new("Counter 2", TerminalInfo.ByClient);

    private readonly string _root = Path.Combine(Path.GetTempPath(), "hc360-terminals-" + Guid.NewGuid().ToString("N"));

    private static WorkstationPrinters AtCounter1() => new(
        Receipts: new RolePrinter("EPSON TM-T82 Counter 1"),
        Documents: new RolePrinter("HP LaserJet M404"),
        UpdatedBy: "Asha Rao");

    private PrinterSetupStore Store(TerminalInfo? terminal, string? policy = null, int session = 3) =>
        Store(_ => terminal, policy, session);

    private PrinterSetupStore Store(Func<TerminalPolicy?, TerminalInfo?> findTerminal, string? policy = null, int session = 3)
    {
        Directory.CreateDirectory(_root);
        var policyPath = Path.Combine(_root, "policy.json");
        if (policy is not null)
        {
            File.WriteAllText(policyPath, policy);
        }

        return new PrinterSetupStore(Path.Combine(_root, "Workstation"), policyPath, File.ReadAllBytes, findTerminal, session);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Each_terminal_keeps_printers_of_its_own()
    {
        var counter1 = Store(Counter1);

        var saved = counter1.Save(AtCounter1(), Installed, Now);

        counter1.Load(Installed).ShouldSatisfyAllConditions(
            loaded => loaded.Setup.ShouldBe(saved),
            loaded => loaded.Terminal.ShouldBe(Counter1),
            loaded => loaded.LockedByPolicy.ShouldBeFalse());
        Store(Counter2).Load(Installed).Setup.ShouldBe(new WorkstationPrinters(), "a terminal with no printers of its own shows the print dialog");
        Store(terminal: null).Load(Installed).ShouldSatisfyAllConditions(
            loaded => loaded.Setup.ShouldBe(new WorkstationPrinters(), "the computer's own printers are not changed"),
            loaded => loaded.Terminal.ShouldBeNull());
        File.Exists(counter1.FilePath).ShouldBeFalse();
        Directory.GetFiles(counter1.TerminalsFolder).ShouldBe([counter1.FilePathFor(Counter1)], "the temporary file is replaced, not left behind");
    }

    [Fact]
    public void A_terminal_never_prints_to_the_computers_printers()
    {
        Store(terminal: null).Save(AtCounter1(), Installed, Now);

        Store(Counter1).Load(Installed).Setup.ShouldBe(new WorkstationPrinters());
    }

    [Fact]
    public void Printers_it_set_for_a_terminal_lock_that_terminal_only()
    {
        const string policy = """
            {
              "printers": { "documents": { "printer": "HP LaserJet M404" } },
              "terminals": { "printers": { " counter 1 ": { "receipts": { "printer": "EPSON TM-T82 Counter 1" } } } }
            }
            """;
        var counter1 = Store(Counter1, policy);
        var counter2 = Store(Counter2, policy);

        counter1.Load(Installed).ShouldSatisfyAllConditions(
            loaded => loaded.LockedByPolicy.ShouldBeTrue(),
            loaded => loaded.Setup.ShouldBe(new WorkstationPrinters(Receipts: new RolePrinter("EPSON TM-T82 Counter 1"))));
        Should.Throw<BridgeException>(() => counter1.Save(AtCounter1(), Installed, Now)).Message.ShouldContain("terminal 'Counter 1'");
        counter2.Load(Installed).ShouldSatisfyAllConditions(
            loaded => loaded.LockedByPolicy.ShouldBeFalse("the computer's printers in the policy are not a terminal's"),
            loaded => loaded.Setup.ShouldBe(new WorkstationPrinters()));
        Should.NotThrow(() => counter2.Save(AtCounter1() with { Receipts = new RolePrinter("EPSON TM-T82 Counter 2") }, Installed, Now));
        Store(terminal: null, policy).Load(Installed).Setup.Documents.ShouldBe(new RolePrinter("HP LaserJet M404"));
        Should.Throw<BridgeException>(() => Store(terminal: null, policy).Save(AtCounter1(), Installed, Now)).Code.ShouldBe("not_allowed");
    }

    [Fact]
    public void It_may_tell_the_terminals_apart_by_windows_account()
    {
        TerminalPolicy? given = null;
        var store = Store(
            policy =>
            {
                given = policy;
                return Counter1;
            },
            """{ "terminals": { "identifyBy": "account" } }""");

        store.Load(Installed);

        given.ShouldNotBeNull().ByAccount.ShouldBeTrue();
    }

    [Fact]
    public void A_printer_the_terminal_brings_is_found_again_in_its_next_session()
    {
        Store(Counter1, session: 3).Save(
            new WorkstationPrinters(Receipts: new RolePrinter("EPSON TM-T82 (redirected 3)")),
            ["EPSON TM-T82", "EPSON TM-T82 (redirected 3)"],
            Now);

        var loaded = Store(Counter1, session: 5).Load(["EPSON TM-T82", "EPSON TM-T82 (redirected 3)", "EPSON TM-T82 (redirected 5)"]);

        loaded.Setup.Receipts.ShouldBe(new RolePrinter("EPSON TM-T82 (redirected 5)"));
    }

    [Fact]
    public void A_printer_another_session_brought_is_never_used()
    {
        Store(Counter1, session: 3).Save(
            new WorkstationPrinters(Receipts: new RolePrinter("EPSON TM-T82 (redirected 3)")),
            ["EPSON TM-T82 (redirected 3)"],
            Now);

        var loaded = Store(Counter1, session: 5).Load(["EPSON TM-T82", "EPSON TM-T82 (redirected 3)"]);

        loaded.Setup.Receipts.ShouldBeNull();
        loaded.Problems.ShouldHaveSingleItem().ShouldBe(
            "The receipt printer is not used: The terminal's printer 'EPSON TM-T82' is not connected now. Check that it is switched on and connected to the terminal.");
        Should.Throw<BridgeException>(() => Store(Counter1, session: 5).Save(
                new WorkstationPrinters(Receipts: new RolePrinter("EPSON TM-T82 (redirected 3)")),
                ["EPSON TM-T82 (redirected 3)"],
                Now))
            .Code.ShouldBe("printer_not_found");
    }

    [Fact]
    public void Printers_shown_for_another_terminal_are_not_saved()
    {
        var counter2 = Store(Counter2);

        Should.Throw<BridgeException>(() => counter2.Save(AtCounter1(), Installed, Now, new ShownTerminal("Counter 1"))).ShouldSatisfyAllConditions(
            ex => ex.Code.ShouldBe("terminal_changed"),
            ex => ex.Message.ShouldContain("terminal 'Counter 2'"));
        Should.Throw<BridgeException>(() => counter2.Save(AtCounter1(), Installed, Now, new ShownTerminal(null))).Code.ShouldBe("terminal_changed");
        Should.Throw<BridgeException>(() => Store(terminal: null).Save(AtCounter1(), Installed, Now, new ShownTerminal("Counter 2")))
            .Code.ShouldBe("terminal_changed");
        Directory.Exists(counter2.TerminalsFolder).ShouldBeFalse();

        Should.NotThrow(() => counter2.Save(AtCounter1(), Installed, Now, new ShownTerminal(" COUNTER 2 ")));
        Should.NotThrow(() => Store(terminal: null).Save(AtCounter1(), Installed, Now, new ShownTerminal(null)));
        Should.NotThrow(() => counter2.Save(AtCounter1(), Installed, Now), "an older staff app does not say which terminal it showed");
    }

    [Fact]
    public void A_terminal_name_another_session_has_too_shows_the_print_dialog()
    {
        var shared = Counter1 with { NameShared = true };
        Store(Counter1).Save(AtCounter1(), Installed, Now);

        var loaded = Store(shared).Load(Installed);

        loaded.Setup.ShouldBe(new WorkstationPrinters());
        loaded.Terminal.ShouldBe(shared);
        loaded.Problems.ShouldHaveSingleItem().ShouldContain("cannot tell the two apart");
        Should.Throw<BridgeException>(() => Store(shared).Save(AtCounter1(), Installed, Now)).Code.ShouldBe("terminal_shared");
        Store(new TerminalInfo(@"NANA\reception", TerminalInfo.ByAccount, NameShared: true)).Load(Installed)
            .Problems.ShouldHaveSingleItem().ShouldContain(@"The Windows account 'NANA\reception' is signed in at another terminal too");
    }

    [Fact]
    public void A_junction_in_place_of_the_terminals_folder_is_refused()
    {
        var store = Store(Counter1);
        var elsewhere = Path.Combine(_root, "Elsewhere");
        Directory.CreateDirectory(elsewhere);
        Directory.CreateDirectory(Path.Combine(_root, "Workstation"));
        try
        {
            // A junction needs no privilege, unlike a symbolic link: any user could put one there.
            var mklink = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{store.TerminalsFolder}\" \"{elsewhere}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using (var made = System.Diagnostics.Process.Start(mklink)!)
            {
                made.WaitForExit();
            }

            WorkstationFiles.IsLink(store.TerminalsFolder).ShouldBeTrue();

            Should.Throw<BridgeException>(() => store.Save(AtCounter1(), Installed, Now)).Code.ShouldBe("not_saved");
            Directory.GetFiles(elsewhere).ShouldBeEmpty();
            store.Load(Installed).Problems.ShouldHaveSingleItem().ShouldContain("could not be read");
        }
        finally
        {
            if (Directory.Exists(store.TerminalsFolder))
            {
                Directory.Delete(store.TerminalsFolder);
            }
        }
    }
}

public sealed class TerminalSessionTests
{
    [Fact]
    public void A_terminal_is_known_by_its_client_name_else_by_the_windows_account()
    {
        TerminalSession.Identify(false, " VCP-COUNTER1 ", @"NANA\reception1", []).ShouldBe(new TerminalInfo("VCP-COUNTER1", TerminalInfo.ByClient));
        TerminalSession.Identify(false, " \t", @"NANA\reception1", []).ShouldBe(new TerminalInfo(@"NANA\reception1", TerminalInfo.ByAccount));
        TerminalSession.Identify(false, null, " ", []).ShouldBe(new TerminalInfo("Unknown account", TerminalInfo.ByAccount));
        TerminalSession.Identify(true, "VCP-COUNTER1", @"NANA\reception1", []).ShouldBe(
            new TerminalInfo(@"NANA\reception1", TerminalInfo.ByAccount),
            "IT's policy says to tell the terminals apart by account");
    }

    [Fact]
    public void A_name_another_session_has_now_is_marked_shared()
    {
        TerminalSession.Identify(false, "VCLOUD", @"NANA\a", [new OtherSession("vcloud ", @"NANA\b")]).NameShared.ShouldBeTrue();
        TerminalSession.Identify(false, "VCP-1", @"NANA\a", [new OtherSession("VCP-2", @"NANA\a")]).NameShared.ShouldBeFalse("the client names differ");
        TerminalSession.Identify(true, "VCP-1", @"NANA\a", [new OtherSession("VCP-2", @"nana\A")]).NameShared.ShouldBeTrue();
        TerminalSession.Identify(true, "VCP-1", @"NANA\a", [new OtherSession(null, null)]).NameShared.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("\u0007", null)]
    [InlineData(" Counter\t1\n ", "Counter1")]
    public void Names_are_kept_without_control_characters_or_spaces_around_them(string? name, string? expected) =>
        TerminalSession.Clean(name).ShouldBe(expected);

    [Fact]
    public void Long_names_are_cut() =>
        TerminalSession.Clean(new string('x', 100)).ShouldBe(new string('x', TerminalSession.MaxNameLength));

    [Fact]
    public void A_terminals_file_name_cannot_reach_outside_its_folder()
    {
        var name = TerminalSession.FileName(new TerminalInfo(@"..\..\Windows\System32\Counter:1 " + new string('x', 60), TerminalInfo.ByClient));

        name.ShouldMatch("^client-[a-z0-9_-]{40}-[0-9a-f]{12}\\.json$");
        Path.GetFileName(name).ShouldBe(name);
    }

    [Fact]
    public void Terminal_names_keep_a_file_each_whatever_case_windows_gives_them()
    {
        TerminalSession.FileName(new TerminalInfo("Counter 1", TerminalInfo.ByClient))
            .ShouldBe(TerminalSession.FileName(new TerminalInfo("COUNTER 1", TerminalInfo.ByClient)));
        TerminalSession.FileName(new TerminalInfo("Counter/1", TerminalInfo.ByClient))
            .ShouldNotBe(TerminalSession.FileName(new TerminalInfo(@"Counter\1", TerminalInfo.ByClient)), "both read counter_1, but they are two names");
        TerminalSession.FileName(new TerminalInfo("Counter1", TerminalInfo.ByClient))
            .ShouldNotBe(TerminalSession.FileName(new TerminalInfo("Counter1", TerminalInfo.ByAccount)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("Counter 1", "Counter 1")]
    [InlineData("counter 1 ", "Counter 1")]
    public void The_terminal_shown_is_the_one_the_session_is_on(string? shown, string? now) =>
        Should.NotThrow(() => TerminalSession.CheckStillOn(shown, now is null ? null : new TerminalInfo(now, TerminalInfo.ByClient)));

    [Theory]
    [InlineData(null, "Counter 1")]
    [InlineData("Counter 1", null)]
    [InlineData("Counter 1", "Counter 2")]
    public void A_session_taken_up_at_another_terminal_is_on_another_terminal(string? shown, string? now) =>
        Should.Throw<BridgeException>(() => TerminalSession.CheckStillOn(shown, now is null ? null : new TerminalInfo(now, TerminalInfo.ByClient)))
            .Code.ShouldBe("terminal_changed");

    [Fact]
    public void The_policy_names_terminals_whatever_the_case_and_spaces()
    {
        var policy = new TerminalPolicy("Account", new Dictionary<string, WorkstationPrinters>
        {
            [" Counter 1 "] = new(Receipts: new RolePrinter("EPSON TM-T82 Counter 1")),
        });

        policy.ByAccount.ShouldBeTrue();
        policy.PrintersOf(new TerminalInfo("counter 1", TerminalInfo.ByClient)).ShouldNotBeNull().Receipts.ShouldNotBeNull();
        policy.PrintersOf(new TerminalInfo("Counter 2", TerminalInfo.ByClient)).ShouldBeNull();
        new TerminalPolicy().ByAccount.ShouldBeFalse();
    }
}

public sealed class PrinterNamesTests
{
    [Theory]
    [InlineData("EPSON TM-T82 (redirected 3)", "EPSON TM-T82", 3)]
    [InlineData("HP (Front desk) (redirected 12)", "HP (Front desk)", 12)]
    [InlineData("Zebra GK420t (from COUNTER-3) in session 7", "Zebra GK420t", 7)]
    [InlineData("HP LaserJet M404", "HP LaserJet M404", null)]
    [InlineData("HP (redirected)", "HP (redirected)", null)]
    [InlineData(@"\\print-srv\Ward3 Zebra", @"\\print-srv\Ward3 Zebra", null)]
    public void A_printer_a_terminal_brings_is_named_after_its_session(string printer, string name, int? session) =>
        PrinterNames.Split(printer).ShouldBe((name, session));

    [Fact]
    public void A_printer_of_the_computers_own_is_found_by_its_name()
    {
        PrinterNames.Resolve("hp laserjet m404", ["HP LaserJet M404", "HP LaserJet M404 (redirected 3)"], 3).ShouldBe("HP LaserJet M404");
        PrinterNames.Resolve("HP LaserJet M405", ["HP LaserJet M404"], 3).ShouldBeNull();
    }

    [Fact]
    public void A_printer_a_terminal_brought_is_found_among_this_sessions_printers_only()
    {
        string[] installed = ["EPSON TM-T82", "EPSON TM-T82 (redirected 3)", "EPSON TM-T82 (redirected 5)", "Zebra (from COUNTER-3) in session 5"];

        PrinterNames.Resolve("EPSON TM-T82 (redirected 3)", installed, 5).ShouldBe("EPSON TM-T82 (redirected 5)");
        PrinterNames.Resolve("Zebra (redirected 9)", installed, 5).ShouldBe("Zebra (from COUNTER-3) in session 5");
        PrinterNames.Resolve("EPSON TM-T82 (redirected 3)", installed, 4).ShouldBeNull("never the computer's own, nor another session's");
        PrinterNames.Resolve("EPSON TM-T82 (redirected 3)", installed, null).ShouldBeNull();
    }
}
