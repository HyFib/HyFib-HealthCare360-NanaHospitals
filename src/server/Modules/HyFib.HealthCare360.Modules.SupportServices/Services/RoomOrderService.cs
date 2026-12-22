using System.Globalization;
using HyFib.HealthCare360.Modules.Inpatient.Domain;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Patients.Services;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Canteen;
using HyFib.HealthCare360.Modules.SupportServices.Domain.Dietary;
using HyFib.HealthCare360.Modules.SupportServices.Features.Canteen;
using HyFib.HealthCare360.Platform.Numbering;
using HyFib.HealthCare360.Platform.Realtime;
using HyFib.HealthCare360.Platform.Settings;

namespace HyFib.HealthCare360.Modules.SupportServices.Services;

/// <summary>
/// Food ordered from the QR code at a bed (CAN-05). Whoever holds the card orders from the canteen's menu for the patient or
/// for the attendant staying with them; the canteen takes it to the bed, and what is delivered is charged to the patient's
/// stay, line by line, through billing (<see cref="IChargePoster"/>). Nothing is charged before the food reaches the bed:
/// an order the bed does not take is cancelled as not accepted, at no charge.
/// <para>
/// The card names the bed, never a person: an order is for the stay of whoever is admitted in the bed when it is placed,
/// and the menu and the orders it shows say nothing about the patient. A photo of the card taken by a visitor is limited
/// by what an order needs: someone admitted in the bed, at most <see cref="RoomOrderRules.MaxOpenOrders"/> orders on the
/// way at once, a day's limit per stay (<see cref="RoomOrderRules.DailyLimitSetting"/>) and delivery to the bed itself.
/// </para>
/// </summary>
public sealed class RoomOrderService(
    HospitalDbContext db,
    INumberSeries numbers,
    ISettingsService settings,
    IChargePoster charges,
    IRealtimePublisher realtime,
    IFeatureFlags features,
    PatientAccessGuard guard,
    ICurrentUser currentUser,
    TimeProvider time)
{
    /// <summary>The real-time event that tells the kitchen's screen its orders changed.</summary>
    public const string ChangedEvent = "canteen.roomOrder.changed";

    /// <summary>An unknown, malformed or retired QR code: one answer for all, so the codes cannot be guessed at.</summary>
    public static Error InvalidLink { get; } = new("roomorder.invalid_link", "This link is not valid.", ErrorType.NotFound);

    private static Error OrderNotFound { get; } = new("roomorder.not_found", "This order was not found.", ErrorType.NotFound);

    private static Error NoPatient { get; } = Error.Rule("roomorder.no_patient",
        "Food can't be ordered from this bed now: nobody is admitted in it. Please ask at the nurses' station.");

    // ------------------------------------------------------------------ the room

    /// <summary>The menu a bed's QR code opens, and whether an order can be placed from it now.</summary>
    public async Task<Result<PublicRoomMenuDto>> MenuAsync(string token, CancellationToken ct)
    {
        if (await FindBedAsync(token, ct) is not { } bed)
        {
            return InvalidLink;
        }

        if (await CanteenOffAsync(bed, ct) is { } off)
        {
            return off;
        }

        var hospital = await db.Set<Facility>().AsNoTracking().Where(f => f.Id == bed.Point.FacilityId).Select(f => f.Name).FirstOrDefaultAsync(ct);
        var items = await db.Set<MenuItem>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(m => m.FacilityId == bed.Point.FacilityId && m.IsAvailable && m.OfferedToRooms)
            .OrderBy(m => m.Category).ThenBy(m => m.DisplayOrder).ThenBy(m => m.Name)
            .Take(300)
            .ToListAsync(ct);
        return new PublicRoomMenuDto(
            hospital ?? string.Empty,
            bed.WardName,
            bed.RoomNumber,
            bed.BedLabel,
            bed.Stay is null ? RoomMenuClosed.NoPatient : null,
            RoomOrderRules.DailyLimit(await DailyLimitSettingAsync(bed.Point.FacilityId, ct)),
            RoomOrderRules.MaxLines,
            RoomOrderRules.MaxQuantity,
            items.Select(m => new PublicMenuItemDto(m.Id, m.Name, m.Category, m.Price, m.GstRate, m.PriceIncludesGst, m.IsVeg, m.Description,
                m.TrackStock && m.StockOnHand <= 0)).ToList());
    }

    /// <summary>
    /// Places an order from a bed for the stay of whoever is admitted in it. The kitchen sees it at once; nothing is charged
    /// until it is delivered.
    /// </summary>
    public async Task<Result<PublicRoomOrderDto>> PlaceAsync(string token, PlaceRoomOrderRequest request, CancellationToken ct)
    {
        if (await FindBedAsync(token, ct) is not { } bed)
        {
            return InvalidLink;
        }

        if (await CanteenOffAsync(bed, ct) is { } off)
        {
            return off;
        }

        if (bed.Stay is not { } stay)
        {
            return NoPatient;
        }

        var today = time.Today();
        if (request.For == RoomOrderFor.Patient && await DietInForceAsync(stay.AdmissionId, today, ct) is { } diet && RoomOrderRules.KeepsFromFood(diet.Category))
        {
            // The diet itself is not named: whoever holds the card is not necessarily someone the patient would tell.
            return Error.Rule("roomorder.patient_diet",
                "Food can't be ordered for the patient right now. Please ask the nurse. You can still order for yourself.");
        }

        var facilityId = bed.Point.FacilityId;
        var ids = request.Lines.Select(l => l.MenuItemId).ToList();
        var items = await db.Set<MenuItem>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(m => m.FacilityId == facilityId && ids.Contains(m.Id))
            .ToDictionaryAsync(m => m.Id, ct);
        var lines = new List<RoomOrderLine>();
        foreach (var line in request.Lines)
        {
            if (!items.TryGetValue(line.MenuItemId, out var item) || !item.IsAvailable || !item.OfferedToRooms)
            {
                return Error.Rule("roomorder.item_unavailable", item is null
                    ? "One of the items you chose is no longer on the menu. Please refresh the menu and order again."
                    : $"{item.Name} is no longer on the menu. Please refresh the menu and order again.");
            }

            if (item.TrackStock && item.StockOnHand < line.Quantity)
            {
                return Error.Rule("roomorder.out_of_stock", item.StockOnHand <= 0
                    ? $"{item.Name} has run out. Please choose something else."
                    : $"Only {item.StockOnHand} {item.Name} left. Please order fewer.");
            }

            lines.Add(new RoomOrderLine
            {
                MenuItemId = item.Id,
                ItemName = item.Name,
                Quantity = line.Quantity,
                UnitPrice = item.Price,
                GstRate = item.GstRate,
                PriceIncludesGst = item.PriceIncludesGst,
                HsnSac = item.HsnSac,
                Amount = RoomOrderPricing.MenuAmount(line.Quantity, item.Price, item.GstRate, item.PriceIncludesGst),
            });
        }

        var amount = lines.Sum(l => l.Amount);
        var limit = RoomOrderRules.DailyLimit(await DailyLimitSettingAsync(facilityId, ct));
        var now = time.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // Under the stay's lock, held to the commit, which its discharge, cancellation or move takes too (EncounterLocks): a stay that ended or
        // left the bed at the same moment is found so here, and one that ends later finds this order and cancels it. It is also one order at
        // a time per stay, so two phones at the bed cannot both pass the limits below.
        await EncounterLocks.LockAsync(db, [stay.AdmissionId], ct);
        if (await StayInBedAsync(stay.AdmissionId, bed.Point, ct) is null)
        {
            return NoPatient;
        }

        var open = await db.Set<RoomOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .CountAsync(o => o.PointId == bed.Point.Id && (o.Status == RoomOrderStatus.Placed || o.Status == RoomOrderStatus.Accepted
                || o.Status == RoomOrderStatus.OnTheWay), ct);
        if (open >= RoomOrderRules.MaxOpenOrders)
        {
            return Error.Rule("roomorder.too_many_open",
                $"This bed already has {RoomOrderRules.MaxOpenOrders} orders on the way. Please wait for one to arrive before ordering more.");
        }

        var orderedToday = await db.Set<RoomOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(o => o.AdmissionId == stay.AdmissionId && o.BusinessDate == today && o.Status != RoomOrderStatus.Cancelled)
            .SumAsync(o => (decimal?)o.Amount, ct) ?? 0m;
        var withinLimit = RoomOrderRules.WithinDailyLimit(orderedToday, amount, limit);
        if (withinLimit.IsFailure)
        {
            return withinLimit.Error!;
        }

        var order = new RoomOrder
        {
            FacilityId = facilityId,
            OrderNumber = await numbers.NextAsync(SupportServicesNumberSeries.RoomFoodOrder, facilityId, ct),
            PointId = bed.Point.Id,
            BedId = bed.Point.BedId,
            AdmissionId = stay.AdmissionId,
            PatientId = stay.PatientId,
            For = request.For,
            Notes = Clean(request.Notes),
            Status = RoomOrderStatus.Placed,
            PlacedAt = now,
            BusinessDate = today,
            Amount = amount,
        };
        lines.ForEach(l => l.RoomOrderId = order.Id);
        order.Lines.AddRange(lines);
        db.Add(order);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        await realtime.ToFacilityAsync(facilityId, ChangedEvent, new { order.Id, order.Status }, ct);
        return ToPublic(order);
    }

    /// <summary>
    /// An order placed from the bed, while the stay it was placed for is still the bed's: once the patient has left, the next
    /// patient's visitors cannot read what the last one ordered.
    /// </summary>
    public async Task<Result<PublicRoomOrderDto>> OrderAsync(string token, Guid orderId, CancellationToken ct)
    {
        var order = await FindRoomOrderAsync(token, orderId, tracked: false, ct);
        return order.IsSuccess ? ToPublic(order.Value) : order.Error!;
    }

    /// <summary>Cancels an order from the bed, while the kitchen has not taken it on.</summary>
    public async Task<Result<PublicRoomOrderDto>> CancelFromRoomAsync(string token, Guid orderId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var found = await FindRoomOrderAsync(token, orderId, tracked: true, ct);
        if (found.IsFailure)
        {
            return found.Error!;
        }

        var order = found.Value;
        if (order.Status == RoomOrderStatus.Cancelled)
        {
            // Cancelled already (by the canteen, or from another phone at the bed): nothing to do.
            return ToPublic(order);
        }

        var cancelled = order.CancelFromRoom(time.GetUtcNow());
        if (cancelled.IsFailure)
        {
            return cancelled.Error!;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.ToFacilityAsync(order.FacilityId, ChangedEvent, new { order.Id, order.Status }, ct);
        return ToPublic(order);
    }

    // ------------------------------------------------------------------ the kitchen

    /// <summary>
    /// The orders still to take to the beds, oldest first, or those delivered or cancelled on a day (today when none is given),
    /// newest first: an order placed before midnight and delivered after it is the next day's.
    /// </summary>
    public async Task<IReadOnlyList<RoomOrderDto>> ListAsync(RoomOrderView view, DateOnly? date, CancellationToken ct)
    {
        var orders = db.Set<RoomOrder>().AsNoTracking().Include(o => o.Lines).AsQueryable();
        var day = date ?? time.Today();
        var dayStart = IndiaClock.StartOfDayUtc(day);
        var dayEnd = IndiaClock.StartOfDayUtc(day.AddDays(1));
        orders = view switch
        {
            RoomOrderView.Delivered => orders.Where(o => o.Status == RoomOrderStatus.Delivered && o.DeliveredAt >= dayStart && o.DeliveredAt < dayEnd)
                .OrderByDescending(o => o.DeliveredAt),
            RoomOrderView.Cancelled => orders.Where(o => o.Status == RoomOrderStatus.Cancelled && o.CancelledAt >= dayStart && o.CancelledAt < dayEnd)
                .OrderByDescending(o => o.CancelledAt),
            _ => orders.Where(o => o.Status == RoomOrderStatus.Placed || o.Status == RoomOrderStatus.Accepted || o.Status == RoomOrderStatus.OnTheWay)
                .OrderBy(o => o.PlacedAt),
        };
        return await ToDtosAsync(await orders.Take(500).ToListAsync(ct), ct);
    }

    public async Task<Result<RoomOrderDto>> GetAsync(Guid id, CancellationToken ct)
    {
        var order = await db.Set<RoomOrder>().AsNoTracking().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);
        return order is null ? Error.NotFound("Room order", id) : (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>The kitchen has seen the order and is making it: the room can no longer cancel it.</summary>
    public Task<Result<RoomOrderDto>> AcceptAsync(Guid id, uint version, CancellationToken ct) =>
        StepAsync(id, version, order => order.Accept(time.GetUtcNow()), ct);

    /// <summary>The order has left the kitchen for the bed.</summary>
    public Task<Result<RoomOrderDto>> DispatchAsync(Guid id, uint version, CancellationToken ct) =>
        StepAsync(id, version, order => order.Dispatch(time.GetUtcNow()), ct);

    /// <summary>
    /// Handed over at the bed: the stock leaves the canteen and each line is charged to the patient's stay, at no more than
    /// its menu price (<see cref="RoomOrderPricing.ChargePrice"/>), with its item's GST, under the room-order service of that
    /// rate (<see cref="RoomOrderRules.ServiceCode"/>). The order, the stock and the charges are saved together, or none.
    /// Food for a patient whose diet now keeps them from food (nil by mouth, tube feeds) is not handed over: the ward decides.
    /// </summary>
    public async Task<Result<RoomOrderDto>> DeliverAsync(Guid id, uint version, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockStayOfAsync(id, ct);
        var order = await db.Set<RoomOrder>().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
        {
            return Error.NotFound("Room order", id);
        }

        db.SetExpectedVersion(order, version);
        if (!order.IsOpen)
        {
            return order.Deliver(currentUser.DisplayName, time.GetUtcNow()).Error!;
        }

        var stay = await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.Id == order.AdmissionId)
            .Select(a => new { a.Id, a.VisitId, a.Status })
            .FirstOrDefaultAsync(ct);
        if (stay is null || stay.Status is not (AdmissionStatus.Admitted or AdmissionStatus.DischargeInitiated))
        {
            return Error.Rule("roomorder.stay_ended", "The patient's stay has ended, so this order can't be charged to it. Cancel the order.");
        }

        var today = time.Today();
        if (order.For == RoomOrderFor.Patient && await DietInForceAsync(order.AdmissionId, today, ct) is { } diet && RoomOrderRules.KeepsFromFood(diet.Category))
        {
            return Error.Rule("roomorder.diet_changed",
                $"The patient is now on '{diet.Name}', so this food can't be given to them. Ask the ward, and cancel the order if it is not to be served.");
        }

        var services = await ServicesForAsync(order.Lines.Select(l => l.GstRate).Distinct().ToList(), ct);
        if (services.IsFailure)
        {
            return services.Error!;
        }

        var itemIds = order.Lines.Select(l => l.MenuItemId).Distinct().ToList();
        var items = await db.Set<MenuItem>().Where(m => itemIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        foreach (var line in order.Lines)
        {
            // An item taken off the menu since still goes to the bed; one that keeps stock leaves it.
            if (items.TryGetValue(line.MenuItemId, out var item) && item.Consume(line.Quantity) is { IsFailure: true } consumed)
            {
                return consumed.Error!;
            }
        }

        var now = time.GetUtcNow();
        foreach (var line in order.Lines)
        {
            var price = RoomOrderPricing.ChargePrice(line.Quantity, line.UnitPrice, line.GstRate, line.PriceIncludesGst);
            var posted = await charges.PostAsync(new ChargeRequest
            {
                PatientId = order.PatientId,
                VisitId = stay.VisitId,
                AdmissionId = order.AdmissionId,
                FacilityId = order.FacilityId,
                ServiceItemId = services.Value[line.GstRate],
                Quantity = 1,
                UnitPriceOverride = price,
                Description = RoomOrderRules.ChargeDescription(line, order.OrderNumber),
                SourceModule = RoomOrderRules.ChargeSource,
                SourceReference = RoomOrderRules.ChargeReference(order.Id, line.Id),
                ServiceDate = now,
            }, ct);
            if (posted.IsFailure)
            {
                return posted.Error!;
            }

            line.Charged(posted.Value, RoomOrderPricing.Charged(price, line.GstRate));
        }

        var delivered = order.Deliver(currentUser.DisplayName, now);
        if (delivered.IsFailure)
        {
            return delivered.Error!;
        }

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Error.Conflict("roomorder.changed",
                "The order or the canteen's stock changed meanwhile (the counter may have sold the same item). Refresh the list and deliver it again.");
        }

        await transaction.CommitAsync(ct);
        await realtime.ToFacilityAsync(order.FacilityId, ChangedEvent, new { order.Id, order.Status }, ct);
        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>
    /// Cancelled by the kitchen (it cannot make the order), or taken to the bed and not accepted there
    /// (<paramref name="notAccepted"/>): either way nothing is charged.
    /// </summary>
    public Task<Result<RoomOrderDto>> CancelAsync(Guid id, string reason, bool notAccepted, uint version, CancellationToken ct) =>
        StepAsync(id, version, order => order.Cancel(notAccepted ? RoomOrderCancellation.NotAccepted : RoomOrderCancellation.Kitchen,
            reason.Trim(), currentUser.DisplayName, time.GetUtcNow()), ct);

    /// <summary>
    /// Stages the cancellation of a stay's open orders when the stay ends (discharge, a cancelled admission): the kitchen stops
    /// making them, and nothing is charged. The caller saves.
    /// </summary>
    internal async Task<IReadOnlyList<RoomOrder>> CancelForEndedStayAsync(Guid admissionId, string reason, DateTimeOffset at, CancellationToken ct)
    {
        var open = await db.Set<RoomOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
            .Where(o => o.AdmissionId == admissionId && (o.Status == RoomOrderStatus.Placed || o.Status == RoomOrderStatus.Accepted
                || o.Status == RoomOrderStatus.OnTheWay))
            .ToListAsync(ct);
        foreach (var order in open)
        {
            _ = order.Cancel(RoomOrderCancellation.StayEnded, reason, null, at);
        }

        foreach (var facilityId in open.Select(o => o.FacilityId).Distinct())
        {
            db.AfterCommit(() => _ = realtime.ToFacilityAsync(facilityId, ChangedEvent, null, CancellationToken.None));
        }

        return open;
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Takes the lock of the stay an order is for (<see cref="EncounterLocks"/>), in the caller's transaction, before the order is
    /// read to be changed. The end of a stay cancels its open orders under the same lock, so it never finds one changed under it
    /// and is not held up by the canteen, and an order it has cancelled is found cancelled here.
    /// </summary>
    private async Task LockStayOfAsync(Guid orderId, CancellationToken ct)
    {
        var admissionId = await db.Set<RoomOrder>().Where(o => o.Id == orderId).Select(o => (Guid?)o.AdmissionId).FirstOrDefaultAsync(ct);
        await EncounterLocks.LockAsync(db, [admissionId], ct);
    }

    private async Task<Result<RoomOrderDto>> StepAsync(Guid id, uint version, Func<RoomOrder, Result> step, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockStayOfAsync(id, ct);
        var order = await db.Set<RoomOrder>().Include(o => o.Lines).FirstOrDefaultAsync(o => o.Id == id, ct);
        if (order is null)
        {
            return Error.NotFound("Room order", id);
        }

        db.SetExpectedVersion(order, version);
        var done = step(order);
        if (done.IsFailure)
        {
            return done.Error!;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        await realtime.ToFacilityAsync(order.FacilityId, ChangedEvent, new { order.Id, order.Status }, ct);
        return (await ToDtosAsync([order], ct))[0];
    }

    /// <summary>
    /// The room-order service of each GST rate: it must exist, be offered and charge that rate, or the line would be taxed
    /// otherwise than the menu taxes it.
    /// </summary>
    private async Task<Result<Dictionary<decimal, Guid>>> ServicesForAsync(IReadOnlyCollection<decimal> rates, CancellationToken ct)
    {
        var codes = rates.Select(RoomOrderRules.ServiceCode).ToList();
        var found = await db.Set<ServiceItem>().AsNoTracking()
            .Where(s => codes.Contains(s.Code))
            .Select(s => new { s.Id, s.Code, s.Name, s.TaxRate, s.IsActive })
            .ToListAsync(ct);
        var services = new Dictionary<decimal, Guid>();
        foreach (var rate in rates)
        {
            var code = RoomOrderRules.ServiceCode(rate);
            var service = found.FirstOrDefault(s => s.Code == code);
            if (service is null || !service.IsActive)
            {
                return Error.Rule("roomorder.no_service",
                    $"Food at GST {Rate(rate)}% can't be charged to a stay: the service {code} is missing or not offered (Billing, Services). Ask the billing manager to set it up, then deliver again.");
            }

            if (service.TaxRate != rate)
            {
                return Error.Rule("roomorder.service_rate",
                    $"The service {code} charges GST at {Rate(service.TaxRate)}%, but this food's GST is {Rate(rate)}%. Ask the billing manager to correct the service (Billing, Services), then deliver again.");
            }

            services[rate] = service.Id;
        }

        return services;
    }

    /// <summary>
    /// An order of the stay now in the code's bed. <paramref name="tracked"/> reads it to be changed: in the caller's transaction,
    /// under the stay's lock (<see cref="LockStayOfAsync"/> says why).
    /// </summary>
    private async Task<Result<RoomOrder>> FindRoomOrderAsync(string token, Guid orderId, bool tracked, CancellationToken ct)
    {
        if (await FindBedAsync(token, ct) is not { } bed)
        {
            return InvalidLink;
        }

        if (bed.Stay is not { } stay)
        {
            return OrderNotFound;
        }

        if (tracked)
        {
            await EncounterLocks.LockAsync(db, [stay.AdmissionId], ct);
        }

        var orders = db.Set<RoomOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).Include(o => o.Lines).AsQueryable();
        var order = await (tracked ? orders : orders.AsNoTracking())
            .FirstOrDefaultAsync(o => o.Id == orderId && o.PointId == bed.Point.Id && o.AdmissionId == stay.AdmissionId, ct);
        return order is null ? OrderNotFound : order;
    }

    /// <summary>The bed behind a QR code, and the stay of whoever is admitted in it; null for a code that opens nothing.</summary>
    private async Task<RoomBed?> FindBedAsync(string token, CancellationToken ct)
    {
        if (!RoomOrderPoint.IsWellFormed(token))
        {
            return null;
        }

        var point = await db.Set<RoomOrderPoint>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .FirstOrDefaultAsync(p => p.Token == token && p.IsActive, ct);
        if (point is null)
        {
            return null;
        }

        var bed = await (
                from b in db.Set<Bed>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                join w in db.Set<Ward>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]) on b.WardId equals w.Id
                where b.Id == point.BedId && b.FacilityId == point.FacilityId && b.IsActive && w.IsActive
                select new { b.Label, b.RoomId, b.CurrentAdmissionId, WardName = w.Name })
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
        if (bed is null)
        {
            return null;
        }

        var room = bed.RoomId is { } roomId
            ? await db.Set<Room>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
                .Where(r => r.Id == roomId).Select(r => r.Number).FirstOrDefaultAsync(ct)
            : null;
        var stay = bed.CurrentAdmissionId is { } admissionId ? await StayInBedAsync(admissionId, point, ct) : null;
        return new RoomBed(point, bed.WardName, room, bed.Label, stay);
    }

    /// <summary>The stay, while its patient is admitted in the code's bed; null once it has ended or moved to another bed.</summary>
    private Task<RoomStay?> StayInBedAsync(Guid admissionId, RoomOrderPoint point, CancellationToken ct) =>
        db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => a.Id == admissionId && a.FacilityId == point.FacilityId && a.BedId == point.BedId
                && (a.Status == AdmissionStatus.Admitted || a.Status == AdmissionStatus.DischargeInitiated))
            .Select(a => new RoomStay(a.Id, a.PatientId))
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// The canteen switched off at the bed's facility. The endpoints' switch is read hospital-wide for a caller who is not
    /// signed in, so a facility that turned its canteen off is checked here.
    /// </summary>
    private async Task<Error?> CanteenOffAsync(RoomBed bed, CancellationToken ct) =>
        await features.IsEnabledAsync(FeatureKeys.Canteen, bed.Point.FacilityId, ct) ? null : FeatureProblems.DisabledError(FeatureCatalog.Canteen, forPatients: true);

    private async Task<decimal?> DailyLimitSettingAsync(Guid facilityId, CancellationToken ct) =>
        await settings.GetAsync<decimal?>(RoomOrderRules.DailyLimitSetting, facilityId, ct);

    private Task<DietInForce?> DietInForceAsync(Guid admissionId, DateOnly date, CancellationToken ct) =>
        (from o in db.Set<DietOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
         join t in db.Set<DietType>() on o.DietTypeId equals t.Id
         where o.AdmissionId == admissionId && o.Status == DietOrderStatus.Active && o.StartDate <= date && (o.EndDate == null || o.EndDate >= date)
         orderby o.StartDate descending, o.CreatedAt descending
         select new DietInForce(o.AdmissionId, t.Name, t.Category, o.Preference, o.Restrictions, o.AllergyNotes))
        .AsNoTracking()
        .FirstOrDefaultAsync(ct);

    /// <summary>The orders as the kitchen sees them: where the patient is now, who they are (masked if restricted) and their diet.</summary>
    private async Task<List<RoomOrderDto>> ToDtosAsync(IReadOnlyCollection<RoomOrder> orders, CancellationToken ct)
    {
        if (orders.Count == 0)
        {
            return [];
        }

        var admissionIds = orders.Select(o => o.AdmissionId).Distinct().ToList();
        var stays = await db.Set<Admission>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(a => admissionIds.Contains(a.Id))
            .Select(a => new { a.Id, a.AdmissionNumber, a.WardId, a.BedId })
            .ToDictionaryAsync(a => a.Id, ct);
        var patientIds = orders.Select(o => o.PatientId).Distinct().ToList();
        var patients = await db.Set<Patient>().AsNoTracking()
            .Where(p => patientIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Uhid, p.FullName })
            .ToDictionaryAsync(p => p.Id, ct);
        var hidden = await guard.HiddenNamesAsync(patientIds, ct);

        var bedIds = orders.Select(o => o.BedId).Concat(stays.Values.Where(s => s.BedId != null).Select(s => s.BedId!.Value)).Distinct().ToList();
        var beds = await db.Set<Bed>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(b => bedIds.Contains(b.Id))
            .Select(b => new { b.Id, b.Label, b.WardId, b.RoomId })
            .ToDictionaryAsync(b => b.Id, ct);
        var wardIds = beds.Values.Select(b => b.WardId).Concat(stays.Values.Where(s => s.WardId != null).Select(s => s.WardId!.Value)).Distinct().ToList();
        var wards = await db.Set<Ward>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(w => wardIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Name, ct);
        var roomIds = beds.Values.Where(b => b.RoomId != null).Select(b => b.RoomId!.Value).Distinct().ToList();
        var rooms = await db.Set<Room>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter]).AsNoTracking()
            .Where(r => roomIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => new { r.Number, r.IsIsolation }, ct);

        // The diet matters to an order still to serve, and only to one for the patient.
        var today = time.Today();
        var dietStays = orders.Where(o => o.IsOpen && o.For == RoomOrderFor.Patient).Select(o => o.AdmissionId).Distinct().ToList();
        var dietRows = dietStays.Count == 0
            ? []
            : await (
                    from o in db.Set<DietOrder>().IgnoreQueryFilters([HospitalDbContext.FacilityFilter])
                    join t in db.Set<DietType>() on o.DietTypeId equals t.Id
                    where dietStays.Contains(o.AdmissionId) && o.Status == DietOrderStatus.Active && o.StartDate <= today
                        && (o.EndDate == null || o.EndDate >= today)
                    orderby o.StartDate descending, o.CreatedAt descending
                    select new DietInForce(o.AdmissionId, t.Name, t.Category, o.Preference, o.Restrictions, o.AllergyNotes))
                .AsNoTracking()
                .ToListAsync(ct);
        var diets = dietRows.GroupBy(d => d.AdmissionId).ToDictionary(g => g.Key, g => g.First());

        RoomOrderPlace? Place(Guid? bedId, Guid? wardId)
        {
            var bed = bedId is { } b ? beds.GetValueOrDefault(b) : null;
            var ward = bed?.WardId ?? wardId;
            if (bed is null && ward is null)
            {
                return null;
            }

            var room = bed?.RoomId is { } r ? rooms.GetValueOrDefault(r) : null;
            return new RoomOrderPlace(ward, ward is { } w ? wards.GetValueOrDefault(w) : null, room?.Number, bed?.Label, room?.IsIsolation ?? false);
        }

        return orders.Select(o =>
        {
            var stay = stays.GetValueOrDefault(o.AdmissionId);
            var patient = patients.GetValueOrDefault(o.PatientId);
            var name = patient is null ? "Patient" : hidden.Contains(o.PatientId) ? PatientNames.Restricted(patient.FullName) : patient.FullName;
            var deliverTo = Place(stay?.BedId ?? o.BedId, stay?.WardId) ?? new RoomOrderPlace(null, null, null, null, false);
            var orderedFrom = stay?.BedId is { } currentBed && currentBed != o.BedId ? Place(o.BedId, null) : null;
            var diet = diets.GetValueOrDefault(o.AdmissionId) is { } d && o.IsOpen && o.For == RoomOrderFor.Patient
                ? new RoomOrderDietDto(d.Name, d.Category, d.Preference, d.Restrictions, d.AllergyNotes,
                    d.Category != DietCategory.Regular || d.Restrictions.Count > 0 || !string.IsNullOrWhiteSpace(d.AllergyNotes))
                : null;
            return new RoomOrderDto(
                o.Id, o.OrderNumber, o.Status, o.For, o.PlacedAt, o.BusinessDate, o.AdmissionId, stay?.AdmissionNumber, o.PatientId, patient?.Uhid, name,
                deliverTo, orderedFrom, o.Notes, o.Amount, o.ChargedAmount, diet, o.AcceptedAt, o.DispatchedAt, o.DeliveredAt, o.DeliveredByName,
                o.CancelledAt, o.CancelledAs, o.CancelReason, o.CancelledByName,
                o.Lines.Select(l => new RoomOrderLineDto(l.Id, l.MenuItemId, l.ItemName, l.Quantity, l.UnitPrice, l.GstRate, l.PriceIncludesGst, l.Amount,
                    l.ChargedAmount)).ToList(),
                o.Version);
        }).ToList();
    }

    private static PublicRoomOrderDto ToPublic(RoomOrder o) => new(
        o.Id, o.OrderNumber, o.Status, o.For, o.PlacedAt, o.DeliveredAt, o.CancelledAs, o.Notes, o.Amount, o.ChargedAmount, o.CanCancelFromRoom,
        o.Lines.Select(l => new PublicRoomOrderLineDto(l.ItemName, l.Quantity, l.Amount)).ToList());

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Rate(decimal rate) => rate.ToString("0.##", CultureInfo.InvariantCulture);

    private sealed record RoomStay(Guid AdmissionId, Guid PatientId);

    private sealed record RoomBed(RoomOrderPoint Point, string WardName, string? RoomNumber, string BedLabel, RoomStay? Stay);

    private sealed record DietInForce(
        Guid AdmissionId, string Name, DietCategory Category, FoodPreference Preference, List<string> Restrictions, string? AllergyNotes);
}
