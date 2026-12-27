using System.Globalization;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Platform.Security;
using Npgsql;

namespace HyFib.HealthCare360.Modules.Patients.Persistence;

internal static class PatientsSchema
{
    public const string Name = "patients";
}

internal sealed class PatientConfiguration : IEntityTypeConfiguration<Patient>
{
    /// <summary>
    /// One record per Aadhaar number. Registration, editing and identity checks look first; this index refuses the second
    /// of two desks that link the same number at the same moment. A merged record gives its number up.
    /// </summary>
    public const string OneRecordPerAadhaarNumber = "ux_patients_aadhaar_index";

    /// <summary>
    /// One record per ABHA number, as per Aadhaar number (platform-integrity-3, review of 4 December 2026): two UHIDs holding one
    /// ABHA would each be offered the other's health records. A merged record gives its number up.
    /// </summary>
    public const string OneRecordPerAbhaNumber = "ux_patients_abha_number_index";

    /// <summary>Whether saving failed because another record took the Aadhaar number first.</summary>
    public static bool AadhaarNumberTaken(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OneRecordPerAadhaarNumber };

    /// <summary>Whether saving failed because another record took the ABHA number first.</summary>
    public static bool AbhaNumberTaken(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OneRecordPerAbhaNumber };

    public void Configure(EntityTypeBuilder<Patient> b)
    {
        // A set of flags, so a number: enums are stored by name elsewhere, which cannot hold a combination.
        b.Property(x => x.SensitiveCategories).HasConversion<int>().HasDefaultValue(SensitiveCategory.None).HasSentinel(SensitiveCategory.None);
        b.ToTable("patients", PatientsSchema.Name);
        b.Property(x => x.Uhid).HasMaxLength(20);
        b.Property(x => x.Title).HasMaxLength(16);
        b.Property(x => x.FirstName).HasMaxLength(100);
        b.Property(x => x.MiddleName).HasMaxLength(100);
        b.Property(x => x.LastName).HasMaxLength(100);
        b.Property(x => x.FullName).HasMaxLength(302);
        b.Property(x => x.Phone).HasMaxLength(20);
        b.Property(x => x.PhoneVerifiedNumber).HasMaxLength(20);
        b.Ignore(x => x.IsPhoneVerified);
        b.Property(x => x.AlternatePhone).HasMaxLength(20);
        b.Property(x => x.Email).HasMaxLength(256);
        b.Property(x => x.GuardianName).HasMaxLength(200);
        b.Property(x => x.EmergencyContactName).HasMaxLength(200);
        b.Property(x => x.EmergencyContactPhone).HasMaxLength(20);
        b.Property(x => x.EmergencyContactRelation).HasMaxLength(64);
        b.Property(x => x.Occupation).HasMaxLength(100);
        b.Property(x => x.Religion).HasMaxLength(64);
        b.Property(x => x.Nationality).HasMaxLength(64);
        b.Property(x => x.PreferredLanguage).HasMaxLength(32);
        b.Property(x => x.AbhaNumberCipher).HasMaxLength(256).IsProtectedValue();
        b.Property(x => x.AbhaNumberIndex).HasMaxLength(64).IsBlindIndexOf(nameof(Patient.AbhaNumberCipher));
        b.Property(x => x.AbhaNumberMasked).HasMaxLength(20);
        b.Property(x => x.AbhaAddress).HasMaxLength(128);
        b.Property(x => x.AadhaarLast4).HasMaxLength(4);
        b.Property(x => x.AadhaarCipher).HasMaxLength(256).IsProtectedValue();
        // On the original key for good (FixedBlindIndex): the numbers linked before the number was kept in full have only this and
        // the last four digits, so theirs cannot be computed again, and every number is looked for the same way.
        b.Property(x => x.AadhaarIndex).HasMaxLength(64);
        b.Property(x => x.Notes).HasMaxLength(2000);
        b.ComplexProperty(x => x.Address, a =>
        {
            a.Property(p => p.Line1).HasMaxLength(200);
            a.Property(p => p.Line2).HasMaxLength(200);
            a.Property(p => p.City).HasMaxLength(100);
            a.Property(p => p.District).HasMaxLength(100);
            a.Property(p => p.State).HasMaxLength(100);
            a.Property(p => p.PinCode).HasMaxLength(10);
            a.Property(p => p.Country).HasMaxLength(100);
        });

        b.HasIndex(x => x.Uhid).IsUnique();
        b.HasIndex(x => x.Phone);
        b.HasIndex(x => x.AbhaNumberIndex).IsUnique().HasFilter("abha_number_index IS NOT NULL AND is_deleted = false")
            .HasDatabaseName(OneRecordPerAbhaNumber);
        b.HasIndex(x => x.AadhaarIndex).IsUnique().HasFilter("aadhaar_index IS NOT NULL AND is_deleted = false")
            .HasDatabaseName(OneRecordPerAadhaarNumber);
        b.HasIndex(x => x.RegisteredAt);
        b.HasIndex(x => new { x.FirstName, x.DateOfBirth });
        // Fuzzy name search (PERF-02): trigram GIN index.
        b.HasIndex(x => x.FullName).HasMethod("gin").HasOperators("gin_trgm_ops");

        // The other searches the front desk types (PERF-02, PatientQueries.Search), each matched by an index: a mobile
        // number may be the alternate one, a UHID is typed in full or by its start, and a few last digits are a UHID's or
        // a mobile number's. Over a million patients any of them without its index reads the whole register.
        b.HasIndex(x => x.AlternatePhone);
        b.HasIndex(x => x.Uhid, "UhidPrefix").HasOperators("varchar_pattern_ops").HasDatabaseName("ix_patients_uhid_prefix");
        b.HasIndex(x => x.Uhid, "UhidTrigram").HasMethod("gin").HasOperators("gin_trgm_ops").HasDatabaseName("ix_patients_uhid_trigram");
        b.HasIndex(x => x.Phone, "PhoneTrigram").HasMethod("gin").HasOperators("gin_trgm_ops").HasDatabaseName("ix_patients_phone_trigram");

        // The records merged into a patient, whose tests and scans the patient's record shows (MergedRecords): looked up on
        // every list of a patient's diagnostics, and few, so a partial index.
        b.HasIndex(x => x.MergedIntoPatientId).HasFilter("merged_into_patient_id IS NOT NULL");
    }
}

