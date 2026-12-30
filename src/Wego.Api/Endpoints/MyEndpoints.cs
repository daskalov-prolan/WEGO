using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wego.Api.Data;

namespace Wego.Api.Endpoints;

/// <summary>"Mein Bereich": what every signed-in employee may see about themselves, e.g. their vacation.</summary>
public static class MyEndpoints
{
    /// <summary>Vacation days are counted from this year on; before, they were kept elsewhere.</summary>
    public const int VacationCountedFrom = 2027;

    /// <summary>A stretch of vacation: days one after the other (a weekend in between does not break it).</summary>
    public record VacationBlock(DateOnly From, DateOnly To, decimal Days);

    /// <summary>
    /// <paramref name="Used"/>: all vacation days entered in the year, <paramref name="Taken"/> those up to today.
    /// <paramref name="Counted"/>: false before <see cref="VacationCountedFrom"/>, then there are no numbers.
    /// </summary>
    public record MyVacationDto(int Year, bool Counted, int CountedFrom, int Entitlement, decimal Used, decimal Taken,
        decimal Remaining, IReadOnlyList<VacationBlock> Blocks, int? DayAccount = null);

    /// <summary>
    /// 24 and 31 December are no public holidays, but work ends at noon: everybody takes half a day of vacation
    /// for each (on a weekday), whether entered in the plan or not.
    /// </summary>
    public static IEnumerable<DateOnly> HalfVacationDays(int year) =>
        new[] { new DateOnly(year, 12, 24), new DateOnly(year, 12, 31) }
            .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday));

    /// <summary>The vacation of one employee in the overview of all (Planer G).</summary>
    public record EmployeeVacationDto(int EmployeeId, string Name, MyVacationDto Vacation);

    public static void MapMyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/me/vacation", async (int year, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var employee = await db.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == user.EmployeeId());
            if (employee is null) return Results.NotFound();
            if (year >= VacationCountedFrom) await SchoolHolidayEndpoints.CatchUpClosuresAsync(db);
            await BlockedDays.CatchUpAsync(db);
            var vacation = await VacationsAsync(db, [employee], year);
            return Results.Ok(vacation[employee.Id]);
        }).RequireAuthorization();

        // Planer G: the vacation of every active employee, as each sees it under "Mein Bereich". More than the
        // entitlement can be entered; what is left is then below zero.
        app.MapGet("/api/vacation", async (int year, WegoDbContext db) =>
        {
            if (year >= VacationCountedFrom) await SchoolHolidayEndpoints.CatchUpClosuresAsync(db);
            await BlockedDays.CatchUpAsync(db);
            var employees = await db.Employees.AsNoTracking().Where(e => e.IsActive)
                .OrderBy(e => e.SortOrder).ThenBy(e => e.Name).ToListAsync();
            var vacation = await VacationsAsync(db, employees, year);
            return Results.Ok(employees.Select(e => new EmployeeVacationDto(e.Id, e.Name, vacation[e.Id])).ToList());
        }).RequireAuthorization(Policies.Admin);
    }

    /// <summary>The vacation of the employees in a year: the days entered, used up, taken and left.</summary>
    private static async Task<Dictionary<int, MyVacationDto>> VacationsAsync(WegoDbContext db, IReadOnlyList<Employee> employees,
        int year)
    {
        // A four-day week: the days still to be blocked for him.
        var accounts = await BlockedDays.AccountsAsync(db, employees);
        int? AccountOf(Employee e) => accounts.TryGetValue(e.Id, out var account) ? account : null;
        if (year < VacationCountedFrom)
            return employees.ToDictionary(e => e.Id, e => new MyVacationDto(year, false, VacationCountedFrom,
                BlockedDays.Entitlement(e), 0, 0, BlockedDays.Entitlement(e), [], AccountOf(e)));

        var (from, to) = PlanEndpoints.YearRange(year);
        var publicHolidays = await SchoolHolidayEndpoints.PublicHolidaysAsync(db, from, to);
        var ids = employees.Select(e => e.Id).ToList();
        // Saturdays, Sundays and public holidays do not use up vacation days (as in the reports).
        var entered = (await db.PlanEntries.AsNoTracking()
                .Where(e => ids.Contains(e.EmployeeId) && e.Type == EntryType.Urlaub && e.Date >= from && e.Date <= to)
                .Select(e => new { e.EmployeeId, e.Date })
                .ToListAsync())
            .ToLookup(e => e.EmployeeId, e => e.Date);

        // Full days, and the half days of 24 and 31 December (also when entered as a whole day of vacation).
        var allHalves = HalfVacationDays(year).ToList();
        var today = DateOnly.FromDateTime(DateTime.Today);
        return employees.ToDictionary(e => e.Id, employee =>
        {
            // Half days on his blocked weekday (four-day week) are none of his.
            var halves = allHalves.Where(d => BlockedDays.UsesVacation(employee.BlockedWeekday, d)).ToList();
            var whole = entered[employee.Id]
                .Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !publicHolidays.Contains(d))
                .Where(d => !halves.Contains(d))
                // His blocked weekday (four-day week) is no working day of his.
                .Where(d => BlockedDays.UsesVacation(employee.BlockedWeekday, d))
                .Distinct()
                .Order()
                .ToList();
            var blocks = Blocks(whole, employee.BlockedWeekday).Concat(halves.Select(d => new VacationBlock(d, d, 0.5m))).OrderBy(b => b.From).ToList();
            var used = blocks.Sum(b => b.Days);
            var taken = whole.Count(d => d <= today) + 0.5m * halves.Count(d => d <= today);
            var entitlement = BlockedDays.Entitlement(employee);
            return new MyVacationDto(year, true, VacationCountedFrom, entitlement, used, taken, entitlement - used, blocks,
                AccountOf(employee));
        });
    }

    /// <summary>
    /// Joins the days (weekdays, in order) to stretches; only a weekend (or his blocked weekday) may lie between two
    /// of them.
    /// </summary>
    public static List<VacationBlock> Blocks(IReadOnlyList<DateOnly> days, DayOfWeek? blockedWeekday = null)
    {
        var blocks = new List<VacationBlock>();
        foreach (var day in days)
        {
            var last = blocks.Count > 0 ? blocks[^1] : null;
            if (last is not null && OnlyWeekendBetween(last.To, day, blockedWeekday))
                blocks[^1] = last with { To = day, Days = last.Days + 1 };
            else
                blocks.Add(new VacationBlock(day, day, 1));
        }
        return blocks;
    }

    private static bool OnlyWeekendBetween(DateOnly from, DateOnly to, DayOfWeek? blockedWeekday)
    {
        for (var day = from.AddDays(1); day < to; day = day.AddDays(1))
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && day.DayOfWeek != blockedWeekday) return false;
        return true;
    }
}
