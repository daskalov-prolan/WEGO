using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wego.Api.Data;

namespace Wego.Api.Endpoints;

public static class PlanEndpoints
{
    public const int MaxEntriesPerDay = 10;

    /// <summary>
    /// <paramref name="IsPlaner"/>: Planer A or G, who do all activities of the offer phase.
    /// <paramref name="IsCraftsman"/>: has a row in the plan and does all activities of the construction phase.
    /// Somebody can be both.
    /// </summary>
    /// <summary><paramref name="Birthday"/>: day and month, "MM-dd"; marked in the plan.</summary>
    public record PlanEmployeeDto(int Id, string Name, string? MainActivity, IReadOnlyList<string> AdditionalActivities,
        bool IsPlaner, bool IsCraftsman, string? Birthday = null, int? BlockedWeekday = null, int? DayAccount = null);
    public record SchoolHolidayDto(int Id, string Name, HolidayKind Kind, DateOnly StartDate, DateOnly EndDate);
    public record EntryDto(int Id, int EmployeeId, string EmployeeName, DateOnly Date, EntryType Type,
        int? SiteId, string? SiteName, string? Activity, TimeOnly? StartTime, TimeOnly? EndTime,
        string? Note, bool NoteImportant, CraftsmanConfirmation? Confirmation = null);
    /// <summary>
    /// <paramref name="Planners"/>: the active planners not shown in the plan otherwise, for the offer phase.
    /// <paramref name="OfferPhase"/>: whether the viewer may see the offer phase (see <see cref="OfferAccess"/>);
    /// without it the plan holds no offer sites and no offer work of others.
    /// <paramref name="Notes"/>: the notes in the fields of the employees shown, for everybody.
    /// </summary>
    public record PlanDto(int Year, IReadOnlyList<PlanEmployeeDto> Employees, IReadOnlyList<EntryDto> Entries,
        IReadOnlyList<SchoolHolidayDto> SchoolHolidays, IReadOnlyList<SiteEndpoints.SiteDto> Sites,
        IReadOnlyList<PlanEmployeeDto> Planners, bool OfferPhase, IReadOnlyList<CalendarNoteEndpoints.CalendarNoteDto> Notes,
        IReadOnlyList<BirthdayDto>? Birthdays = null, IReadOnlyList<MeetingEndpoints.OccurrenceDto>? Meetings = null,
        IReadOnlyList<CalendarEndpoints.BusyDto>? Busy = null);

    /// <summary>The birthday of an employee, "MM-dd": of everybody active, planners as well, seen by everybody.</summary>
    public record BirthdayDto(int EmployeeId, string Name, string Birthday);

    /// <summary>A site entry names its construction site by <paramref name="SiteId"/>.</summary>
    public record DayEntryInput(EntryType Type, int? SiteId, TimeOnly? StartTime, TimeOnly? EndTime,
        string? Note, string? Activity = null, bool NoteImportant = false);
    public record DayInput(int EmployeeId, DateOnly Date, DayEntryInput[] Entries);

    /// <summary>An entry as it is written into the change log, with the site name for readability.</summary>
    private record LoggedEntry(EntryType Type, int? SiteId, string? SiteName, string? Activity,
        TimeOnly? StartTime, TimeOnly? EndTime, string? Note, bool NoteImportant);

    public const int MaxDaysPerBatch = 400;

    public static void MapPlanEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/plan", async (int year, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var (from, to) = YearRange(year);
            await SiteEndpoints.StartDueSitesAsync(db);
            await SchoolHolidayEndpoints.CatchUpClosuresAsync(db);
            await BlockedDays.CatchUpAsync(db);
            var access = await OfferAccess.ForAsync(user, db);
            var allSites = await db.Sites.AsNoTracking().Include(s => s.Tasks).OrderBy(s => s.Name).ToListAsync();
            var siteStatus = allSites.ToDictionary(s => s.Id, s => s.Status);

            var entries = (await EntriesQuery(db)
                    .Where(e => e.Date >= from && e.Date <= to)
                    .ToListAsync())
                .Where(e => access.Shows(e, siteStatus))
                .ToList();
            // A public holiday is no vacation: Urlaub on it (e.g. from a company closure) is not shown.
            var publicHolidays = await SchoolHolidayEndpoints.PublicHolidaysAsync(db, from, to);
            entries = entries.Where(e => !(e.Type == EntryType.Urlaub && publicHolidays.Contains(e.Date))).ToList();

