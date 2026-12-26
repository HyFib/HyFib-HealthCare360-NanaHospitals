namespace HyFib.HealthCare360.Modules.Engagement.Domain;

/// <summary>
/// Decides whether an open lead and a patient who just booked are the same person. Leads are found by mobile number,
/// but Indian families often share one number, so the number alone would mark a son's enquiry as converted by his
/// mother's appointment. The first names must also agree: either the same word, or the same initial ("R. Kumar")
/// plus another shared word such as the surname. Honorifics and punctuation are ignored.
/// </summary>
public static class LeadMatching
{
    public static bool IsSamePerson(string? leadName, string? patientName)
    {
        var lead = Tokens(leadName);
        var patient = Tokens(patientName);
        if (lead.Length == 0 || patient.Length == 0)
        {
            return false;
        }

        if (lead[0].Length > 1 && patient[0].Length > 1)
        {
            return lead[0] == patient[0];
        }

        return lead[0][0] == patient[0][0] && lead.Skip(1).Intersect(patient.Skip(1)).Any();
    }

    /// <summary>
    /// Whether two names can be one person's in full: every name of the shorter one is in the longer, as the word or its
    /// initial, and at least one as a word. "Ravi K." is Ravi Kumar, and Ravi Sharma on the same family phone is not. For a
    /// list worked without anyone looking, where taking two people for one would leave the second out unseen.
    /// </summary>
    public static bool IsSameFullName(string? one, string? other)
    {
        var (shorter, longer) = (Tokens(one), Tokens(other).ToList());
        if (shorter.Length > longer.Count)
        {
            (shorter, longer) = ([.. longer], [.. shorter]);
        }

        // Whole words first, so an initial cannot take the word that another name needs.
        var initials = shorter.Where(name => !longer.Remove(name)).ToList();
        return initials.Count < shorter.Length && initials.All(name =>
        {
            var match = longer.FindIndex(l => l[0] == name[0] && (l.Length == 1 || name.Length == 1));
            if (match >= 0)
            {
                longer.RemoveAt(match);
            }

            return match >= 0;
        });
    }

    private static string[] Tokens(string? name) =>
        ReferralNameMatcher.Normalize(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
}
