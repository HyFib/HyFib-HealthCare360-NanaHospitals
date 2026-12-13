using HyFib.HealthCare360.Modules.Clinical.Features.Emergency;
using HyFib.HealthCare360.Modules.Clinical.Features.Idsp;
using HyFib.HealthCare360.Modules.Clinical.Features.Stewardship;
using HyFib.HealthCare360.Modules.Clinical.Features.VitalRegistration;
using HyFib.HealthCare360.Modules.Clinical.Documents;
using HyFib.HealthCare360.Modules.Clinical.Features.DischargeSummaries;
using HyFib.HealthCare360.Modules.Clinical.Features.Diagnoses;
using HyFib.HealthCare360.Modules.Clinical.Features.Emr;
using HyFib.HealthCare360.Modules.Clinical.Features.Encounters;
using HyFib.HealthCare360.Modules.Clinical.Features.Flags;
using HyFib.HealthCare360.Modules.Clinical.Features.HealthCheckups;
using HyFib.HealthCare360.Modules.Clinical.Features.Immunizations;
using HyFib.HealthCare360.Modules.Clinical.Features.MedicalRecords;
using HyFib.HealthCare360.Modules.Clinical.Features.Notes;
using HyFib.HealthCare360.Modules.Clinical.Features.Orders;
using HyFib.HealthCare360.Modules.Clinical.Features.Portal;
using HyFib.HealthCare360.Modules.Clinical.Features.Prescriptions;
using HyFib.HealthCare360.Modules.Clinical.Features.Procedures;
using HyFib.HealthCare360.Modules.Clinical.Features.Templates;
using HyFib.HealthCare360.Modules.Clinical.Features.Vitals;
using HyFib.HealthCare360.Modules.Clinical.Services;
using HyFib.HealthCare360.Modules.Clinical.Services.Catalogue;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Platform.Documents;
using HyFib.HealthCare360.Platform.Identity;
using HyFib.HealthCare360.Platform.Networking;
using HyFib.HealthCare360.Platform.Notifications;
using HyFib.HealthCare360.Platform.Numbering;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HyFib.HealthCare360.Modules.Clinical;

/// <summary>
/// EHR / EMR physician desktop, e-prescribing, clinical orders, medical records with ICD coding and master health
/// checkup (SRS EHR-01..08, EMR-01..07, ERX-01..06, MRD-01..06, MHC-01..05).
/// </summary>
public sealed class ClinicalModule : IModule
{
    public string Name => "clinical";

    public IEnumerable<PermissionDefinition> Permissions => ClinicalPermissions.All;

    public IEnumerable<NumberSeriesDefinition> NumberSeries => ClinicalNumberSeries.All;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<ClinicalAccess>();
        services.Replace(ServiceDescriptor.Scoped<IVisitClinicalWork, VisitClinicalWorkQuery>());
        services.AddScoped<EncounterService>();
        services.AddScoped<ClinicalOrderService>();
        services.AddScoped<PrescriptionSafetyService>();
        services.AddScoped<IMedicationSafetyCheck, WardMedicationSafety>();

        // The pharmacy's refills and counter sales get the allergy and interaction checks of an e-prescription's signing.
        services.AddScoped<IDispensingSafetyCheck, DispensingMedicationSafety>();
        services.AddScoped<PrescriptionService>();
        services.AddScoped<DrugSafetyApprovals>();
        services.AddScoped<PrescriptionPrintBuilder>();
        services.AddScoped<PrescriptionSignatureSettings>();
        services.AddScoped<PrescriptionFinalCopies>();
        services.AddScoped<PrescriptionDigitalSignatureService>();
        services.AddScoped<PrescriptionNoticeRelease>();
        services.AddHostedService<PrescriptionNoticeReleaseJob>();
        services.AddSingleton<DscTrustStore>();
        services.AddSingleton<DscCrlCache>();
        services.AddSingleton<IDscOnlineRevocation, DscOnlineRevocation>();
        services.AddScoped<DscRevocationCheck>();
        services.AddHostedService<DscCrlRefreshJob>();
        services.AddScoped<IHealthWarningSource, DscTrustHealthWarnings>();
        services.AddScoped<PatientRecordQueries>();
        services.AddScoped<TimelineQueries>();
        services.AddScoped<WorklistQueries>();
        services.AddScoped<DoctorHandovers>();
        services.AddScoped<DischargeSummaryService>();
        services.AddScoped<IDischargeHoldSource, DischargeSummaryDischargeHold>();

