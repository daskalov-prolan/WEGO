using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wego.Api.Data;

namespace Wego.Api.Endpoints;

/// <summary>
/// The offer phase as an overview: the enquiries (sites in the offer) with their steps in a fixed order, each step
/// once; the customer says yes (into the construction phase, with its start) or no (declined, with a reason).
/// </summary>
public static class OfferEndpoints
{
    /// <summary>What a customer may want done (Umfang).</summary>
    public static readonly string[] Scopes =
    [
        "Komplettsanierung Bad", "Gäste-WC", "Duschumbau", "Wanne zu Dusche", "Nur Fliesen", "Nur Sanitär",
        "Sanierung Wohnung / Haus", "Sonstiges",
    ];

    /// <summary>Why a customer said no; "Sonstiges" needs a few words.</summary>
    public static readonly string[] DeclineReasons =
    [
        "Preis zu hoch", "Anderer Anbieter beauftragt", "Baubeginn zu spät / Termin passt nicht",
        "Vorhaben verschoben", "Finanzierung oder Förderung nicht geklärt",
        "Keine Rückmeldung mehr", "Sonstiges",
    ];

    public const string Other = "Sonstiges";

    /// <summary>Why a customer says no while the visit is being agreed, and at the Objektauswahl.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> EarlyDeclineReasons = new Dictionary<string, string[]>
    {
        ["Besichtigung"] = ["Zu lange gewartet", "Anderer Anbieter beauftragt", "Vorhaben verschoben", "Kein Interesse mehr",
            "Mehrfach nicht erreicht", Other],
        ["Objektauswahl"] = ["Zu lange gewartet", "Anderer Anbieter beauftragt", "Vorhaben verschoben", "Kein Interesse mehr", Other],
    };

    /// <summary>Where the customer stands, for saying no: the step ahead (planned or not), or Wartet when all are behind.</summary>
    internal static async Task<string> DeclineStepAsync(WegoDbContext db, int siteId)
    {
        var steps = await StepActivitiesAsync(db);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var entries = await db.PlanEntries.Where(e => e.SiteId == siteId && e.Activity != null && steps.Contains(e.Activity)).ToListAsync();
        foreach (var step in steps)
        {
            var own = entries.Where(e => e.Activity == step).ToList();
            if (own.Count == 0 || own.Any(e => e.Date > today)) return step;
        }
        return "Wartet";
    }

    internal static void ClearReport(Site site)
    {
        site.ReportedDeclineReason = null;
        site.ReportedDeclineNote = null;
        site.ReportedDeclineBy = null;
        site.ReportedDeclineAt = null;
    }