            // Former employees stay visible in the years they still have entries in.
            var withEntries = entries.Select(e => e.EmployeeId).ToHashSet();
            var all = await db.Employees.OrderBy(e => e.SortOrder).ThenBy(e => e.Name).ToListAsync();
            // The day accounts of a four-day week: for Planer G only (the employee sees his own under Mein Bereich).
            var accounts = user.IsPlanerG() ? await BlockedDays.AccountsAsync(db, all) : [];
            PlanEmployeeDto ToPlanEmployee(Employee e) => PlanEndpoints.ToPlanEmployee(e) with
            {
                BlockedWeekday = (int?)e.BlockedWeekday,
                DayAccount = accounts.TryGetValue(e.Id, out var account) ? account : null,
            };
            var employees = all
                .Where(e => e.ShowInPlan && (e.IsActive || withEntries.Contains(e.Id)))
                .Select(ToPlanEmployee)
                .ToList();
            // Planners do the visits and offers even when the plan does not show them as a column.
            var planners = all
                .Where(e => access.SeesOffers && !e.ShowInPlan && Roles.CanPlan(e.Role) && (e.IsActive || withEntries.Contains(e.Id)))
                .Select(ToPlanEmployee)
                .ToList();

            var holidays = await db.SchoolHolidays
                .Where(h => h.StartDate <= to && h.EndDate >= from)
                .OrderBy(h => h.StartDate)
                .Select(h => new SchoolHolidayDto(h.Id, h.Name, h.Kind, h.StartDate, h.EndDate))
                .ToListAsync();
            // The public holidays of Berlin also when they were not loaded for the year (no id of their own).
            var known = holidays.Where(h => h.Kind == HolidayKind.Feiertag && h.StartDate == h.EndDate)
                .Select(h => h.StartDate).ToHashSet();
            holidays = holidays
                .Concat(BerlinHolidays.Named(year).Where(h => !known.Contains(h.Date))
                    .Select(h => new SchoolHolidayDto(-h.Date.DayNumber, h.Name, HolidayKind.Feiertag, h.Date, h.Date)))
                .OrderBy(h => h.StartDate)
                .ToList();

            var sites = allSites.Where(access.Shows).Select(SiteEndpoints.ToDto).ToList();

            var employeeIds = employees.Concat(planners).Select(e => e.Id).ToList();
            var notes = (await db.CalendarNotes.AsNoTracking()
                    .Where(n => n.Date >= from && n.Date <= to)
                    .Where(n => employeeIds.Contains(n.EmployeeId))
                    .OrderBy(n => n.Date).ThenBy(n => n.Id)
                    .ToListAsync())
                .Select(CalendarNoteEndpoints.ToDto)
                .ToList();

            var birthdays = all
                .Where(e => e.IsActive && e.DeletedAt == null && e.BirthDate != null)
                .Select(e => new BirthdayDto(e.Id, e.Name, EmployeeEndpoints.Birthday(e.BirthDate)!))
                .ToList();

            // The meetings of every week (e.g. the Bauberatung), in the plans of their participants.
            var meetings = await MeetingEndpoints.OccurrencesAsync(db, from, to);
            // The times busy after their own calendars (e.g. Apple's): for the planners, and each his own.
            var busy = await CalendarEndpoints.BusyAsync(db, user, from, to);