internal sealed class VisitConfiguration : IEntityTypeConfiguration<Visit>
{
    /// <summary>
    /// The hospital's calendar day (India) of the visit's <c>visited_at</c>, worked out by the database as a stored column.
    /// A shadow property: the visit's own day is its <see cref="Visit.VisitedAt"/>, and this column is there for
    /// <see cref="OneOpenVisitPerDay"/> and the check-in's look for the visit that index holds.
    /// </summary>
    public const string VisitDate = "VisitDate";

    /// <summary>
    /// One open out-patient visit (waiting or in consultation) per patient, facility, department and hospital day (PMS-03),
    /// and so one queue token: the check-in looks for it under the patient's lock (<see cref="Services.FrontDeskLocks"/>),
    /// and this index refuses the second of two check-ins at the same moment even from a path that took no lock. A visit
    /// without a department is the same visit as another without one (nulls not distinct), as the check-in's look has it.
    /// It holds from <see cref="OneOpenVisitPerDayFrom"/>.
    /// </summary>
    public const string OneOpenVisitPerDay = "ux_visits_one_open_out_patient_visit_per_day";

    /// <summary>
    /// The first hospital day <see cref="OneOpenVisitPerDay"/> holds, as the index's filter and the upgrade's check
    /// (<see cref="OpenVisitDuplicates"/>) write it: the day of the release that brings the index, set when its migration is
    /// made. Two open visits of one patient on an earlier day, as two desks checking the patient in at once could make before,
    /// stay as they are, for the desk to close one of them; two on that day or later stop the upgrade before the index is
    /// built, with the visits named (<see cref="OpenVisitDuplicates.StopUpgradeSql"/>). The check-in's own look under the
    /// patient's lock holds every day.
    /// </summary>
    public const string OneOpenVisitPerDayFromDate = "2026-11-22";

    /// <summary>The first hospital day <see cref="OneOpenVisitPerDay"/> holds (<see cref="OneOpenVisitPerDayFromDate"/>).</summary>
    public static readonly DateOnly OneOpenVisitPerDayFrom = DateOnly.ParseExact(OneOpenVisitPerDayFromDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Whether saving failed because the patient already has that open visit (<see cref="OneOpenVisitPerDay"/>).</summary>
    public static bool SecondOpenVisit(DbUpdateException exception) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: OneOpenVisitPerDay };

    public void Configure(EntityTypeBuilder<Visit> b)
    {
        b.ToTable("visits", PatientsSchema.Name);
        b.Property(x => x.VisitNumber).HasMaxLength(24);
        b.Property(x => x.ReferredBy).HasMaxLength(200);
        b.Property(x => x.ChiefComplaint).HasMaxLength(500);
        b.Property(x => x.MlcNumber).HasMaxLength(64);
        b.Property(x => x.FreeTreatmentReason).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Property(x => x.CancelReason).HasMaxLength(300);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.VisitNumber).IsUnique();
        b.HasIndex(x => new { x.PatientId, x.VisitedAt });
        b.HasIndex(x => new { x.FacilityId, x.VisitedAt });
        b.HasIndex(x => new { x.PractitionerId, x.VisitedAt });
        b.HasIndex(x => x.AppointmentId);