    /// <summary>
    /// A no reported by who visits: checked like a decline (reason of the step, a few words for "Sonstiges"), kept
    /// for a planner to confirm.
    /// </summary>
    internal static async Task<string?> ReportDeclineAsync(WegoDbContext db, ClaimsPrincipal user, Site site, string reason, string? note)
    {
        if (!IsOffer(site)) return "Die Baustelle ist nicht (mehr) im Angebot.";
        if (!ReasonsAt(await DeclineStepAsync(db, site.Id)).Contains(reason)) return "Bitte einen Grund der Absage wählen.";
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (reason == Other && note is null) return "Bei „Sonstiges“ bitte kurz den Grund angeben.";
        if (note?.Length > 500) return "Die Bemerkung darf höchstens 500 Zeichen lang sein.";
        site.ReportedDeclineReason = reason;
        site.ReportedDeclineNote = note;
        site.ReportedDeclineBy = (await db.Employees.FindAsync(user.EmployeeId()))?.Name ?? user.Identity?.Name;
        site.ReportedDeclineAt = DateTime.UtcNow;
        ChangeLog.Add(db, user, ChangeArea.Baustelle, "Absage gemeldet", site.Id, null, new { reason, note });
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>The reasons offered for saying no at this step.</summary>
    public static string[] ReasonsAt(string step) => EarlyDeclineReasons.TryGetValue(step, out var reasons) ? reasons : DeclineReasons;

    /// <summary>
    /// The customer says no, at any step: declined with the reason of that step; appointments still ahead are taken out.
    /// </summary>
    /// <returns>Why it cannot be saved, or null.</returns>
    internal static async Task<string?> DeclineAsync(WegoDbContext db, ClaimsPrincipal user, Site site, string reason, string? note)
    {
        if (!IsOffer(site)) return "Die Baustelle ist nicht (mehr) im Angebot.";
        var step = await DeclineStepAsync(db, site.Id);
        if (!ReasonsAt(step).Contains(reason)) return "Bitte einen Grund der Absage wählen.";
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (reason == Other && note is null) return "Bei „Sonstiges“ bitte kurz den Grund angeben.";
        if (note?.Length > 500) return "Die Bemerkung darf höchstens 500 Zeichen lang sein.";

        var before = SiteEndpoints.ToDto(site);
        var today = DateOnly.FromDateTime(DateTime.Today);
        db.PlanEntries.RemoveRange(await db.PlanEntries.Where(e => e.SiteId == site.Id && e.Date > today).ToListAsync());
        site.DeclineReason = reason;
        site.DeclineNote = note;
        site.DeclineStep = step;
        ClearReport(site);
        // The reason goes into the log too: it stays known when the customer is taken up again.
        ChangeStatus(db, user, site, SiteStatus.Abgelehnt, DeclineText(reason, note));
        ChangeLog.Add(db, user, ChangeArea.Baustelle, "Abgelehnt", site.Id, before, SiteEndpoints.ToDto(site));
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>Steps that may need more than one appointment (a second or third Objektauswahl).</summary>
    public static readonly string[] Repeatable = ["Objektauswahl"];

    /// <summary>One appointment of a step: an entry in the plan of an employee.</summary>
    public record StepDto(int SiteId, string Activity, int EntryId, int EmployeeId, string EmployeeName, DateOnly Date,
        TimeOnly? StartTime, TimeOnly? EndTime);

    /// <summary>A site decided lately: into the construction phase, or declined.</summary>
    public record DecidedDto(int SiteId, string Name, SiteStatus Status, DateTime DecidedAt, DateOnly? PlannedStart,
        string? DeclineReason, string? DeclineNote, string? DeclineStep = null);

    /// <summary>
    /// <paramref name="StepActivities"/>: the steps after the enquiry, in their order (the offer activities but
    /// Anfrage, by the order kept under Verwaltung).
    /// </summary>
    public record OffersDto(IReadOnlyList<SiteEndpoints.SiteDto> Sites, IReadOnlyList<StepDto> Steps,
        IReadOnlyList<string> StepActivities, IReadOnlyList<DecidedDto> Decided, IReadOnlyList<CallDto> Calls,
        IReadOnlyList<DeclineReportDto> Reports, IReadOnlyList<VisitDocumentDto> Documents,
        IReadOnlyList<UnscheduledDto> Unscheduled, IReadOnlyList<VisitInvoiceDto> VisitInvoices);

    /// <summary>
    /// A visit done whose invoice is to be written (or was: <paramref name="DoneAt"/>, kept for the card of an enquiry
    /// still in the overview). <paramref name="Visitors"/>: who visited; <paramref name="ConfirmationId"/>: the
    /// confirmation signed by the customer, sent from the tablet, that goes with the invoice.
    /// </summary>
    public record VisitInvoiceDto(SiteEndpoints.SiteDto Site, DateOnly VisitDate, IReadOnlyList<string> Visitors,
        int? ConfirmationId, DateTime? DoneAt, string? DoneBy);

    /// <summary>Visits before this day are not listed: invoiced the old way.</summary>
    public static readonly DateOnly VisitInvoicesFrom = new(2026, 12, 1);

    public record VisitInvoiceInput(bool Done);

    /// <summary>
    /// A site ordered but without a Baubeginn yet: in the construction phase, its start still to be fixed.
    /// <paramref name="AcceptedAt"/>: when the customer said yes (UTC); <paramref name="Note"/>: what he wishes for the start.
    /// </summary>
    public record UnscheduledDto(SiteEndpoints.SiteDto Site, DateTime? AcceptedAt, string? Note);

    /// <summary>
    /// A document of a visit sent from the tablet (the protocol, the confirmation signed by the customer): shown on the
    /// card of the enquiry, to open it straight from there. <paramref name="At"/>: when it came in (UTC).
    /// </summary>
    public record VisitDocumentDto(int Id, int SiteId, string Kind, DateTime At, string? By);

    /// <summary>A no reported by who visits, waiting for a planner to confirm it.</summary>
    public record DeclineReportDto(int SiteId, string Reason, string? Note, string By, DateTime At);

    internal static DeclineReportDto? ReportOf(Site s) =>
        s.ReportedDeclineReason is { } reason ? new DeclineReportDto(s.Id, reason, s.ReportedDeclineNote, s.ReportedDeclineBy ?? "", s.ReportedDeclineAt ?? DateTime.UtcNow) : null;

    /// <summary>A customer called for the visit and not reached: the last time, by whom, and how often in all.</summary>
    public record CallDto(int SiteId, DateTime At, string By, int Count);

    /// <summary>
    /// <paramref name="Another"/>: one more appointment of a step that may have several (see <see cref="Repeatable"/>);
    /// <paramref name="From"/>: the day of the appointment moved, when the step has several; else all of it moves.
    /// </summary>
    public record StepInput(string Activity, int[] EmployeeIds, DateOnly Date, TimeOnly StartTime, TimeOnly EndTime,
        bool Another = false, DateOnly? From = null);
    /// <summary>Without <paramref name="PlannedStart"/>: ordered, the start is fixed later (see UnscheduledDto).</summary>
    public record AcceptInput(DateOnly? PlannedStart, string? Note = null);
    public record StartInput(DateOnly PlannedStart);
    public record DeclineInput(string Reason, string? Note);
    public record ReopenInput(string? Note);

    /// <summary>How far back decided sites are listed below the overview.</summary>
    private const int DecidedDays = 60;

    public static void MapOfferEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/offers").RequireAuthorization(Policies.Plan);

        group.MapGet("/", async (WegoDbContext db) => Results.Ok(await LoadAsync(db)));

        // A step planned for one or more employees: in the fixed order, after the step before it and before the
        // one after it; planned again, it moves (it is there once, but for an Objektauswahl that needs another).
        group.MapPost("/{siteId:int}/steps", async (int siteId, StepInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            if (await SaveStepAsync(db, user, siteId, input) is { } error) return ApiErrors.BadRequest(error);
            await transaction.CommitAsync();
            return Results.Ok(await LoadAsync(db));
        });

        // The customer says yes: the construction phase, its activities come along; the start may be fixed later.
        group.MapPost("/{siteId:int}/accept", async (int siteId, AcceptInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.Include(s => s.Tasks).FirstOrDefaultAsync(s => s.Id == siteId);
            if (site is null) return Results.NotFound();
            if (!IsOffer(site)) return ApiErrors.BadRequest("Die Baustelle ist nicht (mehr) im Angebot.");
            var note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim();
            if (note?.Length > 500) return ApiErrors.BadRequest("Die Bemerkung darf höchstens 500 Zeichen lang sein.");
            var before = SiteEndpoints.ToDto(site);
            site.PlannedStart = input.PlannedStart;
            if (site.PlannedStart is null || site.PlannedEnd < site.PlannedStart) site.PlannedEnd = null;
            ChangeStatus(db, user, site, SiteStatus.Bauphase, note);
            site.GenerateTasks(await db.Activities.ToListAsync());
            site.DeclineReason = null;
            site.DeclineNote = null;
            site.DeclineStep = null;
            ChangeLog.Add(db, user, ChangeArea.Baustelle, "Zusage", siteId, before, SiteEndpoints.ToDto(site));
            await db.SaveChangesAsync();
            return Results.Ok(await LoadAsync(db));
        });

        // The start of a site ordered without one is fixed: it leaves the list of those still to schedule.
        group.MapPost("/{siteId:int}/start", async (int siteId, StartInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.Include(s => s.Tasks).FirstOrDefaultAsync(s => s.Id == siteId);
            if (site is null) return Results.NotFound();
            if (site.Status != SiteStatus.Bauphase || site.IsService || site.PlannedStart is not null)
                return ApiErrors.BadRequest("Die Baustelle wartet nicht (mehr) auf einen Baubeginn, bitte die Seite neu laden.");
            var before = SiteEndpoints.ToDto(site);
            site.PlannedStart = input.PlannedStart;
            if (site.PlannedEnd < site.PlannedStart) site.PlannedEnd = null;
            ChangeLog.Add(db, user, ChangeArea.Baustelle, "Baubeginn festgelegt", siteId, before, SiteEndpoints.ToDto(site));
            await db.SaveChangesAsync();
            return Results.Ok(await LoadAsync(db));
        });

        // The invoice of the visit written (or, by mistake, not yet): any planner; the site leaves the list.
        group.MapPost("/{siteId:int}/visit-invoice", async (int siteId, VisitInvoiceInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId);
            if (site is null) return Results.NotFound();
            var before = new { site.VisitInvoicedAt, site.VisitInvoicedBy };
            site.VisitInvoicedAt = input.Done ? DateTime.UtcNow : null;
            site.VisitInvoicedBy = input.Done ? (await db.Employees.FindAsync(user.EmployeeId()))?.Name ?? user.Identity?.Name : null;
            ChangeLog.Add(db, user, ChangeArea.Baustelle, input.Done ? "Rechnung Besichtigung geschrieben" : "Rechnung Besichtigung wieder offen",
                siteId, before, new { site.VisitInvoicedAt, site.VisitInvoicedBy });
            await db.SaveChangesAsync();
            return Results.Ok(await LoadAsync(db));
        });

        // A no reported by who visits, not confirmed: the enquiry goes on.
        group.MapPost("/{siteId:int}/decline-report/discard", async (int siteId, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId);
            if (site is null) return Results.NotFound();
            ChangeLog.Add(db, user, ChangeArea.Baustelle, "Absage verworfen", siteId, ReportOf(site), null);
            ClearReport(site);
            await db.SaveChangesAsync();
            return Results.Ok(await LoadAsync(db));
        });

