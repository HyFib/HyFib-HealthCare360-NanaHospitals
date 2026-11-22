using System.Globalization;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using HyFib.HealthCare360.Integrations.Domain;
using HyFib.HealthCare360.Integrations.Features.LabConnections;
using HyFib.HealthCare360.Integrations.Laboratory;
using HyFib.HealthCare360.Integrations.Laboratory.Astm;
using HyFib.HealthCare360.Integrations.Laboratory.Hl7;
using HyFib.HealthCare360.Integrations.Laboratory.Relay;
using HyFib.HealthCare360.Modules.Diagnostics;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Laboratory;
using HyFib.HealthCare360.Modules.Diagnostics.Domain.Quality;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabMasters;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabOrders;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabReports;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabResults;
using HyFib.HealthCare360.Modules.Diagnostics.Features.LabSamples;
using HyFib.HealthCare360.Modules.Diagnostics.Features.QualityControl;
using HyFib.HealthCare360.Modules.Diagnostics.Features.UnmatchedResults;
using HyFib.HealthCare360.Modules.Diagnostics.Services;
using HyFib.HealthCare360.Modules.Patients.Features.Patients;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Settings;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Lab analysers over the real API (INT-LAB): a serial analyser reached through an enrolled lab agent's relay, a sample
/// received in the lab queued as an order for the bidirectional analyser that runs its test, and results from the
/// gateway's own mapper reaching the LIS: auto-validated only on QC their analyser ran, held with the reasons when the
/// analyser flags them, reports them preliminary or in another unit, and kept for the lab to assign or discard, with the
/// analyser acknowledged, when they cannot go on a sample's test.
/// </summary>
public sealed class LabAnalyserTests(HospitalServer server)
{
    private const byte Enq = 0x05;
    private const byte Ack = 0x06;
    private const byte Eot = 0x04;