        // AT TIME ZONE with a named zone, then ::date, is immutable, as a stored column needs (timestamptz::date is not).
        b.Property<DateOnly>(VisitDate).HasComputedColumnSql($"(visited_at AT TIME ZONE '{HospitalTimeZone.Id}')::date", stored: true);
        b.HasIndex(nameof(Visit.PatientId), nameof(Visit.FacilityId), nameof(Visit.DepartmentId), VisitDate)
            .IsUnique()
            .HasFilter($"type = 'OutPatient' AND status IN ('Open', 'InProgress') AND is_deleted = false AND visit_date >= DATE '{OneOpenVisitPerDayFromDate}'")
            .AreNullsDistinct(false)
            .HasDatabaseName(OneOpenVisitPerDay);
    }
}

internal sealed class QueueTokenConfiguration : IEntityTypeConfiguration<QueueToken>
{
    public void Configure(EntityTypeBuilder<QueueToken> b)
    {
        b.ToTable("queue_tokens", PatientsSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.Label).HasMaxLength(16);
        b.Property(x => x.Room).HasMaxLength(32);
        b.Property(x => x.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        b.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.FacilityId, x.DepartmentId, x.TokenDate, x.Sequence }).IsUnique();
        b.HasIndex(x => new { x.TokenDate, x.Status });
        b.HasIndex(x => x.VisitId);
    }
}

internal sealed class VisitJourneyOverrideConfiguration : IEntityTypeConfiguration<VisitJourneyOverride>
{
    /// <summary>A step of a visit is let go once: the second of two at the same moment is refused.</summary>
    public const string OnePerStep = "ux_visit_journey_overrides_visit_step";

    public void Configure(EntityTypeBuilder<VisitJourneyOverride> b)
    {
        b.ToTable("visit_journey_overrides", PatientsSchema.Name);
        b.Property(x => x.HoldCode).HasMaxLength(64);
        b.Property(x => x.Pending).HasMaxLength(500);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.HasOne<Visit>().WithMany().HasForeignKey(x => x.VisitId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.VisitId, x.Step }).IsUnique().HasDatabaseName(OnePerStep);
        b.HasIndex(x => x.PatientId);
    }
}

internal sealed class EnquiryConfiguration : IEntityTypeConfiguration<Enquiry>
{
    public void Configure(EntityTypeBuilder<Enquiry> b)
    {
        b.ToTable("enquiries", PatientsSchema.Name);
        b.Property(x => x.Name).HasMaxLength(200);
        b.Property(x => x.Phone).HasMaxLength(20);
        b.Property(x => x.Details).HasMaxLength(2000);
        b.Property(x => x.Response).HasMaxLength(2000);
        b.HasIndex(x => new { x.Status, x.CreatedAt });
    }
}

internal sealed class VisitorPassConfiguration : IEntityTypeConfiguration<VisitorPass>
{
    public void Configure(EntityTypeBuilder<VisitorPass> b)
    {
        b.ToTable("visitor_passes", PatientsSchema.Name);
        b.Property(x => x.PassNumber).HasMaxLength(24);
        b.Property(x => x.VisitorName).HasMaxLength(200);
        b.Property(x => x.Phone).HasMaxLength(20);
        b.Property(x => x.Relation).HasMaxLength(64);
        b.Property(x => x.IdProofType).HasMaxLength(64);
        b.Property(x => x.IdProofLast4).HasMaxLength(4);
        b.Property(x => x.AadhaarCipher).HasMaxLength(256).IsProtectedValue();
        b.Property(x => x.AadhaarIndex).HasMaxLength(64);
        b.Property(x => x.Purpose).HasMaxLength(200);
        b.Property(x => x.Location).HasMaxLength(128);
        b.Property(x => x.Organisation).HasMaxLength(200);
        b.Property(x => x.PersonToMeet).HasMaxLength(200);
        b.Property(x => x.WorkDone).HasMaxLength(1000);
        b.HasIndex(x => x.PassNumber).IsUnique();
        b.HasIndex(x => new { x.Status, x.ValidUntil });
        b.HasIndex(x => x.PatientId);
        b.HasIndex(x => x.AadhaarIndex).HasFilter("aadhaar_index IS NOT NULL");
    }
}

internal sealed class PortalFamilyLinkConfiguration : IEntityTypeConfiguration<PortalFamilyLink>
{
    public void Configure(EntityTypeBuilder<PortalFamilyLink> b)
    {
        b.ToTable("portal_family_links", PatientsSchema.Name);
        b.Property(x => x.AccountPhone).HasMaxLength(20);
        b.Property(x => x.ConsentGivenBy).HasMaxLength(200);
        b.Property(x => x.CodeSentTo).HasMaxLength(20);
        b.Property(x => x.RevokedReason).HasMaxLength(300);
        b.Ignore(x => x.IsActive);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);