        // The reasons of saying no at the step where the customer stands.
        group.MapGet("/{siteId:int}/decline-reasons", async (int siteId, WegoDbContext db) =>
        {
            var step = await DeclineStepAsync(db, siteId);
            return Results.Ok(new { step, reasons = ReasonsAt(step) });
        });

        // The customer says no, at any step: declined with the reason; appointments still ahead are taken out.
        group.MapPost("/{siteId:int}/decline", async (int siteId, DeclineInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.Include(s => s.Tasks).FirstOrDefaultAsync(s => s.Id == siteId);
            if (site is null) return Results.NotFound();
            if (await DeclineAsync(db, user, site, input.Reason, input.Note) is { } error) return ApiErrors.BadRequest(error);
            return Results.Ok(await LoadAsync(db));
        });

        // The customer who said no wants to go on after all: back into the offer, where the steps done left him.
        group.MapPost("/{siteId:int}/reopen", async (int siteId, ReopenInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId);
            if (site is null) return Results.NotFound();
            if (await ReopenAsync(db, user, site, input.Note) is { } error) return ApiErrors.BadRequest(error);
            return Results.Ok(await LoadAsync(db));
        });
    }

    /// <summary>
    /// Plans a step of an enquiry for one or more employees and saves it (in the transaction of the caller): in the
    /// fixed order, after the step before it and before the one after it; planned again, it moves.
    /// </summary>
    /// <returns>Why it cannot be planned, or null when it is saved.</returns>
    internal static async Task<string?> SaveStepAsync(WegoDbContext db, ClaimsPrincipal user, int siteId, StepInput input)
    {
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == siteId);
        if (site is null) return "Die Anfrage gibt es nicht (mehr).";
        if (!IsOffer(site)) return "Die Baustelle ist nicht (mehr) im Angebot.";

        var steps = await StepActivitiesAsync(db);
        var index = steps.IndexOf(input.Activity);
        if (index < 0) return "Das ist kein Schritt der Angebotsphase.";
        if (input.StartTime >= input.EndTime) return "Das Ende muss nach dem Beginn liegen.";
        var employeeIds = (input.EmployeeIds ?? []).Distinct().ToList();
        if (employeeIds.Count == 0) return "Bitte angeben, wer den Termin macht.";

        var labels = await db.Activities.ToDictionaryAsync(a => a.Key, a => a.Label);
        var siteEntries = await db.PlanEntries.Where(e => e.SiteId == siteId && e.Activity != null && steps.Contains(e.Activity))
            .ToListAsync();
        // The step before has to be there; this one comes after every step before it and before every step after it
        // (on the same day by the time, e.g. not a visit after the Angebotsübergabe of that morning).
        if (index > 0 && !siteEntries.Any(e => e.Activity == steps[index - 1]))
            return $"Erst kommt „{labels[steps[index - 1]]}“, dann „{labels[input.Activity]}“.";
        if (siteEntries.Where(e => steps.IndexOf(e.Activity!) < index)
                .OrderByDescending(e => e.Date).ThenByDescending(e => e.EndTime)
                .FirstOrDefault(e => e.Date > input.Date || (e.Date == input.Date && e.EndTime is { } end && end > input.StartTime)) is { } earlier)
            return $"„{labels[input.Activity]}“ kann nicht vor „{labels[earlier.Activity!]}“ ({When(earlier)}) liegen.";
        if (siteEntries.Where(e => steps.IndexOf(e.Activity!) > index)
                .OrderBy(e => e.Date).ThenBy(e => e.StartTime)
                .FirstOrDefault(e => e.Date < input.Date || (e.Date == input.Date && e.StartTime is { } start && start < input.EndTime)) is { } later)
            return $"„{labels[input.Activity]}“ kann nicht nach „{labels[later.Activity!]}“ ({When(later)}) liegen.";

        // Who does it: planners all steps, craftsmen those given to them (e.g. Besichtigung).
        var employees = await db.Employees.Where(e => employeeIds.Contains(e.Id) && e.IsActive).ToListAsync();
        if (employees.Count != employeeIds.Count) return "Einen der Mitarbeiter gibt es nicht (mehr).";
        if (employees.FirstOrDefault(e => !Roles.CanPlan(e.Role) && !e.AdditionalActivities.Contains(input.Activity)) is { } cannot)
            return $"{cannot.Name} macht keine {labels[input.Activity]}.";

        var own = siteEntries.Where(e => e.Activity == input.Activity).ToList();
        if (input.Another && !Repeatable.Contains(input.Activity))
            return $"„{labels[input.Activity]}“ gibt es nur einmal, der Termin kann verschoben werden.";
        if (input.Another && own.Count == 0)
            return $"Erst den ersten Termin für „{labels[input.Activity]}“ planen.";
        var moved = input.Another ? [] : input.From is { } from ? own.Where(e => e.Date == from).ToList() : own;
        if (input.From is not null && !input.Another && moved.Count == 0)
            return "Den Termin gibt es nicht mehr, bitte die Seite neu laden.";
        var movedIds = moved.Select(e => e.Id).ToHashSet();
        var note = moved.Select(e => e.Note).FirstOrDefault(n => n is not null);
        foreach (var employee in employees)
        {
            var day = await db.PlanEntries.Include(e => e.Site)
                .Where(e => e.EmployeeId == employee.Id && e.Date == input.Date).ToListAsync();
            day = day.Where(e => !movedIds.Contains(e.Id)).ToList();
            // A day set aside for this step (e.g. a day of visits) takes the appointment in.
            day = day.Where(e => !(e.SiteId is null && e.Activity == input.Activity)).ToList();
            // Time kept free ("verfügbar") gives way; anything else in the way is said.
            foreach (var free in day.Where(e => IsFree(e) && Overlaps(e, input)).ToList())
            {
                db.PlanEntries.Remove(free);
                day.Remove(free);
            }
            if (day.FirstOrDefault(e => Overlaps(e, input)) is { } taken)
                return $"{employee.Name} hat am {input.Date:dd.MM.yyyy} schon {Describe(taken, labels)}.";
            if (day.Count >= PlanEndpoints.MaxEntriesPerDay)
                return $"{employee.Name} hat am {input.Date:dd.MM.yyyy} schon {PlanEndpoints.MaxEntriesPerDay} Einträge.";
            db.PlanEntries.Add(new PlanEntry
            {
                EmployeeId = employee.Id, Date = input.Date, Type = EntryType.Baustelle, SiteId = siteId,
                Activity = input.Activity, StartTime = input.StartTime, EndTime = input.EndTime, Note = note,
            });
        }
        db.PlanEntries.RemoveRange(moved);
        ChangeLog.Add(db, user, ChangeArea.Baustelle, moved.Count > 0 ? "Termin verschoben" : input.Another ? "Weiterer Termin" : "Termin", siteId,
            moved.Count == 0 ? null : moved.Select(e => new { e.Activity, e.EmployeeId, e.Date, e.StartTime, e.EndTime }).ToList(),
            employees.Select(e => new { input.Activity, EmployeeId = e.Id, input.Date, input.StartTime, input.EndTime }).ToList());
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>An enquiry: a site in the offer, neither a service call nor an appointment not confirmed yet.</summary>
    internal static bool IsOffer(Site site) => site.Status == SiteStatus.Angebot && !site.IsService && !site.IsTentative;

    internal static string When(PlanEntry e) => e.StartTime is { } start ? $"{e.Date:dd.MM.yyyy} {start:HH\\:mm}" : $"{e.Date:dd.MM.yyyy}";

    internal static bool IsFree(PlanEntry e) => e.Type == EntryType.Baustelle && e.SiteId is null && e.Activity is null;

    /// <summary>An entry without times takes the whole day.</summary>
    private static bool Overlaps(PlanEntry e, StepInput input) =>
        e.StartTime is null || e.EndTime is null || (e.StartTime < input.EndTime && input.StartTime < e.EndTime);

    private static string Describe(PlanEntry e, IReadOnlyDictionary<string, string> labels)
    {
        var what = e.Type != EntryType.Baustelle ? BlockedDays.Name(e.Type)
            : e.Site?.Name ?? (e.Activity is { } a && labels.TryGetValue(a, out var label) ? label : "einen Eintrag");
        return e.StartTime is { } start && e.EndTime is { } end ? $"{what} ({start:HH\\:mm}–{end:HH\\:mm})" : $"{what} (ganzer Tag)";
    }

    private static void ChangeStatus(WegoDbContext db, ClaimsPrincipal user, Site site, SiteStatus to, string? note = null)
    {
        db.SiteStatusChanges.Add(new SiteStatusChange
        {
            SiteId = site.Id, From = site.Status, To = to, ChangedAt = DateTime.UtcNow, ChangedBy = user.Identity?.Name, Note = note,
        });
        site.Status = to;
    }

    /// <summary>"Preis – zu teuer": the reason of a no with its note, as kept in the log.</summary>
    internal static string? DeclineText(string? reason, string? note) =>
        string.Join(" – ", new[] { reason, note }.Where(s => !string.IsNullOrWhiteSpace(s))) is { Length: > 0 } text ? text : null;

    /// <summary>
    /// A customer who said no comes back: the site is in the offer again, with the steps done so far (the card stands
    /// after the last of them); the no stays in the log with its reason.
    /// </summary>
    /// <returns>Why it cannot be saved, or null.</returns>
    internal static async Task<string?> ReopenAsync(WegoDbContext db, ClaimsPrincipal user, Site site, string? note)
    {
        if (site.Status != SiteStatus.Abgelehnt) return "Nur eine abgesagte Baustelle kann wieder aufgenommen werden.";
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (note?.Length > 500) return "Die Bemerkung darf höchstens 500 Zeichen lang sein.";

        var before = SiteEndpoints.ToDto(site);
        // A no from before the reason was logged: the reason is written to it now, before it is cleared on the site.
        var no = await db.SiteStatusChanges.Where(c => c.SiteId == site.Id && c.To == SiteStatus.Abgelehnt)
            .OrderByDescending(c => c.ChangedAt).ThenByDescending(c => c.Id).FirstOrDefaultAsync();
        if (no is { Note: null }) no.Note = DeclineText(site.DeclineReason, site.DeclineNote);
        site.DeclineReason = null;
        site.DeclineNote = null;
        site.DeclineStep = null;
        ChangeStatus(db, user, site, SiteStatus.Angebot, note);
        ChangeLog.Add(db, user, ChangeArea.Baustelle, "Wieder aufgenommen", site.Id, before, SiteEndpoints.ToDto(site));
        await db.SaveChangesAsync();
        return null;
    }

    /// <summary>The calls of these enquiries that did not reach the customer: the last of each, with the number.</summary>
    internal static async Task<List<CallDto>> CallsAsync(WegoDbContext db, IReadOnlyCollection<int> siteIds) =>
        (await db.CallAttempts.AsNoTracking().Include(c => c.Employee).Where(c => siteIds.Contains(c.SiteId)).ToListAsync())
        .GroupBy(c => c.SiteId)
        .Select(g => g.OrderByDescending(c => c.At).First() is var last ? new CallDto(g.Key, last.At, last.Employee.Name, g.Count()) : null!)
        .ToList();

    internal static async Task<List<string>> StepActivitiesAsync(WegoDbContext db) =>
        await db.Activities.Where(a => a.Phase == SiteStatus.Angebot && a.Key != "Anfrage")
            .OrderBy(a => a.SortOrder).Select(a => a.Key).ToListAsync();

    /// <summary>
    /// The visits done since <see cref="VisitInvoicesFrom"/> whose invoice is still to be written, the oldest first: a
    /// visit is done when its day has passed, or today when it was sent from the tablet. Not when the customer
    /// ordered (Bauphase or done): then there is no invoice. Also those written, of the enquiries in <paramref name="offerIds"/>.
    /// </summary>
    internal static async Task<List<VisitInvoiceDto>> VisitInvoicesAsync(WegoDbContext db, IReadOnlyCollection<int> offerIds)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var visits = await db.PlanEntries.AsNoTracking().Include(e => e.Employee).Include(e => e.Site).ThenInclude(s => s!.Tasks)
            .Where(e => e.SiteId != null && e.Activity == "Besichtigung" && e.Date >= VisitInvoicesFrom && e.Date <= today
                && !e.Site!.IsService && e.Site.Status != SiteStatus.Bauphase && e.Site.Status != SiteStatus.Abgeschlossen
                && (e.Site.VisitInvoicedAt == null || offerIds.Contains(e.SiteId.Value)))
            .ToListAsync();
        var siteIds = visits.Select(e => e.SiteId!.Value).Distinct().ToList();
        var confirmations = await db.SiteDocuments.AsNoTracking()
            .Where(d => siteIds.Contains(d.SiteId) && d.Kind == "Bestätigung Besichtigung")
            .Select(d => new { d.Id, d.SiteId, d.CreatedAt }).ToListAsync();
        return visits.GroupBy(e => e.SiteId!.Value)
            .Select(g =>
            {
                var day = g.Max(e => e.Date);
                var confirmation = confirmations.Where(d => d.SiteId == g.Key).MaxBy(d => (d.CreatedAt, d.Id));
                return (Day: day, Confirmation: confirmation, Entries: g.Where(e => e.Date == day).ToList());
            })
            // Today only once it was sent: before that it may still be ahead.
            .Where(x => x.Day < today || x.Confirmation is not null)
            .OrderBy(x => x.Day).ThenBy(x => x.Entries[0].Site!.Name)
            .Select(x => x.Entries[0].Site! is var site
                ? new VisitInvoiceDto(SiteEndpoints.ToDto(site), x.Day, x.Entries.Select(e => e.Employee.Name).Distinct().ToList(),
                    x.Confirmation?.Id, site.VisitInvoicedAt, site.VisitInvoicedBy)
                : null!)
            .ToList();
    }

    private static async Task<OffersDto> LoadAsync(WegoDbContext db)
    {
        await SiteEndpoints.StartDueSitesAsync(db);
        var steps = await StepActivitiesAsync(db);
        var sites = await db.Sites.AsNoTracking().Include(s => s.Tasks)
            .Where(s => s.Status == SiteStatus.Angebot && !s.IsService && !s.IsTentative)
            .OrderBy(s => s.RequestedOn).ThenBy(s => s.Name).ToListAsync();
        var ids = sites.Select(s => s.Id).ToList();
        var entries = await db.PlanEntries.AsNoTracking().Include(e => e.Employee)
            .Where(e => e.SiteId != null && ids.Contains(e.SiteId.Value) && e.Activity != null && steps.Contains(e.Activity))
            .OrderBy(e => e.Date).ThenBy(e => e.StartTime).ToListAsync();

        // Decided lately: the last change out of the offer, into the construction phase or declined.
        var since = DateTime.UtcNow.AddDays(-DecidedDays);
        var changes = await db.SiteStatusChanges.AsNoTracking().Include(c => c.Site)
            .Where(c => c.From == SiteStatus.Angebot && (c.To == SiteStatus.Bauphase || c.To == SiteStatus.Abgelehnt)
                && c.ChangedAt >= since && !c.Site.IsService)
            .OrderByDescending(c => c.ChangedAt).ToListAsync();
        var decided = changes.GroupBy(c => c.SiteId).Select(g => g.First())
            .Where(c => c.Site.Status == c.To)
            .Select(c => new DecidedDto(c.SiteId, c.Site.Name, c.To, c.ChangedAt, c.Site.PlannedStart, c.Site.DeclineReason, c.Site.DeclineNote, c.Site.DeclineStep))
            .ToList();

        // The documents of the visits that came in from the tablet, the newest first (without their content).
        var documents = await db.SiteDocuments.AsNoTracking()
            // "Besichtigungsprotokoll" and "Bestätigung Besichtigung".
            .Where(d => ids.Contains(d.SiteId) && d.Kind.Contains("Besichtigung"))
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new VisitDocumentDto(d.Id, d.SiteId, d.Kind, d.CreatedAt, d.CreatedBy))
            .ToListAsync();

        // Ordered, the start still open: who said yes longest ago on top.
        var open = await db.Sites.AsNoTracking().Include(s => s.Tasks).Include(s => s.StatusChanges)
            .Where(s => s.Status == SiteStatus.Bauphase && s.PlannedStart == null && !s.IsService).ToListAsync();
        var unscheduled = open
            .Select(s => (Site: s, Yes: s.StatusChanges.Where(c => c.To == SiteStatus.Bauphase).MaxBy(c => (c.ChangedAt, c.Id))))
            .OrderBy(x => x.Yes?.ChangedAt ?? DateTime.MinValue).ThenBy(x => x.Site.Name)
            .Select(x => new UnscheduledDto(SiteEndpoints.ToDto(x.Site), x.Yes?.ChangedAt, x.Yes?.Note)).ToList();

        return new OffersDto(sites.Select(SiteEndpoints.ToDto).ToList(),
            entries.Select(e => new StepDto(e.SiteId!.Value, e.Activity!, e.Id, e.EmployeeId, e.Employee.Name, e.Date, e.StartTime, e.EndTime)).ToList(),
            steps, decided, await CallsAsync(db, ids), sites.Select(ReportOf).OfType<DeclineReportDto>().ToList(), documents, unscheduled,
            await VisitInvoicesAsync(db, ids));
    }
}