            return new PlanDto(year, employees, Sort(entries.Select(ToDto)), holidays, sites, planners, access.SeesOffers, notes,
                birthdays, meetings, busy);
        });

        // Replaces all entries of one employee on one day, so a split day is always saved as a whole.
        app.MapPut("/api/plan/{employeeId:int}/{date}", async (int employeeId, DateOnly date,
            DayEntryInput[] inputs, ClaimsPrincipal user, WegoDbContext db) =>
        {
            if (!await db.Employees.AnyAsync(e => e.Id == employeeId)) return Results.NotFound();
            return await SaveDays(db, user, [new DayInput(employeeId, date, inputs)]);
        }).RequireAuthorization(Policies.Plan);

        // Several days at once (a selection in the plan, pasting, copying a week, undo), all or nothing.
        app.MapPut("/api/plan/batch", async (DayInput[] days, ClaimsPrincipal user, WegoDbContext db) =>
        {
            if (days.Length > MaxDaysPerBatch)
                return ApiErrors.BadRequest($"Es können höchstens {MaxDaysPerBatch} Tage auf einmal gespeichert werden.");
            if (days.GroupBy(d => (d.EmployeeId, d.Date)).Any(g => g.Count() > 1))
                return ApiErrors.BadRequest("Jeder Tag eines Mitarbeiters darf nur einmal vorkommen.");

            var employeeIds = days.Select(d => d.EmployeeId).Distinct().ToList();
            if (await db.Employees.CountAsync(e => employeeIds.Contains(e.Id)) != employeeIds.Count)
                return Results.NotFound();

            return await SaveDays(db, user, days);
        }).RequireAuthorization(Policies.Plan);
    }

    /// <summary>
    /// Replaces the entries of the given days in one transaction, logs every day that changed,
    /// and returns what is stored now.
    /// </summary>
    /// <summary>The whole working day, given to a day with one site and no times.</summary>
    public static readonly (TimeOnly Start, TimeOnly End) WholeDay = (new TimeOnly(7, 0), new TimeOnly(16, 0));

    /// <summary>
    /// Somebody on one site the whole day: without times the entry gets 07:00 to 16:00 (the costing counts
    /// these hours). Several entries of a day keep what they have.
    /// </summary>
    private static DayEntryInput[] WithWholeDay(DayEntryInput[] entries) =>
        entries is [{ Type: EntryType.Baustelle, SiteId: not null, StartTime: null, EndTime: null } only]
            ? [only with { StartTime = WholeDay.Start, EndTime = WholeDay.End }]
            : entries;

    private static async Task<IResult> SaveDays(WegoDbContext db, ClaimsPrincipal user, IReadOnlyList<DayInput> days)
    {
        days = days.Select(d => d with { Entries = WithWholeDay(d.Entries ?? []) }).ToList();
        var activities = (await db.Activities.Select(a => a.Key).ToListAsync()).ToHashSet();
        foreach (var day in days)
        {
            var error = Validate(day.Entries ?? [], activities);
            if (error is not null) return ApiErrors.BadRequest($"{day.Date:dd.MM.yyyy}: {error}");
        }

        var siteIds = days.SelectMany(d => d.Entries ?? []).Where(e => e.SiteId is not null)
            .Select(e => e.SiteId!.Value).Distinct().ToList();
        var siteNames = await db.Sites.Where(s => siteIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Name);
        if (siteNames.Count != siteIds.Count)
            return ApiErrors.BadRequest("Eine der Baustellen gibt es nicht (mehr).");

        await using var transaction = await db.Database.BeginTransactionAsync();
        // Appointments not confirmed yet that lose an entry: one left without any entry goes from the sites too.
        var tentativeIds = new HashSet<int>();
        var added = new List<PlanEntry>();
        var removedEntries = new List<PlanEntry>();

        foreach (var day in days)
        {
            var existing = await db.PlanEntries
                .Include(e => e.Site)
                .Where(e => e.EmployeeId == day.EmployeeId && e.Date == day.Date)
                .OrderBy(e => e.Id)
                .ToListAsync();
            db.PlanEntries.RemoveRange(existing);
            removedEntries.AddRange(existing);
            foreach (var removed in existing)
                if (removed.Site is { IsTentative: true } tentative) tentativeIds.Add(tentative.Id);
            var before = existing.Select(e => new LoggedEntry(e.Type, e.SiteId, e.Site?.Name, e.Activity,
                e.StartTime, e.EndTime, e.Note, e.NoteImportant)).ToList();
            var after = new List<LoggedEntry>();

            foreach (var input in day.Entries ?? [])
            {
                var entry = new PlanEntry
                {
                    EmployeeId = day.EmployeeId,
                    Date = day.Date,
                    Type = input.Type,
                    SiteId = input.Type == EntryType.Baustelle ? input.SiteId : null,
                    // The activity belongs to work on a site; vacation and sick days have none.
                    Activity = input.Type == EntryType.Baustelle ? input.Activity : null,
                    // A blocked day is the whole day.
                    StartTime = input.Type == EntryType.Geblockt ? null : input.StartTime,
                    EndTime = input.Type == EntryType.Geblockt ? null : input.EndTime,
                    Note = string.IsNullOrWhiteSpace(input.Note) ? null : input.Note.Trim(),
                    // Only a note can be important.
                    NoteImportant = input.NoteImportant && !string.IsNullOrWhiteSpace(input.Note),
                };
                db.PlanEntries.Add(entry);
                // New or changed (a day is saved as a whole: what stays as it was is not new).
                if (!existing.Any(x => x.SiteId == entry.SiteId && x.Activity == entry.Activity
                        && x.StartTime == entry.StartTime && x.EndTime == entry.EndTime))
                    added.Add(entry);
                after.Add(new LoggedEntry(entry.Type, entry.SiteId,
                    entry.SiteId is { } siteId ? siteNames[siteId] : null, entry.Activity,
                    entry.StartTime, entry.EndTime, entry.Note, entry.NoteImportant));
            }

            // Urlaub and Krank are entered, changed and removed by Planer G only (everybody sees them).
            if (!user.IsPlanerG() && ChangeLog.ToJson(Absences(before)) != ChangeLog.ToJson(Absences(after)))
                return ApiErrors.BadRequest($"{day.Date:dd.MM.yyyy}: Urlaub und Krankheitstage werden nur seitens der Geschäftsleitung im Kalender eingetragen.");

            // Saving a day unchanged (e.g. a selection that covers it) is no change worth logging.
            if (ChangeLog.ToJson(before) == ChangeLog.ToJson(after)) continue;
            var action = before.Count == 0 ? "Eingetragen" : after.Count == 0 ? "Gelöscht" : "Geändert";
            ChangeLog.Add(db, user, ChangeArea.Plan, action, day.EmployeeId,
                before.Count == 0 ? null : before, after.Count == 0 ? null : after, day.Date);
        }

        await db.SaveChangesAsync();
        if (await StepOrderErrorAsync(db, added, removedEntries) is { } orderError) return ApiErrors.BadRequest(orderError);

        if (tentativeIds.Count > 0)
        {
            var unused = await db.Sites.Include(s => s.Tasks)
                .Where(s => tentativeIds.Contains(s.Id) && s.IsTentative && !db.PlanEntries.Any(e => e.SiteId == s.Id))
                .ToListAsync();
            foreach (var site in unused)
                ChangeLog.Add(db, user, ChangeArea.Baustelle, "Gelöscht", site.Id, SiteEndpoints.ToDto(site), null);
            db.Sites.RemoveRange(unused);
            await db.SaveChangesAsync();
        }
        await transaction.CommitAsync();

        var employeeIds = days.Select(d => d.EmployeeId).Distinct().ToList();
        var dates = days.Select(d => d.Date).Distinct().ToList();
        var keys = days.Select(d => (d.EmployeeId, d.Date)).ToHashSet();
        var saved = (await EntriesQuery(db)
                .Where(e => employeeIds.Contains(e.EmployeeId) && dates.Contains(e.Date))
                .ToListAsync())
            .Where(e => keys.Contains((e.EmployeeId, e.Date)));
        return Results.Ok(Sort(saved.Select(ToDto)));
    }


    /// <summary>
    /// The steps of an enquiry in their order, also when a day is changed in the plan, as in the offer phase: an
    /// appointment entered or changed here needs the step before it, and lies after the steps before it and before
    /// those after it (on the same day by the time); a step goes only after the steps after it. Only what changes
    /// now is looked at, so that one wrong from before does not stop every other change.
    /// </summary>
    private static async Task<string?> StepOrderErrorAsync(WegoDbContext db, List<PlanEntry> added, List<PlanEntry> removed)
    {
        var steps = await OfferEndpoints.StepActivitiesAsync(db);
        bool IsStep(PlanEntry e) => e.SiteId is not null && e.Activity is not null && steps.Contains(e.Activity);
        var saved = added.Where(IsStep).ToList();
        var gone = removed.Where(IsStep).ToList();
        if (saved.Count == 0 && gone.Count == 0) return null;
        var ids = saved.Concat(gone).Select(e => e.SiteId!.Value).Distinct().ToList();
        var sites = await db.Sites.Where(s => ids.Contains(s.Id) && s.Status == SiteStatus.Angebot).ToDictionaryAsync(s => s.Id, s => s.Name);
        var offers = sites.Keys.ToList();
        var all = await db.PlanEntries
            .Where(e => e.SiteId != null && offers.Contains(e.SiteId.Value) && e.Activity != null && steps.Contains(e.Activity))
            .ToListAsync();
        var labels = await db.Activities.ToDictionaryAsync(a => a.Key, a => a.Label);
        static bool Before(PlanEntry first, PlanEntry second) =>
            first.Date < second.Date
            || (first.Date == second.Date && (first.EndTime is null || second.StartTime is null || first.EndTime <= second.StartTime));
        // A step taken out while a later one is still there.
        foreach (var entry in gone.Where(e => offers.Contains(e.SiteId!.Value)))
        {
            var ofSite = all.Where(o => o.SiteId == entry.SiteId).ToList();
            var index = steps.IndexOf(entry.Activity!);
            if (ofSite.Any(o => o.Activity == entry.Activity)) continue;
            if (ofSite.Where(o => steps.IndexOf(o.Activity!) > index).OrderBy(o => steps.IndexOf(o.Activity!)).FirstOrDefault() is { } later)
                return $"{sites[entry.SiteId!.Value]}: erst „{labels[later.Activity!]}“ entfernen oder verschieben, dann „{labels[entry.Activity!]}“.";
        }
        foreach (var entry in saved.Where(e => offers.Contains(e.SiteId!.Value)))
        {
            // The step before has to be there.
            var index = steps.IndexOf(entry.Activity!);
            if (index > 0 && !all.Any(o => o.SiteId == entry.SiteId && o.Activity == steps[index - 1]))
                return $"{sites[entry.SiteId!.Value]}: erst kommt „{labels[steps[index - 1]]}“, dann „{labels[entry.Activity!]}“.";
            foreach (var other in all.Where(o => o.SiteId == entry.SiteId && o.Id != entry.Id))
            {
                var (mine, theirs) = (steps.IndexOf(entry.Activity!), steps.IndexOf(other.Activity!));
                if (mine == theirs) continue;
                var (first, second) = mine < theirs ? (entry, other) : (other, entry);
                if (!Before(first, second))
                    return $"{sites[entry.SiteId!.Value]}: „{labels[first.Activity!]}“ ({OfferEndpoints.When(first)}) muss vor „{labels[second.Activity!]}“ ({OfferEndpoints.When(second)}) liegen.";
            }
        }
        return null;
    }

    private static List<LoggedEntry> Absences(IEnumerable<LoggedEntry> entries) =>
        entries.Where(e => e.Type is EntryType.Urlaub or EntryType.Krank).ToList();

    public static (DateOnly From, DateOnly To) YearRange(int year) =>
        (new DateOnly(year, 1, 1), new DateOnly(year, 12, 31));

    public static IQueryable<PlanEntry> EntriesQuery(WegoDbContext db) =>
        db.PlanEntries.AsNoTracking().Include(e => e.Site).Include(e => e.Employee);

    private static PlanEmployeeDto ToPlanEmployee(Employee e) =>
        new(e.Id, e.Name, e.MainActivity, e.AdditionalActivities, Roles.CanPlan(e.Role), e.ShowInPlan,
            EmployeeEndpoints.Birthday(e.BirthDate));

    public static EntryDto ToDto(PlanEntry e) => new(e.Id, e.EmployeeId, e.Employee.Name, e.Date, e.Type,
        e.SiteId, e.Site?.Name, e.Activity, e.StartTime, e.EndTime, e.Note, e.NoteImportant, e.Site?.Confirmation);

    public static List<EntryDto> Sort(IEnumerable<EntryDto> entries) => entries
        .OrderBy(e => e.Date)
        .ThenBy(e => e.StartTime ?? TimeOnly.MaxValue)
        .ThenBy(e => e.Id)
        .ToList();

    private static string? Validate(DayEntryInput[] inputs, IReadOnlySet<string> activities)
    {
        if (inputs.Length > MaxEntriesPerDay)
            return $"Pro Tag sind höchstens {MaxEntriesPerDay} Einträge möglich.";

        foreach (var input in inputs)
        {
            if (!Enum.IsDefined(input.Type)) return "Unbekannte Art des Eintrags.";
            if (input.Activity is { } activity && !activities.Contains(activity)) return "Unbekannte Tätigkeit.";

            // Without a site an entry is a Besichtigung planned before it is known where (the activity says
            // so), or, without an activity as well, time kept free: "verfügbar" (e.g. the other half of a day).

            if ((input.StartTime is null) != (input.EndTime is null))
                return "Bitte Beginn und Ende des Zeitfensters angeben oder beide leer lassen.";
            if (input.StartTime >= input.EndTime)
                return "Das Ende eines Zeitfensters muss nach dem Beginn liegen.";
            if (input.Note?.Length > 500) return "Die Notiz darf höchstens 500 Zeichen lang sein.";
        }

        // Time windows of a day may overlap (e.g. an entry moved onto a day that has one at that time): the plan
        // marks them in red and the planner sets the times right.

        return null;
    }
}
