using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Wego.Api.Data;

public class WegoDbContext(DbContextOptions<WegoDbContext> options) : DbContext(options)
{
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<SiteStatusChange> SiteStatusChanges => Set<SiteStatusChange>();
    public DbSet<SiteTask> SiteTasks => Set<SiteTask>();
    public DbSet<PlanEntry> PlanEntries => Set<PlanEntry>();
    public DbSet<SiteDocument> SiteDocuments => Set<SiteDocument>();
    public DbSet<SitePhoto> SitePhotos => Set<SitePhoto>();
    public DbSet<OfferRate> OfferRates => Set<OfferRate>();
    public DbSet<SiteHourlyRate> SiteHourlyRates => Set<SiteHourlyRate>();
    public DbSet<SchoolHoliday> SchoolHolidays => Set<SchoolHoliday>();
    public DbSet<CalendarNote> CalendarNotes => Set<CalendarNote>();
    public DbSet<Meeting> Meetings => Set<Meeting>();
    public DbSet<ExternalBusy> ExternalBusy => Set<ExternalBusy>();
    public DbSet<ExternalCalendar> ExternalCalendars => Set<ExternalCalendar>();
    public DbSet<ClosureVacation> ClosureVacations => Set<ClosureVacation>();
    public DbSet<ChangeLogEntry> ChangeLog => Set<ChangeLogEntry>();
    public DbSet<ActivityType> Activities => Set<ActivityType>();
    public DbSet<CallAttempt> CallAttempts => Set<CallAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ActivityType>(e =>
        {
            e.ToTable("Activities");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(30);
            e.Property(x => x.Label).HasMaxLength(100);
            e.Property(x => x.Phase).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Color).HasMaxLength(20);
        });

        modelBuilder.Entity<Employee>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.UserName).HasMaxLength(100);
            e.Property(x => x.Role).HasMaxLength(50);
            e.Property(x => x.MainActivity).HasMaxLength(30);
            e.Property(x => x.HourlyRate).HasPrecision(8, 2);
            e.Property(x => x.CalendarToken).HasMaxLength(64);
            e.HasIndex(x => x.CalendarToken).IsUnique();
            e.Property(x => x.Phone).HasMaxLength(50);
            // A deleted activity is no longer the main activity of anybody.
            e.HasOne<ActivityType>().WithMany().HasForeignKey(x => x.MainActivity).OnDelete(DeleteBehavior.SetNull);
            // Stored as a comma separated list of keys, e.g. "Abriss,RenoDeco".
            e.Property(x => x.AdditionalActivities)
                .HasConversion(
                    v => string.Join(',', v),
                    v => v.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList(),
                    new ValueComparer<List<string>>(
                        (a, b) => a!.SequenceEqual(b!),
                        v => v.Aggregate(0, (hash, activity) => HashCode.Combine(hash, activity)),
                        v => v.ToList()))
                .HasMaxLength(400);
            e.HasIndex(x => x.UserName).IsUnique();
        });

        modelBuilder.Entity<Site>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(220);
            e.Property(x => x.Client).HasMaxLength(200);
            e.Property(x => x.ClientPhone).HasMaxLength(50);
            e.Property(x => x.ClientPhone2).HasMaxLength(50);
            e.Property(x => x.Salutation).HasMaxLength(20);
            e.Property(x => x.LabelProjectNumber).HasMaxLength(50);
            e.Property(x => x.Street).HasMaxLength(200);
            e.Property(x => x.HouseNumber).HasMaxLength(20);
            e.Property(x => x.AddressAddition).HasMaxLength(200);
            e.Property(x => x.PostalCode).HasMaxLength(10);
            e.Property(x => x.City).HasMaxLength(100);
            e.Property(x => x.NameSource).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Description).HasMaxLength(1000);
            // Stored as a list separated by "|": the scopes are fixed words without it.
            e.Property(x => x.Scope)
                .HasConversion(
                    v => string.Join('|', v),
                    v => v.Split('|', StringSplitOptions.RemoveEmptyEntries).ToList(),
                    new ValueComparer<List<string>>(
                        (a, b) => a!.SequenceEqual(b!),
                        v => v.Aggregate(0, (hash, scope) => HashCode.Combine(hash, scope)),
                        v => v.ToList()))
                .HasMaxLength(400);
            e.Property(x => x.DeclineReason).HasMaxLength(60);
            e.Property(x => x.Confirmation).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ConfirmationNote).HasMaxLength(500);
            e.Property(x => x.ConfirmationBy).HasMaxLength(100);
            e.Property(x => x.DeclineStep).HasMaxLength(30);
            e.Property(x => x.ReportedDeclineReason).HasMaxLength(60);
            e.Property(x => x.ReportedDeclineNote).HasMaxLength(500);
            e.Property(x => x.ReportedDeclineBy).HasMaxLength(200);
            e.Property(x => x.VisitInvoicedBy).HasMaxLength(200);
            e.Property(x => x.VisitFeeConsent).HasMaxLength(20);
            e.Property(x => x.DeclineNote).HasMaxLength(500);
            // Not unique: one property management can order jobs at several addresses.
            e.HasIndex(x => x.Name);
            e.HasOne(x => x.ResponsiblePlanner).WithMany().HasForeignKey(x => x.ResponsiblePlannerId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<SiteTask>(e =>
        {
            e.Property(x => x.Activity).HasMaxLength(30);
            e.HasOne(x => x.Site).WithMany(x => x.Tasks).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            // A deleted activity is no task of any site any more.
            e.HasOne<ActivityType>().WithMany().HasForeignKey(x => x.Activity).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SiteId, x.Activity }).IsUnique();
        });

        modelBuilder.Entity<OfferRate>(e =>
        {
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(50);
            e.Property(x => x.HourlyRate).HasPrecision(8, 2);
        });

        modelBuilder.Entity<SitePhoto>(e =>
        {
            e.Property(x => x.ContentType).HasMaxLength(50);
            e.Property(x => x.Caption).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.Property(x => x.ClientKey).HasMaxLength(100);
            e.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SiteId, x.ClientKey }).IsUnique();
        });

        modelBuilder.Entity<SiteDocument>(e =>
        {
            e.Property(x => x.Kind).HasMaxLength(100);
            e.Property(x => x.FileName).HasMaxLength(200);
            e.Property(x => x.CreatedBy).HasMaxLength(200);
            e.Property(x => x.ClientKey).HasMaxLength(100);
            e.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SiteId, x.ClientKey }).IsUnique();
        });

        modelBuilder.Entity<SiteStatusChange>(e =>
        {
            e.Property(x => x.From).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.To).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.ChangedBy).HasMaxLength(200);
            e.Property(x => x.Note).HasMaxLength(600);
            e.HasOne(x => x.Site).WithMany(x => x.StatusChanges).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.SiteId, x.ChangedAt });
        });

        modelBuilder.Entity<PlanEntry>(e =>
        {
            e.Property(x => x.Note).HasMaxLength(500);
            e.Property(x => x.Activity).HasMaxLength(30);
            // Entries of a deleted activity stay, without an activity.
            e.HasOne<ActivityType>().WithMany().HasForeignKey(x => x.Activity).OnDelete(DeleteBehavior.SetNull);
            e.HasIndex(x => new { x.EmployeeId, x.Date });
            e.HasIndex(x => new { x.SiteId, x.Date });
            e.HasOne(x => x.Employee).WithMany(x => x.Entries).HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.Site).WithMany(x => x.Entries).HasForeignKey(x => x.SiteId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SiteHourlyRate>(e =>
        {
            e.HasKey(x => new { x.SiteId, x.EmployeeId });
            e.Property(x => x.HourlyRate).HasPrecision(8, 2);
            e.HasOne(x => x.Site).WithMany(x => x.HourlyRates).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SchoolHoliday>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        });

        modelBuilder.Entity<Site>().Property(x => x.GeocodedFor).HasMaxLength(500);

        modelBuilder.Entity<CalendarNote>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(Endpoints.CalendarNoteEndpoints.MaxTitle);
            e.Property(x => x.Text).HasMaxLength(Endpoints.CalendarNoteEndpoints.MaxText);
            e.HasIndex(x => new { x.EmployeeId, x.Date });
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ExternalCalendar>(e =>
        {
            e.Property(x => x.Url).HasMaxLength(1000);
            e.Property(x => x.Error).HasMaxLength(300);
            e.HasIndex(x => x.EmployeeId);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ExternalBusy>(e =>
        {
            e.HasIndex(x => new { x.EmployeeId, x.Date });
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Calendar).WithMany().HasForeignKey(x => x.CalendarId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Meeting>(e =>
        {
            e.Property(x => x.Title).HasMaxLength(Endpoints.MeetingEndpoints.MaxTitle);
        });

        modelBuilder.Entity<MeetingParticipant>(e =>
        {
            e.HasKey(x => new { x.MeetingId, x.EmployeeId });
            e.HasOne(x => x.Meeting).WithMany(x => x.Participants).HasForeignKey(x => x.MeetingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MeetingChange>(e =>
        {
            e.HasIndex(x => new { x.MeetingId, x.Date }).IsUnique();
            e.HasOne(x => x.Meeting).WithMany(x => x.Changes).HasForeignKey(x => x.MeetingId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MeetingAbsence>(e =>
        {
            e.Property(x => x.Reason).HasMaxLength(Endpoints.MeetingEndpoints.MaxReason);
            e.Property(x => x.DecidedBy).HasMaxLength(200);
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(x => new { x.MeetingId, x.Date, x.EmployeeId }).IsUnique();
            e.HasOne(x => x.Meeting).WithMany(x => x.Absences).HasForeignKey(x => x.MeetingId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CallAttempt>(e =>
        {
            e.HasIndex(x => x.SiteId);
            e.HasOne(x => x.Site).WithMany().HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Employee>().Property(x => x.Region).HasMaxLength(50);

        modelBuilder.Entity<ClosureVacation>(e =>
        {
            e.HasKey(x => new { x.HolidayId, x.EmployeeId });
            e.HasOne(x => x.Holiday).WithMany().HasForeignKey(x => x.HolidayId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Employee).WithMany().HasForeignKey(x => x.EmployeeId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ChangeLogEntry>(e =>
        {
            e.Property(x => x.ChangedBy).HasMaxLength(200);
            e.Property(x => x.Area).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Action).HasMaxLength(50);
            e.Property(x => x.Before).HasColumnType("jsonb");
            e.Property(x => x.After).HasColumnType("jsonb");
            // No foreign keys: the log outlives deleted sites and employees.
            e.HasIndex(x => x.ChangedAt);
            e.HasIndex(x => new { x.Area, x.EntityId, x.Date });
        });
    }
}
