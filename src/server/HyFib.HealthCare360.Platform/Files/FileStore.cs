using System.Buffers.Binary;
using System.Security.Cryptography;
using HyFib.HealthCare360.Platform.Auditing;
using HyFib.HealthCare360.Platform.Files.OneDrive;
using HyFib.HealthCare360.Platform.Hosting;
using HyFib.HealthCare360.Platform.Http;
using HyFib.HealthCare360.Platform.Persistence;
using HyFib.HealthCare360.Platform.Security;
using HyFib.HealthCare360.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Logging;

namespace HyFib.HealthCare360.Platform.Files;

/// <summary>Metadata for a document stored encrypted (AES-256-GCM) under the data directory.</summary>
public sealed class StoredFile : AuditableEntity
{
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string Sha256 { get; set; } = string.Empty;
    public string StoragePath { get; set; } = string.Empty;
    public string Category { get; set; } = "document";
    public Guid? PatientId { get; set; }
    public string? OwnerModule { get; set; }
    public Guid? FacilityId { get; set; }

    /// <summary>The field key the content is encrypted with (<see cref="IFieldKeyRing"/>); null for the original key.</summary>
    public string? EncryptionKeyId { get; set; }

    /// <summary>
    /// When the copy in the OneDrive folder (gap review D2, <see cref="DocumentCopier"/>) was confirmed to hold the content
    /// as it is now; null while the document is on this server alone.
    /// </summary>
    public DateTimeOffset? CopiedAt { get; set; }

    /// <summary>
    /// The QuickXorHash of the content the copy holds: as Microsoft Graph gave it back or, for a copy in the folder the
    /// OneDrive app uploads, as HC360 put it there, which <see cref="CopiedAt"/> follows once OneDrive holds it.
    /// </summary>
    public string? CopyHash { get; set; }

    /// <summary>The copies tried and failed since the content was last copied.</summary>
    public int CopyAttempts { get; set; }

    /// <summary>Why the last copy failed.</summary>
    public string? CopyError { get; set; }
}

internal sealed class StoredFileConfiguration : IEntityTypeConfiguration<StoredFile>
{
    public void Configure(EntityTypeBuilder<StoredFile> b)
    {
        b.ToTable("stored_files", "platform");
        b.Property(x => x.FileName).HasMaxLength(255);
        b.Property(x => x.ContentType).HasMaxLength(100);
        b.Property(x => x.Sha256).HasMaxLength(64);
        b.Property(x => x.StoragePath).HasMaxLength(300);
        b.Property(x => x.Category).HasMaxLength(32);
        b.Property(x => x.OwnerModule).HasMaxLength(32);
        b.Property(x => x.EncryptionKeyId).HasMaxLength(16);
        b.Property(x => x.CopyHash).HasMaxLength(28);
        b.Property(x => x.CopyError).HasMaxLength(DocumentCopier.ErrorLength);
        b.HasIndex(x => x.PatientId);
        // The documents not yet copied to OneDrive, which the background copy reads newest first.
        b.HasIndex(x => x.CreatedAt).HasDatabaseName("ix_stored_files_not_copied").HasFilter("copied_at IS NULL");
    }
}

public sealed record StoredFileDto(Guid Id, string FileName, string ContentType, long SizeBytes, string Category, Guid? PatientId, DateTimeOffset CreatedAt);

public interface IFileStore
{
    /// <summary>Validates type by content signature, encrypts and stores the file.</summary>
    Task<Result<StoredFile>> SaveAsync(Stream content, string fileName, string category, Guid? patientId, string? ownerModule, CancellationToken cancellationToken);

    Task<Result<(StoredFile File, byte[] Content)>> ReadAsync(Guid id, CancellationToken cancellationToken);

    Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the content of files saved in a transaction that is rolled back: their rows go with it, and content that no
    /// row names is PHI that retention and deletion cannot find. Never for a file whose row is kept: <see cref="DeleteAsync"/>
    /// keeps the content of those, for retention.
    /// </summary>
    void Discard(IEnumerable<StoredFile> files);
}

