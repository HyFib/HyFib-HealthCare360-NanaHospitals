using System.Globalization;

namespace HyFib.HealthCare360.Platform.Contracts;

/// <summary>
/// The councils a clinician is registered with to practise: a doctor with a medical council (the Tamil Nadu Medical
/// Council, TNMC, another State Medical Council or the national register), a nurse with the nursing council (the Tamil
/// Nadu Nurses and Midwives Council, TNNMC).
/// </summary>
public enum ProfessionalCouncil
{
    Medical = 0,
    Nursing,
}

/// <summary>
/// A council registration that has lapsed, as HR recorded it: the registration that expired last (its
/// <paramref name="Name"/>, such as "Tamil Nadu Medical Council", and its <paramref name="Number"/>) and the day it expired.
/// </summary>
public sealed record LapsedRegistration(string Name, string Number, DateOnly ExpiredOn)
{
    /// <summary>The registration and its expiry in words: "Tamil Nadu Medical Council registration no. 54321 expired on 15 Oct 2026".</summary>
    public string Describe()
    {
        var name = Name.Trim();
        if (!name.Contains("registration", StringComparison.OrdinalIgnoreCase))
        {
            name += " registration";
        }

        return string.Create(CultureInfo.InvariantCulture, $"{name} no. {Number.Trim()} expired on {ExpiredOn:dd MMM yyyy}");
    }
}

/// <summary>
/// The standing of a practitioner's council registration on a day, kept by HR from the credentials of the employee record
/// that links the practitioner, in any facility. Clinical asks before an e-prescription is signed in a doctor's name, and
/// before a ward medication order is written in one, the doctor's own or a verbal or telephone one (Inpatient's check,
/// <see cref="IMedicationSafetyCheck"/>). Pharmacy asks before a refill authorisation that grants more is recorded on a
/// prescription, and before a refill is approved (<c>RefillService</c>). A doctor whose medical council registration has
/// lapsed is stopped, unless a clinical reason is given for going ahead.
/// </summary>
public interface IRegistrationStanding
{
    /// <summary>
    /// The practitioner's registration with <paramref name="council"/> that has lapsed on <paramref name="day"/>: HR records at
    /// least one that expired before that day and none is valid that day (a registration is valid from its issue date, when
    /// recorded, to its expiry date: one expiring that day is still valid, one with no expiry date is for life). The one that
    /// expired last. Null when one is valid, and when HR records none that has expired: no record is not a lapse, as HR goes
    /// live after the doctors do.
    /// </summary>
    Task<LapsedRegistration?> LapsedOnAsync(Guid practitionerId, ProfessionalCouncil council, DateOnly day, CancellationToken cancellationToken);
}

/// <summary>Fallback used until the HR module registers its implementation: no registration is known, so none has lapsed.</summary>
internal sealed class NullRegistrationStanding : IRegistrationStanding
{
    public Task<LapsedRegistration?> LapsedOnAsync(Guid practitionerId, ProfessionalCouncil council, DateOnly day, CancellationToken cancellationToken) =>
        Task.FromResult<LapsedRegistration?>(null);
}
