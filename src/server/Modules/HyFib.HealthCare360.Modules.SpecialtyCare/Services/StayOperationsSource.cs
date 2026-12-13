using HyFib.HealthCare360.Modules.SpecialtyCare.Domain.OperationTheatre;

namespace HyFib.HealthCare360.Modules.SpecialtyCare.Services;

/// <summary>
/// The operations of a stay as its documents print them (<see cref="IStayOperationsSource"/>): each completed booking of
/// the admission, with the signed operation note's findings and the implants put in. An implant is the line the theatre
/// keeps now: one corrected since prints as corrected (<see cref="SurgeryMaterial.SupersededAt"/>), and one given back
/// was removed. A note not yet signed gives nothing but its absence: the documents print what the surgeon signed. Read in
/// every facility, with the team named as they are now, removed or not: they are history.
/// </summary>
internal sealed class StayOperationsSource(HospitalDbContext db) : IStayOperationsSource
{
    public async Task<IReadOnlyList<StayOperation>> CompletedAsync(Guid admissionId, CancellationToken cancellationToken)
    {
        var bookings = await db.Set<SurgeryBooking>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(s => s.AdmissionId == admissionId && s.Status == SurgeryStatus.Completed)
            .OrderBy(s => s.StartedAt ?? s.CompletedAt)
            .ToListAsync(cancellationToken);
        if (bookings.Count == 0)
        {
            return [];
        }

        var bookingIds = bookings.Select(b => b.Id).ToList();
        var notes = await db.Set<OperationNote>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(n => bookingIds.Contains(n.SurgeryBookingId) && n.SignedAt != null)
            .ToDictionaryAsync(n => n.SurgeryBookingId, cancellationToken);
        var implants = (await db.Set<SurgeryMaterial>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(m => bookingIds.Contains(m.SurgeryBookingId) && m.Kind == MaterialKind.Implant && m.SupersededAt == null)
                .OrderBy(m => m.CreatedAt)
                .ToListAsync(cancellationToken))
            .ToLookup(m => m.SurgeryBookingId);
        var teamIds = bookings
            .SelectMany(b => b.AssistantIds.Select(id => (Guid?)id).Append(b.SurgeonId).Append(b.AnaesthetistId))
            .OfType<Guid>()
            .Distinct()
            .ToList();
        var names = await db.Set<Practitioner>().IgnoreQueryFilters([HospitalDbContext.SoftDeleteFilter]).AsNoTracking()
            .Where(p => teamIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName, cancellationToken);

        return [.. bookings.Select(b => Operation(b, notes.GetValueOrDefault(b.Id), implants[b.Id], names))];
    }

    internal static StayOperation Operation(
        SurgeryBooking booking, OperationNote? note, IEnumerable<SurgeryMaterial> implants, IReadOnlyDictionary<Guid, string> names)
    {
        string? Name(Guid? id) => id is { } known ? names.GetValueOrDefault(known) : null;
        return new StayOperation(
            booking.Id,
            booking.BookingNumber,
            note is { ProcedurePerformed: { Length: > 0 } performed } ? performed : booking.ProcedureName,
            booking.ProcedureCode,
            SideOf(booking.Laterality),
            booking.SiteLevel,
            Name(booking.SurgeonId),
            [.. booking.AssistantIds.Select(id => Name(id)).OfType<string>()],
            Name(booking.AnaesthetistId),
            booking.AnaesthesiaType.ToString(),
            booking.StartedAt,
            booking.CompletedAt,
            note?.SignedAt,
            note?.Findings,
            note?.EstimatedBloodLossMl,
            note?.Drains,
            note is null ? [] : [.. note.Specimens.Select(Specimen)],
            note?.Complications,
            [
                .. implants.Select(m => new StayImplant(
                    m.ItemName, m.Brand, m.Manufacturer, m.Specification, m.LotNumber, m.SerialNumber, m.Quantity)),
            ]);
    }

    /// <summary>"Left", "Right" or "Bilateral", as the OT register writes the side; null where a side does not apply.</summary>
    internal static string? SideOf(Laterality laterality) => laterality switch
    {
        Laterality.Left => "Left",
        Laterality.Right => "Right",
        Laterality.Bilateral => "Bilateral",
        _ => null,
    };

    /// <summary>A specimen as the summary lists it: what it is, and where it went ("Gallbladder (histopathology)").</summary>
    internal static string Specimen(SurgicalSpecimen specimen) => specimen.SentTo switch
    {
        SpecimenDestination.Histopathology => $"{specimen.Description} (histopathology)",
        SpecimenDestination.Microbiology => $"{specimen.Description} (microbiology)",
        SpecimenDestination.Cytology => $"{specimen.Description} (cytology)",
        SpecimenDestination.FrozenSection => $"{specimen.Description} (frozen section)",
        _ => specimen.Description,
    };
}
