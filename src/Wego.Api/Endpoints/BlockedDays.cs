using Microsoft.EntityFrameworkCore;
using Wego.Api.Data;

namespace Wego.Api.Endpoints;

/// <summary>
/// A four-day week: the weekday an employee does not work here (e.g. Friday, for the Objektbetreuung) is blocked
/// in the plan every week. The planner may move it to another day of the week, or block a second day. A week
/// without a blocked day adds one to his day account, a week with two takes one off; a week whose usual blocked
/// day is a public holiday or a day of his vacation or sickness has none, and the account stays as it is.
/// </summary>
public static class BlockedDays
{
    /// <summary>What the planners see in the plan.</summary>
    public const string PlanName = "Mitarbeiter geblockt";

    /// <summary>What the employee himself sees, in his plan and his calendar.</summary>
    public const string OwnName = "Objektbetreuung";

    /// <summary>The name of an entry without a site, in messages and lists.</summary>
    public static string Name(EntryType type) => type == EntryType.Geblockt ? PlanName : type.ToString();

    public static DateOnly Monday(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    private static DateOnly DayIn(DateOnly monday, DayOfWeek weekday) => monday.AddDays(((int)weekday + 6) % 7);

    /// <summary>The vacation days of his year: those of the five-day week, as four fifths with a blocked day.</summary>
    public static int Entitlement(Employee employee) => employee.BlockedWeekday is null
        ? employee.VacationDaysPerYear
        : (int)Math.Round(employee.VacationDaysPerYear * 4m / 5m, MidpointRounding.AwayFromZero);

    /// <summary>His blocked weekday is no working day of his: vacation on it uses up no vacation day.</summary>
    public static bool UsesVacation(DayOfWeek? blockedWeekday, DateOnly day) => blockedWeekday != day.DayOfWeek;

    /// <summary>The blocked days are entered up to the end of next year.</summary>
    private static DateOnly Horizon() => new(DateTime.Today.Year + 1, 12, 31);

    /// <summary>The profile got a blocked weekday, another one or none: the blocked days from today on follow it.</summary>
    public static async Task ChangedAsync(WegoDbContext db, Employee employee, DayOfWeek? before)
    {
        if (employee.BlockedWeekday == before) return;
        var today = DateOnly.FromDateTime(DateTime.Today);
        db.PlanEntries.RemoveRange(await db.PlanEntries
            .Where(e => e.EmployeeId == employee.Id && e.Type == EntryType.Geblockt && e.Date >= today).ToListAsync());
        if (employee.BlockedWeekday is null)
        {
            employee.BlockedSince = null;
            employee.BlockedFilledUntil = null;
            return;
        }
        // The weeks count from the week it was set first; changing the weekday keeps the account.
        employee.BlockedSince ??= Monday(today);
        employee.BlockedFilledUntil = today.AddDays(-1);
    }

    /// <summary>Enters the blocked days of everybody with a blocked weekday up to the end of next year.</summary>
    public static async Task CatchUpAsync(WegoDbContext db)
    {
        var horizon = Horizon();
        var employees = await db.Employees
            .Where(e => e.IsActive && e.BlockedWeekday != null && e.BlockedSince != null
                && (e.BlockedFilledUntil == null || e.BlockedFilledUntil < horizon))
            .ToListAsync();
        if (employees.Count == 0) return;
        foreach (var employee in employees)
            await FillAsync(db, employee, employee.BlockedFilledUntil?.AddDays(1) ?? employee.BlockedSince!.Value, horizon);
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// His weekday blocked in every week from <paramref name="from"/> to <paramref name="to"/>: not on a public
    /// holiday, not where something is entered already (e.g. vacation or a site), and not in a week that has a
    /// blocked day already (moved there by the planner).
    /// </summary>
    private static async Task FillAsync(WegoDbContext db, Employee employee, DateOnly from, DateOnly to)
    {
        var weekday = employee.BlockedWeekday!.Value;
        var entries = await db.PlanEntries
            .Where(e => e.EmployeeId == employee.Id && e.Date >= Monday(from) && e.Date <= to.AddDays(6))
            .Select(e => new { e.Date, e.Type })
            .ToListAsync();
        var taken = entries.Select(e => e.Date).ToHashSet();
        var blockedWeeks = entries.Where(e => e.Type == EntryType.Geblockt).Select(e => Monday(e.Date)).ToHashSet();
        for (var monday = Monday(from); monday <= to; monday = monday.AddDays(7))
        {
            var day = DayIn(monday, weekday);
            if (day < from || day > to || BerlinHolidays.IsHoliday(day) || taken.Contains(day) || blockedWeeks.Contains(monday))
                continue;
            db.PlanEntries.Add(new PlanEntry { EmployeeId = employee.Id, Date = day, Type = EntryType.Geblockt });
        }
        employee.BlockedFilledUntil = to;
    }

    /// <summary>
    /// The day accounts, by employee (only those with a blocked weekday): the days still to be blocked for him,
    /// over the weeks since it was set, as far as the plan is filled (the weeks planned count already).
    /// </summary>
    public static async Task<Dictionary<int, int>> AccountsAsync(WegoDbContext db, IEnumerable<Employee> employees)
    {
        var counted = employees.Where(e => e.BlockedWeekday is not null && e.BlockedSince is not null).ToList();
        if (counted.Count == 0) return [];
        var ids = counted.Select(e => e.Id).ToList();
        var since = counted.Min(e => e.BlockedSince!.Value);
        var entries = (await db.PlanEntries.AsNoTracking()
                .Where(e => ids.Contains(e.EmployeeId) && e.Date >= since && e.Type != EntryType.Baustelle)
                .Select(e => new { e.EmployeeId, e.Date, e.Type })
                .ToListAsync())
            .ToLookup(e => e.EmployeeId);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return counted.ToDictionary(e => e.Id, employee =>
        {
            var mine = entries[employee.Id].ToList();
            var away = mine.Where(e => e.Type != EntryType.Geblockt).Select(e => e.Date).ToHashSet();
            var blocked = mine.Where(e => e.Type == EntryType.Geblockt).Select(e => e.Date).ToList();
            var until = Monday(employee.BlockedFilledUntil is { } filled && filled > today ? filled : today);
            var account = 0;
            for (var monday = employee.BlockedSince!.Value; monday <= until; monday = monday.AddDays(7))
            {
                var usual = DayIn(monday, employee.BlockedWeekday!.Value);
                var owed = BerlinHolidays.IsHoliday(usual) || away.Contains(usual) ? 0 : 1;
                account += owed - blocked.Count(d => d >= monday && d < monday.AddDays(7));
            }
            return account;
        });
    }
}
