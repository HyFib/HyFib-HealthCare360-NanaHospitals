namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// A patient's medical certificate of cause of death (MCCD, Form 4/4A) as the mortuary needs it before a body is handed to
/// the relatives or for donation: its register number, whether it is a medico-legal death, and whether the certificate is
/// enough (confirmed by a second doctor where the facility asks for it, or reported to the Registrar).
/// </summary>
public sealed record DeathCertificateStatus(string SerialNumber, bool MedicoLegal, bool Settled, string Words);

/// <summary>Implemented by the Clinical module, which issues and confirms the certificate; read by SupportServices (the mortuary).</summary>
public interface IDeathCertificateStatusSource
{
    /// <summary>The patient's certificate (not entered in error), in any facility; null when none is issued.</summary>
    Task<DeathCertificateStatus?> ForPatientAsync(Guid patientId, CancellationToken cancellationToken);
}

internal sealed class NullDeathCertificateStatusSource : IDeathCertificateStatusSource
{
    public Task<DeathCertificateStatus?> ForPatientAsync(Guid patientId, CancellationToken cancellationToken) => Task.FromResult<DeathCertificateStatus?>(null);
}