        // One link in force per account and patient; ended links stay as history.
        b.HasIndex(x => new { x.AccountPhone, x.PatientId }).IsUnique().HasFilter("revoked_at IS NULL");
        b.HasIndex(x => x.PatientId);
    }
}

internal sealed class PortalLinkConfiguration : IEntityTypeConfiguration<PortalLink>
{
    public void Configure(EntityTypeBuilder<PortalLink> b)
    {
        b.ToTable("portal_links", PatientsSchema.Name);
        b.Property(x => x.Phone).HasMaxLength(20);
        b.Property(x => x.TokenHash).HasMaxLength(64);
        b.Property(x => x.RevokedReason).HasMaxLength(32);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);

        // Every opening of a link looks it up by its token's hash.
        b.HasIndex(x => x.TokenHash).IsUnique();

        // The patient's links, newest first: the list on the record, the 24-hour count and the links a new one replaces.
        b.HasIndex(x => new { x.PatientId, x.CreatedAt });
    }
}

internal sealed class PatientPhoneChangeConfiguration : IEntityTypeConfiguration<PatientPhoneChange>
{
    public void Configure(EntityTypeBuilder<PatientPhoneChange> b)
    {
        b.ToTable("patient_phone_changes", PatientsSchema.Name);
        b.Property(x => x.Phone).HasMaxLength(20);
        b.Property(x => x.PreviousPhone).HasMaxLength(20);
        b.Property(x => x.CodeHash).HasMaxLength(64);
        b.Ignore(x => x.AttemptsLeft);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);

        // The patient's latest change (the one a new code supersedes, the dialog's pending one), and the data summary's count.
        b.HasIndex(x => new { x.PatientId, x.CreatedAt });

        // The codes a number was sent in the last 15 minutes, whichever patient they were for.
        b.HasIndex(x => new { x.Phone, x.CreatedAt });
    }
}

internal sealed class BreakGlassAccessConfiguration : IEntityTypeConfiguration<BreakGlassAccess>
{
    public void Configure(EntityTypeBuilder<BreakGlassAccess> b)
    {
        b.ToTable("break_glass_grants", PatientsSchema.Name);
        b.HasKey(x => x.Id);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);

        // Every opening of a restricted record looks up the user's grant for it.
        b.HasIndex(x => new { x.PatientId, x.UserId, x.ExpiresAt });
    }
}

internal sealed class PortalFamilyCodeConfiguration : IEntityTypeConfiguration<PortalFamilyCode>
{
    public void Configure(EntityTypeBuilder<PortalFamilyCode> b)
    {
        b.ToTable("portal_family_codes", PatientsSchema.Name);
        b.HasKey(x => x.Id);
        b.Property(x => x.AccountPhone).HasMaxLength(20);
        b.Property(x => x.TargetPhone).HasMaxLength(20);
        b.Property(x => x.CodeHash).HasMaxLength(64);
        b.Property(x => x.MemberCodeHash).HasMaxLength(64);
        b.Ignore(x => x.IsFrontDesk);
        b.HasIndex(x => new { x.AccountPhone, x.CreatedAt });
        b.HasIndex(x => new { x.TargetPhone, x.CreatedAt });
    }
}

internal sealed class PatientConsentConfiguration : IEntityTypeConfiguration<PatientConsent>
{
    public void Configure(EntityTypeBuilder<PatientConsent> b)
    {
        b.ToTable("patient_consents", PatientsSchema.Name);
        b.Property(x => x.ConsentVersion).HasMaxLength(16);
        b.Property(x => x.WitnessName).HasMaxLength(200);
        b.Property(x => x.SignedByRelation).HasMaxLength(64);
        b.Property(x => x.SignedByName).HasMaxLength(200);
        b.Property(x => x.RevokedReason).HasMaxLength(300);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.Ignore(x => x.IsActive);
        b.Ignore(x => x.IsScopedSharing);

        // A record-sharing consent's scope: arrays the FHIR checks read in SQL (any element, none at all); the purposes and
        // kinds as their names, like every enum.
        b.PrimitiveCollection(x => x.SharePurposes).ElementType(e => e.HasConversion<string>().HasMaxLength(32));
        b.PrimitiveCollection(x => x.ShareKinds).ElementType(e => e.HasConversion<string>().HasMaxLength(32));
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.PatientId, x.Type });
    }
}

internal sealed class PatientDocumentConfiguration : IEntityTypeConfiguration<PatientDocument>
{
    public void Configure(EntityTypeBuilder<PatientDocument> b)
    {
        b.ToTable("patient_documents", PatientsSchema.Name);
        b.Property(x => x.Title).HasMaxLength(200);
        b.Property(x => x.Source).HasMaxLength(200);
        b.Property(x => x.Notes).HasMaxLength(1000);
        b.HasOne<Patient>().WithMany().HasForeignKey(x => x.PatientId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.PatientId);
    }
}
