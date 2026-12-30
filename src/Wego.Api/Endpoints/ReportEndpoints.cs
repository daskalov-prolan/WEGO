using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wego.Api.Data;
using static Wego.Api.Endpoints.PlanEndpoints;

namespace Wego.Api.Endpoints;

public static class ReportEndpoints
{
    /// <summary>Days = number of days with at least one entry; Hours = sum of the time windows that were entered.</summary>
    public record ReportRow(int Id, string Name, int Days, double Hours);
    public record SiteReportDto(int SiteId, string SiteName, int Year, int TotalDays, double TotalHours,
        IReadOnlyList<ReportRow> Employees, IReadOnlyList<EntryDto> Entries);

    public record VacationDto(int EmployeeId, string EmployeeName, int Entitlement, int Used, int Remaining,
        int SickDays);
    public record EmployeeReportDto(int EmployeeId, string EmployeeName, int Year, int TotalDays, double TotalHours,
        IReadOnlyList<ReportRow> Sites, IReadOnlyList<EntryDto> Entries, VacationDto Vacation);

    public static void MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/reports");

        // One year, or without a year the whole time of the site (for its costing afterwards; Year is 0 then).
        group.MapGet("/sites/{id:int}", async (int id, int? year, WegoDbContext db) =>
        {
            var site = await db.Sites.FindAsync(id);
            if (site is null) return Results.NotFound();

            var (from, to) = year is { } one ? YearRange(one) : (DateOnly.MinValue, DateOnly.MaxValue);
            var entries = Sort((await EntriesQuery(db)
                    .Where(e => e.SiteId == id && e.Type == EntryType.Baustelle && e.Date >= from && e.Date <= to)
                    .ToListAsync())
                .Select(ToDto));

            var rows = entries
                .GroupBy(e => (e.EmployeeId, e.EmployeeName))
                .Select(g => ToRow(g.Key.EmployeeId, g.Key.EmployeeName, g))
                .OrderByDescending(r => r.Days).ThenBy(r => r.Name)
                .ToList();

            return Results.Ok(new SiteReportDto(site.Id, site.Name, year ?? 0,
                rows.Sum(r => r.Days), rows.Sum(r => r.Hours), rows, entries));
        }).RequireAuthorization(Policies.Plan);

        // Planer G see every employee, everybody else only their own report.
        group.MapGet("/employees/{id:int}", async (int id, int year, ClaimsPrincipal user, WegoDbContext db) =>
        {
            if (!user.IsPlanerG() && user.EmployeeId() != id) return Results.Forbid();

            var employee = await db.Employees.FindAsync(id);
            if (employee is null) return Results.NotFound();

            var (from, to) = YearRange(year);
            var all = await EntriesQuery(db)
                .Where(e => e.EmployeeId == id && e.Date >= from && e.Date <= to)
                .ToListAsync();

            var entries = Sort(all.Where(e => e.Type == EntryType.Baustelle).Select(ToDto));
            var rows = entries
                .GroupBy(e => (e.SiteId, e.SiteName))
                .Select(g => ToRow(g.Key.SiteId ?? 0, g.Key.SiteName ?? "ohne Baustelle", g))
                .OrderByDescending(r => r.Days).ThenBy(r => r.Name)
                .ToList();

            var vacation = ToVacation(employee, all);

            return Results.Ok(new EmployeeReportDto(employee.Id, employee.Name, year,
                entries.Select(e => e.Date).Distinct().Count(), rows.Sum(r => r.Hours), rows, entries, vacation));
        });

        group.MapGet("/vacation", async (int year, WegoDbContext db) =>
        {
            var (from, to) = YearRange(year);
            var absences = await db.PlanEntries.AsNoTracking()
                .Where(e => (e.Type == EntryType.Urlaub || e.Type == EntryType.Krank) && e.Date >= from && e.Date <= to)
                .ToListAsync();
            var byEmployee = absences.ToLookup(e => e.EmployeeId);

            var employees = await db.Employees.AsNoTracking()
                .Where(e => e.IsActive)
                .OrderBy(e => e.SortOrder).ThenBy(e => e.Name)
                .ToListAsync();

            return employees.Select(e => ToVacation(e, byEmployee[e.Id])).ToList();
        }).RequireAuthorization(Policies.Admin);
    }

    private static ReportRow ToRow(int id, string name, IEnumerable<EntryDto> entries)
    {
        var list = entries.ToList();
        return new ReportRow(id, name, list.Select(e => e.Date).Distinct().Count(), list.Sum(Hours));
    }

    private static double Hours(EntryDto entry) =>
        entry.StartTime is { } start && entry.EndTime is { } end ? (end - start).TotalHours : 0;

    private static VacationDto ToVacation(Employee employee, IEnumerable<PlanEntry> entries)
    {
        var list = entries.ToList();
        // His blocked weekday (four-day week) uses up no vacation day; the days of the year are four fifths then.
        var used = CountWeekdays(list.Where(e => BlockedDays.UsesVacation(employee.BlockedWeekday, e.Date)), EntryType.Urlaub);
        var entitlement = BlockedDays.Entitlement(employee);
        return new VacationDto(employee.Id, employee.Name, entitlement, used, entitlement - used, CountWeekdays(list, EntryType.Krank));
    }

    // Saturdays, Sundays and the public holidays of Berlin do not use up vacation days.
    private static int CountWeekdays(IEnumerable<PlanEntry> entries, EntryType type) => entries
        .Where(e => e.Type == type && e.Date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)
            && !BerlinHolidays.IsHoliday(e.Date))
        .Select(e => e.Date)
        .Distinct()
        .Count();
}