        // The vitals and the consultation's outcome of an out-patient visit's journey (SRS OPW-02..04).
        services.AddScoped<IOutpatientJourneySource, ClinicalJourneySource>();
        services.AddScoped<CodingService>();
        services.AddScoped<IVerifiedCodingSource, VerifiedCodingSource>();
        services.AddScoped<IProcedureCatalogue, ProcedureCatalogue>();
        services.AddScoped<IDiagnosisCatalogue, DiagnosisCatalogue>();
        services.AddScoped<MedicalRecordService>();
        services.AddScoped<RecordCopyService>();
        services.AddScoped<HealthCheckupService>();
        services.AddScoped<ProcedureService>();
        services.AddScoped<VitalRegistrationService>();
        services.AddScoped<DeathCertificateStandings>();
        services.Replace(ServiceDescriptor.Scoped<IDeathCertificateStatusSource, DeathCertificateStatusSource>());
        services.AddScoped<PatientFlagApprovals>();
        services.AddScoped<HyFib.HealthCare360.Modules.Patients.Services.IDeathCertificateLookup, DeathCertificateLookup>();
        services.AddScoped<NotifiableDiseases>();
        services.AddScoped<IdspService>();
        services.AddScoped<EmergencyService>();
        services.AddScoped<AgainstAdviceDeclarations>();
        services.AddWitnessPurpose(AgainstAdviceDeclarations.DoctorPurpose);
        services.AddWitnessPurpose(AgainstAdviceDeclarations.ErWitness);
        services.AddScoped<StewardshipService>();
        services.AddScoped<AntimicrobialCultureReview>();
        services.AddScoped<IAntimicrobialStewardship, AntimicrobialStewardship>();

        // The ICD-10 and ICD-10-PCS catalogues: imports of the hospital's WHO and CMS files, and the chapters and blocks in use.
        services.AddScoped<IcdClassificationProvider>();
        services.AddScoped<CatalogueImporter>();

        // The PDFs that messages to patients carry (the prescription with the "prescription shared" message).
        services.AddScoped<INotificationDocumentSource, PrescriptionDocumentSource>();
        services.AddScoped<INotificationDocumentSource, DischargeSummaryDocumentSource>();

        // The documents a copy of the record holds (MRD-04, BSA 2023 s.63), with the other modules' own.
        services.AddScoped<IRecordDocumentSource, ClinicalRecordDocuments>();
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        WorklistEndpoints.Map(endpoints);
        HandoverEndpoints.Map(endpoints);
        PatientRecordEndpoints.Map(endpoints);
        EncounterEndpoints.Map(endpoints);
        VitalEndpoints.Map(endpoints);
        Features.Journey.OutpatientStepEndpoints.Map(endpoints);
        FlagEndpoints.Map(endpoints);
        DiagnosisEndpoints.Map(endpoints);
        NoteEndpoints.Map(endpoints);
        ImmunizationEndpoints.Map(endpoints);
        ProcedureEndpoints.Map(endpoints);
        TemplateEndpoints.Map(endpoints);
        OrderEndpoints.Map(endpoints);
        PrescriptionEndpoints.Map(endpoints);
        DrugSearchEndpoints.Map(endpoints);
        DrugSafetyEndpoints.Map(endpoints);
        PrescriptionVerificationEndpoints.Map(endpoints);
        DischargeSummaryEndpoints.Map(endpoints);
        VitalRegistrationEndpoints.Map(endpoints);
        IdspEndpoints.Map(endpoints);
        EmergencyEndpoints.Map(endpoints);
        StewardshipEndpoints.Map(endpoints);
        CodeCatalogueEndpoints.Map(endpoints);
        CatalogueEndpoints.Map(endpoints);
        CodingEndpoints.Map(endpoints);
        ChartEndpoints.Map(endpoints);
        PackageEndpoints.Map(endpoints);
        BookingEndpoints.Map(endpoints);
        PortalEndpoints.Map(endpoints);
    }
}
