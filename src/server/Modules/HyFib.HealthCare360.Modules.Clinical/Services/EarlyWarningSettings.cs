using HyFib.HealthCare360.Modules.Clinical.Domain;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.Clinical.Services;

/// <summary>The settings of the early warning scores (<see cref="EarlyWarning"/>).</summary>
public static class EarlyWarningSettings
{
    /// <summary>
    /// Per facility, or for the whole hospital: whether a child's vital signs are scored on the paediatric early warning
    /// chart (<see cref="Pews"/>). Off unless set to <c>true</c>: the chart's respiration and heart-rate bands are
    /// provisional placeholders until the hospital's paediatricians sign off a transcription of the NHS England charts.
    /// While it is off a child's vital signs get no score and raise no escalation, and the observation chart, the ward
    /// round, the bed board and the downtime sheet say why (<see cref="EarlyWarning.PewsNotSwitchedOn"/>).
    /// </summary>
    public const string PewsEnabled = "clinical.pews.enabled";

    /// <summary>Whether PEWS is switched on at <paramref name="facilityId"/>: its own value, else the hospital's; off when neither is set.</summary>
    public static async Task<bool> PewsEnabledAsync(ISettingsService settings, Guid? facilityId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return await settings.GetAsync<bool?>(PewsEnabled, facilityId, ct) == true;
    }
}