    /// <summary>The lab's zone, in which analysers write their times.</summary>
    private static readonly TimeZoneInfo India = TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "IST", "IST");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_lab_agent_relays_a_serial_analyser_it_is_assigned()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);

        // Lab setup knows the analyser; it is cabled to a lab PC whose agent is enrolled with a one-time code.
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            "AGENT1", "Serial chemistry analyser", "Erba", "Chem 7", LabSection.Biochemistry, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: false, Location: "Bench 3", IsActive: true, Version: null));
        var (deviceId, secret) = await EnrolLabAgentAsync(admin);
        await EnableGatewayAsync(admin);

        var listed = await admin.GetAsync<LabConnectionsDto>("/api/v1/integrations/lab/connections");
        listed.Agents.ShouldContain(a => a.Id == deviceId);
        await admin.PutAsync("/api/v1/integrations/lab/connections/AGENT1", new SaveLabConnectionRequest(
            "Serial", true, null, null, null, null, null, deviceId, new LabSerialPortDto("COM3", 9600, 8, "None", "One", "None", true, true), listed.ListVersion));

        // The agent's heartbeat gives it the analyser and its port settings.
        var agent = AgentClient(deviceId, secret);
        var assignments = await agent.PostAsync<LabAgentAssignments>(LabAgentProtocol.HeartbeatPath,
            new LabAgentHeartbeatRequest("1.0.0", [new LabAgentPortReport("AGENT1", true, null)]));
        var assignment = assignments.Instruments.ShouldHaveSingleItem();
        assignment.Code.ShouldBe("AGENT1");
        assignment.Port.PortName.ShouldBe("COM3");

        // The relay carries the analyser's bytes to the protocol session on the server, which answers them.
        using var socket = await ConnectRelayAsync(deviceId, secret, "AGENT1");
        socket.SubProtocol.ShouldBe(LabAgentProtocol.Subprotocol);
        await socket.SendAsync(new[] { Enq }, WebSocketMessageType.Binary, endOfMessage: true, Ct);
        var reply = new byte[1];
        var received = await ReceiveAsync(socket, reply);
        received.MessageType.ShouldBe(WebSocketMessageType.Binary);
        reply[0].ShouldBe(Ack, "the server's ASTM session acknowledges the analyser's bid");

        var connection = (await admin.GetAsync<LabConnectionsDto>("/api/v1/integrations/lab/connections")).Connections.Single(c => c.Code == "AGENT1");
        connection.Transport.ShouldBe("Serial");
        connection.InLabSetup.ShouldBeTrue();
        connection.Status.ShouldNotBeNull().State.ShouldBe("connected");
        (await admin.GetAsync<LabConnectionsDto>("/api/v1/integrations/lab/connections")).Agents.Single(a => a.Id == deviceId).Online.ShouldBeTrue();

        await socket.SendAsync(new[] { Eot }, WebSocketMessageType.Binary, endOfMessage: true, Ct);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "agent stopping", Ct);
    }

    [Fact]
    public async Task Only_an_enrolled_lab_agent_may_relay_and_only_its_own_analysers()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (deviceId, secret) = await EnrolLabAgentAsync(admin);
        await EnableGatewayAsync(admin);

        using (var wrongKey = await AgentClient(deviceId, "not-the-secret").SendRawAsync(HttpMethod.Post, LabAgentProtocol.HeartbeatPath, new LabAgentHeartbeatRequest("1.0.0", [])))
        {
            wrongKey.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        // The agent is enrolled, but no analyser is assigned to it: the relay is refused before any WebSocket opens.
        var refused = await Should.ThrowAsync<Exception>(() => ConnectRelayAsync(deviceId, secret, "EM360"));
        refused.Message.ShouldContain("404");

        var assignments = await AgentClient(deviceId, secret).PostAsync<LabAgentAssignments>(LabAgentProtocol.HeartbeatPath, new LabAgentHeartbeatRequest("1.0.0", null));
        assignments.Instruments.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_revoked_agent_a_desktop_or_another_agent_may_not_relay_an_analyser()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var code = "RLY" + Letters(6).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            code, "Serial analyser " + code, "Erba", "Chem 7", LabSection.Biochemistry, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: false, Location: null, IsActive: true, Version: null));
        var (assigned, assignedSecret) = await EnrolLabAgentAsync(admin);
        var (other, otherSecret) = await EnrolLabAgentAsync(admin);
        var (desktop, desktopSecret) = await EnrolDeviceAsync(admin, DeviceKind.Workstation);
        await EnableGatewayAsync(admin);
        var version = (await admin.GetAsync<LabConnectionsDto>("/api/v1/integrations/lab/connections")).ListVersion;
        await admin.PutAsync($"/api/v1/integrations/lab/connections/{code}", new SaveLabConnectionRequest(
            "Serial", true, null, null, null, null, null, assigned,
            new LabSerialPortDto("COM4", 9600, 8, "None", "One", "None", true, true), version));

        // Another lab agent is refused the analyser, and an HC360 Desktop's credential is no lab agent's.
        (await RefusedRelayAsync(other, otherSecret, code)).ShouldContain("404");
        (await RefusedRelayAsync(desktop, desktopSecret, code)).ShouldContain("401");

        // A relay replaced by a newer one is told why before it is closed.
        // The server takes a relay on only after accepting its socket, so the second waits until the first is relaying.
        using var first = await ConnectRelayAsync(assigned, assignedSecret, code);
        await WaitUntilRelayingAsync(admin, code);
        using var second = await ConnectRelayAsync(assigned, assignedSecret, code);
        var closed = await ReceiveAsync(first, new byte[16]);
        closed.MessageType.ShouldBe(WebSocketMessageType.Close);
        first.CloseStatusDescription.ShouldBe(RelayLease.Replaced);
        await first.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "agent replaced", Ct);
        await second.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "agent stopping", Ct);

        // Once revoked, the agent may not relay any more.
        await admin.PostAsync($"/api/v1/admin/devices/{assigned}/revoke");
        (await RefusedRelayAsync(assigned, assignedSecret, code)).ShouldContain("401");
    }

    [Fact]
    public async Task A_lab_agent_credential_does_not_count_as_an_enrolled_workstation()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var (agentId, agentSecret) = await EnrolLabAgentAsync(admin);
        var (workstationId, workstationSecret) = await EnrolDeviceAsync(admin, DeviceKind.Workstation);
        var anonymous = server.Anonymous(ownAddress: true);

        // The desktop heartbeat is for HC360 Desktop only.
        using (var agent = await anonymous.SendRawAsync(HttpMethod.Post, "/api/v1/devices/heartbeat",
                   new DeviceHeartbeatRequest(agentId, agentSecret, "1.0.0", null, null)))
        {
            agent.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        }

        using (var workstation = await anonymous.SendRawAsync(HttpMethod.Post, "/api/v1/devices/heartbeat",
                   new DeviceHeartbeatRequest(workstationId, workstationSecret, "1.0.0", null, null)))
        {
            workstation.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        // Signing in with the agent's id and secret is a sign-in from no enrolled device: the session is bound to none,
        // so the agent's credential cannot satisfy the roles that may sign in only at an enrolled workstation.
        var fromAgent = await server.SignInFromDeviceAsync(HospitalServer.Users.Lab, agentId, agentSecret);
        (await CurrentSessionAsync(fromAgent)).DeviceName.ShouldBeNull();
        var fromWorkstation = await server.SignInFromDeviceAsync(
            HospitalServer.Users.Lab, workstationId, workstationSecret);
        (await CurrentSessionAsync(fromWorkstation)).DeviceName.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_received_sample_is_queued_for_the_bidirectional_analyser_that_runs_its_test()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);

        // Diagnostics asked, in the receipt's own transaction, for the chemistry analyser (bidirectional, on the
        // biochemistry bench) to be sent the order; the haematology analyser is not told, nor the unidirectional one.
        var requested = (await OutboxRequestsAsync()).Single(r => r.SampleBarcode == tube.Barcode);
        requested.Action.ShouldBe(InstrumentOrderAction.New);
        requested.Analysers.Select(a => a.InstrumentCode).ShouldBe(["EM360"]);

        // The outbox hands it to the lab gateway's queue, where it waits until the analyser is connected.
        var queued = await WaitForQueuedOrderAsync(tube.Barcode);
        queued.InstrumentCode.ShouldBe("EM360");
        queued.Status.ShouldBe(LabOrderDownloadStatus.Pending);
        queued.Action.ShouldBe(InstrumentOrderAction.New);
    }

    [Fact]
    public async Task A_result_from_the_training_analyser_is_open_until_it_is_entered_again_from_a_real_measurement()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await Em360RanGlucoseQcTodayAsync(lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        await EnableGatewayAsync(admin);
        const string connections = "/api/v1/integrations/lab/connections";
        var version = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
        await admin.PutAsync($"{connections}/EM360", new SaveLabConnectionRequest("Simulator", true, null, null, null, null, null, null, null, version));
        try
        {
            var channel = (await admin.GetAsync<TrainingSampleDto>($"{connections}/EM360/training/samples/{tube.Barcode}")).Channels.ShouldHaveSingleItem();
            (await admin.PostAsync<TrainingResultsOutcome>($"{connections}/EM360/training/results",
                new TrainingResultsRequest(tube.Barcode, [new TrainingResult(channel, "96", "mg/dL")]))).Accepted.ShouldBeTrue();

            // The result came from no analyser: open, by the sample's barcode, on its order.
            var open = (await SimulatorRecords.OpenAsync(admin, "lab-results")).Single(r => r.Reference == tube.Barcode);
            open.Entity.ShouldBe("LabOrder");

            // The analyser's result was verified on its own rules: a pathologist reopens it, and it is entered again from a
            // real measurement. It is the lab's result then, no longer the training analyser's.
            var sheet = await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");
            var resultId = sheet.Lines.Single().ResultId;
            var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
            using (var reopened = await pathologist.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/results/{resultId}/reopen",
                       new ReopenResultRequest("Typed into the training analyser: to be measured again.")))
            {
                reopened.IsSuccessStatusCode.ShouldBeTrue(await reopened.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }

            await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results",
                new EnterResultsRequest([new ResultEntry(resultId, "98", "Measured again on the laboratory's own analyser.", null, null, null)]));
            (await SimulatorRecords.OpenAsync(admin, "lab-results")).ShouldNotContain(r => r.Reference == tube.Barcode);
        }
        finally
        {
            var current = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
            using var removed = await admin.SendRawAsync(HttpMethod.Delete, $"{connections}/EM360?version={current}");
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task A_result_from_the_training_analyser_for_no_known_sample_is_open_until_it_is_discarded()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await EnableGatewayAsync(admin);
        const string connections = "/api/v1/integrations/lab/connections";
        var version = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
        await admin.PutAsync($"{connections}/EM360", new SaveLabConnectionRequest("Simulator", true, null, null, null, null, null, null, null, version));
        try
        {
            var unknown = "9" + Digits(8);
            (await admin.PostAsync<TrainingResultsOutcome>($"{connections}/EM360/training/results",
                new TrainingResultsRequest(unknown, [new TrainingResult("GLU", "97", "mg/dL")]))).Accepted.ShouldBeTrue();

            // Kept aside for a person to place, and open while it waits.
            var kept = (await UnmatchedAsync(lab, unknown)).ShouldHaveSingleItem();
            var open = (await SimulatorRecords.OpenAsync(admin, "lab-results")).Single(r => r.Reference == unknown);
            (open.Entity, open.EntityId).ShouldBe(("UnmatchedLabResult", kept.Id));

            using (var discarded = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/discard",
                       new DiscardUnmatchedResultRequest("Typed into the training analyser: no sample was measured.")))
            {
                discarded.StatusCode.ShouldBe(HttpStatusCode.NoContent, await discarded.Content.ReadAsStringAsync(Ct));
            }

            (await SimulatorRecords.OpenAsync(admin, "lab-results")).ShouldNotContain(r => r.Reference == unknown);
        }
        finally
        {
            var current = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
            using var removed = await admin.SendRawAsync(HttpMethod.Delete, $"{connections}/EM360?version={current}");
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task A_released_result_from_the_training_analyser_is_open_until_the_report_is_amended_from_a_real_measurement()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        await EnableGatewayAsync(admin);
        const string connections = "/api/v1/integrations/lab/connections";
        var version = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
        await admin.PutAsync($"{connections}/EM360", new SaveLabConnectionRequest("Simulator", true, null, null, null, null, null, null, null, version));
        try
        {
            var channel = (await admin.GetAsync<TrainingSampleDto>($"{connections}/EM360/training/samples/{tube.Barcode}")).Channels.ShouldHaveSingleItem();
            (await admin.PostAsync<TrainingResultsOutcome>($"{connections}/EM360/training/results",
                new TrainingResultsRequest(tube.Barcode, [new TrainingResult(channel, "96", "mg/dL")]))).Accepted.ShouldBeTrue();

            // Released as the analyser's value, before anyone knew it came from no analyser: open.
            var sheet = await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");
            var stored = sheet.Lines.Single();
            var resultId = stored.ResultId;
            (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify",
                new VerifyResultsRequest([stored.AsSeen()], null, null, Release: true))).ReleasedItemIds.ShouldNotBeEmpty();
            (await SimulatorRecords.OpenAsync(admin, "lab-results")).ShouldContain(r => r.Reference == tube.Barcode);

            // The report amended with a real measurement: the result keeps the analyser's code, but no longer its value.
            var reportId = (await lab.GetAsync<LabOrderDetail>($"/api/v1/lab/orders/{sheet.LabOrderId}")).ReportId.ShouldNotBeNull();
            using (var amended = await pathologist.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/reports/{reportId}/amend",
                       new AmendReportRequest("Typed into the training analyser: measured again on the laboratory's own analyser.",
                           [new AmendmentChange(resultId, "98", null, null, null)], null)))
            {
                amended.StatusCode.ShouldBe(HttpStatusCode.NoContent, await amended.Content.ReadAsStringAsync(Ct));
            }

            (await SimulatorRecords.OpenAsync(admin, "lab-results")).ShouldNotContain(r => r.Reference == tube.Barcode);
        }
        finally
        {
            var current = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
            using var removed = await admin.SendRawAsync(HttpMethod.Delete, $"{connections}/EM360?version={current}");
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task Results_sent_from_the_training_analyser_reach_the_sample_as_that_analysers()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        await EnableGatewayAsync(admin);
        const string connections = "/api/v1/integrations/lab/connections";
        var version = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
        await admin.PutAsync($"{connections}/EM360", new SaveLabConnectionRequest("Simulator", true, null, null, null, null, null, null, null, version));
        try
        {
            // The training analyser lists the sample's tests it runs, by its own channel codes.
            var sample = await admin.GetAsync<TrainingSampleDto>($"{connections}/EM360/training/samples/{tube.Barcode}");
            sample.SampleBarcode.ShouldBe(tube.Barcode);
            var channel = sample.Channels.ShouldHaveSingleItem();

            // The results go through the analyser's own message and the same path as a real analyser's.
            var outcome = await admin.PostAsync<TrainingResultsOutcome>($"{connections}/EM360/training/results",
                new TrainingResultsRequest(tube.Barcode, [new TrainingResult(channel, "96", "mg/dL")]));
            outcome.Accepted.ShouldBeTrue(outcome.Message);
            outcome.RawMessage.ShouldContain(tube.Barcode);

            var sheet = await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");
            var line = sheet.Lines.ShouldHaveSingleItem();
            (line.Value, line.InstrumentCode).ShouldBe(("96", "EM360"));

            // Only a training analyser takes results from the screen.
            using var refused = await admin.SendRawAsync(HttpMethod.Post, $"{connections}/XN550/training/results",
                new TrainingResultsRequest(tube.Barcode, [new TrainingResult(channel, "96", null)]));
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            using var unsafeValue = await admin.SendRawAsync(HttpMethod.Post, $"{connections}/EM360/training/results",
                new TrainingResultsRequest(tube.Barcode, [new TrainingResult(channel, "9|6", null)]));
            unsafeValue.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
        finally
        {
            var current = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
            using var removed = await admin.SendRawAsync(HttpMethod.Delete, $"{connections}/EM360?version={current}");
            removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task On_a_live_server_no_results_are_typed_in_as_an_analysers()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        await EnableGatewayAsync(admin);
        const string connections = "/api/v1/integrations/lab/connections";
        try
        {
            // On the hospital's live server an analyser cannot be made the training analyser...
            using (server.AsLiveServer())
            {
                var version = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
                using var refused = await admin.SendRawAsync(HttpMethod.Put, $"{connections}/EM360",
                    new SaveLabConnectionRequest("Simulator", true, null, null, null, null, null, null, null, version));
                refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.training_server");
            }

            // ...and one made on a training server takes no results from the screen once the server is live.
            var current = (await admin.GetAsync<LabConnectionsDto>(connections)).ListVersion;
            await admin.PutAsync($"{connections}/EM360", new SaveLabConnectionRequest("Simulator", true, null, null, null, null, null, null, null, current));
            var channel = (await admin.GetAsync<TrainingSampleDto>($"{connections}/EM360/training/samples/{tube.Barcode}")).Channels.ShouldHaveSingleItem();
            using (server.AsLiveServer())
            {
                using var sample = await admin.SendRawAsync(HttpMethod.Get, $"{connections}/EM360/training/samples/{tube.Barcode}");
                sample.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                using var results = await admin.SendRawAsync(HttpMethod.Post, $"{connections}/EM360/training/results",
                    new TrainingResultsRequest(tube.Barcode, [new TrainingResult(channel, "96", "mg/dL")]));
                results.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                (await results.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.training_server");
            }

            var line = (await lab.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results")).Lines.ShouldHaveSingleItem();
            (line.Value, line.InstrumentCode).ShouldBe((null, null));
        }
        finally
        {
            var list = await admin.GetAsync<LabConnectionsDto>(connections);
            if (list.Connections.Any(c => c.Code == "EM360"))
            {
                using var removed = await admin.SendRawAsync(HttpMethod.Delete, $"{connections}/EM360?version={list.ListVersion}");
                removed.StatusCode.ShouldBe(HttpStatusCode.NoContent);
            }
        }
    }

    /// <summary>
    /// Nana Hospitals uses no barcodes: the technician writes the tube's 10-digit number on it and types it on the analyser,
    /// whose results come back under it. They go on the tube with exactly that number, and on no other.
    /// </summary>
    [Fact]
    public async Task A_tube_number_typed_on_the_analyser_finds_its_tube_by_the_exact_ten_digits()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);

        tube.Barcode.ShouldMatch(@"^[1-9][0-9]{9}$", "every tube number has 10 digits and no leading zero");
        DammCheckDigit.Verifies(tube.Barcode).ShouldBeTrue("the last digit is the check digit of the nine before it");

        // A digit dropped, or a zero put in front, as a technician might type it: no tube has that number.
        var dropped = tube.Barcode[..9];
        var padded = "0" + tube.Barcode;
        (await AnalyserSendsAsync("EM360", $"O|1|{dropped}||^^^GLU|R", "R|1|^^^GLU|93|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await AnalyserSendsAsync("EM360", $"O|1|{padded}||^^^GLU|R", "R|1|^^^GLU|94|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBeNull();
        (await UnmatchedAsync(lab, dropped)).ShouldContain(u => u.Reason == UnmatchedResultReason.UnknownSample && u.Value == "93");
        (await UnmatchedAsync(lab, padded)).ShouldContain(u => u.Reason == UnmatchedResultReason.UnknownSample && u.Value == "94");

        // Typed right, the result goes on the tube.
        (await AnalyserSendsAsync("EM360", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBe("92");
    }

    /// <summary>
    /// L1: tubes for patients A and B are drawn minutes apart and collected. A's tube is run, but its number is typed on
    /// the analyser with one digit wrong, then with two neighbouring digits swapped. Neither is a tube number, because the
    /// last digit is a check digit: the results are kept for the lab with the reason, the analyser is acknowledged, and
    /// neither A's tube nor B's is changed or received. Asked for the order of that number, HC360 sends none, so the
    /// analyser shows no patient; the lab screens refuse it with the same words. Typed right, the result goes on A's tube.
    /// </summary>
    [Fact]
    public async Task A_tube_number_typed_on_the_analyser_with_one_digit_wrong_is_kept_and_the_neighbouring_tube_is_untouched()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var a = await SampleAsync(admin, lab, "LAB-FBS", receive: false);
        var b = await SampleAsync(admin, lab, "LAB-FBS", receive: false);

        // One wrong digit: the ninth, as typing B's running number with A's check digit would be when the two differ only there.
        var ninth = a.Barcode[..8] == b.Barcode[..8] && a.Barcode[8] != b.Barcode[8] ? b.Barcode[8] : (char)('0' + ((a.Barcode[8] - '0' + 1) % 10));
        var wrongDigit = a.Barcode[..8] + ninth + a.Barcode[9];
        var place = Enumerable.Range(0, 9).Last(i => a.Barcode[i] != a.Barcode[i + 1]);
        var swapped = a.Barcode[..place] + a.Barcode[place + 1] + a.Barcode[place] + a.Barcode[(place + 2)..];
        foreach (var (typed, value) in new[] { (wrongDigit, "88"), (swapped, "89") })
        {
            typed.ShouldNotBe(b.Barcode);
            TubeNumbers.IsMistyped(typed).ShouldBeTrue(typed);

            (await AnalyserSendsAsync("EM360", $"O|1|{typed}||^^^GLU|R", $"R|1|^^^GLU|{value}|mg/dL||N||F")).ShouldNotBeNull().Accepted
                .ShouldBeTrue("acknowledged, so the analyser moves on");
            var kept = (await UnmatchedAsync(lab, typed)).ShouldHaveSingleItem();
            (kept.Reason, kept.Value, kept.SampleId, kept.PatientId).ShouldBe((UnmatchedResultReason.MistypedTubeNumber, value, null, null));
            kept.Detail.ShouldBe(TubeNumbers.MistypedByAnalyser("EM360", typed));
        }

        foreach (var tube in new[] { a, b })
        {
            var sheet = await SheetAsync(lab, tube);
            sheet.SampleStatus.ShouldBe(SampleStatus.Collected, "no tube is received for results typed under another number");
            sheet.Lines.ShouldAllBe(line => line.Value == null);
        }

        // The analyser asks for the order of the number typed: none, and no patient's name. B's own number still has B's.
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var sink = scope.ServiceProvider.GetRequiredService<IInstrumentResultSink>();
            (await sink.GetOrderForSampleAsync("EM360", wrongDigit, Ct)).ShouldBeNull();
            (await sink.GetOrderForSampleAsync("EM360", b.Barcode, Ct)).ShouldNotBeNull().SampleBarcode.ShouldBe(b.Barcode);
        }

        // Typed at the lab counter or in a lab screen, the number is refused with why.
        using (var lookedUp = await lab.SendRawAsync(HttpMethod.Get, $"/api/v1/lab/samples/by-barcode/{wrongDigit}"))
        {
            lookedUp.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            var problem = JsonNode.Parse(await lookedUp.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull();
            problem["code"]!.GetValue<string>().ShouldBe(TubeNumbers.MistypedCode);
            problem["detail"]!.GetValue<string>().ShouldBe(TubeNumbers.MistypedMessage(wrongDigit));
        }

        var refused = (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([wrongDigit]))).ShouldHaveSingleItem();
        (refused.Received, refused.SampleId, refused.Message).ShouldBe((false, null, TubeNumbers.MistypedMessage(wrongDigit)));
        (await lab.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={wrongDigit}&status=Collected")).Items.ShouldBeEmpty();

        // Typed right, the result goes on A's tube, which is received; B's is still untouched.
        (await AnalyserSendsAsync("EM360", $"O|1|{a.Barcode}||^^^GLU|R", "R|1|^^^GLU|88|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var stored = await SheetAsync(lab, a);
        stored.SampleStatus.ShouldNotBe(SampleStatus.Collected);
        stored.Lines.ShouldHaveSingleItem().Value.ShouldBe("88");
        (await SheetAsync(lab, b)).Lines.ShouldAllBe(line => line.Value == null);
    }

    /// <summary>
    /// A database from before the check digit keeps the tubes it numbered without one, and finds them by their exact number
    /// during the grace period after the switch: only a tube made before tube numbers gained their check digit is found by
    /// a number that does not check. Its result is never auto-validated, whatever the settings and QC: the pathologist is
    /// told to check the patient's name, and a bulk verification leaves it for the tube's own result sheet.
    /// </summary>
    [Fact]
    public async Task A_tube_numbered_before_the_check_digit_is_found_by_its_exact_number_and_its_result_is_never_auto_validated()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await Em360RanGlucoseQcTodayAsync(lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        var old = await MakeOldTubeAsync(tube, since);
        try
        {
            // The worklist's search finds it by that number too: the number is a condition in the search's own query, not a
            // query of every facility's tubes inside it, which answered 500.
            (await lab.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={old}")).Items.ShouldHaveSingleItem().SampleId.ShouldBe(tube.Id);
            (await AnalyserSendsAsync("EM360", $"O|1|{old}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
            var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
            line.Value.ShouldBe("91");
            (line.Status, line.AutoValidated).ShouldBe((LabResultStatus.Entered, false), "QC passed today and the value is normal, yet it waits for a person");
            line.HeldReasons.ShouldBe([TubeNumbers.NoCheckDigitNotice], "the pathologist is told to check the label");
            line.TubeNumberNotice.ShouldBeTrue();
            (await lab.GetAsync<SampleLookup>($"/api/v1/lab/samples/by-barcode/{old}")).Id.ShouldBe(tube.Id);
            (await UnmatchedAsync(lab, old)).ShouldBeEmpty();

            // A bulk verification does not show the notice, so it verifies nothing (L5: such a result is never normal enough
            // for it), and neither does a verification that does not acknowledge it; the tube's own sheet acknowledges it.
            var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
            using (var bulk = await pathologist.SendRawAsync(HttpMethod.Post, "/api/v1/lab/results/verify",
                       new VerifyResultsRequest([line.AsSeen()], null, null, Release: false, Bulk: true)))
            {
                bulk.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                JsonNode.Parse(await bulk.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull()["code"]!.GetValue<string>().ShouldBe("lab.bulk_not_normal");
            }

            using (var unacknowledged = await pathologist.SendRawAsync(HttpMethod.Post, "/api/v1/lab/results/verify", new VerifyResultsRequest([line.AsSeen()], null, null, Release: false)))
            {
                unacknowledged.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                JsonNode.Parse(await unacknowledged.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull()["code"]!.GetValue<string>().ShouldBe("lab.tube_number_notice");
            }

            (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Status.ShouldBe(LabResultStatus.Entered, "the refused verifications changed nothing");
            // The acknowledgement is per result: an empty list, or the id of another result, acknowledges nothing.
            foreach (var wrong in new List<Guid>[] { [], [Guid.CreateVersion7()] })
            {
                using var refusedAck = await pathologist.SendRawAsync(HttpMethod.Post, "/api/v1/lab/results/verify",
                    new VerifyResultsRequest([line.AsSeen()], null, null, Release: false, AcknowledgedTubeNumberNoticeIds: wrong));
                refusedAck.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            }

            // A value typed in again does not settle the doubt about the tube: the notice stays, and the line still needs it.
            var typed = (await lab.PostAsync<List<ResultSheetLine>>("/api/v1/lab/results",
                new EnterResultsRequest([new ResultEntry(line.ResultId, "93", null, null, null, null)]))).ShouldHaveSingleItem();
            (typed.Value, typed.TubeNumberNotice).ShouldBe(("93", true));
            typed.HeldReasons.ShouldBe([TubeNumbers.NoCheckDigitNotice]);

            (await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify",
                new VerifyResultsRequest([typed.AsSeen()], null, null, Release: false, AcknowledgedTubeNumberNoticeIds: [line.ResultId]))).Verified.ShouldBe(1);
        }
        finally
        {
            await RestoreTubeSwitchAsync();
        }
    }

    /// <summary>
    /// Once the grace period is over, an old tube's exact number finds nothing: by-barcode answers that it is a tube from
    /// before check digits (not that a digit was typed wrong), the analyser's result is kept for the lab, the analyser's
    /// host query gets no order, and receipt says the same. The tube is still found by its order on the worklist.
    /// </summary>
    [Fact]
    public async Task After_the_grace_period_the_exact_number_of_an_old_tube_finds_nothing_and_the_tube_is_found_by_its_order()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var old = await MakeOldTubeAsync(tube, DateTimeOffset.UtcNow.AddDays(-4));
        try
        {
            using (var lookedUp = await lab.SendRawAsync(HttpMethod.Get, $"/api/v1/lab/samples/by-barcode/{old}"))
            {
                lookedUp.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
                var problem = JsonNode.Parse(await lookedUp.Content.ReadAsStringAsync(Ct)).ShouldNotBeNull();
                problem["code"]!.GetValue<string>().ShouldBe(TubeNumbers.BeforeCheckDigitCode);
                problem["detail"]!.GetValue<string>().ShouldBe(TubeNumbers.BeforeCheckDigitMessage(old));
            }

            (await AnalyserSendsAsync("EM360", $"O|1|{old}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
            var kept = (await UnmatchedAsync(lab, old)).ShouldHaveSingleItem();
            (kept.Reason, kept.SampleId).ShouldBe((UnmatchedResultReason.MistypedTubeNumber, null));
            kept.Detail.ShouldBe(TubeNumbers.BeforeCheckDigitByAnalyser("EM360", old));
            (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBeNull();

            await using (var scope = server.Services.CreateAsyncScope())
            {
                var sink = scope.ServiceProvider.GetRequiredService<IInstrumentResultSink>();
                (await sink.GetOrderForSampleAsync("EM360", old, Ct)).ShouldBeNull();
            }

            var refused = (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([old]))).ShouldHaveSingleItem();
            (refused.Received, refused.Message).ShouldBe((false, TubeNumbers.BeforeCheckDigitMessage(old)));

            var accession = (await SheetAsync(lab, tube)).AccessionNumber;
            (await lab.GetAsync<PagedResult<WorklistItem>>($"/api/v1/lab/worklist?search={accession}")).Items.ShouldContain(i => i.SampleId == tube.Id);
        }
        finally
        {
            await RestoreTubeSwitchAsync();
        }
    }

    /// <summary>
    /// A number that checks but is one slip from an old tube's, which is still in the lab during the grace period, is
    /// doubtful: the analyser may have been given the old tube's number typed wrong. Its result is held with a notice
    /// (never auto-validated); a tube with no old tube near it still auto-validates.
    /// </summary>
    [Fact]
    public async Task A_result_for_a_new_tube_one_slip_from_an_old_tube_in_the_lab_is_not_auto_validated_and_carries_a_notice()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await Em360RanGlucoseQcTodayAsync(lab);
        var oldTube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var near = await ReceivedFastingSugarSampleAsync(admin, lab);
        var apart = await ReceivedFastingSugarSampleAsync(admin, lab);
        var oldNumber = TubeNumbers.Slips(near.Barcode).First(slip => !DammCheckDigit.Verifies(slip));
        var since = DateTimeOffset.UtcNow.AddDays(-1);
        await MakeOldTubeAsync(oldTube, since, oldNumber);
        try
        {
            (await AnalyserSendsAsync("EM360", $"O|1|{near.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
            (await AnalyserSendsAsync("EM360", $"O|1|{apart.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

            var held = (await SheetAsync(lab, near)).Lines.ShouldHaveSingleItem();
            (held.Status, held.AutoValidated, held.TubeNumberNotice).ShouldBe((LabResultStatus.Entered, false, true));
            held.HeldReasons.ShouldBe([TubeNumbers.NearOldTubeNotice]);
            var trusted = (await SheetAsync(lab, apart)).Lines.ShouldHaveSingleItem();
            (trusted.Status, trusted.AutoValidated).ShouldBe((LabResultStatus.Verified, true), "no old tube is one slip from this number");
        }
        finally
        {
            await RestoreTubeSwitchAsync();
        }
    }

    /// <summary>
    /// The reverse slip is not bound by the grace period: an old tube still in the lab cannot be found by its own number any
    /// more, so its number typed with a slip that checks must not auto-validate onto the new tube it lands on.
    /// </summary>
    [Fact]
    public async Task After_the_grace_period_a_result_for_a_new_tube_one_slip_from_an_old_tube_in_the_lab_is_still_held_with_a_notice()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await Em360RanGlucoseQcTodayAsync(lab);
        var oldTube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var near = await ReceivedFastingSugarSampleAsync(admin, lab);
        var oldNumber = TubeNumbers.Slips(near.Barcode).First(slip => !DammCheckDigit.Verifies(slip));
        await MakeOldTubeAsync(oldTube, DateTimeOffset.UtcNow.AddDays(-10), oldNumber);
        try
        {
            (await AnalyserSendsAsync("EM360", $"O|1|{near.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

            var held = (await SheetAsync(lab, near)).Lines.ShouldHaveSingleItem();
            (held.Status, held.AutoValidated, held.TubeNumberNotice).ShouldBe((LabResultStatus.Entered, false, true));
            held.HeldReasons.ShouldBe([TubeNumbers.NearOldTubeNotice]);
        }
        finally
        {
            await RestoreTubeSwitchAsync();
        }
    }

    /// <summary>One bad value of the grace period (text, a decimal, a huge number) stops no look-up of a tube.</summary>
    [Fact]
    public async Task A_malformed_grace_period_setting_stops_no_tube_look_up()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var old = await MakeOldTubeAsync(tube, DateTimeOffset.UtcNow.AddDays(-1));
        try
        {
            await using var scope = server.Services.CreateAsyncScope();
            var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
            await settings.SetAsync(TubeNumbers.LegacyGraceDaysSetting, "3 days", cancellationToken: Ct);
            (await lab.GetAsync<SampleLookup>($"/api/v1/lab/samples/by-barcode/{old}")).Id.ShouldBe(tube.Id, "read as the default 3 days");
            (await lab.GetAsync<PagedResult<WorklistItem>>("/api/v1/lab/worklist?search=NOBODY-AT-ALL")).Items.ShouldBeEmpty();

            await settings.SetAsync(TubeNumbers.LegacyGraceDaysSetting, 3.5, cancellationToken: Ct);
            (await lab.GetAsync<SampleLookup>($"/api/v1/lab/samples/by-barcode/{old}")).Id.ShouldBe(tube.Id);

            await settings.SetAsync(TubeNumbers.LegacyGraceDaysSetting, int.MaxValue, cancellationToken: Ct);
            (await lab.GetAsync<SampleLookup>($"/api/v1/lab/samples/by-barcode/{old}")).Id.ShouldBe(tube.Id, "at most 30 days");
        }
        finally
        {
            await RestoreTubeSwitchAsync();
        }
    }

    /// <summary>
    /// Makes <paramref name="tube"/> a tube from before the check digit: a number of the old series (no check digit, and
    /// nowhere near the new tubes' numbers unless <paramref name="number"/> says), made three days before
    /// <paramref name="since"/>, the moment tube numbers gained their check digit. Returns the number.
    /// </summary>
    private async Task<string> MakeOldTubeAsync(CreatedSample tube, DateTimeOffset since, string? number = null)
    {
        var old = number;
        while (old is null || DammCheckDigit.Verifies(old))
        {
            old = "95" + Digits(8);
        }

        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.SetAsync<DateTimeOffset?>(TubeNumbers.CheckDigitSinceSetting, since, cancellationToken: Ct);
        await settings.RemoveAsync(TubeNumbers.LegacyGraceDaysSetting, null, Ct);
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        (await db.Set<LabSample>().IgnoreQueryFilters().Where(s => s.Id == tube.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Barcode, old).SetProperty(x => x.CreatedAt, since.AddDays(-3)), Ct))
            .ShouldBe(1);
        return old;
    }

    /// <summary>The tests' database numbers every tube with a check digit: no switch is recorded, and the grace period is the default.</summary>
    private async Task RestoreTubeSwitchAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
        await settings.RemoveAsync(TubeNumbers.CheckDigitSinceSetting, null, Ct);
        await settings.RemoveAsync(TubeNumbers.LegacyGraceDaysSetting, null, Ct);
    }

    /// <summary>
    /// The Yumizen H500 sends every parameter of a CBC with differential under its own code (H500-1, H500-2, N6): each goes
    /// on its own test of the CBC, the differential in per cent too (NEU%, not NEUT%), and nothing is left over. Its units
    /// written HORIBA's way (1E03/mm3, µm3) are the tests' units.
    /// </summary>
    [Fact]
    public async Task A_yumizen_h500_cbc_with_differential_fills_every_test_of_the_cbc()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var h500 = "H5" + Letters(6).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            h500, "Yumizen H500", "HORIBA", "Yumizen H500", LabSection.Hematology, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: false, Location: null, IsActive: true, Version: null));
        var tube = await ReceivedSampleAsync(admin, lab, "LAB-CBC");
        (string Test, string Code, string Value, string Unit)[] sent =
        [
            ("HB", "HGB", "13.9", "g/dL"), ("TLC", "WBC", "9.45", "1E03/mm3"), ("NEUT", "NEU%", "62", "%"), ("LYMPH", "LYM%", "28", "%"),
            ("MONO", "MON%", "6", "%"), ("EOS", "EOS%", "3", "%"), ("BASO", "BAS%", "1", "%"), ("IG", "IMG%", "0.2", "%"),
            ("NEUT-ABS", "NEU#", "5.86", "1E03/mm3"), ("LYMPH-ABS", "LYM#", "2.65", "1E03/mm3"), ("MONO-ABS", "MON#", "0.57", "1E03/mm3"),
            ("EOS-ABS", "EOS#", "0.28", "1E03/mm3"), ("BASO-ABS", "BAS#", "0.07", "1E03/mm3"), ("IG-ABS", "IMG#", "0.02", "1E03/mm3"),
            ("RBC", "RBC", "4.71", "1E06/mm3"), ("PCV", "HCT", "41.8", "%"), ("MCV", "MCV", "88.7", "µm3"), ("MCH", "MCH", "29.5", "pg"),
            ("MCHC", "MCHC", "33.3", "g/dL"), ("RDW-CV", "RDW-CV", "12.9", "%"), ("RDW-SD", "RDW-SD", "41.2", "µm3"),
            ("PLT", "PLT", "250", "1E03/mm3"), ("MPV", "MPV", "9.1", "µm3"), ("PCT", "PCT", "0.228", "%"), ("PDW", "PDW", "15.2", "fL"),
            ("P-LCR", "P-LCR", "24.6", "%"),
        ];

        (await AnalyserSendsAsync(h500, [$"O|1|{tube.Barcode}||^^^DIF|R", .. sent.Select((s, i) => $"R|{i + 1}|^^^{s.Code}|{s.Value}|{s.Unit}||N||F")]))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();

        var sheet = await SheetAsync(lab, tube);
        sheet.Lines.Select(l => l.TestCode).ShouldBe(sent.Select(s => s.Test), ignoreOrder: true, "the CBC has a test for each parameter, and no other");
        foreach (var (test, code, value, unit) in sent)
        {
            var line = sheet.Lines.Single(l => l.TestCode == test);
            (line.Value, line.InstrumentCode, line.InstrumentUnit).ShouldBe((value, h500, unit), $"{code} goes on {test}");
            line.HeldReasons.ShouldNotContain(r => r.Contains("unit", StringComparison.OrdinalIgnoreCase), $"{unit} is {test}'s unit written another way");
        }

        (await UnmatchedAsync(lab, tube.Barcode)).ShouldBeEmpty();
    }

    /// <summary>
    /// The Yumizen C150 reads the glucose challenge test on its glucose channel (C150-2). A fasting sugar and a challenge
    /// test ordered together are drawn into two tubes, and the GLU each tube's number brings goes on the test that tube was
    /// drawn for.
    /// </summary>
    [Fact]
    public async Task A_glucose_result_goes_on_the_glucose_test_its_tube_was_drawn_for()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var patient = await RegisterPatientAsync();
        var ordered = new List<Guid>();
        foreach (var code in new[] { "LAB-FBS", "LAB-GCT" })
        {
            ordered.Add((await lab.GetAsync<PagedResult<LabTestListItem>>($"/api/v1/lab/tests?search={code}")).Items.Single(t => t.Code == code).Id);
        }

        var order = await lab.PostAsync<LabOrderCreated>("/api/v1/lab/orders", new CreateLabOrderRequest(
            patient.Id, null, ordered, OrderPriority.Routine, LabOrderSource.WalkIn, null, null, null));
        order.Samples.Count.ShouldBe(2, "the challenge test is drawn an hour after the glucose drink, into its own tube");
        var fasting = order.Samples.Single(s => s.Tests.Any(t => t.StartsWith("Glucose, fasting", StringComparison.Ordinal)));
        var challenge = order.Samples.Single(s => s.Tests.Any(t => t.StartsWith("Glucose challenge", StringComparison.Ordinal)));

        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId ?? throw new InvalidOperationException("No facility.");
        await SetPaymentGateAsync(admin, facilityId, required: false);
        try
        {
            await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{order.Id}/collect", new CollectSamplesRequest(null, null, null));
            (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([fasting.Barcode, challenge.Barcode])))
                .ShouldAllBe(o => o.Received);
        }
        finally
        {
            await SetPaymentGateAsync(admin, facilityId, required: true);
        }

        (await AnalyserSendsAsync("EM360", $"O|1|{challenge.Barcode}||^^^GLU|R", "R|1|^^^GLU|152|mg/dL||H||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await AnalyserSendsAsync("EM360", $"O|1|{fasting.Barcode}||^^^GLU|R", "R|1|^^^GLU|88|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        var onChallenge = (await SheetAsync(lab, challenge)).Lines.ShouldHaveSingleItem();
        (onChallenge.TestCode, onChallenge.Value, onChallenge.Flag).ShouldBe(("LAB-GCT", "152", ResultFlag.High));
        var onFasting = (await SheetAsync(lab, fasting)).Lines.ShouldHaveSingleItem();
        (onFasting.TestCode, onFasting.Value).ShouldBe(("LAB-FBS", "88"));
    }

    [Fact]
    public async Task An_analysers_results_auto_validate_only_on_the_qc_that_analyser_ran_today()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);

        // A back-up chemistry analyser, auto-validation on, beside the EM 360, which ran today's glucose QC.
        await Em360RanGlucoseQcTodayAsync(lab);
        var backup = "QCB" + Letters(5).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            backup, "Back-up chemistry analyser", "Erba", "Chem 7", LabSection.Biochemistry, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: true, Location: null, IsActive: true, Version: null));
        var onEm360 = await ReceivedFastingSugarSampleAsync(admin, lab);
        var onBackup = await ReceivedFastingSugarSampleAsync(admin, lab);

        // Each sends an in-range fasting sugar, final, in the test's unit, with no flag.
        (await AnalyserSendsAsync("EM360", $"O|1|{onEm360.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await AnalyserSendsAsync(backup, $"O|1|{onBackup.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        var trusted = (await SheetAsync(lab, onEm360)).Lines.ShouldHaveSingleItem();
        (trusted.Status, trusted.AutoValidated).ShouldBe((LabResultStatus.Verified, true), "the EM 360's own glucose QC was accepted today");
        trusted.HeldReasons.ShouldBeEmpty();

        // The EM 360's QC says nothing about the back-up analyser: its result waits for a pathologist, who sees why.
        var held = (await SheetAsync(lab, onBackup)).Lines.ShouldHaveSingleItem();
        (held.Status, held.Value, held.InstrumentCode).ShouldBe((LabResultStatus.Entered, "92", backup));
        held.HeldReasons.ShouldBe(["Today's QC for this test on this analyser is missing or not accepted."]);
    }

    [Fact]
    public async Task A_value_in_another_spelling_of_the_tests_unit_is_auto_validated_and_one_in_another_unit_waits()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await Em360RanGlucoseQcTodayAsync(lab);
        var inPerCent = await ReceivedFastingSugarSampleAsync(admin, lab);
        var inMillimoles = await ReceivedFastingSugarSampleAsync(admin, lab);

        // mg% is milligrams per 100 mL, the test's mg/dL as Indian analysers print it; mmol/L is another unit.
        (await AnalyserSendsAsync("EM360", $"O|1|{inPerCent.Barcode}||^^^GLU|R", "R|1|^^^GLU|92|mg%||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await AnalyserSendsAsync("EM360", $"O|1|{inMillimoles.Barcode}||^^^GLU|R", "R|1|^^^GLU|5.1|mmol/L||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        var trusted = (await SheetAsync(lab, inPerCent)).Lines.ShouldHaveSingleItem();
        (trusted.Status, trusted.AutoValidated, trusted.InstrumentUnit).ShouldBe((LabResultStatus.Verified, true, "mg%"));
        var held = (await SheetAsync(lab, inMillimoles)).Lines.ShouldHaveSingleItem();
        held.Status.ShouldBe(LabResultStatus.Entered);
        held.HeldReasons.ShouldContain("The analyser sent the value in mmol/L, not in the test's unit, mg/dL.");
    }

    [Fact]
    public async Task A_strip_readers_words_go_on_the_urine_tests_as_their_answers_and_the_readers_own_word_is_kept()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);

        // A urine strip reader of the test's own, its protein and nitrite channels mapped as the masters screen maps them.
        var reader = "URS" + Letters(5).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            reader, "Urine strip reader", "ACON", "U120", LabSection.ClinicalPathology, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: true, Location: null, IsActive: true, Version: null));
        await MapChannelAsync(admin, "UR-PROT", reader, "PRO");
        await MapChannelAsync(admin, "UR-NIT", reader, "NIT");
        await MapChannelAsync(admin, "UR-GLU", reader, "GLU");
        var urine = await ReceivedSampleAsync(admin, lab, "LAB-URINE-RE");

        // "NEG", "POS" and "++" in the reader's words; a glucose as a concentration needs the strip maker's chart.
        (await AnalyserSendsAsync(reader, $"O|1|{urine.Barcode}||^^^PRO|R",
            "R|1|^^^PRO|NEG|||||F", "R|2|^^^NIT|POS|||||F", "R|3|^^^GLU|250 mg/dL|||||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        var sheet = await SheetAsync(lab, urine);
        var protein = sheet.Lines.Single(l => l.TestCode == "UR-PROT");
        (protein.Value, protein.InstrumentValue, protein.InstrumentCode).ShouldBe(("Nil", "NEG", reader));
        var nitrite = sheet.Lines.Single(l => l.TestCode == "UR-NIT");
        (nitrite.Value, nitrite.InstrumentValue, nitrite.Flag).ShouldBe(("Positive", "POS", ResultFlag.Abnormal));
        sheet.Lines.Single(l => l.TestCode == "UR-GLU").Value.ShouldBeNull();
        var kept = (await UnmatchedAsync(lab, reader)).ShouldHaveSingleItem();
        (kept.Reason, kept.Value).ShouldBe((UnmatchedResultReason.InvalidValue, "250 mg/dL"));
        await DiscardAsync(lab, kept.Id);

        // A reading sent without a sample id, put on the right tube's protein by the technician: read the same way.
        var second = await ReceivedSampleAsync(admin, lab, "LAB-URINE-RE");
        (await AnalyserSendsAsync(reader, "O|1||||R", "R|1|^^^PRO|TR|||||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var sentAlone = (await UnmatchedAsync(lab, reader)).ShouldHaveSingleItem();
        await AssignAsync(lab, sentAlone.Id, (await SheetAsync(lab, second)).Lines.Single(l => l.TestCode == "UR-PROT").ResultId);
        var assigned = (await SheetAsync(lab, second)).Lines.Single(l => l.TestCode == "UR-PROT");
        (assigned.Value, assigned.InstrumentValue, assigned.Status).ShouldBe(("Trace", "TR", LabResultStatus.Entered));
    }

    [Fact]
    public async Task Channels_an_analyser_sends_that_no_test_maps_are_listed_until_mapped_or_ignored_and_the_lab_is_told_once()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);

        // A chemistry analyser of the test's own, sending its whole profile for a tube that needs the fasting sugar.
        var analyser = "CHM" + Letters(5).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            analyser, "Chemistry analyser", "HORIBA", "Yumizen C150", LabSection.Biochemistry, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: true, Location: null, IsActive: true, Version: null));
        await MapChannelAsync(admin, "LAB-FBS", analyser, "GLU");
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);

        // GLU goes on the tube; CHOL maps a test the tube did not need; CA, CHOL-T and NA/K map no test at all.
        (await AnalyserSendsAsync(analyser, $"O|1|{tube.Barcode}||^^^GLU|R",
            "R|1|^^^GLU|95|mg/dL||N||F", "R|2|^^^CHOL|180|mg/dL||N||F", "R|3|^^^CA|9.1|mg/dL||N||F",
            "R|4|^^^CHOL-T|182|mg/dL||N||F", "R|5|^^^NA/K|33.6|||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBe("95");
        var listed = await ChannelsAsync(lab, analyser);
        listed.Select(c => c.ChannelCode).ShouldBe(["CA", "CHOL-T", "NA/K"]);
        var calcium = listed[0];
        (calcium.TimesSeen, calcium.LastValue, calcium.LastUnit, calcium.Mapping, calcium.Ignored)
            .ShouldBe((1, "9.1", "mg/dL", $"{analyser}:CA", (IgnoredAnalyserChannelDto?)null));
        listed[2].Mapping.ShouldBeNull("a mapping cannot hold '/', so the lab is told rather than shown a code it cannot save");

        // Whoever manages the masters is told once, with every channel the analyser sent for the first time.
        var told = await ToldAsync(admin, analyser);
        told.ShouldHaveSingleItem().Body.ShouldNotBeNull().ShouldContain("CA, CHOL-T, NA/K");
        told[0].Link.ShouldBe("/lab/setup?tab=analysers");

        // A message without a sample id is kept for the lab, and its channels are noted too: CA again, PHOS for the first time.
        (await AnalyserSendsAsync(analyser, "O|1||||R", "R|1|^^^CA|9.4|mg/dL||N||F", "R|2|^^^PHOS|3.8|mg/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        listed = await ChannelsAsync(lab, analyser);
        listed.Select(c => c.ChannelCode).ShouldBe(["CA", "CHOL-T", "NA/K", "PHOS"]);
        (listed[0].TimesSeen, listed[0].LastValue).ShouldBe((2, "9.4"));
        listed[0].LastSeenAt.ShouldBeGreaterThan(calcium.LastSeenAt);
        listed[0].FirstSeenAt.ShouldBe(calcium.FirstSeenAt);
        told = await ToldAsync(admin, analyser);
        told.Count.ShouldBe(2);
        told[0].Body.ShouldNotBeNull().ShouldContain("sent PHOS, which");

        // Mapped in a test as the list says to write it, CHOL-T leaves the list, and has nothing left to ignore.
        var cholesterol = listed[1];
        await MapChannelAsync(admin, "CHOL", analyser, "CHOL-T");
        (await ChannelsAsync(lab, analyser)).Select(c => c.ChannelCode).ShouldBe(["CA", "NA/K", "PHOS"]);
        using (var mapped = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/instruments/channels/{cholesterol.Id}/ignore",
                   new IgnoreAnalyserChannelRequest("Reported from the CHOL channel.")))
        {
            mapped.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await mapped.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.channel_mapped");
        }

        // A technician sees the list but does not decide what goes on no report; whoever manages the masters does, with why.
        var ratio = listed[2];
        var why = "A ratio the analyser works out; the report shows sodium and potassium.";
        using (var refused = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/instruments/channels/{ratio.Id}/ignore", new IgnoreAnalyserChannelRequest(why)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var unsaid = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/instruments/channels/{ratio.Id}/ignore", new IgnoreAnalyserChannelRequest("No")))
        {
            unsaid.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        using (var ignored = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/instruments/channels/{ratio.Id}/ignore", new IgnoreAnalyserChannelRequest(why)))
        {
            ignored.StatusCode.ShouldBe(HttpStatusCode.NoContent, await ignored.Content.ReadAsStringAsync(Ct));
        }

        var decision = (await ChannelsAsync(lab, analyser)).Single(c => c.ChannelCode == "NA/K").Ignored.ShouldNotBeNull();
        (decision.Reason, decision.IgnoredBy).ShouldBe((why, (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).DisplayName));
        using (var twice = await admin.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/instruments/channels/{ratio.Id}/ignore", new IgnoreAnalyserChannelRequest(why)))
        {
            twice.StatusCode.ShouldBe(HttpStatusCode.Conflict);
            (await twice.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.channel_ignored", Case.Sensitive, "said as already ignored, not as a clash in the database");
        }

        // Taken back, it waits to be mapped again; both decisions are in the audit trail.
        using (var back = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/lab/instruments/channels/{ratio.Id}/ignore"))
        {
            back.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        (await ChannelsAsync(lab, analyser)).Single(c => c.ChannelCode == "NA/K").Ignored.ShouldBeNull();
        using (var none = await admin.SendRawAsync(HttpMethod.Delete, $"/api/v1/lab/instruments/channels/{ratio.Id}/ignore"))
        {
            none.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        var trail = (await admin.GetAsync<PagedResult<AuditEventDto>>("/api/v1/admin/audit?entityType=IgnoredAnalyserChannel&pageSize=200")).Items
            .Where(e => e.Details?.Contains(ratio.InstrumentId.ToString(), StringComparison.Ordinal) == true)
            .Select(e => e.Action)
            .ToList();
        trail.ShouldBe(["IgnoredAnalyserChannel.delete", "IgnoredAnalyserChannel.create"], ignoreOrder: true);

        // An analyser taken out of use sends nothing more: its channels leave the list with it.
        var saved = (await admin.GetAsync<List<LabInstrumentDto>>("/api/v1/lab/instruments")).Single(i => i.Code == analyser);
        await admin.PutAsync($"/api/v1/lab/instruments/{saved.Id}", new SaveLabInstrumentRequest(
            saved.Code, saved.Name, saved.Manufacturer, saved.Model, saved.Section, saved.Protocol, saved.IsBidirectional,
            saved.AutoValidationEnabled, saved.Location, IsActive: false, saved.Version));
        (await ChannelsAsync(lab, analyser)).ShouldBeEmpty();
    }

    [Fact]
    public async Task Two_messages_at_once_with_a_new_channel_count_it_twice_and_tell_the_lab_once()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var analyser = "IMM" + Letters(5).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            analyser, "Immunoassay analyser", "Boditech", "AFIAS-1", LabSection.Biochemistry, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: true, Location: null, IsActive: true, Version: null));

        // Two results without a sample id, each kept for the lab, sent on two connections at the same moment.
        var sends = await Task.WhenAll(
            AnalyserSendsAsync(analyser, "O|1||||R", "R|1|^^^TNI|0.02|ng/mL||N||F"),
            AnalyserSendsAsync(analyser, "O|1||||R", "R|1|^^^TNI|0.03|ng/mL||N||F"));

        sends.ShouldAllBe(outcome => outcome != null && outcome.Accepted);
        (await ChannelsAsync(lab, analyser)).ShouldHaveSingleItem().TimesSeen.ShouldBe(2);
        (await ToldAsync(admin, analyser)).ShouldHaveSingleItem().Body.ShouldNotBeNull().ShouldContain("sent TNI, which");
    }

    [Fact]
    public async Task Results_under_an_order_record_without_a_sample_id_are_kept_for_the_lab_to_assign_never_dropped()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var channel = "G" + Letters(6).ToUpperInvariant();

        // As in the production-style run: the analyser's sample number is not in O.3 or O.4, where the gateway reads it.
        var outcome = await AnalyserSendsAsync("EM360", "O|1||||R", $"R|1|^^^{channel}|93|mg/dL||N||F");

        outcome.ShouldNotBeNull("the gateway hands the results to the LIS rather than acknowledging an empty message").Accepted
            .ShouldBeTrue("the analyser is acknowledged, so it moves on to its next sample");
        var kept = (await UnmatchedAsync(lab, channel)).ShouldHaveSingleItem();
        (kept.Reason, kept.InstrumentCode, kept.SampleBarcode, kept.Value, kept.InstrumentUnit, kept.InstrumentStatus)
            .ShouldBe((UnmatchedResultReason.NoSampleId, "EM360", null, "93", "mg/dL", "F"));

        // The technician knows the tube: the value goes on its fasting sugar, entered, for a person to verify.
        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        using (var assigned = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/assign",
                   new AssignUnmatchedResultRequest(line.ResultId)))
        {
            assigned.StatusCode.ShouldBe(HttpStatusCode.NoContent, await assigned.Content.ReadAsStringAsync(Ct));
        }

        var sheet = await SheetAsync(lab, tube);
        var entered = sheet.Lines.ShouldHaveSingleItem();
        (entered.Status, entered.Value, entered.InstrumentCode, entered.AutoValidated).ShouldBe((LabResultStatus.Entered, "93", "EM360", false));
        entered.HeldReasons.ShouldBe([UnmatchedResultService.AssignedReason]);
        (await UnmatchedAsync(lab, channel)).ShouldBeEmpty();
        (await UnmatchedAsync(lab, channel, UnmatchedResultStatus.Assigned)).ShouldHaveSingleItem().AssignedResultId.ShouldBe(line.ResultId);
        (await AuditedAsync(admin, "lab.unmatched.assigned", kept.Id)).PatientId.ShouldBe(sheet.PatientId);

        // It was put on a test once: it cannot be put on another, nor discarded.
        using var again = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/discard",
            new DiscardUnmatchedResultRequest("Assigned by mistake"));
        again.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task An_unknown_sample_is_kept_and_acknowledged_once_and_the_known_sample_beside_it_is_stored()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var known = await ReceivedFastingSugarSampleAsync(admin, lab);
        var unknown = "9" + Digits(8);
        string[] message = [$"O|1|{known.Barcode}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F", $"O|2|{unknown}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||F"];

        // The analyser is acknowledged, so it neither sends the message for ever nor sends the known sample twice.
        (await AnalyserSendsAsync("EM360", message)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await SheetAsync(lab, known)).Lines.ShouldHaveSingleItem().Value.ShouldBe("91");
        var kept = (await UnmatchedAsync(lab, unknown)).ShouldHaveSingleItem();
        (kept.Reason, kept.Value, kept.SampleId, kept.PatientName).ShouldBe((UnmatchedResultReason.UnknownSample, "97", null, null));

        // The same message again, after an acknowledgement the analyser did not get: nothing is stored twice.
        (await AnalyserSendsAsync("EM360", message)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, unknown)).ShouldHaveSingleItem().Id.ShouldBe(kept.Id);

        // A run of control material under a made-up sample id: set aside with the reason, which the audit trail keeps.
        using (var discarded = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/discard",
                   new DiscardUnmatchedResultRequest("Control material run under a made-up sample id")))
        {
            discarded.StatusCode.ShouldBe(HttpStatusCode.NoContent, await discarded.Content.ReadAsStringAsync(Ct));
        }

        (await UnmatchedAsync(lab, unknown)).ShouldBeEmpty();
        (await UnmatchedAsync(lab, unknown, UnmatchedResultStatus.Discarded)).ShouldHaveSingleItem().DiscardReason
            .ShouldBe("Control material run under a made-up sample id");
        (await AuditedAsync(admin, "lab.unmatched.discarded", kept.Id)).Summary.ShouldNotBeNull().ShouldContain(unknown);
    }

    /// <summary>
    /// A sample whose own save fails (the database refuses it once) stores nothing and the message is refused for it,
    /// while the next sample of the message, saved in a scope of its own, is stored whole. Nothing of the failed sample
    /// can be written by that save.
    /// </summary>
    [Fact]
    public async Task A_sample_whose_save_fails_stores_nothing_and_the_next_sample_of_the_message_is_stored()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var failing = await ReceivedFastingSugarSampleAsync(admin, lab);
        var healthy = await ReceivedFastingSugarSampleAsync(admin, lab);
        var before = (await SheetAsync(lab, failing)).Lines.ShouldHaveSingleItem();
        before.Value.ShouldBeNull();

        // The first write to the failing sample's results raises; a sequence counts the calls, as its values survive the rollback.
        var name = "lab_fail_" + Letters(8);
        await using (var scope = server.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await RunDdlAsync(db, "CREATE SEQUENCE public." + name + "_seq", Ct);
            await RunDdlAsync(db,
                "CREATE FUNCTION public." + name + "_fn() RETURNS trigger LANGUAGE plpgsql AS $body$ BEGIN "
                + "IF nextval('public." + name + "_seq') = 1 THEN RAISE EXCEPTION 'the first save of the sample fails'; END IF; RETURN NEW; END $body$", Ct);
            await RunDdlAsync(db,
                "CREATE TRIGGER " + name + "_trg BEFORE INSERT OR UPDATE ON diagnostics.lab_results FOR EACH ROW "
                + "WHEN (NEW.sample_id = '" + failing.Id + "') EXECUTE FUNCTION public." + name + "_fn()", Ct);
        }

        try
        {
            var outcome = (await AnalyserSendsAsync("EM360",
                $"O|1|{failing.Barcode}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F",
                $"O|2|{healthy.Barcode}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||F")).ShouldNotBeNull();

            outcome.Accepted.ShouldBeFalse("the analyser keeps a message one of whose samples was not stored, and sends it again");
            outcome.Error.ShouldNotBeNull().ShouldContain($"{failing.Barcode}: could not be stored");
            outcome.Error.ShouldNotContain(healthy.Barcode);

            var untouched = (await SheetAsync(lab, failing)).Lines.ShouldHaveSingleItem();
            (untouched.Value, untouched.Status).ShouldBe((null, before.Status), "nothing of the failed sample was saved, not even by the next sample's save");
            (await SheetAsync(lab, healthy)).Lines.ShouldHaveSingleItem().Value.ShouldBe("97");

            // Sent again, the failed sample is stored (the database refuses only once) and the stored one changes nothing.
            (await AnalyserSendsAsync("EM360",
                $"O|1|{failing.Barcode}||^^^GLU|R", "R|1|^^^GLU|91|mg/dL||N||F",
                $"O|2|{healthy.Barcode}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
            (await SheetAsync(lab, failing)).Lines.ShouldHaveSingleItem().Value.ShouldBe("91");
            (await SheetAsync(lab, healthy)).Lines.ShouldHaveSingleItem().Value.ShouldBe("97");
        }
        finally
        {
            await using var scope = server.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
            await RunDdlAsync(db, "DROP TRIGGER IF EXISTS " + name + "_trg ON diagnostics.lab_results", CancellationToken.None);
            await RunDdlAsync(db, "DROP FUNCTION IF EXISTS public." + name + "_fn()", CancellationToken.None);
            await RunDdlAsync(db, "DROP SEQUENCE IF EXISTS public." + name + "_seq", CancellationToken.None);
        }
    }

    [Fact]
    public async Task A_verified_result_sent_again_is_acknowledged_and_another_value_for_it_is_kept_for_the_lab()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        string[] message = [$"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|94|mg/dL||N||F"];
        (await AnalyserSendsAsync("EM360", message)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var stored = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        if (stored.Status != LabResultStatus.Verified)
        {
            await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest([stored.AsSeen()], null, null, Release: false));
        }

        var verified = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        verified.Status.ShouldBe(LabResultStatus.Verified);

        // The acknowledgement was lost and the analyser sends the message again: taken, and nothing changes.
        (await AnalyserSendsAsync("EM360", message)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Version.ShouldBe(verified.Version);
        (await UnmatchedAsync(lab, tube.Barcode)).ShouldBeEmpty();

        // A rerun with another value does not overwrite the verified result: it waits for the lab, beside it.
        (await AnalyserSendsAsync("EM360", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|131|mg/dL||H||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Value, line.Status).ShouldBe(("94", LabResultStatus.Verified));
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.LabResultId, kept.Value, kept.InstrumentFlags, kept.SampleId, kept.TestName)
            .ShouldBe((UnmatchedResultReason.DiffersFromVerified, verified.ResultId, "131", "H", tube.Id, verified.TestName));
        kept.Detail.ShouldBe($"{verified.TestName} on sample {tube.Barcode} is verified as 94 mg/dL; EM360 sent 131 mg/dL.");
    }

    [Fact]
    public async Task What_the_analyser_says_of_a_result_is_kept_and_a_flagged_preliminary_or_other_unit_value_waits_for_a_person()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        await Em360RanGlucoseQcTodayAsync(lab);
        var preliminary = await ReceivedFastingSugarSampleAsync(admin, lab);
        var otherUnit = await ReceivedFastingSugarSampleAsync(admin, lab);

        // In range, but the analyser flagged it, reported it as preliminary and commented on the sample.
        (await AnalyserSendsAsync("EM360", $"O|1|{preliminary.Barcode}||^^^GLU|R", "R|1|^^^GLU|90|mg/dL||W||P", "C|1|I|Lipaemic sample|G"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var held = (await SheetAsync(lab, preliminary)).Lines.ShouldHaveSingleItem();
        (held.Status, held.Flag, held.InstrumentUnit, held.InstrumentFlags, held.InstrumentStatus, held.InstrumentComment)
            .ShouldBe((LabResultStatus.Entered, ResultFlag.Normal, "mg/dL", "W", "P", "Lipaemic sample"));
        held.HeldReasons.ShouldBe(["The analyser flagged the result (W).", "The analyser did not report the result as final (status P)."]);

        // 85 mmol/L (some 1,530 mg/dL) reads as normal against the test's interval of 70 - 100 mg/dL: never taken as it stands.
        (await AnalyserSendsAsync("EM360", $"O|1|{otherUnit.Barcode}||^^^GLU|R", "R|1|^^^GLU|85|mmol/L||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var mmol = (await SheetAsync(lab, otherUnit)).Lines.ShouldHaveSingleItem();
        mmol.Status.ShouldBe(LabResultStatus.Entered);
        mmol.HeldReasons.ShouldContain("The analyser sent the value in mmol/L, not in the test's unit, mg/dL.");
    }

    [Fact]
    public async Task A_serial_analysers_transmission_with_no_sample_id_and_an_unknown_sample_is_acknowledged_once_every_result_is_kept()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);

        // A serial analyser cabled to a lab PC, as on the bench: the agent relays its bytes to the server's ASTM session.
        var code = "RLY" + Letters(5).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            code, "Serial chemistry analyser", "Erba", "Chem 7", LabSection.Biochemistry, InstrumentProtocol.Astm,
            IsBidirectional: false, AutoValidationEnabled: false, Location: "Bench 4", IsActive: true, Version: null));
        var (deviceId, secret) = await EnrolLabAgentAsync(admin);
        await EnableGatewayAsync(admin);
        var listed = await admin.GetAsync<LabConnectionsDto>("/api/v1/integrations/lab/connections");
        await admin.PutAsync($"/api/v1/integrations/lab/connections/{code}", new SaveLabConnectionRequest(
            "Serial", true, null, null, null, null, null, deviceId, new LabSerialPortDto("COM4", 9600, 8, "None", "One", "None", true, true), listed.ListVersion));
        await AgentClient(deviceId, secret).PostAsync<LabAgentAssignments>(LabAgentProtocol.HeartbeatPath,
            new LabAgentHeartbeatRequest("1.0.0", [new LabAgentPortReport(code, true, null)]));

        // One transmission, in E1381 frames: an order record whose sample number is not in O.3 or O.4, where the gateway
        // reads it, and a sample id no tube has (a control run under a made-up number).
        var channel = "R" + Letters(6).ToUpperInvariant();
        var unknown = "8" + Digits(8);
        var frames = AstmFrames.BuildMessage(
        [
            $@"H|\^&|||{code}|||||||P|1", "P|1",
            "O|1||||R", $"R|1|^^^{channel}|93|mg/dL||N||F",
            $"O|2|{unknown}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||F",
            "L|1|N",
        ], Encoding.ASCII);

        using var socket = await ConnectRelayAsync(deviceId, secret, code);
        async Task<byte> AnswerToAsync(byte[] sent)
        {
            await socket.SendAsync(sent, WebSocketMessageType.Binary, endOfMessage: true, Ct);
            var reply = new byte[16];
            var received = await ReceiveAsync(socket, reply);
            (received.MessageType, received.Count).ShouldBe((WebSocketMessageType.Binary, 1), "the session answers with one control character");
            return reply[0];
        }

        (await AnswerToAsync([Enq])).ShouldBe(Ack, "the server's ASTM session takes the analyser's bid");
        for (var i = 0; i < frames.Count; i++)
        {
            (await AnswerToAsync(frames[i])).ShouldBe(Ack,
                $"frame {i + 1} of {frames.Count} (the last is acknowledged once the LIS has stored the message, refused with NAK else)");
        }

        await socket.SendAsync(new[] { Eot }, WebSocketMessageType.Binary, endOfMessage: true, Ct);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "agent stopping", Ct);

        // Acknowledged, and nothing lost: both results wait for the lab with what the analyser said of them.
        var noSampleId = (await UnmatchedAsync(lab, channel)).ShouldHaveSingleItem();
        (noSampleId.Reason, noSampleId.InstrumentCode, noSampleId.SampleBarcode, noSampleId.Value, noSampleId.InstrumentUnit)
            .ShouldBe((UnmatchedResultReason.NoSampleId, code, null, "93", "mg/dL"));
        var unknownSample = (await UnmatchedAsync(lab, unknown)).ShouldHaveSingleItem();
        (unknownSample.Reason, unknownSample.InstrumentCode, unknownSample.SampleBarcode, unknownSample.Value)
            .ShouldBe((UnmatchedResultReason.UnknownSample, code, unknown, "97"));
    }

    [Fact]
    public async Task The_same_value_sent_for_a_verified_result_as_a_correction_is_kept_for_the_lab_and_only_a_resend_changes_nothing()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        string[] final = [$"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|94|mg/dL||N||F"];
        (await AnalyserSendsAsync("EM360", final)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var stored = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        if (stored.Status != LabResultStatus.Verified)
        {
            await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest([stored.AsSeen()], null, null, Release: false));
        }

        var verified = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        verified.Status.ShouldBe(LabResultStatus.Verified);

        // The analyser sends the value again as a correction (status C): not the message sent again, so not dropped.
        (await AnalyserSendsAsync("EM360", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|94|mg/dL||N||C")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Version.ShouldBe(verified.Version);
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.LabResultId, kept.Value, kept.InstrumentStatus)
            .ShouldBe((UnmatchedResultReason.DiffersFromVerified, verified.ResultId, "94", "C"));
        kept.Detail.ShouldBe($"{verified.TestName} on sample {tube.Barcode} is verified as 94 mg/dL; EM360 sent the same value with status C.");

        // The final reading sent again after a lost acknowledgement is the one on the test: nothing more is kept.
        (await AnalyserSendsAsync("EM360", final)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem().Id.ShouldBe(kept.Id);
    }

    [Fact]
    public async Task Results_for_an_unknown_sample_that_differ_only_in_what_the_analyser_said_are_each_kept_and_each_once()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var unknown = "7" + Digits(8);
        (await AnalyserSendsAsync("EM360", $"O|1|{unknown}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();

        // A rerun of the tube: the same value, as a correction and flagged, two readings in one message.
        string[] rerun = [$"O|1|{unknown}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||C", "R|2|^^^GLU|97|mg/dL||H||F"];
        (await AnalyserSendsAsync("EM360", rerun)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, unknown)).Select(k => (k.Value, k.InstrumentFlags, k.InstrumentStatus))
            .ShouldBe([("97", "N", "F"), ("97", "N", "C"), ("97", "H", "F")], ignoreOrder: true);

        // The rerun sent again: each of its readings is kept already.
        (await AnalyserSendsAsync("EM360", rerun)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, unknown)).Count.ShouldBe(3);
    }

    [Fact]
    public async Task A_result_assigned_from_the_unmatched_results_is_entered_at_the_time_the_analyser_measured_it()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var channel = "T" + Letters(6).ToUpperInvariant();
        var measured = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(-90).ToUnixTimeSeconds());
        (await AnalyserSendsAsync("EM360", "O|1||||R", $"R|1|^^^{channel}|93|mg/dL||N||F||||{Stamp(measured)}")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, channel)).ShouldHaveSingleItem();
        kept.ResultedAt.ShouldBe(measured);

        await AssignAsync(lab, kept.Id, (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().ResultId);
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().EnteredAt.ShouldBe(measured, "entered as measured, not when it was assigned");

        // An analyser whose clock runs a day ahead: its result is entered when assigned, never in the future.
        var ahead = await ReceivedFastingSugarSampleAsync(admin, lab);
        var aheadChannel = "T" + Letters(6).ToUpperInvariant();
        (await AnalyserSendsAsync("EM360", "O|1||||R", $"R|1|^^^{aheadChannel}|95|mg/dL||N||F||||{Stamp(DateTimeOffset.UtcNow.AddDays(1))}"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var early = (await UnmatchedAsync(lab, aheadChannel)).ShouldHaveSingleItem();
        var before = DateTimeOffset.UtcNow;
        await AssignAsync(lab, early.Id, (await SheetAsync(lab, ahead)).Lines.ShouldHaveSingleItem().ResultId);
        (await SheetAsync(lab, ahead)).Lines.ShouldHaveSingleItem().EnteredAt.ShouldNotBeNull()
            .ShouldBeInRange(before.AddSeconds(-1), DateTimeOffset.UtcNow.AddSeconds(1));
    }

    [Fact]
    public async Task A_result_the_analyser_withdraws_stops_counting_before_verification_and_is_put_to_the_lab_after()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var pathologist = await server.SignInAsync(HospitalServer.Users.Pathologist);
        var analyser = await Hl7AnalyserAsync(admin);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var at = DateTimeOffset.UtcNow.AddMinutes(-30);
        (await AnalyserSendsHl7Async(analyser, Oru(analyser, tube.Barcode, at, "OBX|1|NM|GLU^Glucose||98|mg/dL||N|||F"))).Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Status.ShouldBe(LabResultStatus.Entered);

        // Posted in error (OBX-11 W): the value no longer counts as a result to verify, and the bench is told why.
        var withdrawal = Oru(analyser, tube.Barcode, at.AddMinutes(5), "OBX|1|NM|GLU^Glucose||98|mg/dL||N|||W");
        (await AnalyserSendsHl7Async(analyser, withdrawal)).Accepted.ShouldBeTrue();
        var withdrawn = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (withdrawn.Status, withdrawn.Value, withdrawn.InstrumentCode).ShouldBe((LabResultStatus.Pending, null, null));
        withdrawn.HeldReasons.ShouldBe([$"{analyser} withdrew its result 98 mg/dL (status W): run the test again or enter the result by hand."]);
        using (var refused = await pathologist.SendRawAsync(HttpMethod.Post, "/api/v1/lab/results/verify",
                   new VerifyResultsRequest([withdrawn.AsSeen()], null, null, Release: false)))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.result_missing");
        }

        // Sent again, with nothing of the analyser's left on the test, it changes nothing and keeps nothing aside.
        (await AnalyserSendsHl7Async(analyser, withdrawal)).Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Version.ShouldBe(withdrawn.Version);
        (await UnmatchedAsync(lab, tube.Barcode)).ShouldBeEmpty();

        // The rerun goes on the test, the withdrawal's note with the old value, and a pathologist verifies it.
        (await AnalyserSendsHl7Async(analyser, Oru(analyser, tube.Barcode, at.AddMinutes(10), "OBX|1|NM|GLU^Glucose||101|mg/dL||H|||F")))
            .Accepted.ShouldBeTrue();
        var rerun = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (rerun.Status, rerun.Value).ShouldBe((LabResultStatus.Entered, "101"));
        rerun.HeldReasons.ShouldNotContain(reason => reason.Contains("withdrew", StringComparison.Ordinal));
        await pathologist.PostAsync<VerificationOutcome>("/api/v1/lab/results/verify", new VerifyResultsRequest([rerun.AsSeen()], null, null, Release: false));

        // Withdrawn once verified: the verified result stands, and the withdrawal waits for the lab beside it, kept once.
        var late = Oru(analyser, tube.Barcode, at.AddMinutes(20), "OBX|1|NM|GLU^Glucose||101|mg/dL||H|||W");
        (await AnalyserSendsHl7Async(analyser, late)).Accepted.ShouldBeTrue();
        (await AnalyserSendsHl7Async(analyser, late)).Accepted.ShouldBeTrue();
        var verified = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (verified.Status, verified.Value).ShouldBe((LabResultStatus.Verified, "101"));
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.LabResultId, kept.Value, kept.InstrumentStatus).ShouldBe((UnmatchedResultReason.Withdrawn, verified.ResultId, "101", "W"));
        kept.Detail.ShouldBe(
            $"{verified.TestName} on sample {tube.Barcode} is verified as 101 mg/dL; {analyser} withdrew it (status W). Check it, and reopen or amend it if it is wrong.");

        // A withdrawal is no value: it is never put on a test, only discarded once the result is checked.
        using (var assigned = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{kept.Id}/assign",
                   new AssignUnmatchedResultRequest(verified.ResultId)))
        {
            assigned.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
            (await assigned.Content.ReadAsStringAsync(Ct)).ShouldContain("lab.unmatched_withdrawn");
        }
    }

    [Fact]
    public async Task A_result_the_analyser_could_not_obtain_is_noted_on_the_test_and_one_it_withdraws_is_not_left_to_be_assigned()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);

        // The EM 360 could not run the glucose (ASTM R.9 X): the test stays pending, and the bench sees why, once.
        string[] notRun = [$"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU||mg/dL||||X"];
        (await AnalyserSendsAsync("EM360", notRun)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        var line = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (line.Status, line.Value).ShouldBe((LabResultStatus.Pending, null));
        line.HeldReasons.ShouldBe(["EM360 could not obtain a result for this test (status X): run it again or enter the result by hand."]);
        (await AnalyserSendsAsync("EM360", notRun)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Version.ShouldBe(line.Version);
        (await UnmatchedAsync(lab, tube.Barcode)).ShouldBeEmpty();

        // A value for a sample no tube has is kept for the lab until the analyser deletes it (OBX-11 D): then it is
        // discarded with why, so nobody puts it on a test. Sent again, the deletion finds nothing more.
        var analyser = await Hl7AnalyserAsync(admin);
        var unknown = "6" + Digits(8);
        var at = DateTimeOffset.UtcNow.AddMinutes(-30);
        (await AnalyserSendsHl7Async(analyser, Oru(analyser, unknown, at, "OBX|1|NM|GLU^Glucose||97|mg/dL||N|||F"))).Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, unknown)).ShouldHaveSingleItem();
        var deletion = Oru(analyser, unknown, at.AddMinutes(5), "OBX|1|NM|GLU^Glucose||||||||D");
        (await AnalyserSendsHl7Async(analyser, deletion)).Accepted.ShouldBeTrue();
        (await AnalyserSendsHl7Async(analyser, deletion)).Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, unknown)).ShouldBeEmpty();
        var discarded = (await UnmatchedAsync(lab, unknown, UnmatchedResultStatus.Discarded)).ShouldHaveSingleItem();
        (discarded.Id, discarded.DiscardReason, discarded.ResolvedBy).ShouldBe((kept.Id, $"{analyser} withdrew this result (status D).", null));
    }

    [Fact]
    public async Task A_critical_result_kept_aside_tells_whoever_assigns_unmatched_results_once()
    {
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var unknown = "5" + Digits(8);

        // A glucose the analyser flagged above its panic limit, for a sample no tube has: on no test, so no pathologist
        // hears of it. Whoever assigns unmatched results is told, in the transaction that keeps it.
        string[] critical = [$"O|1|{unknown}||^^^GLU|R", "R|1|^^^GLU|480|mg/dL||HH||F"];
        (await AnalyserSendsAsync("EM360", critical)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, unknown)).ShouldHaveSingleItem().InstrumentFlags.ShouldBe("HH");
        var alert = (await StaffAlertsAsync(unknown)).ShouldHaveSingleItem();
        (alert.Permission, alert.Severity, alert.Link).ShouldBe((DiagnosticsPermissions.LabResultsEnter, "critical", $"/lab/unmatched?search={unknown}"));
        alert.Title.ShouldBe("Critical analyser result to match: GLU from EM360");
        alert.Body.ShouldContain($"sent GLU 480 mg/dL, flagged HH, for sample {unknown}");

        // Sent again after a lost acknowledgement it is kept once, so told once; a value not flagged critical tells nobody.
        (await AnalyserSendsAsync("EM360", critical)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await AnalyserSendsAsync("EM360", $"O|1|{unknown}||^^^GLU|R", "R|1|^^^GLU|97|mg/dL||N||F")).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, unknown)).Count.ShouldBe(2);
        (await StaffAlertsAsync(unknown)).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_analyser_that_names_another_registered_patient_for_a_tube_has_its_results_kept_and_the_tube_is_untouched()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var other = await RegisterPatientAsync();
        var tube = await SampleAsync(admin, lab, "LAB-FBS", receive: false);
        var owner = await SheetAsync(lab, tube);
        owner.SampleStatus.ShouldBe(SampleStatus.Collected);

        // The analyser holds the tube's barcode against another registered patient (typed in at the analyser, or a sample
        // number reused while it still held that patient), and names that patient by UHID (P.3).
        string[] swapped = [$"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|94|mg/dL||N||F"];
        (await AnalyserSendsAsync("EM360", swapped)).ShouldNotBeNull().Accepted.ShouldBeTrue("acknowledged, so the analyser moves on");

        var untouched = await SheetAsync(lab, tube);
        untouched.SampleStatus.ShouldBe(SampleStatus.Collected, "a tube is not received for another patient's results");
        untouched.Lines.ShouldAllBe(pending => pending.Value == null);
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.Value, kept.SampleId, kept.PatientId, kept.Uhid)
            .ShouldBe((UnmatchedResultReason.PatientMismatch, "94", tube.Id, owner.PatientId, owner.Uhid));
        kept.Detail.ShouldBe($"EM360 sent sample {tube.Barcode} for patient {other.Uhid}, not the sample's patient {owner.PatientName} ({owner.Uhid}).");

        // Sent again after a lost acknowledgement: acknowledged, and kept once.
        (await AnalyserSendsAsync("EM360", swapped)).ShouldNotBeNull().Accepted.ShouldBeTrue();
        (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem().Id.ShouldBe(kept.Id);

        // The tube patient's own UHID, in lower case and padded as an analyser may write it, puts the result on the tube
        // whatever the name beside it (corrected since the order went out), and the tube is received.
        (await AnalyserSendsAsync("EM360", $"P|1| {owner.Uhid.ToLowerInvariant()} |||SOMEONE^ELSE", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|96|mg/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var stored = await SheetAsync(lab, tube);
        stored.SampleStatus.ShouldNotBe(SampleStatus.Collected);
        var line = stored.Lines.ShouldHaveSingleItem();
        (line.Value, line.InstrumentCode).ShouldBe(("96", "EM360"));
    }

    [Fact]
    public async Task Without_a_uhid_the_name_an_hl7_analyser_sends_decides_whether_its_results_go_on_the_tube()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var analyser = await Hl7AnalyserAsync(admin);
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        var owner = await SheetAsync(lab, tube);
        var at = DateTimeOffset.UtcNow.AddMinutes(-30);

        // The analyser's own patient number (no registered patient has it) says nothing, and the name is another patient's.
        (await AnalyserSendsHl7Async(analyser, OruNaming("PID|1||LAB-77||VERMA^RAVI", analyser, tube.Barcode, at, "OBX|1|NM|GLU^Glucose||97|mg/dL|||||F")))
            .Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBeNull();
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        (kept.Reason, kept.Value).ShouldBe((UnmatchedResultReason.PatientMismatch, "97"));
        kept.Detail.ShouldBe($"{analyser} sent sample {tube.Barcode} for VERMA RAVI, not the sample's patient {owner.PatientName} ({owner.Uhid}).");

        // The tube patient's name as the analyser writes it (family name first, in capitals) puts the result on the tube.
        var names = owner.PatientName.Split(' ');
        var pid = $"PID|1||LAB-77||{names[^1].ToUpperInvariant()}^{names[0].ToUpperInvariant()}";
        (await AnalyserSendsHl7Async(analyser, OruNaming(pid, analyser, tube.Barcode, at.AddMinutes(5), "OBX|1|NM|GLU^Glucose||98|mg/dL|||||F")))
            .Accepted.ShouldBeTrue();
        (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().Value.ShouldBe("98");
    }

    [Fact]
    public async Task A_patient_mismatch_put_on_the_tube_anyway_waits_for_a_pathologist_who_is_told_whom_the_analyser_named()
    {
        var admin = await server.SignInAsync(HospitalServer.Users.HospitalAdmin);
        var lab = await server.SignInAsync(HospitalServer.Users.Lab);
        var other = await RegisterPatientAsync();
        var tube = await ReceivedFastingSugarSampleAsync(admin, lab);
        (await AnalyserSendsAsync("EM360", $"P|1|{other.Uhid}", $"O|1|{tube.Barcode}||^^^GLU|R", "R|1|^^^GLU|90|mg/dL||N||F"))
            .ShouldNotBeNull().Accepted.ShouldBeTrue();
        var kept = (await UnmatchedAsync(lab, tube.Barcode)).ShouldHaveSingleItem();
        kept.Reason.ShouldBe(UnmatchedResultReason.PatientMismatch);

        // The technician finds the analyser held stale details and the tube is right: the value goes on its test, and
        // waits for a pathologist, who is told what was overridden.
        await AssignAsync(lab, kept.Id, (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem().ResultId);
        var entered = (await SheetAsync(lab, tube)).Lines.ShouldHaveSingleItem();
        (entered.Status, entered.Value, entered.AutoValidated).ShouldBe((LabResultStatus.Entered, "90", false));
        entered.HeldReasons.ShouldBe([UnmatchedResultService.AssignedReason, $"{UnmatchedResultService.PatientMismatchReason} {kept.Detail}"]);
        (await AuditedAsync(admin, "lab.unmatched.assigned", kept.Id)).Details.ShouldNotBeNull().ShouldContain(nameof(UnmatchedResultReason.PatientMismatch));
    }

    /// <summary>
    /// The EM 360 runs each of its glucose controls today, on its target mean, so today's QC for glucose on it is accepted
    /// and its results may auto-validate. The demo seed runs them on the morning the server starts, which is yesterday once
    /// a run of the tests goes past midnight in India.
    /// </summary>
    private static async Task Em360RanGlucoseQcTodayAsync(ApiClient lab)
    {
        var fbs = (await lab.GetAsync<PagedResult<LabTestListItem>>("/api/v1/lab/tests?search=LAB-FBS")).Items.Single(t => t.Code == "LAB-FBS");
        var controls = (await lab.GetAsync<List<QcLotDto>>($"/api/v1/lab/qc/lots?labTestId={fbs.Id}"))
            .Where(l => l.InstrumentCode == "EM360" && !l.IsExpired).ToList();
        controls.ShouldNotBeEmpty();
        foreach (var control in controls)
        {
            var run = await lab.PostAsync<QcRunDto>("/api/v1/lab/qc/runs", new RecordQcRunRequest(control.Id, control.TargetMean, null));
            run.Outcome.ShouldBe(QcOutcome.Accepted);
        }
    }

    /// <summary>A walk-in fasting blood sugar, collected and received in the lab (the counter's payment gate waived).</summary>
    private Task<CreatedSample> ReceivedFastingSugarSampleAsync(ApiClient admin, ApiClient lab) => ReceivedSampleAsync(admin, lab, "LAB-FBS");

    /// <summary>
    /// Maps the analyte <paramref name="code"/> to <paramref name="instrument"/>'s channel as well, as the masters screen
    /// saves it: an analyser of the test's own, so other tests' analysers are untouched.
    /// </summary>
    private static async Task MapChannelAsync(ApiClient admin, string code, string instrument, string channel)
    {
        var listed = (await admin.GetAsync<PagedResult<LabTestListItem>>($"/api/v1/lab/tests?search={code}")).Items.Single(t => t.Code == code);
        var t = await admin.GetAsync<LabTestDetail>($"/api/v1/lab/tests/{listed.Id}");
        await admin.PutAsync($"/api/v1/lab/tests/{t.Id}", new SaveLabTestRequest(
            t.Code, t.Name, t.ShortName, t.Section, t.SpecimenType, t.Container, t.Method, t.TatHours, t.Loinc, t.LoincName, t.ServiceItemId,
            t.IsOrderable, t.IsPanel, t.ResultType, t.Unit, t.Decimals, t.Options, [.. t.InstrumentChannelCodes, $"{instrument}:{channel}"], t.QcGroup,
            t.DeltaThresholdPercent, t.AllowAutoValidation, t.Preparation, t.DrawSeparately, t.Interpretation, t.DefaultReferralLabId, t.DisplayOrder,
            t.IsActive, t.Version));
    }

    /// <summary>A walk-in order for the test <paramref name="code"/>, its one tube collected and received in the lab.</summary>
    private Task<CreatedSample> ReceivedSampleAsync(ApiClient admin, ApiClient lab, string code) => SampleAsync(admin, lab, code, receive: true);

    /// <summary>
    /// A walk-in order for the test <paramref name="code"/> for a newly registered patient, its one tube collected and,
    /// when <paramref name="receive"/>, received in the lab.
    /// </summary>
    private async Task<CreatedSample> SampleAsync(ApiClient admin, ApiClient lab, string code, bool receive)
    {
        var patient = await RegisterPatientAsync();
        var test = (await lab.GetAsync<PagedResult<LabTestListItem>>($"/api/v1/lab/tests?search={code}")).Items.Single(t => t.Code == code);
        var order = await lab.PostAsync<LabOrderCreated>("/api/v1/lab/orders", new CreateLabOrderRequest(
            patient.Id, null, [test.Id], OrderPriority.Routine, LabOrderSource.WalkIn, null, null, null));
        var tube = order.Samples.ShouldHaveSingleItem();

        // A walk-in test is drawn only once paid; these tests are about the analyser, so the counter waives that here.
        var facilityId = (await admin.GetAsync<AuthUser>("/api/v1/auth/me")).FacilityId
                         ?? throw new InvalidOperationException("The hospital administrator has no facility.");
        await SetPaymentGateAsync(admin, facilityId, required: false);
        try
        {
            await lab.PostAsync<List<SampleLabel>>($"/api/v1/lab/orders/{order.Id}/collect", new CollectSamplesRequest(null, null, null));
            if (receive)
            {
                var outcome = (await lab.PostAsync<List<ReceiveOutcome>>("/api/v1/lab/samples/receive", new ReceiveSamplesRequest([tube.Barcode]))).ShouldHaveSingleItem();
                outcome.Received.ShouldBeTrue(outcome.Message);
            }
        }
        finally
        {
            await SetPaymentGateAsync(admin, facilityId, required: true);
        }

        return tube;
    }

    /// <summary>
    /// An ASTM E1394 message from the analyser (records between its header and terminator), read by the gateway's own
    /// mapper and handed to the LIS as the analyser's session hands it; the session acknowledges the message when the
    /// outcome is accepted. Null when the gateway found no results in it: the session acknowledges that too, with
    /// nothing stored.
    /// </summary>
    private async Task<LabSubmitOutcome?> AnalyserSendsAsync(string code, params string[] records)
    {
        var raw = string.Join("\r", [$@"H|\^&|||{code}|||||||P|1", .. records, "L|1|N"]);
        var results = AstmMessageMapper.MapResults(AstmRecords.Parse(raw), code, raw, DateTimeOffset.UtcNow, India);
        if (results.Count == 0)
        {
            return null;
        }

        var instrument = new LabInstrumentSettings { Code = code, Name = code, Protocol = LabProtocol.Astm };
        return await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, results, raw, Ct);
    }

    /// <summary>An HL7 chemistry analyser of the test's own, which leaves every result for a person to verify.</summary>
    private static async Task<string> Hl7AnalyserAsync(ApiClient admin)
    {
        var code = "HL" + Letters(6).ToUpperInvariant();
        await admin.PostAsync<JsonObject>("/api/v1/lab/instruments", new SaveLabInstrumentRequest(
            code, "Chemistry analyser " + code, "Beckman", "AU480", LabSection.Biochemistry, InstrumentProtocol.Hl7,
            IsBidirectional: false, AutoValidationEnabled: false, Location: null, IsActive: true, Version: null));
        return code;
    }

    /// <summary>
    /// An ORU^R01 from the analyser for one sample (OBR-3), its OBX segments sent at <paramref name="at"/> (MSH-7, the
    /// results' time): the same text is the message sent again.
    /// </summary>
    private static string Oru(string code, string barcode, DateTimeOffset at, params string[] observations) =>
        string.Join("\r", [$@"MSH|^~\&|{code}|Lab|HC360|Nana|{Stamp(at)}||ORU^R01|M{Stamp(at)}|P|2.5.1", $"OBR|1||{barcode}", .. observations]);

    /// <summary>As <see cref="Oru"/>, with the patient the analyser names for the sample: <paramref name="pid"/> before the order.</summary>
    private static string OruNaming(string pid, string code, string barcode, DateTimeOffset at, params string[] observations) =>
        string.Join("\r", [$@"MSH|^~\&|{code}|Lab|HC360|Nana|{Stamp(at)}||ORU^R01|M{Stamp(at)}|P|2.5.1", pid, $"OBR|1||{barcode}", .. observations]);

    /// <summary>
    /// An HL7 result message from the analyser, read by the gateway's own mapper and handed to the LIS as the analyser's
    /// MLLP session hands it; the session answers AA when the outcome is accepted.
    /// </summary>
    private async Task<LabSubmitOutcome> AnalyserSendsHl7Async(string code, string raw)
    {
        Hl7Message.TryParse(raw, out var message, out var error).ShouldBeTrue(error);
        var mapped = Hl7ResultMapper.Map(message, code, null, raw, DateTimeOffset.UtcNow, India);
        mapped.Error.ShouldBeNull();
        var instrument = new LabInstrumentSettings { Code = code, Name = code, Protocol = LabProtocol.Hl7v2 };
        return await server.Services.GetRequiredService<ILabMessageProcessor>().SubmitResultsAsync(instrument, mapped.Messages, raw, Ct);
    }

    /// <summary>The channels <paramref name="analyser"/> sends that no test maps, as Lab setup lists them.</summary>
    private static async Task<List<AnalyserChannelDto>> ChannelsAsync(ApiClient api, string analyser) =>
        [.. (await api.GetAsync<List<AnalyserChannelDto>>("/api/v1/lab/instruments/channels")).Where(c => c.InstrumentCode == analyser)];

    /// <summary>
    /// The notifications <paramref name="user"/> was sent about channels <paramref name="analyser"/> sends that no test
    /// maps, newest first: read where they are kept, as other tests notify the same user meanwhile.
    /// </summary>
    private async Task<List<UserNotification>> ToldAsync(ApiClient user, string analyser)
    {
        var userId = (await user.GetAsync<AuthUser>("/api/v1/auth/me")).Id;
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        return await db.Set<UserNotification>().AsNoTracking()
            .Where(n => n.UserId == userId && EF.Functions.Like(n.Title, analyser + " sends %"))
            .OrderByDescending(n => n.CreatedAt)
            .ToListAsync(Ct);
    }

    /// <summary>Runs DDL built from names this test generated itself (letters, digits and a guid): nothing a user typed.</summary>
    private static Task<int> RunDdlAsync(HospitalDbContext db, string sql, CancellationToken ct)
    {
#pragma warning disable EF1003 // The text holds only names and a guid made by the test.
        return db.Database.ExecuteSqlRawAsync(sql, ct);
#pragma warning restore EF1003
    }

    private static Task<ResultSheet> SheetAsync(ApiClient api, CreatedSample tube) => api.GetAsync<ResultSheet>($"/api/v1/lab/samples/{tube.Id}/results");

    /// <summary>The facility's analyser results kept aside, found by sample barcode, analyser or channel.</summary>
    private static async Task<IReadOnlyList<UnmatchedResultDto>> UnmatchedAsync(
        ApiClient lab, string search, UnmatchedResultStatus status = UnmatchedResultStatus.Open) =>
        (await lab.GetAsync<PagedResult<UnmatchedResultDto>>(
            $"/api/v1/lab/unmatched-results?search={Uri.EscapeDataString(search)}&status={status}&pageSize=50")).Items;

    /// <summary>A lab user puts an analyser result kept aside on a sample's test.</summary>
    private static async Task AssignAsync(ApiClient lab, Guid unmatchedId, Guid resultId)
    {
        using var assigned = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{unmatchedId}/assign", new AssignUnmatchedResultRequest(resultId));
        assigned.StatusCode.ShouldBe(HttpStatusCode.NoContent, await assigned.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A lab user sets aside for good an analyser result kept for the lab, with the reason.</summary>
    private static async Task DiscardAsync(ApiClient lab, Guid unmatchedId)
    {
        using var discarded = await lab.SendRawAsync(HttpMethod.Post, $"/api/v1/lab/unmatched-results/{unmatchedId}/discard",
            new DiscardUnmatchedResultRequest("A strip concentration, read against the strip maker's chart by hand."));
        discarded.StatusCode.ShouldBe(HttpStatusCode.NoContent, await discarded.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A time as an analyser in the lab writes it (ASTM, the lab's zone).</summary>
    private static string Stamp(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, India).ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

    private static async Task<AuditEventDto> AuditedAsync(ApiClient admin, string action, Guid unmatchedId) =>
        (await admin.GetAsync<PagedResult<AuditEventDto>>(
            $"/api/v1/admin/audit?action={action}&entityType=UnmatchedLabResult&entityId={unmatchedId}")).Items.ShouldHaveSingleItem();

    private Task<(Guid DeviceId, string Secret)> EnrolLabAgentAsync(ApiClient admin, Guid? facilityId = null) =>
        EnrolDeviceAsync(admin, DeviceKind.LabAgent, facilityId);

    private async Task<(Guid DeviceId, string Secret)> EnrolDeviceAsync(
        ApiClient admin, DeviceKind kind, Guid? facilityId = null)
    {
        var code = await server.EnrollmentCodeAsync(admin,
            new CreateEnrollmentCodeRequest(kind, facilityId, "Lab PC for serial analysers", 30));
        var enrolled = await server.Anonymous(ownAddress: true).PostAsync<EnrollDeviceResponse>("/api/v1/devices/enroll",
            new EnrollDeviceRequest(code.Code, "Lab PC " + Guid.NewGuid().ToString("N")[..6], "LAB-PC-1", "Windows 11", "1.0.0"));
        return (enrolled.DeviceId, enrolled.DeviceSecret);
    }

    /// <summary>The refusal of a relay the server does not open (its message names the HTTP status).</summary>
    private async Task<string> RefusedRelayAsync(Guid deviceId, string secret, string code) =>
        (await Should.ThrowAsync<Exception>(() => ConnectRelayAsync(deviceId, secret, code))).Message;

    private static async Task<SessionInfo> CurrentSessionAsync(ApiClient client) =>
        (await client.GetAsync<List<SessionInfo>>("/api/v1/auth/sessions")).Single(s => s.IsCurrent);

    private Task EnableGatewayAsync(ApiClient admin) =>
        server.SaveSettingAsync(admin, "integrations.lab", new SaveSettingRequest(JsonNode.Parse("""{"enabled":true}"""), null, false, null));

    private Task SetPaymentGateAsync(ApiClient admin, Guid facilityId, bool required) =>
        server.SaveSettingAsync(admin, "lab.requirePaymentBeforeCollection", new SaveSettingRequest(JsonValue.Create(required), facilityId, false, null));

    private ApiClient AgentClient(Guid deviceId, string secret)
    {
        var agent = server.Anonymous(ownAddress: true);
        agent.Http.DefaultRequestHeaders.Add(LabAgentProtocol.DeviceIdHeader, deviceId.ToString());
        agent.Http.DefaultRequestHeaders.Add(LabAgentProtocol.DeviceKeyHeader, secret);
        return agent;
    }

    /// <summary>Waits until Lab setup shows the analyser's relay as connected.</summary>
    private static async Task WaitUntilRelayingAsync(ApiClient admin, string code)
    {
        for (var attempt = 0; attempt < 50; attempt++)
        {
            var connections = await admin.GetAsync<LabConnectionsDto>("/api/v1/integrations/lab/connections");
            if (connections.Connections.Single(c => c.Code == code).Status?.State == "connected")
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }

        throw new TimeoutException($"The relay of analyser {code} was not taken on within 10 seconds.");
    }

    /// <summary>The server's next message on a relay, or a failure naming the wait if none comes in 30 seconds.</summary>
    private static async Task<WebSocketReceiveResult> ReceiveAsync(WebSocket socket, byte[] buffer)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        wait.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await socket.ReceiveAsync(buffer, wait.Token);
        }
        catch (OperationCanceledException) when (!Ct.IsCancellationRequested)
        {
            throw new TimeoutException("The server sent nothing on the relay within 30 seconds.");
        }
    }

    private async Task<WebSocket> ConnectRelayAsync(Guid deviceId, string secret, string code)
    {
        var testServer = (TestServer)server.Services.GetRequiredService<IServer>();
        var client = testServer.CreateWebSocketClient();
        client.SubProtocols.Add(LabAgentProtocol.Subprotocol);
        client.ConfigureRequest = request =>
        {
            request.Headers[LabAgentProtocol.DeviceIdHeader] = deviceId.ToString();
            request.Headers[LabAgentProtocol.DeviceKeyHeader] = secret;
        };
        return await client.ConnectAsync(new Uri(testServer.BaseAddress, LabAgentProtocol.RelayPathFor(code).TrimStart('/')), Ct);
    }

    private async Task<List<InstrumentOrderRequest>> OutboxRequestsAsync()
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var messages = await db.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == InstrumentOrderRequest.OutboxType)
            .ToListAsync(Ct);
        return messages.Select(m => m.Read<InstrumentOrderRequest>()).ToList();
    }

    /// <summary>The in-app alerts to staff queued for after commit (Diagnostics' outbox) that link to <paramref name="search"/>.</summary>
    private async Task<List<DeferredStaffAlert>> StaffAlertsAsync(string search)
    {
        await using var scope = server.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
        var messages = await db.Set<OutboxMessage>().AsNoTracking()
            .Where(m => m.Type == DiagnosticsOutboxTypes.StaffAlert)
            .ToListAsync(Ct);
        return [.. messages.Select(m => m.Read<DeferredStaffAlert>()).Where(a => a.Link.EndsWith("search=" + search, StringComparison.Ordinal))];
    }

    private async Task<LabOrderDownload> WaitForQueuedOrderAsync(string barcode)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await using (var scope = server.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<HospitalDbContext>();
                var queued = await db.Set<LabOrderDownload>().IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(d => d.SampleBarcode == barcode, Ct);
                if (queued is not null)
                {
                    return queued;
                }
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        }

        throw new TimeoutException($"The order for sample {barcode} did not reach the lab gateway's queue.");
    }

    private async Task<PatientCreated> RegisterPatientAsync()
    {
        var frontOffice = await server.SignInAsync(HospitalServer.Users.FrontOffice);
        return await frontOffice.PostAsync<PatientCreated>("/api/v1/patients", new RegisterPatientRequest(
            Title: "Mrs.", FirstName: TestPatients.FirstName("Meera"), MiddleName: null, LastName: "Analyser" + Letters(8), Gender: Gender.Female,
            DateOfBirth: new DateOnly(1975, 1, 1).AddDays(Random.Shared.Next(3650)), AgeYears: null, AgeMonths: null,
            Phone: "9" + Digits(9), AlternatePhone: null, Email: null, Address: null, BloodGroup: null, MaritalStatus: null,
            GuardianName: null, GuardianRelation: null, EmergencyContactName: null, EmergencyContactPhone: null,
            EmergencyContactRelation: null, Occupation: null, Religion: null, Nationality: null, PreferredLanguage: null,
            Category: null, AbhaNumber: null, AbhaAddress: null, AadhaarNumber: null, PhotoFileId: null, IsVip: false, Notes: null,
            ConfirmedNotDuplicate: false));
    }

    private static string Digits(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('0' + Random.Shared.Next(10))));

    private static string Letters(int count) => string.Concat(Enumerable.Range(0, count).Select(_ => (char)('a' + Random.Shared.Next(26))));
}
