namespace HyFib.HealthCare360.Modules.VirtualCare.Domain;

/// <summary>A member of an enrolment's care team as paging reads them from the practitioner master.</summary>
public sealed record CareTeamContact(Guid PractitionerId, string Name, bool IsActive, string? Phone)
{
    public bool HasMobile => !string.IsNullOrWhiteSpace(Phone);
}

/// <summary>
/// Who of an enrolment's care team an alert pages by SMS and WhatsApp (RPM-03): its active members with a mobile number.
/// The others are named in <see cref="Gap"/>, which the alert records, so nobody is left to guess why a page never came:
/// no care team at all, nobody in it still active, or the members with no mobile number, by name. Those members are still
/// told in-app.
/// </summary>
public sealed record CareTeamPaging(IReadOnlyList<CareTeamContact> Paged, IReadOnlyList<CareTeamContact> WithoutMobile, string? Gap)
{
    public bool NobodyPaged => Paged.Count == 0;

    /// <param name="team">The enrolment's care team (practitioner ids), in its order.</param>
    /// <param name="contacts">What the practitioner master holds of them; one removed from it is missing.</param>
    public static CareTeamPaging For(IReadOnlyCollection<Guid> team, IReadOnlyCollection<CareTeamContact> contacts)
    {
        var active = team.Distinct()
            .Select(id => contacts.FirstOrDefault(c => c.PractitionerId == id))
            .OfType<CareTeamContact>()
            .Where(c => c.IsActive)
            .ToList();
        if (active.Count == 0)
        {
            return new([], [], team.Count == 0
                ? "Nobody was paged by SMS: no care team on file."
                : "Nobody was paged by SMS: nobody in the care team is still active.");
        }

        List<CareTeamContact> paged = [.. active.Where(c => c.HasMobile)];
        List<CareTeamContact> without = [.. active.Where(c => !c.HasMobile)];
        var names = string.Join(", ", without.Select(c => c.Name));
        var gap = without.Count == 0 ? null
            : paged.Count == 0 ? $"Nobody was paged by SMS: no mobile number for {names}."
            : $"No mobile number for {names}: not paged by SMS.";
        return new(paged, without, gap);
    }
}