internal sealed class EncryptedFileStore(
    HospitalDbContext db,
    DataDirectories directories,
    IFieldProtector protector,
    IFieldKeyRing keys,
    ICurrentUser currentUser,
    TimeProvider time,
    ILogger<EncryptedFileStore> logger,
    DocumentCopier? copier = null) : IFileStore
{
    public const long MaxBytes = 25 * 1024 * 1024;

    /// <summary>SCP-ECG has no registered media type; HC360 stores it under this one.</summary>
    public const string ScpEcgContentType = "application/x-scp-ecg";

    private const string Purpose = "files";

    public async Task<Result<StoredFile>> SaveAsync(Stream content, string fileName, string category, Guid? patientId, string? ownerModule, CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        if (buffer.Length == 0)
        {
            return Error.Field("file", "The file is empty.");
        }

        if (buffer.Length > MaxBytes)
        {
            return Error.Field("file", "Files must be 25 MB or smaller.");
        }

        var bytes = buffer.ToArray();
        var contentType = SniffContentType(bytes);
        if (contentType is null)
        {
            return Error.Field("file", "Only PDF, PNG, JPEG, WebP, DICOM and SCP-ECG files are accepted.");
        }

        var now = time.GetUtcNow();
        var file = new StoredFile
        {
            FileName = FileNameFor(fileName, contentType),
            ContentType = contentType,
            SizeBytes = bytes.LongLength,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            Category = string.IsNullOrWhiteSpace(category) ? "document" : category.Trim().ToLowerInvariant(),
            PatientId = patientId,
            OwnerModule = ownerModule,
            FacilityId = currentUser.FacilityId,
        };
        file.StoragePath = Path.Combine(now.ToString("yyyy", System.Globalization.CultureInfo.InvariantCulture), now.ToString("MM", System.Globalization.CultureInfo.InvariantCulture), $"{file.Id:N}.bin");

        var fullPath = Path.Combine(directories.Files, file.StoragePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var encrypted = protector.ProtectBytes(bytes, Purpose);
        file.EncryptionKeyId = keys.KeyIdOf(encrypted);
        // On the disk before the row is committed, so a power cut cannot leave a row whose file is empty or torn.
        await DurableFile.CreateAsync(fullPath, encrypted, cancellationToken);

        // And on a second machine too, in OneDrive (gap review D2), checked by its hash: a disk that fails a moment after the
        // save loses nothing. When the copy cannot be made in time, the save goes on, the document is on this server alone,
        // and it is copied in the background, with System health saying so meanwhile.
        if (copier is { Enabled: true })
        {
            var copy = await copier.CopyAsync(file.StoragePath, encrypted, copier.SaveBudget, cancellationToken);
            if (copy.Hash is not null)
            {
                // In the folder the OneDrive app uploads, it is on this server alone until OneDrive holds it: the background
                // copy dates it then.
                file.CopyHash = copy.Hash;
                file.CopiedAt = copy.Copied ? time.GetUtcNow() : null;
            }
            else
            {
                (file.CopyAttempts, file.CopyError) = (1, copy.Error);
                copier.CopyLater();
            }
        }

        db.Add(file);
        await db.SaveChangesAsync(cancellationToken);
        return file;
    }

    public async Task<Result<(StoredFile File, byte[] Content)>> ReadAsync(Guid id, CancellationToken cancellationToken)
    {
        var file = await db.Set<StoredFile>().AsNoTracking().FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (file is null)
        {
            return Error.NotFound("File", id);
        }

        var fullPath = Path.Combine(directories.Files, file.StoragePath);
        if (!File.Exists(fullPath))
        {
            return Error.NotFound("File content", id);
        }

        var content = protector.UnprotectBytes(await File.ReadAllBytesAsync(fullPath, cancellationToken), Purpose);
        return (file, content);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        var file = await db.Set<StoredFile>().FirstOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (file is null)
        {
            return Error.NotFound("File", id);
        }

        // Soft delete keeps the encrypted blob for medico-legal retention; purge is a retention job.
        db.Remove(file);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public void Discard(IEnumerable<StoredFile> files)
    {
        var copied = new List<string>();
        foreach (var file in files)
        {
            if (file.CopyHash is not null)
            {
                copied.Add(file.StoragePath);
            }

            db.Entry(file).State = EntityState.Detached;
            var fullPath = Path.Combine(directories.Files, file.StoragePath);
            try
            {
                File.Delete(fullPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Whatever failed before this is what the caller reports; this is left for IT to remove.
                logger.LogWarning(e, "The content of file {FileId}, whose row was rolled back, could not be removed: {Path}", file.Id, fullPath);
            }
        }

        // Their copies in OneDrive too, which no row names now either.
        copier?.DeleteSoon(copied);
    }

    // DICOM Part 10: a 128-byte preamble followed by "DICM" (ECG/echo/cardiology device output, key images).
    private static bool IsDicom(ReadOnlySpan<byte> bytes) => bytes.Length > 132 && bytes.Slice(128, 4).SequenceEqual("DICM"u8);

    /// <summary>
    /// An SCP-ECG record (EN 1064), the format ECG machines export: a CRC and the record's length, then section 0, whose
    /// header holds the section number 0 and "SCPECG" in its reserved bytes. A record without that text is taken when its
    /// length and its CRC-CCITT agree with the file.
    /// </summary>
    private static bool IsScpEcg(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= 22
        && BinaryPrimitives.ReadUInt32LittleEndian(bytes[2..]) == bytes.Length
        && BinaryPrimitives.ReadUInt16LittleEndian(bytes[8..]) == 0
        && (bytes.Slice(16, 6).SequenceEqual("SCPECG"u8)
            || Crc16Ccitt(bytes[2..]) == BinaryPrimitives.ReadUInt16LittleEndian(bytes));

    /// <summary>CRC-CCITT as SCP-ECG computes it: polynomial 0x1021, starting from 0xFFFF.</summary>
    internal static ushort Crc16Ccitt(ReadOnlySpan<byte> bytes)
    {
        var crc = 0xFFFF;
        foreach (var value in bytes)
        {
            crc ^= value << 8;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = ((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)) & 0xFFFF;
            }
        }

        return (ushort)crc;
    }

    internal static string? SniffContentType(ReadOnlySpan<byte> bytes) =>
        IsDicom(bytes) ? "application/dicom" : IsScpEcg(bytes) ? ScpEcgContentType : bytes switch
        {
            [0x25, 0x50, 0x44, 0x46, 0x2D, ..] => "application/pdf",
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, ..] => "image/png",
            [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
            [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
            _ => null,
        };

    // The extensions each accepted type may carry; the first is the one given when the uploaded name's does not fit.
    private static readonly Dictionary<string, string[]> Extensions = new(StringComparer.Ordinal)
    {
        ["application/pdf"] = [".pdf"],
        ["image/png"] = [".png"],
        ["image/jpeg"] = [".jpg", ".jpeg"],
        ["image/webp"] = [".webp"],
        ["application/dicom"] = [".dcm"],
        [ScpEcgContentType] = [".scp"],
    };

    /// <summary>
    /// The uploader's file name, cleaned, with an extension that says what the file really is: a PDF uploaded as
    /// "results.hta" is kept as "results.pdf", so saving it later can never produce a program or a web page.
    /// </summary>
    internal static string FileNameFor(string? fileName, string contentType)
    {
        var name = SanitizeFileName(fileName);
        var extensions = Extensions[contentType];
        if (extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
        {
            return name;
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        return (string.IsNullOrWhiteSpace(stem) ? "document" : stem) + extensions[0];
    }

    // The last part of the name as the browser sent it, whichever separator its machine uses, without a drive ("C:"),
    // cleaned of the characters Windows refuses in a name: the same name on any host (Path.GetFileName and
    // Path.GetInvalidFileNameChars follow the server's own system, so on Linux "C:\fakepath\run.png" kept its folders).
    private static readonly char[] NotInNames = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static string SanitizeFileName(string? fileName)
    {
        var sent = fileName ?? "document";
        var name = sent[(sent.LastIndexOfAny(['/', '\\']) + 1)..];
        if (name.Length >= 2 && name[1] == ':' && char.IsAsciiLetter(name[0]))
        {
            name = name[2..];
        }

        var cleaned = new string(name.Where(c => !NotInNames.Contains(c) && !char.IsControl(c)).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "document" : cleaned.Length > 200 ? cleaned[..200] : cleaned;
    }
}

internal static class FileEndpoints
{
    /// <summary>The category the staff app's Documents tab uploads with.</summary>
    private const string PatientDocumentCategory = "patient-document";

    /// <summary>The Patients module's permission to view patients (<c>PatientsPermissions.Read</c>), which this assembly cannot reference.</summary>
    public const string PatientsRead = "patients.read";

    /// <summary>The Patients module's permission to attach and view patients' documents (<c>PatientsPermissions.Documents</c>).</summary>
    public const string PatientDocuments = "patients.documents";

    public static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/files").WithTags("Documents");

        group.MapPost("/", async (IFormFile file, [Microsoft.AspNetCore.Mvc.FromForm] string? category, [Microsoft.AspNetCore.Mvc.FromForm] Guid? patientId,
                IFileStore store, IPatientRecordAccess records, CancellationToken ct) =>
            {
                // The Documents tab's upload ('patient-document') for a patient whose documents the user may not open is refused before
                // anything is stored. Other categories (lab reports, claim attachments, consent forms...) are served by their own screens
                // under their own rules and are not checked here.
                if (patientId is { } forPatient && category == PatientDocumentCategory
                    && (await records.EnsureCanOpenAsync(forPatient, ct)) is { IsFailure: true } denied)
                {
                    return denied.Error!.ToProblem();
                }

                await using var stream = file.OpenReadStream();
                var result = await store.SaveAsync(stream, file.FileName, category ?? "document", patientId, null, ct);
                return result.ToHttpResult(f => TypedResults.Created($"/api/v1/files/{f.Id}",
                    new StoredFileDto(f.Id, f.FileName, f.ContentType, f.SizeBytes, f.Category, f.PatientId, f.CreatedAt)));
            })
            .RequirePermission(PlatformPermissions.FilesWrite)
            .DisableAntiforgery() // bearer-token API: not vulnerable to CSRF
            .WithMetadata(new RequestSizeLimitAttributeShim(EncryptedFileStore.MaxBytes + (1024 * 1024)));

        group.MapGet("/{id:guid}", async (Guid id, bool? download, IFileStore store, HospitalDbContext db, ICurrentUser user, IPermissionService permissions,
                IPatientRecordAccess records, [Microsoft.AspNetCore.Mvc.FromServices] IEnumerable<IStoredFileOwner> owners, IAuditLogger audit, CancellationToken ct) =>
            {
                var (refused, owner) = await RestrictedAsync(id, db, user, permissions, records, owners, ct);
                if (refused is not null)
                {
                    return refused;
                }

                var result = await store.ReadAsync(id, ct);
                if (result.IsFailure)
                {
                    return result.Error!.ToProblem();
                }

                var (file, content) = result.Value;
                if (owner is not null)
                {
                    await audit.PatientRecordAccessedAsync(owner.PatientId, owner.What is { } what ? $"Viewed the {what}" : $"Opened document '{file.FileName}'", ct);
                }

                return TypedResults.File(content, file.ContentType, download == true ? file.FileName : null);
            })
            .RequirePermission(PlatformPermissions.FilesRead);

        group.MapGet("/{id:guid}/meta", async (Guid id, HospitalDbContext db, ICurrentUser user, IPermissionService permissions, IPatientRecordAccess records,
                [Microsoft.AspNetCore.Mvc.FromServices] IEnumerable<IStoredFileOwner> owners, CancellationToken ct) =>
                (await RestrictedAsync(id, db, user, permissions, records, owners, ct)).Refused ?? (await db.Set<StoredFile>().Where(f => f.Id == id)
                        .Select(f => new StoredFileDto(f.Id, f.FileName, f.ContentType, f.SizeBytes, f.Category, f.PatientId, f.CreatedAt))
                        .FirstOrDefaultAsync(ct) is { } dto
                    ? TypedResults.Ok(dto)
                    : Error.NotFound("File", id).ToProblem()))
            .RequirePermission(PlatformPermissions.FilesRead);
    }

    /// <summary>
    /// Why a patient's file may not be opened by this user (null when it may), and whose it is. A file is a patient's when it
    /// says so (<see cref="StoredFile.PatientId"/>), or when a patient's record names it (<see cref="IStoredFileOwner"/>:
    /// a photo). It is for staff who may view patients or their documents (<see cref="PatientsRead"/>,
    /// <see cref="PatientDocuments"/>: the staff whose work is about patients, DPDP s.8), and it follows its record's
    /// restricted-record rules (EHR-07), as the record's documents list does, so knowing a file's id never opens a record
    /// its user may not.
    /// </summary>
    private static async Task<(IResult? Refused, Owner? Owner)> RestrictedAsync(
        Guid id, HospitalDbContext db, ICurrentUser user, IPermissionService permissions, IPatientRecordAccess records, IEnumerable<IStoredFileOwner> owners,
        CancellationToken ct)
    {
        var owner = await OwnerAsync(id, db, owners, ct);
        if (owner is null)
        {
            return (null, null);
        }

        if (user.UserId is not { } userId
            || !(await permissions.HasPermissionAsync(userId, PatientsRead, ct) || await permissions.HasPermissionAsync(userId, PatientDocuments, ct)))
        {
            return (Error.Forbidden("files.patient_record", "This document is in a patient's record, which your role does not open.").ToProblem(), owner);
        }

        var access = await records.EnsureCanOpenAsync(owner.PatientId, ct);
        return (access.IsFailure ? access.Error!.ToProblem() : null, owner);
    }

    /// <summary>The patient whose file it is: as the file says, or as a patient's record names it (<see cref="IStoredFileOwner"/>).</summary>
    private static async Task<Owner?> OwnerAsync(Guid id, HospitalDbContext db, IEnumerable<IStoredFileOwner> owners, CancellationToken ct)
    {
        var file = await db.Set<StoredFile>().Where(f => f.Id == id).Select(f => new { f.PatientId }).FirstOrDefaultAsync(ct);
        if (file is null)
        {
            return null;
        }

        if (file.PatientId is { } patientId)
        {
            return new Owner(patientId, null);
        }

        foreach (var source in owners)
        {
            if (await source.OwnerOfAsync(id, ct) is { } named)
            {
                return new Owner(named.PatientId, named.What);
            }
        }

        return null;
    }

    /// <param name="What">What the file is to the patient when their record names it ("photo"); null for a document that names them.</param>
    private sealed record Owner(Guid PatientId, string? What);
}

/// <summary>Per-endpoint request size limit (Kestrel honours IRequestSizeLimitMetadata).</summary>
internal sealed class RequestSizeLimitAttributeShim(long maxBytes) : Microsoft.AspNetCore.Http.Metadata.IRequestSizeLimitMetadata
{
    public long? MaxRequestBodySize { get; } = maxBytes;
}
