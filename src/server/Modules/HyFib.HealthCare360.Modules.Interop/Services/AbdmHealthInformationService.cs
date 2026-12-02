using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HyFib.HealthCare360.Modules.Interop.Abdm;
using HyFib.HealthCare360.Modules.Interop.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Modules.Interop.Services;

/// <summary>A record received from another provider, as listed for staff (without its content).</summary>
public sealed record AbdmReceivedRecordSummary(
    Guid Id,
    string ArtefactId,
    string? HipName,
    string CareContextReference,
    string? Title,
    DateTimeOffset? RecordDate,
    DateTimeOffset ReceivedAt,
    bool ChecksumMatches,
    string? Error);

/// <summary>A received record with its FHIR bundle, as a doctor opens it.</summary>
public sealed record AbdmReceivedRecordView(AbdmReceivedRecordSummary Record, JsonElement? Bundle, DateTimeOffset EraseAt);

/// <summary>
/// The hospital as HIU receiving the records a patient consented to (ABDM M3 data flow), following NHA's wrapper but
/// not its mistakes (one key pair per process, a success reported as a failure, the checksum never looked at):
/// <list type="number">
/// <item><b>Request</b> (<see cref="RequestAsync"/>): for a granted artefact, a fresh Fidelius key pair and nonce for this
/// request alone, the private key field-encrypted; <c>POST /data-flow/v3/health-information/request</c> with the
/// artefact's dates, the hospital's <c>dataPushUrl</c> and the public key, valid until the artefact's erase date. The
/// consent manager answers at on-request with the transaction id (<see cref="OnRequestAsync"/>).</item>
/// <item><b>Push</b> (<see cref="ReceiveAsync"/>): the provider posts pages naming the transaction. Each is checked
/// (a transaction awaiting pages, the consent still granted and not past its erase date, the page within the count
/// first announced, ECDH on Curve25519), each entry decrypted with the request's key and the provider's, its care context
/// checked against the artefact, its content read as a FHIR bundle and its MD5 checksum compared. A page of which nothing
/// decrypts with the transfer's key is refused and not kept, so a page posted by someone who has only the transaction id
/// neither takes the provider's page's place nor ends the transfer. That does not prove who sent a page: the request's
/// public key and nonce travel to the provider through the gateway and the consent manager, and whoever sees them on the
/// way can encrypt for them too. In a page that does decrypt, what cannot be read is kept as an error, so the provider is
/// told.</item>
/// <item><b>Notify</b>: when every page has arrived, the private key is dropped and the consent manager told which care
/// contexts arrived (<c>OK</c>) and which could not be read (<c>ERRORED</c>), <c>TRANSFERRED</c> when any arrived.</item>
/// <item><b>Close</b> (<see cref="CloseStalledAsync"/>): a transfer still waiting <see cref="TransferDeadline"/> after it was
/// asked for is closed, as a genuine page can be refused (all of it links, which HC360 does not follow, or all damaged) and
/// the transfer would otherwise wait for good: what arrived is kept, the private key is dropped, and the consent manager is
/// told, the care contexts that never arrived as <c>ERRORED</c>. A request the consent manager never answered has no
/// transaction to report on; its key is dropped.</item>
/// <item><b>Erase</b> (<see cref="EraseAsync"/>): the records are deleted outright when the patient revokes the
/// consent, when it expires, and at its erase date (<see cref="AbdmReceivedRecordEraser"/>); none is shown past it.</item>
/// </list>
/// Staff ask for, list and open the records under the chart's rule (EHR-07): another provider's record of a restricted
/// (VIP) patient, or of one in a sensitive category, only for those who may open the chart, for the patient and for the
/// record kept when it was merged (<see cref="PatientAccessGuard.EnsureCanOpenDocumentsOfRecordKeptAsync"/>), with a
/// refusal that names no category.
/// </summary>
internal sealed class AbdmHealthInformationService(
    HospitalDbContext db,
    AbdmGatewayConfiguration configuration,
    IAbdmGatewayClient gateway,
    IFieldProtector protector,
    PatientAccessGuard guard,
    IAuditLogger audit,
    TimeProvider time,
    ILogger<AbdmHealthInformationService> log)
{
    public const string Requested = "abdm.records_requested";
    public const string Received = "abdm.records_received";
    public const string Viewed = "abdm.records_viewed";
    public const string Erased = "abdm.records_erased";

    public const string Granted = "GRANTED";
    public const string FhirMedia = "application/fhir+json";

    /// <summary>Pages a provider may announce; NHA's wrapper sends seven documents a page.</summary>
    public const int MaxPages = 100;

    /// <summary>A request the consent manager has not answered in this time may be asked again.</summary>
    public static readonly TimeSpan Pending = TimeSpan.FromMinutes(15);

    /// <summary>
    /// How long a transfer waits for the consent manager's answer and the provider's pages before it is closed
    /// (<see cref="CloseStalledAsync"/>). A provider sends its pages within minutes of the request.
    /// </summary>
    public static readonly TimeSpan TransferDeadline = TimeSpan.FromHours(24);

    /// <summary>The most transfers one round closes.</summary>
    private const int CloseBatch = 200;

    /// <summary>Asks for the records under the patient's granted artefact again, for a doctor.</summary>
    public async Task<Result<Guid>> RequestAsync(Guid patientId, string artefactId, CancellationToken ct)
    {
        if ((await guard.EnsureCanOpenDocumentsOfRecordKeptAsync(patientId, ct)).Error is { } denied)
        {
            return denied;
        }

        var artefact = await db.Set<AbdmConsentArtefact>().FirstOrDefaultAsync(a => a.PatientId == patientId && a.ArtefactId == artefactId, ct);
        return artefact is null
            ? Error.NotFound("abdm.artefact_not_found", "No consent of this patient's has that id.")
            : await RequestAsync(artefact, ct);
    }

    /// <summary>Asks the consent manager for the records under a granted artefact, with a key pair of this request's own.</summary>
    public async Task<Result<Guid>> RequestAsync(AbdmConsentArtefact artefact, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (artefact.Status != Granted || artefact.FetchedAt is null || artefact.DateFrom is null || artefact.DateTo is null)
        {
            return Error.Rule("abdm.artefact_not_granted", "The patient's consent for these records is not granted (or not yet fetched).");
        }

        if (artefact.DataEraseAt is not { } eraseAt || eraseAt <= now)
        {
            return Error.Rule("abdm.artefact_expired", "The patient's consent for these records has passed its erase date.");
        }

        var (settings, _, _) = await configuration.ReadAsync(ct);
        if (string.IsNullOrWhiteSpace(settings.DataPushUrl))
        {
            return Error.Rule("abdm.no_data_push_url", "No data-push URL is set (\"dataPushUrl\" in abdm.gateway): other providers would have nowhere to send the records.");
        }

        var cutoff = now - Pending;
        if (await db.Set<AbdmHealthInformationRequest>().AnyAsync(r => r.ArtefactEntityId == artefact.Id
                && ((r.Status == AbdmHealthInformationStatus.Sent && r.CreatedAt > cutoff) || (r.Status == AbdmHealthInformationStatus.Requested && r.CreatedAt > cutoff)), ct))
        {
            return Error.Conflict("abdm.records_pending", "These records were asked for a few minutes ago; wait for them to arrive.");
        }

        var keys = Fidelius.Generate();
        var request = new AbdmHealthInformationRequest
        {
            ArtefactEntityId = artefact.Id,
            PatientId = artefact.PatientId,
            GatewayRequestId = Guid.CreateVersion7(),
            Status = AbdmHealthInformationStatus.Sent,
            PrivateKeyCipher = protector.Protect(Convert.ToBase64String(keys.PrivateKey)),
            Nonce = keys.Nonce,
            KeyExpiresAt = eraseAt,
        };
        db.Add(request);
        audit.Add(new AuditEntry(AuditCategories.PhiAccess, Requested, $"Records asked for from {artefact.HipName ?? artefact.HipId ?? "another provider"} through ABDM")
        {
            PatientId = artefact.PatientId,
            EntityType = "abdm.consent_artefact",
            EntityId = artefact.ArtefactId,
            Details = new { api = "abdm", hip = artefact.HipId, from = artefact.DateFrom, to = artefact.DateTo },
        });

        // Saved before the call, so an on-request that comes back first finds it.
        await db.SaveChangesAsync(ct);

        var sent = await gateway.RequestHealthInformationAsync(
            new AbdmGatewayMessages.HiuHealthInformationRequest(
                request.GatewayRequestId.ToString("D"),
                HttpAbdmGatewayClient.Timestamp(now),
                new AbdmGatewayMessages.HiRequest(
                    new AbdmGatewayMessages.IdRef(artefact.ArtefactId),
                    new AbdmGatewayMessages.DateRange(HttpAbdmGatewayClient.Timestamp(artefact.DateFrom.Value), HttpAbdmGatewayClient.Timestamp(artefact.DateTo.Value)),
                    settings.DataPushUrl,
                    new AbdmGatewayMessages.KeyMaterial(
                        Fidelius.CryptoAlgorithm,
                        Fidelius.Curve,
                        new AbdmGatewayMessages.DhPublicKey(HttpAbdmGatewayClient.Timestamp(eraseAt), Fidelius.KeyParameters, keys.PublicKey),
                        keys.Nonce))),
            request.GatewayRequestId,
            ct);
        if (sent.IsFailure)
        {
            End(request, AbdmHealthInformationStatus.Failed, sent.Error!.Message);
            await db.SaveChangesAsync(ct);
            return sent.Error!;
        }

        return request.Id;
    }

    /// <summary>The consent manager's answer: the transaction the provider's pages will name, or why not.</summary>
    public async Task OnRequestAsync(AbdmGatewayMessages.HiuOnHealthInformationRequest answer, CancellationToken ct)
    {
        if (!Guid.TryParse(answer.Response?.RequestId, out var requestId)
            || await db.Set<AbdmHealthInformationRequest>().FirstOrDefaultAsync(r => r.GatewayRequestId == requestId, ct) is not { } request)
        {
            log.LogWarning("Ignored an on-request for no request for records of this hospital's");
            return;
        }

        if (request.Status != AbdmHealthInformationStatus.Sent)
        {
            return;
        }

        if (answer.Error is null && answer.HiRequest?.TransactionId?.Trim() is { Length: > 0 and <= 64 } transactionId)
        {
            request.TransactionId = transactionId;
            request.Status = AbdmHealthInformationStatus.Requested;
        }
        else
        {
            End(request, AbdmHealthInformationStatus.Failed, Describe(answer.Error) ?? "The consent manager did not pass the request on.");
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>A page of encrypted records posted by the provider; refused (and nothing kept) when it names no transfer awaiting pages.</summary>
    public async Task<Result> ReceiveAsync(AbdmGatewayMessages.ReceivedPush push, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var transactionId = push.TransactionId?.Trim();
        if (string.IsNullOrEmpty(transactionId) || transactionId.Length > 64)
        {
            return Error.Validation("abdm.push_transaction", "The page names no transaction.");
        }

        var found = await db.Set<AbdmHealthInformationRequest>().AsNoTracking().Where(r => r.TransactionId == transactionId)
            .Select(r => new { r.Id, r.ArtefactEntityId }).FirstOrDefaultAsync(ct);
        if (found is null)
        {
            return Error.NotFound("abdm.push_unknown", "No transfer awaiting pages has that transaction id.");
        }

        // The page is kept under the lock an erase of the artefact's records takes (EraseAsync), and the transfer read again
        // under it: a page that arrives while an erase runs finds the key dropped, and one kept first is erased with the rest.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        await LockTransferAsync(found.ArtefactEntityId, ct);
        var request = await db.Set<AbdmHealthInformationRequest>().FirstAsync(r => r.Id == found.Id, ct);
        if (request.Status != AbdmHealthInformationStatus.Requested || request.PrivateKeyCipher is null)
        {
            return Error.NotFound("abdm.push_unknown", "No transfer awaiting pages has that transaction id.");
        }

        var artefact = await db.Set<AbdmConsentArtefact>().FirstAsync(a => a.Id == request.ArtefactEntityId, ct);
        if (artefact.Status != Granted || artefact.DataEraseAt is not { } eraseAt || eraseAt <= now || request.KeyExpiresAt <= now)
        {
            return Error.Rule("abdm.push_consent", "The patient's consent for these records is no longer granted.");
        }

        if (push.PageNumber is not { } page || push.PageCount is not { } count || count is < 1 or > MaxPages || page < 1 || page > count
            || (request.PageCount is { } announced && announced != count))
        {
            return Error.Validation("abdm.push_page", "The page number or count is not valid for this transfer.");
        }

        var key = push.KeyMaterial;
        if (key?.DhPublicKey?.KeyValue is not { Length: > 0 } hipPublicKey || key.Nonce is not { Length: > 0 } hipNonce
            || !string.Equals(key.CryptoAlg, Fidelius.CryptoAlgorithm, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(key.Curve, Fidelius.Curve, StringComparison.OrdinalIgnoreCase))
        {
            return Error.Validation("abdm.push_key", "The page carries no ECDH Curve25519 key material.");
        }

        if (push.Entries is not { Count: > 0 } entries)
        {
            return Error.Validation("abdm.push_entries", "The page carries no records.");
        }

        if (await db.Set<AbdmReceivedRecord>().AnyAsync(r => r.RequestEntityId == request.Id && r.PageNumber == page, ct))
        {
            // The provider sent the page again: it is kept once.
            return Result.Success();
        }

        var careContexts = (JsonSerializer.Deserialize<List<AbdmGatewayMessages.ConsentCareContext>>(artefact.CareContextsJson, AbdmGatewayMessages.Json) ?? [])
            .Select(c => c.CareContextReference).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var privateKey = Convert.FromBase64String(protector.Unprotect(request.PrivateKeyCipher)!);
        var read = new List<(AbdmReceivedRecord Record, bool Decrypted)>(entries.Count);
        for (var i = 0; i < entries.Count; i++)
        {
            read.Add(Read(entries[i], i, page, request, careContexts, privateKey, hipPublicKey, hipNonce));
        }

        // A page of which nothing decrypts with this transfer's key is refused, and neither takes the page's place (a page is
        // kept once) nor sets how many pages there are: someone who has the transaction id but not the request's key
        // material cannot so displace the provider's pages or end the transfer early. The key material itself travels
        // through the gateway and the consent manager, so this keeps out a guess, not them. A genuine page refused so (all
        // of it links, or all damaged) leaves the transfer waiting until CloseStalledAsync closes it.
        if (!read.Exists(r => r.Decrypted))
        {
            log.LogWarning("A page for an ABDM transfer was refused: none of its records decrypt with the transfer's key");
            return Error.Validation("abdm.push_undecryptable", "None of the page's records decrypt with this transfer's key, so the page was not kept.");
        }

        var records = read.ConvertAll(r => r.Record);
        request.PageCount ??= count;
        db.AddRange(records);
        audit.Add(new AuditEntry(AuditCategories.PhiAccess, Received, $"Records received from {artefact.HipName ?? artefact.HipId ?? "another provider"} through ABDM")
        {
            PatientId = request.PatientId,
            EntityType = "abdm.consent_artefact",
            EntityId = artefact.ArtefactId,
            Details = new { api = "abdm", page, count, read = records.Count(r => r.Error is null), unreadable = records.Count(r => r.Error is not null) },
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // The same page posted twice at once: the other copy was kept.
            return Result.Success();
        }

        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        var pages = await db.Set<AbdmReceivedRecord>().Where(r => r.RequestEntityId == request.Id).Select(r => r.PageNumber).Distinct().CountAsync(ct);
        if (pages == count)
        {
            await CompleteAsync(request.Id, artefact, transactionId, ct);
        }

        return Result.Success();
    }

    /// <summary>The records received for the patient, newest first, while their consents last.</summary>
    public async Task<Result<IReadOnlyList<AbdmReceivedRecordSummary>>> ListAsync(Guid patientId, CancellationToken ct)
    {
        if ((await guard.EnsureCanOpenDocumentsOfRecordKeptAsync(patientId, ct)).Error is { } denied)
        {
            return denied;
        }

        var now = time.GetUtcNow();
        var rows = await (
            from r in db.Set<AbdmReceivedRecord>().AsNoTracking()
            join q in db.Set<AbdmHealthInformationRequest>() on r.RequestEntityId equals q.Id
            join a in db.Set<AbdmConsentArtefact>() on q.ArtefactEntityId equals a.Id
            where r.PatientId == patientId && a.Status == Granted && a.DataEraseAt > now
            orderby r.RecordDate descending, r.CreatedAt descending
            select new { r, a.ArtefactId, a.HipName }).Take(200).ToListAsync(ct);
        return Result<IReadOnlyList<AbdmReceivedRecordSummary>>.Ok([.. rows.Select(x => Summary(x.r, x.ArtefactId, x.HipName))]);
    }

    /// <summary>A received record with its bundle, for a doctor; audited as a read of the patient's records.</summary>
    public async Task<Result<AbdmReceivedRecordView>> ReadAsync(Guid patientId, Guid recordId, CancellationToken ct)
    {
        if ((await guard.EnsureCanOpenDocumentsOfRecordKeptAsync(patientId, ct)).Error is { } denied)
        {
            return denied;
        }

        var now = time.GetUtcNow();
        var row = await (
            from r in db.Set<AbdmReceivedRecord>().AsNoTracking()
            join q in db.Set<AbdmHealthInformationRequest>() on r.RequestEntityId equals q.Id
            join a in db.Set<AbdmConsentArtefact>() on q.ArtefactEntityId equals a.Id
            where r.Id == recordId && r.PatientId == patientId && a.Status == Granted && a.DataEraseAt > now
            select new { r, a.ArtefactId, a.HipName, a.DataEraseAt }).FirstOrDefaultAsync(ct);
        if (row is null)
        {
            return Error.NotFound("abdm.record_not_found", "No record received for this patient has that id, or its consent has ended.");
        }

        await audit.WriteAsync(new AuditEntry(AuditCategories.PhiAccess, Viewed, $"Record from {row.HipName ?? "another provider"} received through ABDM opened")
        {
            PatientId = patientId,
            EntityType = "abdm.received_record",
            EntityId = recordId.ToString("D"),
            Details = new { api = "abdm", artefact = row.ArtefactId, careContext = row.r.CareContextReference },
        }, ct);

        JsonElement? bundle = null;
        if (row.r.Content is { } content)
        {
            using var document = JsonDocument.Parse(content);
            bundle = document.RootElement.Clone();
        }

        return new AbdmReceivedRecordView(Summary(row.r, row.ArtefactId, row.HipName), bundle, row.DataEraseAt!.Value);
    }

    /// <summary>
    /// Deletes outright the records received under these artefacts, and drops any key still kept for them. The deletes, the
    /// keys dropped and an audit entry per patient naming the records erased commit together: a failure part-way erases
    /// nothing, and nothing is erased without its entry.
    /// </summary>
    public async Task<int> EraseAsync(IReadOnlyCollection<Guid> artefactIds, string reason, CancellationToken ct)
    {
        if (artefactIds.Count == 0)
        {
            return 0;
        }

        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;

        // A page being kept for these artefacts is kept first, and one arriving now waits, then finds the key dropped
        // (ReceiveAsync): nothing is kept after the records to erase are read. In ascending order, so erases never deadlock.
        foreach (var artefactId in artefactIds.Distinct().Order())
        {
            await LockTransferAsync(artefactId, ct);
        }

        var requests = db.Set<AbdmHealthInformationRequest>().IgnoreQueryFilters().Where(q => artefactIds.Contains(q.ArtefactEntityId));
        var records = await db.Set<AbdmReceivedRecord>().IgnoreQueryFilters()
            .Where(r => requests.Any(q => q.Id == r.RequestEntityId))
            .OrderBy(r => r.Id)
            .Select(r => new { r.Id, r.PatientId })
            .ToListAsync(ct);
        var ids = records.Select(r => r.Id).ToList();
        var erased = await db.Set<AbdmReceivedRecord>().IgnoreQueryFilters().Where(r => ids.Contains(r.Id)).ExecuteDeleteAsync(ct);
        await requests.Where(q => q.PrivateKeyCipher != null)
            .ExecuteUpdateAsync(s => s.SetProperty(q => q.PrivateKeyCipher, (string?)null), ct);
        foreach (var patient in records.GroupBy(r => r.PatientId))
        {
            var erasedIds = patient.Select(r => r.Id).ToList();
            audit.Add(new AuditEntry(AuditCategories.PhiAccess, Erased, $"{erasedIds.Count} record(s) received through ABDM erased: {reason}")
            {
                PatientId = patient.Key,
                EntityType = "abdm.received_record",
                Details = new { api = "abdm", erased = erasedIds.Count, reason, records = erasedIds },
            });
        }

        await db.SaveChangesAsync(ct);
        if (transaction is not null)
        {
            await transaction.CommitAsync(ct);
        }

        return erased;
    }

    /// <summary>
    /// Closes the transfers still waiting <see cref="TransferDeadline"/> after they were asked for; returns how many. Run by
    /// <see cref="AbdmReceivedRecordEraser"/>. Each is closed under the transfer's lock, as a page is kept (a page arriving
    /// now waits, then finds the transfer closed), and failed: what arrived is kept and shown, the private key is dropped,
    /// and the consent manager is told what arrived and, as <c>ERRORED</c>, which care contexts never did.
    /// </summary>
    public async Task<int> CloseStalledAsync(CancellationToken ct)
    {
        var cutoff = time.GetUtcNow() - TransferDeadline;
        var stalled = await db.Set<AbdmHealthInformationRequest>().AsNoTracking()
            .Where(r => (r.Status == AbdmHealthInformationStatus.Sent || r.Status == AbdmHealthInformationStatus.Requested) && r.CreatedAt <= cutoff)
            .OrderBy(r => r.CreatedAt)
            .Select(r => new { r.Id, r.ArtefactEntityId })
            .Take(CloseBatch)
            .ToListAsync(ct);
        var closed = 0;
        foreach (var transfer in stalled)
        {
            if (await CloseOneAsync(transfer.Id, transfer.ArtefactEntityId, ct))
            {
                closed++;
            }
        }

        return closed;
    }

    /// <summary>Erases what was received under artefacts past their erase date; run by <see cref="AbdmReceivedRecordEraser"/>.</summary>
    public async Task<int> EraseExpiredAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var due = await db.Set<AbdmConsentArtefact>()
            .Where(a => a.DataEraseAt <= now && db.Set<AbdmHealthInformationRequest>().Any(q => q.ArtefactEntityId == a.Id
                && (q.PrivateKeyCipher != null || db.Set<AbdmReceivedRecord>().Any(r => r.RequestEntityId == q.Id))))
            .Select(a => a.Id).ToListAsync(ct);
        return await EraseAsync(due, "the consent's erase date passed", ct);
    }

    /// <summary>
    /// One entry of a page, as kept: its FHIR bundle, or what is wrong with it. <c>Decrypted</c> says whether its content
    /// decrypted with the transfer's key (whatever else is wrong with it), which only the provider the request reached can
    /// make happen; the content of a record with any problem is never kept.
    /// </summary>
    private (AbdmReceivedRecord Record, bool Decrypted) Read(
        AbdmGatewayMessages.ReceivedEntry entry, int index, int page, AbdmHealthInformationRequest request,
        HashSet<string> careContexts, byte[] privateKey, string hipPublicKey, string hipNonce)
    {
        var record = new AbdmReceivedRecord
        {
            RequestEntityId = request.Id,
            PatientId = request.PatientId,
            CareContextReference = Clip(entry.CareContextReference?.Trim(), 100) ?? string.Empty,
            PageNumber = page,
            EntryIndex = index,
        };

        var decrypted = string.IsNullOrEmpty(entry.Content) ? null : Fidelius.Decrypt(entry.Content, privateKey, request.Nonce, hipPublicKey, hipNonce);
        string? problem;
        if (record.CareContextReference.Length == 0 || !careContexts.Contains(record.CareContextReference))
        {
            problem = "The record names a care context the patient's consent does not cover.";
        }
        else if (decrypted is null)
        {
            problem = entry.Link is { Length: > 0 } ? "The record was sent as a link, which HC360 does not follow." : "The record has no content.";
        }
        else if (entry.Media is { Length: > 0 } media && !media.StartsWith(FhirMedia, StringComparison.OrdinalIgnoreCase))
        {
            problem = $"The record is {Clip(media, 60)}, not a FHIR bundle.";
        }
        else if (decrypted.IsFailure)
        {
            problem = decrypted.Error!.Message;
        }
        else
        {
            problem = ReadBundle(decrypted.Value, record);
            if (problem is null)
            {
                record.Content = decrypted.Value;
                record.ChecksumMatches = string.Equals(entry.Checksum?.Trim(), Md5(decrypted.Value), StringComparison.OrdinalIgnoreCase);
            }
        }

        record.Error = Clip(problem, 500);
        return (record, decrypted is { IsSuccess: true });
    }

    /// <summary>Null when the text is a FHIR bundle, with its title and date taken; else what is wrong.</summary>
    private static string? ReadBundle(string json, AbdmReceivedRecord record)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("resourceType", out var type) || type.GetString() != "Bundle")
            {
                return "The record is not a FHIR bundle.";
            }

            JsonElement? composition = null;
            if (root.TryGetProperty("entry", out var bundleEntries) && bundleEntries.ValueKind == JsonValueKind.Array)
            {
                foreach (var e in bundleEntries.EnumerateArray())
                {
                    if (e.TryGetProperty("resource", out var resource) && resource.ValueKind == JsonValueKind.Object
                        && resource.TryGetProperty("resourceType", out var rt) && rt.GetString() == "Composition")
                    {
                        composition = resource;
                        break;
                    }
                }
            }

            record.Title = Clip(Text(composition, "title") ?? CodeText(composition) ?? "Health record", 200);
            record.RecordDate = AbdmDataFlowService.Instant(Text(composition, "date") ?? Text(root, "timestamp"));
            return null;
        }
        catch (JsonException)
        {
            return "The record is not valid JSON.";
        }
    }

    private static string? Text(JsonElement? element, string property) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? CodeText(JsonElement? composition)
    {
        if (composition is not { ValueKind: JsonValueKind.Object } c || !c.TryGetProperty("type", out var type) || type.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return Text(type, "text") ?? (type.TryGetProperty("coding", out var coding) && coding.ValueKind == JsonValueKind.Array
            ? coding.EnumerateArray().Select(x => Text(x, "display")).FirstOrDefault(d => !string.IsNullOrWhiteSpace(d))
            : null);
    }

    /// <summary>
    /// Marks the transfer received (once, however many pages arrive together), drops its private key, and tells the
    /// consent manager what arrived per care context.
    /// </summary>
    private async Task CompleteAsync(Guid requestId, AbdmConsentArtefact artefact, string transactionId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var completed = await db.Set<AbdmHealthInformationRequest>()
            .Where(r => r.Id == requestId && r.Status == AbdmHealthInformationStatus.Requested)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, AbdmHealthInformationStatus.Received)
                .SetProperty(r => r.CompletedAt, now)
                .SetProperty(r => r.PrivateKeyCipher, (string?)null), ct);
        if (completed == 0)
        {
            return;
        }

        await NotifyAsync(requestId, artefact, transactionId, closedUnfinished: false, now, ct);
    }

    /// <summary>
    /// One stalled transfer closed (<see cref="CloseStalledAsync"/>): false when it was no longer waiting once its lock was
    /// taken (its last page arrived meanwhile).
    /// </summary>
    private async Task<bool> CloseOneAsync(Guid requestId, Guid artefactId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var now = time.GetUtcNow();
        string? transactionId;
        AbdmConsentArtefact artefact;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await LockTransferAsync(artefactId, ct);
            var request = await db.Set<AbdmHealthInformationRequest>().FirstAsync(r => r.Id == requestId, ct);
            if (request.Status is not (AbdmHealthInformationStatus.Sent or AbdmHealthInformationStatus.Requested))
            {
                return false;
            }

            var pages = await db.Set<AbdmReceivedRecord>().Where(r => r.RequestEntityId == requestId).Select(r => r.PageNumber).Distinct().CountAsync(ct);
            var hours = (int)TransferDeadline.TotalHours;
            transactionId = request.Status == AbdmHealthInformationStatus.Requested ? request.TransactionId : null;
            End(request, AbdmHealthInformationStatus.Failed, transactionId is null
                ? $"The consent manager did not pass the request on within {hours} hours."
                : request.PageCount is { } count
                    ? $"Only {pages} of the {count} pages the provider announced arrived within {hours} hours."
                    : $"No page the hospital could read arrived within {hours} hours.");
            request.CompletedAt = now;
            artefact = await db.Set<AbdmConsentArtefact>().AsNoTracking().FirstAsync(a => a.Id == artefactId, ct);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }

        log.LogWarning("An ABDM transfer that was still waiting {Hours} hours after it was asked for was closed", (int)TransferDeadline.TotalHours);
        if (transactionId is not null)
        {
            await NotifyAsync(requestId, artefact, transactionId, closedUnfinished: true, now, ct);
        }

        return true;
    }

    /// <summary>
    /// Tells the consent manager what arrived of a transfer, per care context: <c>OK</c> when every record of it was read,
    /// <c>ERRORED</c> with what was wrong otherwise; for a transfer closed before every page arrived, the care contexts of the
    /// consent that never arrived too, <c>ERRORED</c>. <c>TRANSFERRED</c> when any arrived, <c>FAILED</c> when none did.
    /// </summary>
    private async Task NotifyAsync(Guid requestId, AbdmConsentArtefact artefact, string transactionId, bool closedUnfinished, DateTimeOffset now, CancellationToken ct)
    {
        var received = await db.Set<AbdmReceivedRecord>().AsNoTracking().Where(r => r.RequestEntityId == requestId)
            .Select(r => new { r.CareContextReference, r.Error }).ToListAsync(ct);
        var statuses = received
            .GroupBy(r => r.CareContextReference, StringComparer.Ordinal)
            .Select(g => g.All(r => r.Error is null)
                ? new AbdmGatewayMessages.CareContextStatus(g.Key, "OK", "Received")
                : new AbdmGatewayMessages.CareContextStatus(g.Key, "ERRORED", g.First(r => r.Error is not null).Error!))
            .ToList();
        if (closedUnfinished)
        {
            var arrived = received.Select(r => r.CareContextReference).ToHashSet(StringComparer.Ordinal);
            var notReceived = $"Not received within {(int)TransferDeadline.TotalHours} hours of the request.";
            statuses.AddRange((JsonSerializer.Deserialize<List<AbdmGatewayMessages.ConsentCareContext>>(artefact.CareContextsJson, AbdmGatewayMessages.Json) ?? [])
                .Select(c => c.CareContextReference).OfType<string>().Distinct(StringComparer.Ordinal)
                .Where(reference => !arrived.Contains(reference))
                .Select(reference => new AbdmGatewayMessages.CareContextStatus(reference, "ERRORED", notReceived)));
        }

        var (settings, _, _) = await configuration.ReadAsync(ct);
        var notified = await gateway.NotifyReceivedAsync(new AbdmGatewayMessages.TransferNotify(new AbdmGatewayMessages.TransferNotification(
            artefact.ArtefactId,
            transactionId,
            HttpAbdmGatewayClient.Timestamp(now),
            new AbdmGatewayMessages.Notifier("HIU", settings.HiuIdentity ?? string.Empty),
            new AbdmGatewayMessages.StatusNotification(
                statuses.Any(s => s.HiStatus == "OK") ? "TRANSFERRED" : "FAILED",
                artefact.HipId ?? string.Empty,
                statuses))), ct);
        if (notified.IsFailure)
        {
            log.LogWarning("The receipt of transfer {Transaction} was not reported: {Reason}", transactionId, notified.Error!.Message);
        }
    }

    /// <summary>The name of the lock of one consent artefact's transfers, held until the transaction ends.</summary>
    internal static string TransferLock(Guid artefactId) => "abdm.transfer:" + artefactId.ToString("N");

    private Task LockTransferAsync(Guid artefactId, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({TransferLock(artefactId)}, 0))", ct);

    private static void End(AbdmHealthInformationRequest request, AbdmHealthInformationStatus status, string error)
    {
        request.Status = status;
        request.PrivateKeyCipher = null;
        request.Error = Clip(error, 500);
    }

    private static AbdmReceivedRecordSummary Summary(AbdmReceivedRecord r, string artefactId, string? hipName) => new(
        r.Id, artefactId, hipName, r.CareContextReference, r.Title, r.RecordDate, r.CreatedAt, r.ChecksumMatches, r.Error);

    [SuppressMessage("Security", "CA5351:Do Not Use Broken Cryptographic Primitives",
        Justification = "ABDM's data push names each entry by the MD5 of its document; integrity comes from AES-GCM's tag.")]
    private static string Md5(string text) => Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(text)));

    private static string? Describe(AbdmGatewayMessages.GatewayError? error) =>
        error is null ? null : string.Join(" ", new[] { error.Code, error.Message }.Where(s => !string.IsNullOrWhiteSpace(s)));

    private static string? Clip(string? text, int length) =>
        string.IsNullOrEmpty(text) ? text : text.Length > length ? text[..length] : text;
}
