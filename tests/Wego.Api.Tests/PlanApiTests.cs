using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Wego.Api.Data;

namespace Wego.Api.Tests;

// One test database for all: the classes run one after the other.
[Collection("Database")]
public class PlanApiTests(WegoApiFactory factory) : IClassFixture<WegoApiFactory>
{
    private const int Year = 2026;

    [Fact]
    public async Task Health_is_reachable_without_login()
    {
        var response = await factory.CreateClient().GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Plan_requires_login()
    {
        var response = await factory.CreateClient().GetAsync($"/api/plan?year={Year}");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Login_with_wrong_password_is_rejected()
    {
        var response = await factory.CreateClient().PostAsJsonAsync("/api/auth/login",
            new { userName = WegoApiFactory.PlanerUserName, password = "wrong" });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Split_day_is_saved_and_counted_in_the_site_report()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var employeeId = await CreateEmployeeAsync(planer, "Split Tester", null, null);
        var schulze = await CreateSiteAsync(planer, "Familie Schulze");
        var meier = await CreateSiteAsync(planer, "Familie Meier");
        var werner = await CreateSiteAsync(planer, "Familie Werner");

        var put = await planer.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-03-02", new object[]
        {
            new { type = "Baustelle", siteId = schulze, startTime = "08:00:00", endTime = "10:00:00" },
            new { type = "Baustelle", siteId = meier, startTime = "11:00:00", endTime = "13:00:00" },
            new { type = "Baustelle", siteId = werner, startTime = "13:00:00", endTime = "16:00:00" },
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        await planer.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-03-03", new object[]
        {
            new { type = "Baustelle", siteId = schulze },
        });

        var plan = await planer.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        var entries = plan.GetProperty("entries").EnumerateArray()
            .Where(e => e.GetProperty("employeeId").GetInt32() == employeeId).ToList();
        Assert.Equal(4, entries.Count);
        Assert.Equal(["Familie Schulze", "Familie Meier", "Familie Werner", "Familie Schulze"],
            entries.Select(e => e.GetProperty("siteName").GetString()));

        var report = await planer.GetFromJsonAsync<JsonElement>($"/api/reports/sites/{schulze}?year={Year}");
        Assert.Equal(2, report.GetProperty("totalDays").GetInt32());
        // Two hours on the split day, and the whole day (07:00 to 16:00) where Schulze came without times.
        Assert.Equal(11.0, report.GetProperty("totalHours").GetDouble());
        Assert.Equal("Split Tester", report.GetProperty("employees")[0].GetProperty("name").GetString());

        var employeeReport = await planer.GetFromJsonAsync<JsonElement>(
            $"/api/reports/employees/{employeeId}?year={Year}");
        Assert.Equal(2, employeeReport.GetProperty("totalDays").GetInt32());
        Assert.Equal(3, employeeReport.GetProperty("sites").GetArrayLength());
    }

    [Fact]
    public async Task Batch_saves_several_days_at_once_or_none_of_them()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var a = await CreateEmployeeAsync(planer, "Batch A", null, null);
        var b = await CreateEmployeeAsync(planer, "Batch B", null, null);

        var siteId = await CreateSiteAsync(planer, "Familie Batch");
        var site = new object[] { new { type = "Baustelle", siteId, activity = "Fliesen", note = "Schlüssel beim Hausmeister", noteImportant = true } };
        var saved = await planer.PutAsJsonAsync("/api/plan/batch", new object[]
        {
            new { employeeId = a, date = $"{Year}-07-06", entries = site },
            new { employeeId = a, date = $"{Year}-07-07", entries = site },
            new { employeeId = b, date = $"{Year}-07-06", entries = new object[] { new { type = "Urlaub" } } },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var savedEntries = await saved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, savedEntries.GetArrayLength());
        Assert.All(savedEntries.EnumerateArray().Where(e => e.GetProperty("employeeId").GetInt32() == a),
            e =>
            {
                Assert.Equal("Fliesen", e.GetProperty("activity").GetString());
                Assert.True(e.GetProperty("noteImportant").GetBoolean());
            });
        // A vacation day has no activity.
        Assert.Equal(JsonValueKind.Null, savedEntries.EnumerateArray()
            .Single(e => e.GetProperty("type").GetString() == "Urlaub").GetProperty("activity").ValueKind);

        // One invalid day rejects the whole batch, the earlier days stay as they were.
        var rejected = await planer.PutAsJsonAsync("/api/plan/batch", new object[]
        {
            new { employeeId = a, date = $"{Year}-07-06", entries = Array.Empty<object>() },
            new { employeeId = b, date = $"{Year}-07-07", entries = new object[] { new { type = "Baustelle", startTime = "08:00:00" } } },
        });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);

        var plan = await planer.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        var ofA = plan.GetProperty("entries").EnumerateArray().Count(e => e.GetProperty("employeeId").GetInt32() == a);
        Assert.Equal(2, ofA);
    }
    [Fact]
    public async Task Employees_have_a_main_activity_and_additional_ones()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await planer.PostAsJsonAsync("/api/employees", new
        {
            name = "Fliesenleger", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName = (string?)null, role = "Handwerker", password = (string?)null,
            mainActivity = "Fliesen", additionalActivities = new[] { "Trockenbau", "Fliesen", "Abriss" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var plan = await planer.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        var column = plan.GetProperty("employees").EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == id);
        Assert.Equal("Fliesen", column.GetProperty("mainActivity").GetString());
        // Without the main activity and in the order of the job.
        Assert.Equal(["Abriss", "Trockenbau"],
            column.GetProperty("additionalActivities").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task Planners_not_in_the_plan_get_vacation_and_are_in_the_vacation_sums()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await planer.PostAsJsonAsync("/api/employees", new
        {
            name = "Büro Planerin", sortOrder = 0, isActive = true, showInPlan = false, vacationDaysPerYear = 28,
            userName = "buero.planerin", role = "PlanerA", password = "buero-planerin-2026",
            mainActivity = (string?)null, additionalActivities = Array.Empty<string>(),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // Monday to Wednesday.
        var saved = await planer.PostAsJsonAsync("/api/absences",
            new { employeeId = id, type = "Urlaub", from = $"{Year}-06-08", to = $"{Year}-06-10" });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var sums = await planer.GetFromJsonAsync<JsonElement>($"/api/reports/vacation?year={Year}");
        var row = sums.EnumerateArray().Single(r => r.GetProperty("employeeId").GetInt32() == id);
        Assert.Equal(3, row.GetProperty("used").GetInt32());
        Assert.Equal(25, row.GetProperty("remaining").GetInt32());
        // Planer G as well, like every other employee.
        var me = await planer.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("PlanerG", me.GetProperty("role").GetString());
        Assert.Contains(sums.EnumerateArray(), r => r.GetProperty("employeeId").GetInt32() == me.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task Employee_without_planning_rights_can_read_but_not_change_the_plan()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var employeeId = await CreateEmployeeAsync(planer, "Leser", "leser", "leser-passwort");
        var reader = await LoginAsync("leser", "leser-passwort");

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/plan?year={Year}")).StatusCode);

        var put = await reader.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-05-04",
            new object[] { new { type = "Urlaub" } });
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/employees")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/reports/vacation?year={Year}")).StatusCode);
        // Sites can be read (the addresses are needed on the way), but not changed.
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync("/api/sites")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync("/api/sites",
            new { client = "X", nameSource = "Auftraggeber" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync("/api/employees/names")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/reports/sites/1?year={Year}")).StatusCode);
    }

    [Fact]
    public async Task Employee_report_with_vacation_balance_is_only_for_planers_and_the_employee()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var annaId = await CreateEmployeeAsync(planer, "Anna", "anna", "anna-passwort");
        await CreateEmployeeAsync(planer, "Bernd", "bernd", "bernd-passwort");

        // Friday to Monday: the weekend in between does not use up vacation days.
        foreach (var day in new[] { "08-07", "08-08", "08-09", "08-10" })
        {
            await planer.PutAsJsonAsync($"/api/plan/{annaId}/{Year}-{day}", new object[] { new { type = "Urlaub" } });
        }
        await planer.PutAsJsonAsync($"/api/plan/{annaId}/{Year}-09-01", new object[] { new { type = "Krank" } });

        var url = $"/api/reports/employees/{annaId}?year={Year}";

        var forPlaner = (await planer.GetFromJsonAsync<JsonElement>(url)).GetProperty("vacation");
        Assert.Equal(30, forPlaner.GetProperty("entitlement").GetInt32());
        Assert.Equal(2, forPlaner.GetProperty("used").GetInt32());
        Assert.Equal(28, forPlaner.GetProperty("remaining").GetInt32());
        Assert.Equal(1, forPlaner.GetProperty("sickDays").GetInt32());

        var anna = await LoginAsync("anna", "anna-passwort");
        var forAnna = (await anna.GetFromJsonAsync<JsonElement>(url)).GetProperty("vacation");
        Assert.Equal(28, forAnna.GetProperty("remaining").GetInt32());

        var bernd = await LoginAsync("bernd", "bernd-passwort");
        Assert.Equal(HttpStatusCode.Forbidden, (await bernd.GetAsync(url)).StatusCode);
    }

    [Fact]
    public async Task Deactivated_employee_is_signed_out_immediately()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(planer, "Ehemalig", "ehemalig", "ehemalig-passwort");
        var former = await LoginAsync("ehemalig", "ehemalig-passwort");

        var update = await planer.PutAsJsonAsync($"/api/employees/{id}", new
        {
            name = "Ehemalig", sortOrder = 0, isActive = false, showInPlan = true, vacationDaysPerYear = 30,
            userName = "ehemalig", role = "Handwerker", password = (string?)null,
        });
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await former.GetAsync($"/api/plan?year={Year}")).StatusCode);
    }

    [Fact]
    public async Task Site_name_comes_from_the_client_or_the_street()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var site = new
        {
            client = "Hausverwaltung Nord", street = "Hauptstraße", houseNumber = "12", addressAddition = "Hinterhaus",
            postalCode = "13125", city = "Berlin", nameSource = "Strasse", description = "Komplettbad",
            plannedStart = $"{Year}-05-04", plannedEnd = $"{Year}-05-29", labelProjectNumber = "P-2026-0815",
        };

        var byStreet = await (await planer.PostAsJsonAsync("/api/sites", site)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Hauptstraße 12", byStreet.GetProperty("name").GetString());
        Assert.Equal("Hausverwaltung Nord", byStreet.GetProperty("client").GetString());
        Assert.Equal($"{Year}-05-04", byStreet.GetProperty("plannedStart").GetString());
        Assert.Equal("P-2026-0815", byStreet.GetProperty("labelProjectNumber").GetString());

        // The same client may order a second job elsewhere; switching the source renames the site.
        var second = await planer.PostAsJsonAsync("/api/sites", site with { });
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var id = byStreet.GetProperty("id").GetInt32();
        var byClient = await (await planer.PutAsJsonAsync($"/api/sites/{id}", new
        {
            site.client, site.street, site.houseNumber, site.addressAddition, site.postalCode, site.city,
            nameSource = "Auftraggeber", site.description, site.plannedStart, site.plannedEnd, site.labelProjectNumber,
        })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Hausverwaltung Nord", byClient.GetProperty("name").GetString());

        var noStreet = await planer.PostAsJsonAsync("/api/sites", new { client = "Ohne Adresse", nameSource = "Strasse" });
        Assert.Equal(HttpStatusCode.BadRequest, noStreet.StatusCode);

        var endBeforeStart = await planer.PostAsJsonAsync("/api/sites", new
        {
            client = "Rückwärts", nameSource = "Auftraggeber", plannedStart = $"{Year}-06-10", plannedEnd = $"{Year}-06-01",
        });
        Assert.Equal(HttpStatusCode.BadRequest, endBeforeStart.StatusCode);
    }

    [Fact]
    public async Task A_service_call_is_a_site_that_says_so_and_stays_one_when_changed()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await planer.PostAsJsonAsync("/api/sites", new
        {
            client = "Familie Kurz", nameSource = "Auftraggeber", status = "Bauphase", plannedStart = $"{Year}-06-12",
            isService = true,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var service = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SE: Familie Kurz", service.GetProperty("name").GetString());
        Assert.True(service.GetProperty("isService").GetBoolean());
        Assert.Equal("Bauphase", service.GetProperty("status").GetString());

        // Changed without the mark (as the form of a site does): still a service call.
        var id = service.GetProperty("id").GetInt32();
        var changed = await (await planer.PutAsJsonAsync($"/api/sites/{id}", new
        {
            client = "Familie Kurz-Lang", nameSource = "Auftraggeber", plannedStart = $"{Year}-06-12",
        })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SE: Familie Kurz-Lang", changed.GetProperty("name").GetString());
        Assert.True(changed.GetProperty("isService").GetBoolean());
    }

    [Fact]
    public async Task Photos_of_a_service_call_for_the_planners_and_the_craftsman_with_it_in_his_plan()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var craftsmanId = await CreateEmployeeAsync(planer, "Bildseher", "bild.seher", "bild-seher-pw-1");
        await CreateEmployeeAsync(planer, "Bildfremder", "bild.fremder", "bild-fremder-pw-1");
        var created = await planer.PostAsJsonAsync("/api/sites", new
        {
            client = "Familie Bild", nameSource = "Auftraggeber", status = "Bauphase", plannedStart = $"{Year}-06-15", isService = true,
        });
        var serviceId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var siteId = await CreateSiteAsync(planer, "Keine Service-Baustelle");
        // A tiny JPEG: what counts is how it begins.
        var jpeg = Convert.ToBase64String([0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0xFF, 0xD9]);

        // The planner adds one when entering the call; sent twice (the answer lost), it is kept once.
        var first = await planer.PostAsJsonAsync($"/api/sites/{serviceId}/photos",
            new { contentBase64 = jpeg, contentType = "image/jpeg", clientKey = "k-1", caption = "Eckventil links" });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var again = await planer.PostAsJsonAsync($"/api/sites/{serviceId}/photos",
            new { contentBase64 = jpeg, contentType = "image/jpeg", clientKey = "k-1" });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        var plannerPhoto = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        // Not a picture, or not a service call: refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await planer.PostAsJsonAsync($"/api/sites/{serviceId}/photos",
            new { contentBase64 = Convert.ToBase64String("%PDF-1.4 kein Bild"u8.ToArray()), contentType = "image/jpeg", clientKey = "k-2" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await planer.PostAsJsonAsync($"/api/sites/{siteId}/photos",
            new { contentBase64 = jpeg, contentType = "image/jpeg", clientKey = "k-3" })).StatusCode);

        // The craftsman sees them once the call is in his plan, and adds his own.
        var craftsman = await LoginAsync("bild.seher", "bild-seher-pw-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await craftsman.GetAsync($"/api/sites/{serviceId}/photos")).StatusCode);
        var put = await planer.PutAsJsonAsync($"/api/plan/{craftsmanId}/{Year}-06-15",
            new object[] { new { type = "Baustelle", siteId = serviceId, activity = "Sanitaer" } });
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        var seen = await craftsman.GetFromJsonAsync<JsonElement>($"/api/sites/{serviceId}/photos");
        var photo = Assert.Single(seen.EnumerateArray());
        Assert.Equal("Eckventil links", photo.GetProperty("caption").GetString());
        Assert.False(photo.GetProperty("mayChange").GetBoolean());
        var image = await craftsman.GetAsync($"/api/sites/photos/{plannerPhoto}");
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);

        var own = await craftsman.PostAsJsonAsync($"/api/sites/{serviceId}/photos",
            new { contentBase64 = jpeg, contentType = "image/jpeg", clientKey = "c-1", caption = "Nachher" });
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);
        var ownPhoto = await own.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ownPhoto.GetProperty("mayChange").GetBoolean());
        Assert.Equal("Bildseher", ownPhoto.GetProperty("createdBy").GetString());

        // He changes and deletes only his own; the planner any.
        Assert.Equal(HttpStatusCode.Forbidden, (await craftsman.DeleteAsync($"/api/sites/photos/{plannerPhoto}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await craftsman.PutAsJsonAsync($"/api/sites/photos/{plannerPhoto}", new { caption = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await craftsman.PutAsJsonAsync($"/api/sites/photos/{ownPhoto.GetProperty("id").GetInt32()}",
            new { caption = "Nach der Arbeit" })).StatusCode);
        var forPlanner = await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{serviceId}/photos");
        Assert.Equal(["Eckventil links", "Nach der Arbeit"], forPlanner.EnumerateArray().Select(p => p.GetProperty("caption").GetString()));
        Assert.All(forPlanner.EnumerateArray(), p => Assert.True(p.GetProperty("mayChange").GetBoolean()));

        // Another craftsman, without the call in his plan, sees nothing.
        var other = await LoginAsync("bild.fremder", "bild-fremder-pw-1");
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/sites/{serviceId}/photos")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/sites/photos/{plannerPhoto}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync($"/api/sites/{serviceId}/photos",
            new { contentBase64 = jpeg, contentType = "image/jpeg", clientKey = "o-1" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await planer.DeleteAsync($"/api/sites/photos/{ownPhoto.GetProperty("id").GetInt32()}")).StatusCode);
        Assert.Single((await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{serviceId}/photos")).EnumerateArray());
    }

    [Fact]
    public async Task A_service_call_waits_for_the_craftsman_to_confirm_it_who_may_say_no()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var craftsmanId = await CreateEmployeeAsync(planer, "Bestätiger", "se.bestaetiger", "bestaetiger-pw-1");
        var created = await (await planer.PostAsJsonAsync("/api/sites", new
        {
            client = "Familie Frage", nameSource = "Auftraggeber", status = "Bauphase", plannedStart = $"{Year}-07-14",
            isService = true, needsConfirmation = true,
        })).Content.ReadFromJsonAsync<JsonElement>();
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal("Offen", created.GetProperty("confirmation").GetString());
        await planer.PutAsJsonAsync($"/api/plan/{craftsmanId}/{Year}-07-14", new object[] { new { type = "Baustelle", siteId = id } });

        // In the plan the entry says it waits.
        var plan = await planer.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        var entry = plan.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("siteId").ValueKind == JsonValueKind.Number
            && e.GetProperty("siteId").GetInt32() == id);
        Assert.Equal("Offen", entry.GetProperty("confirmation").GetString());

        // Only who has it in his plan answers: not the planner.
        Assert.Equal(HttpStatusCode.NotFound,
            (await planer.PostAsJsonAsync($"/api/me/confirmations/{id}", new { accept = true })).StatusCode);
        var craftsman = await LoginAsync("se.bestaetiger", "bestaetiger-pw-1");
        var declined = await (await craftsman.PostAsJsonAsync($"/api/me/confirmations/{id}", new { accept = false, note = "Bin beim Arzt" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Abgelehnt", declined.GetProperty("confirmation").GetString());
        Assert.Equal("Bin beim Arzt", declined.GetProperty("confirmationNote").GetString());
        Assert.Equal("Bestätiger", declined.GetProperty("confirmationBy").GetString());
        // Answered once: no second answer until the planner asks again.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await craftsman.PostAsJsonAsync($"/api/me/confirmations/{id}", new { accept = true })).StatusCode);

        var asked = await (await planer.PostAsJsonAsync($"/api/sites/{id}/confirmation", new { ask = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Offen", asked.GetProperty("confirmation").GetString());
        var accepted = await (await craftsman.PostAsJsonAsync($"/api/me/confirmations/{id}", new { accept = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, accepted.GetProperty("confirmation").ValueKind);
    }

    [Fact]
    public async Task The_visitor_sends_the_PDFs_of_his_visit_to_the_site_once_and_the_planners_open_them()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var visitorId = await CreateEmployeeAsync(planer, "Besichtiger Tablet", "tablet.besichtiger", "tablet-pw-1");
        await CreateEmployeeAsync(planer, "Anderer Handwerker", "tablet.anderer", "tablet-pw-2");
        var siteId = await CreateSiteAsync(planer, "Tablet-Kunde");
        await planer.PutAsJsonAsync($"/api/plan/{visitorId}/{Year}-07-15", new object[]
            { new { type = "Baustelle", siteId, activity = "Besichtigung", startTime = "10:00", endTime = "11:00" } });
        var visitor = await LoginAsync("tablet.besichtiger", "tablet-pw-1");
        var other = await LoginAsync("tablet.anderer", "tablet-pw-2");
        // A craftsman who visits sees the customer of his visit (still in the offer phase), another one does not.
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/api/sites/{siteId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/sites/{siteId}")).StatusCode);
        var visitorPlan = await visitor.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        Assert.Contains(visitorPlan.GetProperty("sites").EnumerateArray(), s => s.GetProperty("id").GetInt32() == siteId);
        var pdf = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 Besichtigung"));
        var input = new { kind = "Besichtigungsprotokoll", fileName = "Besichtigung Tablet-Kunde.pdf", contentBase64 = pdf, clientKey = "k-1" };

        // Only who has the visit in his plan (or a planner) sends it.
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync($"/api/sites/{siteId}/documents", input)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/documents", input)).StatusCode);
        // Sent again (the answer got lost on the way): kept once.
        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/documents", input)).StatusCode);
        // Nothing but a PDF.
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/documents",
            new { kind = "x", fileName = "x.pdf", contentBase64 = Convert.ToBase64String([1, 2, 3, 4, 5, 6]), clientKey = "k-2" })).StatusCode);

        // The planners and the visitor of the site read them; another craftsman does not.
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync($"/api/sites/{siteId}/documents")).StatusCode);
        Assert.Equal(1, (await visitor.GetFromJsonAsync<JsonElement>($"/api/sites/{siteId}/documents")).GetArrayLength());
        var documents = await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{siteId}/documents");
        Assert.Equal(1, documents.GetArrayLength());
        Assert.Equal("Besichtiger Tablet", documents[0].GetProperty("createdBy").GetString());
        var file = await planer.GetAsync($"/api/sites/documents/{documents[0].GetProperty("id").GetInt32()}");
        Assert.Equal("application/pdf", file.Content.Headers.ContentType?.MediaType);
        Assert.StartsWith("%PDF", await file.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await other.GetAsync($"/api/sites/documents/{documents[0].GetProperty("id").GetInt32()}")).StatusCode);
    }

    [Fact]
    public async Task The_visitor_corrects_the_address_before_the_visit_or_with_the_protocol()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var visitorId = await CreateEmployeeAsync(planer, "Adress Besichtiger", "adresse.besichtiger", "adresse-pw-1");
        await CreateEmployeeAsync(planer, "Adress Anderer", "adresse.anderer", "adresse-pw-2");
        var siteId = await CreateSiteAsync(planer, "Adress-Kunde", "Hauptstrase 5");
        await planer.PutAsJsonAsync($"/api/plan/{visitorId}/{Year}-07-17", new object[]
            { new { type = "Baustelle", siteId, activity = "Besichtigung", startTime = "10:00", endTime = "11:00" } });
        var visitor = await LoginAsync("adresse.besichtiger", "adresse-pw-1");
        var other = await LoginAsync("adresse.anderer", "adresse-pw-2");
        async Task<JsonElement> Site() => await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{siteId}");

        // Before the visit, online: only who visits (or a planner).
        var fixedStreet = new { street = "Hauptstraße 5", postalCode = "16341", city = "Panketal" };
        Assert.Equal(HttpStatusCode.Forbidden, (await other.PostAsJsonAsync($"/api/sites/{siteId}/address", fixedStreet)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/address", fixedStreet)).StatusCode);
        var site = await Site();
        Assert.Equal("Hauptstraße 5", site.GetProperty("street").GetString());
        Assert.Equal("16341", site.GetProperty("postalCode").GetString());
        Assert.Equal("Panketal", site.GetProperty("city").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/address",
            new { street = new string('x', 201), postalCode = "1", city = "x" })).StatusCode);

        // At the customer, offline: it comes with the protocol.
        var pdf = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 Besichtigung"));
        Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/documents", new
        {
            kind = "Besichtigungsprotokoll", fileName = "Besichtigung.pdf", contentBase64 = pdf, clientKey = "adresse-1",
            address = new { street = "Hauptstraße 7", postalCode = "16341", city = "Panketal" },
        })).StatusCode);
        Assert.Equal("Hauptstraße 7", (await Site()).GetProperty("street").GetString());
    }

    [Fact]
    public async Task Rates_of_the_offers_are_set_by_Planer_G_read_by_planners_and_the_visit_data_only_by_planners()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Satz Planer A", "rates.planer.a", "rates-a-pw-1", "PlanerA");
        var visitorId = await CreateEmployeeAsync(g, "Satz Besichtiger", "rates.visitor", "rates-v-pw-1");
        var a = await LoginAsync("rates.planer.a", "rates-a-pw-1");
        var visitor = await LoginAsync("rates.visitor", "rates-v-pw-1");
        var rates = new[] { new { key = "demWandfliesen", hourlyRate = 52.5m }, new { key = "frischwasser", hourlyRate = 61m } };

        // Only Planer G sets them; the planners read them; a craftsman does not.
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PutAsJsonAsync("/api/offer-rates", rates)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync("/api/offer-rates", rates)).StatusCode);
        var read = await a.GetFromJsonAsync<JsonElement>("/api/offer-rates");
        Assert.Equal(52.5m, read.EnumerateArray().First(r => r.GetProperty("key").GetString() == "demWandfliesen").GetProperty("hourlyRate").GetDecimal());
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync("/api/offer-rates")).StatusCode);

        // The protocol of a visit keeps what was filled in: the planners read it, the visitor does not.
        var siteId = await CreateSiteAsync(g, "Satz-Kunde");
        await g.PutAsJsonAsync($"/api/plan/{visitorId}/{Year}-07-16", new object[]
            { new { type = "Baustelle", siteId, activity = "Besichtigung", startTime = "10:00", endTime = "11:00" } });
        var pdf = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4 Protokoll"));
        var created = await (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/documents", new
        {
            kind = "Besichtigungsprotokoll", fileName = "p.pdf", contentBase64 = pdf, clientKey = "rates-1",
            data = """{"calc":{"demWandfliesen":{"hours":"5"}}}""",
        })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(created.GetProperty("hasData").GetBoolean());
        var id = created.GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.Forbidden, (await visitor.GetAsync($"/api/sites/documents/{id}/data")).StatusCode);
        Assert.Contains("demWandfliesen", await a.GetStringAsync($"/api/sites/documents/{id}/data"));
    }

    [Fact]
    public async Task The_overview_of_the_offers_carries_the_documents_of_the_visits_to_open_from_the_card()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var visitorId = await CreateEmployeeAsync(g, "Karte Besichtiger", "card.visitor", "card-v-pw-1");
        var visitor = await LoginAsync("card.visitor", "card-v-pw-1");
        var siteId = await CreateSiteAsync(g, "Karte-Kunde");
        await g.PutAsJsonAsync($"/api/plan/{visitorId}/{Year}-07-17", new object[]
            { new { type = "Baustelle", siteId, activity = "Besichtigung", startTime = "10:00", endTime = "11:00" } });
        var pdf = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("%PDF-1.4"));
        foreach (var (kind, key) in new[] { ("Besichtigungsprotokoll", "card-1"), ("Bestätigung Besichtigung", "card-2"), ("Rechnung", "card-3") })
            Assert.Equal(HttpStatusCode.Created, (await visitor.PostAsJsonAsync($"/api/sites/{siteId}/documents",
                new { kind, fileName = "d.pdf", contentBase64 = pdf, clientKey = key })).StatusCode);

        // The protocol and the confirmation, not other documents; who sent them.
        var offers = await g.GetFromJsonAsync<JsonElement>("/api/offers");
        var docs = offers.GetProperty("documents").EnumerateArray().Where(d => d.GetProperty("siteId").GetInt32() == siteId).ToList();
        Assert.Equal(new[] { "Besichtigungsprotokoll", "Bestätigung Besichtigung" },
            docs.Select(d => d.GetProperty("kind").GetString()!).Order().ToArray());
        Assert.All(docs, d => Assert.Equal("Karte Besichtiger", d.GetProperty("by").GetString()));
    }

    [Fact]
    public async Task A_site_a_Planer_A_sets_done_is_shown_to_Planer_G_until_he_saw_it()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Anton Planer", "report.planer.a", "report-a-pw-1", "PlanerA");
        var a = await LoginAsync("report.planer.a", "report-a-pw-1");
        var byA = await CreateSiteAsync(g, "Fertig durch A");
        var byG = await CreateSiteAsync(g, "Fertig durch G");
        foreach (var id in new[] { byA, byG })
            await g.PostAsJsonAsync($"/api/sites/{id}/status", new { status = "Bauphase" });
        await a.PostAsJsonAsync($"/api/sites/{byA}/status", new { status = "Abgeschlossen" });
        // Done by a Planer G himself: he was asked for the summary then.
        await g.PostAsJsonAsync($"/api/sites/{byG}/status", new { status = "Abgeschlossen" });

        // Only Planer G sees the list.
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/api/sites/done-reports")).StatusCode);
        var reports = await g.GetFromJsonAsync<JsonElement>("/api/sites/done-reports");
        var mine = reports.EnumerateArray().Where(r => r.GetProperty("siteId").GetInt32() is var s && (s == byA || s == byG)).ToList();
        Assert.Single(mine);
        Assert.Equal(byA, mine[0].GetProperty("siteId").GetInt32());
        Assert.Equal("Anton Planer", mine[0].GetProperty("changedBy").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await g.PostAsync($"/api/sites/{byA}/done-report/seen", null)).StatusCode);
        reports = await g.GetFromJsonAsync<JsonElement>("/api/sites/done-reports");
        Assert.DoesNotContain(reports.EnumerateArray(), r => r.GetProperty("siteId").GetInt32() == byA);
        Assert.Equal(HttpStatusCode.NotFound, (await g.PostAsync($"/api/sites/{byA}/done-report/seen", null)).StatusCode);
    }

    [Fact]
    public async Task Site_status_follows_the_job_and_every_change_is_logged()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateSiteAsync(planer, "Statusbaustelle");
        Task<HttpResponseMessage> Change(string status) =>
            planer.PostAsJsonAsync($"/api/sites/{id}/status", new { status });

        var site = await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{id}");
        Assert.Equal("Angebot", site.GetProperty("status").GetString());

        // Not two steps at once, and not back to the offer.
        Assert.Equal(HttpStatusCode.BadRequest, (await Change("Abgeschlossen")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change("Bauphase")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Change("Angebot")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change("Abgeschlossen")).StatusCode);
        // Done, but more to do after all: back to the construction phase (its activities are not doubled).
        var reopened = await (await Change("Bauphase")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Bauphase", reopened.GetProperty("status").GetString());
        var keys = reopened.GetProperty("tasks").EnumerateArray().Select(t => t.GetProperty("activity").GetString()).ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
        Assert.Equal(HttpStatusCode.OK, (await Change("Abgeschlossen")).StatusCode);
        // There is no cancelling any more.
        Assert.Equal(HttpStatusCode.BadRequest, (await Change("Storniert")).StatusCode);

        var history = await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{id}/history");
        Assert.Equal(["Angebot", "Bauphase", "Abgeschlossen", "Bauphase", "Abgeschlossen"],
            history.EnumerateArray().Select(c => c.GetProperty("to").GetString()));
        Assert.Equal(JsonValueKind.Null, history[0].GetProperty("from").ValueKind);
        Assert.Equal("Planer", history[1].GetProperty("changedBy").GetString());

        var direct = await planer.PostAsJsonAsync("/api/sites", new { client = "Direkt", nameSource = "Auftraggeber", status = "Bauphase" });
        Assert.Equal("Bauphase", (await direct.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        var closed = await planer.PostAsJsonAsync("/api/sites", new { client = "Zu", nameSource = "Auftraggeber", status = "Abgeschlossen" });
        Assert.Equal(HttpStatusCode.BadRequest, closed.StatusCode);
    }
    [Fact]
    public async Task Every_planner_sets_a_site_done_and_takes_it_back()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Planer Fertig", "planer.fertig", "planer-a-pw", "PlanerA");
        var a = await LoginAsync("planer.fertig", "planer-a-pw");
        var id = await CreateSiteAsync(a, "Fertigbaustelle");
        Task<HttpResponseMessage> Change(HttpClient who, string status) => who.PostAsJsonAsync($"/api/sites/{id}/status", new { status });

        // Planer A starts the construction phase, sets the site done and takes it back; Planer G as well.
        Assert.Equal(HttpStatusCode.OK, (await Change(a, "Bauphase")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(a, "Abgeschlossen")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(a, "Bauphase")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(g, "Abgeschlossen")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Change(g, "Bauphase")).StatusCode);
    }

    [Fact]
    public async Task A_status_brings_its_activities_as_tasks()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateSiteAsync(planer, "Aufgaben");
        string[] Activities(JsonElement site) => site.GetProperty("tasks").EnumerateArray()
            .Select(t => t.GetProperty("activity").GetString()!).ToArray();

        var offer = await planer.GetFromJsonAsync<JsonElement>($"/api/sites/{id}");
        Assert.Equal(["Anfrage", "Besichtigung", "Objektauswahl", "Angebotsuebergabe"], Activities(offer));

        var building = await (await planer.PostAsJsonAsync($"/api/sites/{id}/status", new { status = "Bauphase" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(10, Activities(building).Length);

        var changed = await (await planer.PutAsJsonAsync($"/api/sites/{id}/tasks/RenoDeco",
            new { estimatedDays = 1, notNeeded = true })).Content.ReadFromJsonAsync<JsonElement>();
        var renoDeco = changed.GetProperty("tasks").EnumerateArray().Single(t => t.GetProperty("activity").GetString() == "RenoDeco");
        Assert.True(renoDeco.GetProperty("notNeeded").GetBoolean());
        var tiles = await planer.PutAsJsonAsync($"/api/sites/{id}/tasks/Fliesen", new { estimatedDays = 0, notNeeded = false });
        Assert.Equal(HttpStatusCode.BadRequest, tiles.StatusCode);
    }
    [Fact]
    public async Task Duplicate_sites_are_merged_with_their_entries()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var employeeId = await CreateEmployeeAsync(planer, "Stammdaten Tester", null, null);
        var right = await CreateSiteAsync(planer, "Samarrai");
        var typo = await CreateSiteAsync(planer, "Sammarai", "Karower Damm");
        await planer.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-06-01",
            new object[] { new { type = "Baustelle", siteId = right } });
        await planer.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-06-02",
            new object[] { new { type = "Baustelle", siteId = typo } });

        var merged = await (await planer.PostAsJsonAsync($"/api/sites/{typo}/merge", new { targetId = right }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(right, merged.GetProperty("id").GetInt32());
        // The remaining site takes over the address it did not have.
        Assert.Equal("Karower Damm", merged.GetProperty("street").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await planer.GetAsync($"/api/sites/{typo}")).StatusCode);

        var report = await planer.GetFromJsonAsync<JsonElement>($"/api/reports/sites/{right}?year={Year}");
        Assert.Equal(2, report.GetProperty("totalDays").GetInt32());
    }
    [Fact]
    public async Task Generated_access_lets_the_employee_sign_in_and_asks_for_an_own_password()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(planer, "Jörg Müßig", null, null);

        var access = await (await planer.PostAsync($"/api/employees/{id}/access", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        var userName = access.GetProperty("userName").GetString()!;
        var initialPassword = access.GetProperty("initialPassword").GetString()!;
        Assert.Equal("joerg.muessig", userName);

        var employee = await LoginAsync(userName, initialPassword);
        var me = await employee.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.True(me.GetProperty("mustChangePassword").GetBoolean());
        Assert.True(me.GetProperty("showInPlan").GetBoolean());

        var change = await employee.PostAsJsonAsync("/api/auth/password",
            new { currentPassword = initialPassword, newPassword = "mein-eigenes-passwort" });
        Assert.Equal(HttpStatusCode.NoContent, change.StatusCode);

        me = await employee.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.False(me.GetProperty("mustChangePassword").GetBoolean());
        await LoginAsync(userName, "mein-eigenes-passwort");

        // A second employee with the same name gets a different user name.
        var secondId = await CreateEmployeeAsync(planer, "Jörg Müßig", null, null);
        var second = await (await planer.PostAsync($"/api/employees/{secondId}/access", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("joerg.muessig2", second.GetProperty("userName").GetString());
    }

    [Fact]
    public async Task Changes_are_logged_with_time_author_before_and_after()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var started = DateTime.UtcNow.AddSeconds(-1);
        var employeeId = await CreateEmployeeAsync(planer, "Log Tester", null, null);
        var siteId = await CreateSiteAsync(planer, "Familie Protokoll");
        var url = $"/api/plan/{employeeId}/{Year}-05-04";

        await planer.PutAsJsonAsync(url, new object[] { new { type = "Baustelle", siteId, note = "erst" } });
        // Saved again unchanged: no new log entry.
        await planer.PutAsJsonAsync(url, new object[] { new { type = "Baustelle", siteId, note = "erst" } });
        await planer.PutAsJsonAsync(url, new object[] { new { type = "Urlaub" } });
        await planer.PutAsJsonAsync(url, Array.Empty<object>());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WegoDbContext>();
        var plan = await db.ChangeLog
            .Where(c => c.Area == ChangeArea.Plan && c.EntityId == employeeId)
            .OrderBy(c => c.Id).ToListAsync();

        Assert.Equal(["Eingetragen", "Geändert", "Gelöscht"], plan.Select(c => c.Action));
        Assert.All(plan, c =>
        {
            Assert.Equal(new DateOnly(Year, 5, 4), c.Date);
            Assert.Equal("Planer", c.ChangedBy);
            Assert.True(c.ChangedAt >= started);
        });
        Assert.Null(plan[0].Before);
        Assert.Contains("Familie Protokoll", plan[0].After);
        Assert.Contains("Familie Protokoll", plan[1].Before);
        Assert.Contains("Urlaub", plan[1].After);
        Assert.Null(plan[2].After);

        Assert.True(await db.ChangeLog.AnyAsync(c =>
            c.Area == ChangeArea.Mitarbeiter && c.EntityId == employeeId && c.Action == "Angelegt"));
        Assert.True(await db.ChangeLog.AnyAsync(c =>
            c.Area == ChangeArea.Baustelle && c.EntityId == siteId && c.Action == "Angelegt"));
    }

    [Fact]
    public async Task Passwords_never_reach_the_change_log()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var employeeId = await CreateEmployeeAsync(planer, "Geheim Tester", "geheim.tester", "streng-geheim-123");
        await planer.PostAsync($"/api/employees/{employeeId}/access", null);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<WegoDbContext>();
        var logged = await db.ChangeLog.Where(c => c.Area == ChangeArea.Mitarbeiter && c.EntityId == employeeId)
            .ToListAsync();
        var hash = (await db.Employees.SingleAsync(e => e.Id == employeeId)).PasswordHash!;

        Assert.Equal(["Angelegt", "Passwort zurückgesetzt"], logged.OrderBy(c => c.Id).Select(c => c.Action));
        Assert.All(logged, c =>
        {
            Assert.DoesNotContain("streng-geheim-123", (c.Before ?? "") + c.After);
            Assert.DoesNotContain(hash, (c.Before ?? "") + c.After);
        });
    }

    [Fact]
    public async Task Planer_A_plans_but_sees_neither_employees_nor_administration()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Planerin A", "planerin.a", "planer-a-pw", "PlanerA");
        await CreateEmployeeAsync(g, "Handwerker H", "handwerker.h", "handwerker-pw");
        var a = await LoginAsync("planerin.a", "planer-a-pw");
        var h = await LoginAsync("handwerker.h", "handwerker-pw");

        // Planer A: plan and sites.
        var siteId = await CreateSiteAsync(a, "Familie Rechte");
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync($"/api/reports/sites/{siteId}?year={Year}")).StatusCode);
        // Not the employees, their reports and vacation, nor the administration.
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/api/employees")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync($"/api/reports/vacation?year={Year}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync($"/api/reports/employees/1?year={Year}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await a.PostAsJsonAsync("/api/activities", new { label = "Elektro", phase = "Bauphase", color = "#123456" })).StatusCode);

        // Planners without a column in the plan come along for the offer phase; craftsmen are no planners.
        var plan = await a.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        var planner = plan.GetProperty("planners").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Planer");
        Assert.True(planner.GetProperty("isPlaner").GetBoolean());
        Assert.DoesNotContain(plan.GetProperty("employees").EnumerateArray(), e => e.GetProperty("name").GetString() == "Planer");
        Assert.False(plan.GetProperty("employees").EnumerateArray()
            .Single(e => e.GetProperty("name").GetString() == "Handwerker H").GetProperty("isPlaner").GetBoolean());
        Assert.True(plan.GetProperty("employees").EnumerateArray()
            .Single(e => e.GetProperty("name").GetString() == "Handwerker H").GetProperty("isCraftsman").GetBoolean());
        Assert.False(planner.GetProperty("isCraftsman").GetBoolean());

        // The list of employees with their telephone is for everybody, the wage is not in it.
        var overview = await h.GetFromJsonAsync<JsonElement>("/api/employees/overview");
        var craftsman = overview.EnumerateArray().Single(e => e.GetProperty("name").GetString() == "Handwerker H");
        Assert.True(craftsman.TryGetProperty("phone", out _));
        Assert.False(craftsman.TryGetProperty("hourlyRate", out _));

        // Handwerker only read.
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync($"/api/plan?year={Year}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await h.PostAsJsonAsync("/api/sites", new { client = "Nein", nameSource = "Auftraggeber" })).StatusCode);

        // The last Planer G cannot give up the role.
        var me = await g.GetFromJsonAsync<JsonElement>("/api/auth/me");
        var demote = await g.PutAsJsonAsync($"/api/employees/{me.GetProperty("id").GetInt32()}", new
        {
            name = "Planer", sortOrder = 0, isActive = true, showInPlan = false, vacationDaysPerYear = 30,
            userName = WegoApiFactory.PlanerUserName, role = "PlanerA", password = (string?)null,
        });
        Assert.Equal(HttpStatusCode.BadRequest, demote.StatusCode);
    }

    [Fact]
    public async Task Planer_G_keep_the_hourly_rates_and_a_site_report_spans_all_years()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Planer Satz", "planer.satz", "planer-a-pw", "PlanerA");
        var a = await LoginAsync("planer.satz", "planer-a-pw");
        var employeeId = await CreateEmployeeAsync(g, "Maurer", null, null);

        // The usual rate is kept with the employee.
        object Maurer(decimal? hourlyRate) => new
        {
            name = "Maurer", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName = (string?)null, role = "Handwerker", password = (string?)null, hourlyRate,
        };
        var rate = await g.PutAsJsonAsync($"/api/employees/{employeeId}", Maurer(38.5m));
        Assert.Equal(HttpStatusCode.OK, rate.StatusCode);
        Assert.Equal(38.5m, (await rate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("hourlyRate").GetDecimal());
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PutAsJsonAsync($"/api/employees/{employeeId}", Maurer(-1))).StatusCode);

        // Planer A see the list of employees, but neither the wage nor the full records.
        var overview = await a.GetFromJsonAsync<JsonElement>("/api/employees/overview");
        var maurer = overview.EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == employeeId);
        Assert.False(maurer.TryGetProperty("hourlyRate", out _));
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/api/employees")).StatusCode);

        // A site can have its own rate for an employee; empty goes back to the usual one. Planer G only.
        var siteId = await CreateSiteAsync(a, "Familie Jahreswechsel");
        var own = await g.PutAsJsonAsync($"/api/sites/{siteId}/hourly-rates/{employeeId}", new { hourlyRate = 42.255m });
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var rates = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{siteId}/hourly-rates");
        Assert.Equal(42.26m, rates.EnumerateArray().Single().GetProperty("hourlyRate").GetDecimal());
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync($"/api/sites/{siteId}/hourly-rates")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await a.PutAsJsonAsync($"/api/sites/{siteId}/hourly-rates/{employeeId}", new { hourlyRate = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await g.PutAsJsonAsync($"/api/sites/{siteId}/hourly-rates/{employeeId}", new { hourlyRate = 1001 })).StatusCode);
        var cleared = await g.PutAsJsonAsync($"/api/sites/{siteId}/hourly-rates/{employeeId}", new { hourlyRate = (decimal?)null });
        Assert.Equal(0, (await cleared.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());
        Assert.Equal(38.5m, (await g.GetFromJsonAsync<JsonElement>("/api/employees")).EnumerateArray()
            .Single(e => e.GetProperty("id").GetInt32() == employeeId).GetProperty("hourlyRate").GetDecimal());

        // Without a year the report of a site covers its whole time.
        await a.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-12-30", new object[] { new { type = "Baustelle", siteId } });
        await a.PutAsJsonAsync($"/api/plan/{employeeId}/{Year + 1}-01-04", new object[] { new { type = "Baustelle", siteId } });
        var oneYear = await a.GetFromJsonAsync<JsonElement>($"/api/reports/sites/{siteId}?year={Year}");
        var whole = await a.GetFromJsonAsync<JsonElement>($"/api/reports/sites/{siteId}");
        Assert.Equal(1, oneYear.GetProperty("entries").GetArrayLength());
        Assert.Equal(2, whole.GetProperty("entries").GetArrayLength());
        Assert.Equal(0, whole.GetProperty("year").GetInt32());
    }

    [Fact]
    public async Task A_site_has_a_planner_in_charge_who_creates_it_unless_chosen()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var plannerA = await CreateEmployeeAsync(g, "Planer Zuständig", "planer.zustaendig", "planer-a-pw", "PlanerA");
        var a = await LoginAsync("planer.zustaendig", "planer-a-pw");
        var craftsman = await CreateEmployeeAsync(g, "Fliesenleger Z", null, null);

        var planners = await a.GetFromJsonAsync<JsonElement>("/api/sites/planners");
        Assert.Contains(planners.EnumerateArray(), p => p.GetProperty("id").GetInt32() == plannerA && p.GetProperty("isMe").GetBoolean());
        Assert.DoesNotContain(planners.EnumerateArray(), p => p.GetProperty("id").GetInt32() == craftsman);

        // Created without a choice: the one who creates it is in charge.
        var siteId = await CreateSiteAsync(a, "Familie Zuständig");
        var site = await a.GetFromJsonAsync<JsonElement>($"/api/sites/{siteId}");
        Assert.Equal(plannerA, site.GetProperty("responsiblePlannerId").GetInt32());

        var me = (await g.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetInt32();
        var changed = await a.PutAsJsonAsync($"/api/sites/{siteId}",
            new { client = "Familie Zuständig", nameSource = "Auftraggeber", responsiblePlannerId = me });
        Assert.Equal(me, (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("responsiblePlannerId").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync($"/api/sites/{siteId}",
            new { client = "Familie Zuständig", nameSource = "Auftraggeber", responsiblePlannerId = craftsman })).StatusCode);
    }

    [Fact]
    public async Task Planer_A_delete_a_site_and_with_entries_only_when_asked_again()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Planer Löschen", "planer.loeschen", "planer-a-pw", "PlanerA");
        var a = await LoginAsync("planer.loeschen", "planer-a-pw");
        var employeeId = await CreateEmployeeAsync(g, "Fliesenleger", null, null);

        var empty = await CreateSiteAsync(a, "Familie Leer");
        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync($"/api/sites/{empty}")).StatusCode);

        var used = await CreateSiteAsync(a, "Familie Voll");
        await a.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-08-03", new object[] { new { type = "Baustelle", siteId = used } });
        await a.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-08-04", new object[] { new { type = "Baustelle", siteId = used } });
        var asked = await a.DeleteAsync($"/api/sites/{used}");
        Assert.Equal(HttpStatusCode.Conflict, asked.StatusCode);
        Assert.Equal(2, (await asked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("entries").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await a.DeleteAsync($"/api/sites/{used}?withEntries=true")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/sites/{used}")).StatusCode);
        var plan = await a.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        Assert.DoesNotContain(plan.GetProperty("entries").EnumerateArray(), e => e.GetProperty("employeeId").GetInt32() == employeeId);
    }

    [Fact]
    public async Task Only_Planer_G_enter_or_remove_vacation_and_sick_days()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Planer Urlaub", "planer.urlaub", "planer-a-pw", "PlanerA");
        var a = await LoginAsync("planer.urlaub", "planer-a-pw");
        var employeeId = await CreateEmployeeAsync(g, "Urlauber", null, null);
        var siteId = await CreateSiteAsync(g, "Familie Ferien");
        var day = $"/api/plan/{employeeId}/{Year}-07-06";
        var vacation = new object[] { new { type = "Urlaub" } };

        // Planer A plans sites, but neither enters Urlaub nor replaces it.
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync(day, vacation)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync(day, vacation)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await a.PutAsJsonAsync(day, new object[] { new { type = "Baustelle", siteId } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.PutAsJsonAsync(day, Array.Empty<object>())).StatusCode);
        // Next to it a site is fine, the vacation stays as it is.
        Assert.Equal(HttpStatusCode.OK,
            (await a.PutAsJsonAsync(day, new object[] { new { type = "Urlaub" }, new { type = "Baustelle", siteId } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync(day, Array.Empty<object>())).StatusCode);
    }

    [Fact]
    public async Task Planer_G_enter_absences_for_a_stretch_under_Verwaltung()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        await CreateEmployeeAsync(g, "Planer Abwesend", "planer.abwesend", "planer-a-pw", "PlanerA");
        var a = await LoginAsync("planer.abwesend", "planer-a-pw");
        var id = await CreateEmployeeAsync(g, "Abwesender", null, null);
        var siteId = await CreateSiteAsync(g, "Familie Pfingsten");
        // Planned on Tuesday 4 June 2030.
        await g.PutAsJsonAsync($"/api/plan/{id}/2030-06-04", new object[] { new { type = "Baustelle", siteId } });

        // Mon 3 to Tue 11 June: the weekend and Whit Monday (10 June) are no working days.
        var vacation = new { employeeId = id, type = "Urlaub", from = "2030-06-03", to = "2030-06-11" };
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsJsonAsync("/api/absences", vacation)).StatusCode);
        // The site planned is named first.
        var conflict = await g.PostAsJsonAsync("/api/absences", vacation);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Contains("Familie Pfingsten", await conflict.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK,
            (await g.PostAsJsonAsync("/api/absences", new { employeeId = id, type = "Urlaub", from = "2030-06-03", to = "2030-06-11", force = true })).StatusCode);

        async Task<JsonElement[]> Mine() => (await g.GetFromJsonAsync<JsonElement[]>("/api/absences?year=2030"))!
            .Where(x => x.GetProperty("employeeId").GetInt32() == id).ToArray();
        var one = Assert.Single(await Mine());
        Assert.Equal(("Urlaub", "2030-06-03", "2030-06-11", 6),
            (one.GetProperty("type").GetString(), one.GetProperty("from").GetString(), one.GetProperty("to").GetString(), one.GetProperty("workDays").GetInt32()));
        // The site gave way.
        var plan = await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2030");
        Assert.DoesNotContain(plan.GetProperty("entries").EnumerateArray(), e => e.GetProperty("employeeId").GetInt32() == id
            && e.GetProperty("type").GetString() == "Baustelle");

        // Changed: sick on two days instead.
        Assert.Equal(HttpStatusCode.OK, (await g.PostAsJsonAsync("/api/absences", new
        {
            employeeId = id, type = "Krank", from = "2030-06-03", to = "2030-06-04",
            replaces = new { employeeId = id, type = "Urlaub", from = "2030-06-03", to = "2030-06-11" },
        })).StatusCode);
        var sick = Assert.Single(await Mine());
        Assert.Equal(("Krank", 2), (sick.GetProperty("type").GetString(), sick.GetProperty("workDays").GetInt32()));

        Assert.Equal(HttpStatusCode.OK, (await g.PostAsJsonAsync("/api/absences/remove",
            new { employeeId = id, type = "Krank", from = "2030-06-03", to = "2030-06-04" })).StatusCode);
        Assert.Empty(await Mine());
    }

    [Fact]
    public async Task Visits_are_planned_one_by_one_or_on_the_days_the_planners_set_aside_and_calls_not_reached_are_kept()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await g.PostAsJsonAsync("/api/employees", new
        {
            name = "Besucher Stefan", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName = "besucher.stefan", role = "Handwerker", password = "besucher-pw", additionalActivities = new[] { "Besichtigung" },
        });
        var stefan = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var other = await CreateEmployeeAsync(g, "Besucher Andere", "besucher.andere", "andere-pw");
        var s = await LoginAsync("besucher.stefan", "besucher-pw");
        var plain = await LoginAsync("besucher.andere", "andere-pw");

        // A planner of the region Karow; an unknown region is refused.
        var planner = await g.PostAsJsonAsync("/api/employees", new
        {
            name = "Planerin Karow", sortOrder = 0, isActive = true, showInPlan = false, vacationDaysPerYear = 30,
            role = "PlanerA", region = "Karow",
        });
        var plannerDto = await planner.Content.ReadFromJsonAsync<JsonElement>();
        var plannerId = plannerDto.GetProperty("id").GetInt32();
        Assert.Equal("Karow", plannerDto.GetProperty("region").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync("/api/employees", new
        {
            name = "Planer Nirgends", sortOrder = 0, isActive = true, showInPlan = false, vacationDaysPerYear = 30, role = "PlanerA", region = "Mond",
        })).StatusCode);

        var first = await CreateSiteAsync(g, "Besuch Eins", "Hauptstraße 1");
        var karow = await g.PostAsJsonAsync("/api/sites", new { client = "Besuch Zwei", street = "Hauptstraße 2", nameSource = "Auftraggeber", responsiblePlannerId = plannerId });
        var second = (await karow.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var date = DateOnly.FromDateTime(DateTime.Today).AddDays(14);
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) date = date.AddDays(1);
        var day = date.ToString("yyyy-MM-dd");

        // He knows he does visits; a craftsman without them neither sees nor plans any, nor those of another.
        Assert.True((await s.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("doesVisits").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync($"/api/visits?employeeId={other}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.GetAsync($"/api/visits?employeeId={other}")).StatusCode);

        // His own plan: the open enquiries with their place on the map and the region of their planner.
        var plan = await s.GetFromJsonAsync<JsonElement>("/api/visits");
        Assert.Equal(stefan, plan.GetProperty("employeeId").GetInt32());
        Assert.Empty(plan.GetProperty("visitors").EnumerateArray());
        Assert.Equal(new[] { "Karow", "Reinickendorf" }, plan.GetProperty("regions").EnumerateArray().Select(r => r.GetString()).ToArray());
        var enquiry = plan.GetProperty("enquiries").EnumerateArray().Single(e => e.GetProperty("siteId").GetInt32() == second);
        Assert.Equal((52.52, "Karow"), (enquiry.GetProperty("latitude").GetDouble(), enquiry.GetProperty("region").GetString()));

        // Not reached: kept with time and name, on the card of the offer phase as well.
        var called = await (await s.PostAsJsonAsync("/api/visits/not-reached", new { employeeId = stefan, siteId = first }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var call = called.GetProperty("enquiries").EnumerateArray().Single(e => e.GetProperty("siteId").GetInt32() == first).GetProperty("call");
        Assert.Equal(("Besucher Stefan", 1), (call.GetProperty("by").GetString(), call.GetProperty("count").GetInt32()));
        await s.PostAsJsonAsync("/api/visits/not-reached", new { employeeId = stefan, siteId = first });
        var offers = await g.GetFromJsonAsync<JsonElement>("/api/offers");
        Assert.Equal(2, offers.GetProperty("calls").EnumerateArray().Single(c => c.GetProperty("siteId").GetInt32() == first).GetProperty("count").GetInt32());

        // Only the planners set days aside, the whole day; he plans a customer at 16:00 on another day.
        Assert.Equal(HttpStatusCode.Forbidden, (await s.PostAsJsonAsync("/api/visits/days", new { employeeId = stefan, date = day })).StatusCode);
        var reserved = await (await g.PostAsJsonAsync("/api/visits/days", new { employeeId = stefan, date = day })).Content.ReadFromJsonAsync<JsonElement>();
        var reservedDay = Assert.Single(reserved.GetProperty("days").EnumerateArray());
        Assert.Equal((day, true), (reservedDay.GetProperty("date").GetString(), reservedDay.GetProperty("reserved").GetBoolean()));
        // The days of everybody who goes out, with who; the two branches for the map.
        Assert.Equal(stefan, reservedDay.GetProperty("employeeId").GetInt32());
        Assert.Equal(2, reserved.GetProperty("branches").GetArrayLength());
        var single = date.AddDays(1).ToString("yyyy-MM-dd");
        var one = await (await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = first, date = single, start = "16:00" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var busy = Assert.Single(one.GetProperty("busy").EnumerateArray());
        Assert.Equal(("Besichtigung Besuch Eins", "16:00:00", "17:00:00"),
            (busy.GetProperty("name").GetString(), busy.GetProperty("from").GetString(), busy.GetProperty("to").GetString()));
        Assert.DoesNotContain(one.GetProperty("enquiries").EnumerateArray(), e => e.GetProperty("siteId").GetInt32() == first);

        // The tour on the day set aside: the customer goes into it, not twice at the same time.
        var toured = await (await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = second, date = day, start = "08:15" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        // The day of the single visit is listed as well, not set aside.
        Assert.False(toured.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == single).GetProperty("reserved").GetBoolean());
        var visit = Assert.Single(toured.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == day).GetProperty("visits").EnumerateArray());
        Assert.Equal(("Besuch Zwei", "08:15:00", "09:15:00"),
            (visit.GetProperty("name").GetString(), visit.GetProperty("from").GetString(), visit.GetProperty("to").GetString()));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = first, date = day, start = "08:45" })).StatusCode);

        // A day with visits stays; once empty, he (or the planner) releases it.
        Assert.Equal(HttpStatusCode.BadRequest, (await s.PostAsJsonAsync("/api/visits/days/remove", new { employeeId = stefan, date = day })).StatusCode);
        await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = second, date = single, start = "09:00" });
        var released = await s.PostAsJsonAsync("/api/visits/days/remove", new { employeeId = stefan, date = day });
        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        Assert.DoesNotContain((await released.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("days").EnumerateArray(),
            d => d.GetProperty("date").GetString() == day);

        // The planner's page learns that Stefan changed something (a failed change counts not), and who asks.
        var changes = await g.GetFromJsonAsync<JsonElement>("/api/changes");
        Assert.Contains(changes.GetProperty("recent").EnumerateArray(), c => c.GetProperty("byId").GetInt32() == stefan);
        Assert.NotEqual(stefan, changes.GetProperty("you").GetInt32());
    }

    [Fact]
    public async Task A_visitor_moves_a_visit_to_be_agreed_later_or_takes_it_out_when_the_customer_says_no()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await g.PostAsJsonAsync("/api/employees", new
        {
            name = "Verschieber Stefan", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName = "verschieber", role = "Handwerker", password = "verschieber-pw", additionalActivities = new[] { "Besichtigung" },
        });
        var stefan = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var s = await LoginAsync("verschieber", "verschieber-pw");
        var later = await CreateSiteAsync(g, "Ruft Später", "Hauptstraße 21");
        var no = await CreateSiteAsync(g, "Sagt Ab", "Hauptstraße 22");
        var date = DateOnly.FromDateTime(DateTime.Today).AddDays(10);
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) date = date.AddDays(1);
        var day = date.ToString("yyyy-MM-dd");
        await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = later, date = day, start = "10:00" });
        await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = no, date = day, start = "14:00" });

        // Moved, the new appointment still open: out of the calendar, back on top of the list, saying so.
        var moved = await s.PostAsJsonAsync("/api/visits/postpone", new { employeeId = stefan, siteId = later });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var plan = await moved.Content.ReadFromJsonAsync<JsonElement>();
        var top = plan.GetProperty("enquiries").EnumerateArray().First();
        Assert.Equal((later, day), (top.GetProperty("siteId").GetInt32(), top.GetProperty("cancelledOn").GetString()));
        var visits = plan.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("date").GetString() == day).GetProperty("visits");
        Assert.Equal([no], visits.EnumerateArray().Select(v => v.GetProperty("siteId").GetInt32()));
        // Nothing left to move.
        Assert.Equal(HttpStatusCode.BadRequest, (await s.PostAsJsonAsync("/api/visits/postpone", new { employeeId = stefan, siteId = later })).StatusCode);

        // A new appointment: no longer in the list; moved again, the new day is said.
        var nextDay = date.AddDays(date.DayOfWeek == DayOfWeek.Friday ? 3 : 1).ToString("yyyy-MM-dd");
        var again = await (await s.PostAsJsonAsync("/api/visits", new { employeeId = stefan, siteId = later, date = nextDay, start = "11:00" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(again.GetProperty("enquiries").EnumerateArray(), e => e.GetProperty("siteId").GetInt32() == later);
        var movedAgain = await (await s.PostAsJsonAsync("/api/visits/postpone", new { employeeId = stefan, siteId = later }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(nextDay, movedAgain.GetProperty("enquiries").EnumerateArray()
            .Single(e => e.GetProperty("siteId").GetInt32() == later).GetProperty("cancelledOn").GetString());

        // The customer says no: reported for the planner, the appointment out of the calendar at once.
        var said = await s.PostAsJsonAsync("/api/visits/decline", new { employeeId = stefan, siteId = no, reason = "Kein Interesse mehr" });
        Assert.Equal(HttpStatusCode.OK, said.StatusCode);
        var afterNo = await said.Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(afterNo.GetProperty("days").EnumerateArray().SelectMany(d => d.GetProperty("visits").EnumerateArray()),
            v => v.GetProperty("siteId").GetInt32() == no);
        var waiting = afterNo.GetProperty("enquiries").EnumerateArray().Single(e => e.GetProperty("siteId").GetInt32() == no);
        Assert.Equal("Kein Interesse mehr", waiting.GetProperty("report").GetProperty("reason").GetString());
        Assert.Contains((await g.GetFromJsonAsync<JsonElement>("/api/offers")).GetProperty("reports").EnumerateArray(),
            r => r.GetProperty("siteId").GetInt32() == no);

        // Only his own visits: another visitor's he cannot move.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await s.PostAsJsonAsync("/api/visits/postpone", new { employeeId = stefan + 1000, siteId = later })).StatusCode);
    }

    [Fact]
    public async Task A_customer_says_no_at_any_step_with_the_reasons_of_that_step_and_a_visitor_only_reports_it()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await g.PostAsJsonAsync("/api/employees", new
        {
            name = "Melder Tsonyo", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName = "melder.tsonyo", role = "Handwerker", password = "melder-pw", additionalActivities = new[] { "Besichtigung" },
        });
        var tsonyo = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var t = await LoginAsync("melder.tsonyo", "melder-pw");
        var site = await CreateSiteAsync(g, "Absage Früh", "Hauptstraße 9");

        // Before the visit: the reasons of agreeing the visit, not those of the offer.
        var reasons = await g.GetFromJsonAsync<JsonElement>($"/api/offers/{site}/decline-reasons");
        Assert.Equal("Besichtigung", reasons.GetProperty("step").GetString());
        Assert.Contains("Mehrfach nicht erreicht", reasons.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(HttpStatusCode.BadRequest,
            (await t.PostAsJsonAsync("/api/visits/decline", new { employeeId = tsonyo, siteId = site, reason = "Preis zu hoch" })).StatusCode);

        // He reports it: the enquiry stays until a planner confirms; discarded, it goes on.
        var reported = await t.PostAsJsonAsync("/api/visits/decline", new { employeeId = tsonyo, siteId = site, reason = "Mehrfach nicht erreicht" });
        Assert.Equal(HttpStatusCode.OK, reported.StatusCode);
        var report = (await g.GetFromJsonAsync<JsonElement>("/api/offers")).GetProperty("reports").EnumerateArray()
            .Single(r => r.GetProperty("siteId").GetInt32() == site);
        Assert.Equal(("Mehrfach nicht erreicht", "Melder Tsonyo"), (report.GetProperty("reason").GetString(), report.GetProperty("by").GetString()));
        var discarded = await (await g.PostAsync($"/api/offers/{site}/decline-report/discard", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(discarded.GetProperty("reports").EnumerateArray(), r => r.GetProperty("siteId").GetInt32() == site);
        Assert.Contains(discarded.GetProperty("sites").EnumerateArray(), s => s.GetProperty("id").GetInt32() == site);

        // Reported again and confirmed by the planner: declined at the visit, with the reason.
        await t.PostAsJsonAsync("/api/visits/decline", new { employeeId = tsonyo, siteId = site, reason = "Kein Interesse mehr" });
        var declined = await (await g.PostAsJsonAsync($"/api/offers/{site}/decline", new { reason = "Kein Interesse mehr" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var decided = declined.GetProperty("decided").EnumerateArray().Single(d => d.GetProperty("siteId").GetInt32() == site);
        Assert.Equal(("Kein Interesse mehr", "Besichtigung"), (decided.GetProperty("declineReason").GetString(), decided.GetProperty("declineStep").GetString()));
        Assert.DoesNotContain(declined.GetProperty("reports").EnumerateArray(), r => r.GetProperty("siteId").GetInt32() == site);
    }

    [Fact]
    public async Task A_site_keeps_the_day_its_enquiry_came_in()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateSiteAsync(g, "Anfrage heute");
        var site = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{id}");
        Assert.Equal(DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd"), site.GetProperty("requestedOn").GetString());

        // Came in by telephone a few days ago: changed.
        var input = new { client = "Anfrage heute", nameSource = "Auftraggeber", requestedOn = "2026-01-05" };
        var changed = await (await g.PutAsJsonAsync($"/api/sites/{id}", input)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("2026-01-05", changed.GetProperty("requestedOn").GetString());
        // Left out: it stays.
        var kept = await (await g.PutAsJsonAsync($"/api/sites/{id}", new { client = "Anfrage heute", nameSource = "Auftraggeber" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("2026-01-05", kept.GetProperty("requestedOn").GetString());
        // Not in the future.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await g.PutAsJsonAsync($"/api/sites/{id}", input with { requestedOn = "2999-01-01" })).StatusCode);
    }

    [Fact]
    public async Task The_offer_phase_begins_with_the_enquiry()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var offer = (await g.GetFromJsonAsync<JsonElement>("/api/activities")).EnumerateArray()
            .Where(a => a.GetProperty("phase").GetString() == "Angebot")
            .OrderBy(a => a.GetProperty("sortOrder").GetInt32())
            .Select(a => a.GetProperty("key").GetString())
            .ToList();
        Assert.Equal("Anfrage", offer[0]);
        Assert.Equal("Besichtigung", offer[1]);
    }

    [Fact]
    public async Task Planer_G_keep_the_activities_and_a_deleted_one_leaves_entries_without_it()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await g.PostAsJsonAsync("/api/activities", new { label = "Elektro-Arbeiten", phase = "Bauphase", color = "#123456" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var key = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("key").GetString();
        Assert.Equal("ElektroArbeiten", key);

        // A site entering the construction phase gets it as a task; employees and entries can use it.
        var siteId = await CreateSiteAsync(g, "Familie Strom");
        var building = await (await g.PostAsJsonAsync($"/api/sites/{siteId}/status", new { status = "Bauphase" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(building.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("activity").GetString() == key);
        var employeeId = await CreateEmployeeAsync(g, "Elektriker", null, null, mainActivity: key);
        var day = $"/api/plan/{employeeId}/{Year}-06-01";
        Assert.Equal(HttpStatusCode.OK,
            (await g.PutAsJsonAsync(day, new object[] { new { type = "Baustelle", siteId, activity = key } })).StatusCode);

        // Renamed and moved to the front: the key stays.
        Assert.Equal(HttpStatusCode.OK,
            (await g.PutAsJsonAsync($"/api/activities/{key}", new { label = "Elektro", phase = "Bauphase", color = "#654321" })).StatusCode);
        var all = await g.GetFromJsonAsync<JsonElement>("/api/activities");
        var order = all.EnumerateArray().Select(a => a.GetProperty("key").GetString()!).Where(k => k != key).Prepend(key!).ToArray();
        var reordered = await (await g.PutAsJsonAsync("/api/activities/order", order)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Elektro", reordered[0].GetProperty("label").GetString());

        var usage = await g.GetFromJsonAsync<JsonElement>($"/api/activities/{key}/usage");
        Assert.Equal(1, usage.GetProperty("entries").GetInt32());
        Assert.Equal(1, usage.GetProperty("employees").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/activities/{key}")).StatusCode);
        var plan = await g.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        var entry = plan.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("employeeId").GetInt32() == employeeId);
        Assert.Equal(siteId, entry.GetProperty("siteId").GetInt32());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("activity").ValueKind);
        var employee = plan.GetProperty("employees").EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == employeeId);
        Assert.Equal(JsonValueKind.Null, employee.GetProperty("mainActivity").ValueKind);
        var site = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{siteId}");
        Assert.DoesNotContain(site.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("activity").GetString() == key);
    }

    [Fact]
    public async Task Only_planners_see_the_offer_phase()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var offerSite = await CreateSiteAsync(g, "Familie Angebot");
        var visitor = await CreateEmployeeAsync(g, "Besucherin", "besucherin", "besucherin-pw", "PlanerA");
        await CreateEmployeeAsync(g, "Bauer", "bauer", "bauer-pw", mainActivity: "Fliesen");
        await g.PutAsJsonAsync($"/api/plan/{visitor}/{Year}-07-01", new object[] { new { type = "Baustelle", siteId = offerSite, activity = "Besichtigung" } });
        await g.PutAsJsonAsync($"/api/plan/{visitor}/{Year}-07-02", new object[] { new { type = "Baustelle", activity = "Objektauswahl" } });
        await g.PutAsJsonAsync($"/api/plan/{visitor}/{Year}-07-03", new object[] { new { type = "Urlaub" } });

        async Task<JsonElement> PlanOf(string userName, string password) =>
            await (await LoginAsync(userName, password)).GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}");
        IEnumerable<int> SiteIds(JsonElement plan) => plan.GetProperty("sites").EnumerateArray().Select(s => s.GetProperty("id").GetInt32());
        IEnumerable<string> DaysOf(JsonElement plan, int employeeId) => plan.GetProperty("entries").EnumerateArray()
            .Where(e => e.GetProperty("employeeId").GetInt32() == employeeId).Select(e => e.GetProperty("date").GetString()!);

        // The menu learns it at sign-in.
        async Task<bool> SeesOffers(string userName, string password) =>
            (await (await LoginAsync(userName, password)).GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("seesOffers").GetBoolean();
        Assert.True(await SeesOffers("besucherin", "besucherin-pw"));
        Assert.False(await SeesOffers("bauer", "bauer-pw"));
        Assert.True(await SeesOffers(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword));

        var seen = await PlanOf("besucherin", "besucherin-pw");
        Assert.True(seen.GetProperty("offerPhase").GetBoolean());
        Assert.Contains(offerSite, SiteIds(seen));

        // A craftsman, whatever activity was set at him before: neither the offer site nor the visits of others, but still the vacation.
        var hidden = await PlanOf("bauer", "bauer-pw");
        Assert.False(hidden.GetProperty("offerPhase").GetBoolean());
        Assert.DoesNotContain(offerSite, SiteIds(hidden));
        Assert.Equal([$"{Year}-07-03"], DaysOf(hidden, visitor));
        var client = await LoginAsync("bauer", "bauer-pw");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/sites/{offerSite}")).StatusCode);
    }

    [Fact]
    public async Task Time_windows_of_a_day_may_overlap_the_plan_marks_them()
    {
        var planer = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var employeeId = await CreateEmployeeAsync(planer, "Overlap Tester", null, null);
        var first = await CreateSiteAsync(planer, "Familie Früh");
        var second = await CreateSiteAsync(planer, "Familie Spät");

        // E.g. an entry moved onto a day with one at that time: saved, the planner sets the times right afterwards.
        var put = await planer.PutAsJsonAsync($"/api/plan/{employeeId}/{Year}-05-05", new object[]
        {
            new { type = "Baustelle", siteId = first, startTime = "07:30:00", endTime = "12:00:00" },
            new { type = "Baustelle", siteId = second, startTime = "10:00:00", endTime = "14:00:00" },
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
    }

    [Fact]
    public async Task A_site_keeps_the_phone_number_of_the_customer()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var created = await g.PostAsJsonAsync("/api/sites",
            new { client = "Familie Anruf", clientPhone = " 030 1234567 ", clientPhone2 = " 0171 7654321 ", nameSource = "Auftraggeber" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var site = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{id}");
        Assert.Equal("030 1234567", site.GetProperty("clientPhone").GetString());
        // Many give the landline and the mobile.
        Assert.Equal("0171 7654321", site.GetProperty("clientPhone2").GetString());
        var tooLong = await g.PutAsJsonAsync($"/api/sites/{id}",
            new { client = "Familie Anruf", clientPhone = new string('1', 51), nameSource = "Auftraggeber" });
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        var secondTooLong = await g.PutAsJsonAsync($"/api/sites/{id}",
            new { client = "Familie Anruf", clientPhone2 = new string('1', 51), nameSource = "Auftraggeber" });
        Assert.Equal(HttpStatusCode.BadRequest, secondTooLong.StatusCode);
    }

    [Fact]
    public async Task An_offer_activity_can_be_planned_before_the_site_is_known()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var employeeId = await CreateEmployeeAsync(g, "Berater", null, null, mainActivity: "Besichtigung");
        var url = $"/api/plan/{employeeId}/{Year}-06-02";

        // Two visits on one day, no site yet.
        var saved = await g.PutAsJsonAsync(url, new object[]
        {
            new { type = "Baustelle", activity = "Besichtigung", startTime = "08:00:00", endTime = "09:00:00" },
            new { type = "Baustelle", activity = "Besichtigung", startTime = "10:00:00", endTime = "11:00:00" },
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(2, (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetArrayLength());

        // Neither site nor activity: time kept free ("verfügbar"), what comes is entered later.
        var free = await g.PutAsJsonAsync(url, new object[] { new { type = "Baustelle", startTime = "12:00:00", endTime = "16:00:00" } });
        Assert.Equal(HttpStatusCode.OK, free.StatusCode);
        var kept = Assert.Single((await free.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("siteId").ValueKind);
        Assert.Equal(JsonValueKind.Null, kept.GetProperty("activity").ValueKind);
    }

    [Fact]
    public async Task A_four_day_week_blocks_a_day_each_week_counts_the_weeks_without_and_four_fifths_of_the_vacation()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(g, "Vier Tage", "viertage", "viertage-pw-1");
        var a = await CreateEmployeeAsync(g, "Planer Vier", "planer.vier", "planer-vier-pw-1", role: "PlanerA");
        var profile = (await g.GetFromJsonAsync<JsonElement[]>("/api/employees"))!.Single(e => e.GetProperty("id").GetInt32() == id);
        var input = JsonSerializer.Deserialize<Dictionary<string, object?>>(profile.GetRawText())!;
        input["blockedWeekday"] = 6;
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PutAsJsonAsync($"/api/employees/{id}", input)).StatusCode);
        input["blockedWeekday"] = 5;
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync($"/api/employees/{id}", input)).StatusCode);

        var year = DateTime.Today.Year + 1;
        async Task<JsonElement> Plan(HttpClient who) => await who.GetFromJsonAsync<JsonElement>($"/api/plan?year={year}");
        List<string> Blocked(JsonElement plan) => plan.GetProperty("entries").EnumerateArray()
            .Where(e => e.GetProperty("employeeId").GetInt32() == id && e.GetProperty("type").GetString() == "Geblockt")
            .Select(e => e.GetProperty("date").GetString()!).ToList();
        int? Account(JsonElement plan) => plan.GetProperty("employees").EnumerateArray().Single(e => e.GetProperty("id").GetInt32() == id)
            .GetProperty("dayAccount") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() : null;

        // Every Friday of next year, but not Good Friday.
        var plan = await Plan(g);
        var fridays = Blocked(plan);
        Assert.All(fridays, d => Assert.Equal(DayOfWeek.Friday, DateOnly.Parse(d).DayOfWeek));
        var goodFriday = Wego.Api.Data.BerlinHolidays.EasterSunday(year).AddDays(-2).ToString("yyyy-MM-dd");
        Assert.DoesNotContain(goodFriday, fridays);
        Assert.True(fridays.Count >= 50);
        Assert.Equal(0, Account(plan));

        // Planer A moves it to the Wednesday of a week, and in another week takes it away: the account counts one.
        var friday = DateOnly.Parse(fridays[2]);
        var planner = await LoginAsync("planer.vier", "planer-vier-pw-1");
        var moved = await planner.PutAsJsonAsync("/api/plan/batch", new object[]
        {
            new { employeeId = id, date = friday.ToString("yyyy-MM-dd"), entries = Array.Empty<object>() },
            new { employeeId = id, date = friday.AddDays(-2).ToString("yyyy-MM-dd"), entries = new object[] { new { type = "Geblockt", startTime = "07:00:00", endTime = "16:00:00" } } },
        });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await moved.Content.ReadFromJsonAsync<JsonElement>())[0].GetProperty("startTime").ValueKind);
        Assert.Equal(0, Account(await Plan(g)));
        Assert.Equal(HttpStatusCode.OK, (await planner.PutAsJsonAsync($"/api/plan/{id}/{fridays[3]}", Array.Empty<object>())).StatusCode);
        Assert.Equal(1, Account(await Plan(g)));
        // Planer A does not see the account; a second day blocked in a week takes it back.
        Assert.Null(Account(await Plan(planner)));
        var second = DateOnly.Parse(fridays[4]).AddDays(-1).ToString("yyyy-MM-dd");
        await planner.PutAsJsonAsync($"/api/plan/{id}/{second}", new object[] { new { type = "Geblockt" } });
        Assert.Equal(0, Account(await Plan(g)));

        // Vacation over a week with its Friday: four days; 30 days of a five-day week are 24.
        var monday = DateOnly.Parse(fridays[6]).AddDays(-4);
        Assert.Equal(HttpStatusCode.OK, (await g.PostAsJsonAsync("/api/absences", new
        {
            employeeId = id, type = "Urlaub", from = monday.ToString("yyyy-MM-dd"), to = monday.AddDays(4).ToString("yyyy-MM-dd"),
        })).StatusCode);
        Assert.Equal(0, Account(await Plan(g)));
        var me = await LoginAsync("viertage", "viertage-pw-1");
        var vacation = await me.GetFromJsonAsync<JsonElement>($"/api/me/vacation?year={year}");
        Assert.Equal(24, vacation.GetProperty("entitlement").GetInt32());
        var halves = Wego.Api.Endpoints.MyEndpoints.HalfVacationDays(year).Count(d => d.DayOfWeek != DayOfWeek.Friday) * 0.5m;
        Assert.Equal(4m + halves, vacation.GetProperty("used").GetDecimal());
        Assert.Equal(0, vacation.GetProperty("dayAccount").GetInt32());

        // No blocked weekday any more: the days ahead are free again.
        input["blockedWeekday"] = 0;
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync($"/api/employees/{id}", input)).StatusCode);
        Assert.Empty(Blocked(await Plan(g)));
        _ = a;
    }

    private async Task<HttpClient> LoginAsync(string userName, string password)
    {
        var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new { userName, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<int> CreateSiteAsync(HttpClient planer, string client, string? street = null)
    {
        var response = await planer.PostAsJsonAsync("/api/sites", new { client, street, nameSource = "Auftraggeber" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }

    [Fact]
    public async Task A_note_in_the_field_of_an_employee_is_for_everybody_and_written_by_planners()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var reader = await CreateEmployeeAsync(g, "Notizleser", "notizleser", "notizleser-pw");
        var craftsman = await LoginAsync("notizleser", "notizleser-pw");

        Assert.Equal(HttpStatusCode.BadRequest,
            (await g.PostAsJsonAsync("/api/plan/notes", new { employeeId = reader, date = $"{Year}-05-04", title = " " })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await craftsman.PostAsJsonAsync("/api/plan/notes", new { employeeId = reader, date = $"{Year}-05-04", title = "Nein" })).StatusCode);

        var created = await g.PostAsJsonAsync("/api/plan/notes",
            new { employeeId = reader, date = $"{Year}-05-04", title = " Arzttermin ", text = "Ab 14 Uhr nicht da." });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        // Everybody sees it with the plan of the year.
        var note = Assert.Single((await craftsman.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}"))
            .GetProperty("notes").EnumerateArray(), n => n.GetProperty("id").GetInt32() == id);
        Assert.Equal(reader, note.GetProperty("employeeId").GetInt32());
        Assert.Equal("Arzttermin", note.GetProperty("title").GetString());
        Assert.Equal("Ab 14 Uhr nicht da.", note.GetProperty("text").GetString());

        // Changing keeps the note in its field.
        var changed = await g.PutAsJsonAsync($"/api/plan/notes/{id}", new { employeeId = reader, date = $"{Year}-05-05", title = "Zahnarzt", text = "" });
        var after = await changed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"{Year}-05-04", after.GetProperty("date").GetString());
        Assert.Equal("Zahnarzt", after.GetProperty("title").GetString());
        Assert.Equal(JsonValueKind.Null, after.GetProperty("text").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/plan/notes/{id}")).StatusCode);
        Assert.DoesNotContain((await g.GetFromJsonAsync<JsonElement>($"/api/plan?year={Year}")).GetProperty("notes").EnumerateArray(),
            n => n.GetProperty("id").GetInt32() == id);
    }

    [Fact]
    public async Task Everybody_sees_their_own_vacation_from_2027_on_in_stretches()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(g, "Urlauberin", "urlauberin", "urlauberin-pw");
        // Thursday and Friday, then Monday after the weekend: one stretch; a Saturday does not count. Then one day apart.
        foreach (var day in new[] { "2027-02-04", "2027-02-05", "2027-02-06", "2027-02-08", "2027-02-10" })
            await g.PutAsJsonAsync($"/api/plan/{id}/{day}", new object[] { new { type = "Urlaub" } });
        await g.PutAsJsonAsync($"/api/plan/{id}/2026-07-01", new object[] { new { type = "Urlaub" } });

        var me = await LoginAsync("urlauberin", "urlauberin-pw");
        var vacation = await me.GetFromJsonAsync<JsonElement>("/api/me/vacation?year=2027");
        Assert.True(vacation.GetProperty("counted").GetBoolean());
        // Four days, and half a day each for 24 and 31 December (both Fridays in 2027).
        Assert.Equal(5m, vacation.GetProperty("used").GetDecimal());
        var entitlement = vacation.GetProperty("entitlement").GetInt32();
        Assert.Equal(entitlement - 5m, vacation.GetProperty("remaining").GetDecimal());
        Assert.Equal([("2027-02-04", "2027-02-08", 3m), ("2027-02-10", "2027-02-10", 1m), ("2027-12-24", "2027-12-24", 0.5m), ("2027-12-31", "2027-12-31", 0.5m)],
            vacation.GetProperty("blocks").EnumerateArray().Select(b =>
                (b.GetProperty("from").GetString(), b.GetProperty("to").GetString(), b.GetProperty("days").GetDecimal())));

        // Before 2027 nothing is counted.
        var before = await me.GetFromJsonAsync<JsonElement>("/api/me/vacation?year=2026");
        Assert.False(before.GetProperty("counted").GetBoolean());
        Assert.Empty(before.GetProperty("blocks").EnumerateArray());

        // Planer G sees the vacation of everybody just as they see it themselves; nobody else does.
        var all = await g.GetFromJsonAsync<JsonElement>("/api/vacation?year=2027");
        var hers = all.EnumerateArray().Single(e => e.GetProperty("employeeId").GetInt32() == id);
        Assert.Equal("Urlauberin", hers.GetProperty("name").GetString());
        Assert.Equal(vacation.GetRawText(), hers.GetProperty("vacation").GetRawText());
        Assert.Equal(HttpStatusCode.Forbidden, (await me.GetAsync("/api/vacation?year=2027")).StatusCode);
    }

    [Fact]
    public async Task A_site_in_the_offer_phase_starts_building_when_its_planned_start_has_come()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var today = DateOnly.FromDateTime(DateTime.Today);
        async Task<int> Create(string client, DateOnly start) =>
            (await (await g.PostAsJsonAsync("/api/sites", new { client, nameSource = "Auftraggeber", plannedStart = start.ToString("yyyy-MM-dd") }))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var due = await Create("Heute los", today);
        var later = await Create("Später", today.AddDays(10));

        var site = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{due}");
        Assert.Equal("Bauphase", site.GetProperty("status").GetString());
        // With the activities of the construction phase, and a line in its history.
        Assert.Contains(site.GetProperty("tasks").EnumerateArray(), t => t.GetProperty("activity").GetString() == "Abriss");
        var history = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{due}/history");
        Assert.Equal("automatisch (Baubeginn erreicht)", history[history.GetArrayLength() - 1].GetProperty("changedBy").GetString());

        Assert.Equal("Angebot", (await g.GetFromJsonAsync<JsonElement>($"/api/sites/{later}")).GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_map_shows_the_sites_whose_address_is_found()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        async Task<int> Create(string client, string street) =>
            (await (await g.PostAsJsonAsync("/api/sites", new { client, street, postalCode = "10115", city = "Berlin-Mitte", nameSource = "Auftraggeber" }))
                .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var found = await Create("Kartenkunde", "Invalidenstraße 1");
        var nowhere = await Create("Ohne Ort", "Nirgendwo 1");

        // A few per request: asked until nothing is pending.
        JsonElement map;
        do map = await g.GetFromJsonAsync<JsonElement>("/api/sites/locations");
        while (map.GetProperty("pending").GetInt32() > 0);
        var ids = map.GetProperty("locations").EnumerateArray().Select(l => l.GetProperty("siteId").GetInt32()).ToList();
        Assert.Contains(found, ids);
        Assert.DoesNotContain(nowhere, ids);

        var one = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{found}/location");
        Assert.Equal(52.52, one.GetProperty("latitude").GetDouble());
        Assert.Equal(HttpStatusCode.NotFound, (await g.GetAsync($"/api/sites/{nowhere}/location")).StatusCode);
    }

    [Fact]
    public async Task A_company_closure_gives_every_craftsman_vacation_and_takes_it_back()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var craftsman = await CreateEmployeeAsync(g, "Ferienhandwerker", null, null);
        var site = await CreateSiteAsync(g, "Vor den Ferien");
        // Planned on the Monday of the closure: it gives way.
        await g.PutAsJsonAsync($"/api/plan/{craftsman}/2028-08-07", new object[] { new { type = "Baustelle", siteId = site } });
        await g.PostAsJsonAsync("/api/schoolholidays", new { name = "Tag der Ruhe", kind = "Feiertag", startDate = "2028-08-09", endDate = "2028-08-09" });

        // Monday 7 to Sunday 13 August 2028: five working days, one of them a public holiday.
        var created = await g.PostAsJsonAsync("/api/schoolholidays",
            new { name = "Betriebsferien", kind = "Betriebsferien", startDate = "2028-08-07", endDate = "2028-08-13" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        async Task<List<(string Date, string Type)>> DaysOf() =>
            (await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2028")).GetProperty("entries").EnumerateArray()
                .Where(e => e.GetProperty("employeeId").GetInt32() == craftsman)
                .Select(e => (e.GetProperty("date").GetString()!, e.GetProperty("type").GetString()!)).ToList();
        Assert.Equal([("2028-08-07", "Urlaub"), ("2028-08-08", "Urlaub"), ("2028-08-10", "Urlaub"), ("2028-08-11", "Urlaub")],
            await DaysOf());

        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/schoolholidays/{id}")).StatusCode);
        Assert.Empty(await DaysOf());
    }

    [Fact]
    public async Task A_deleted_employee_keeps_their_entries_and_stands_at_the_end_of_the_list()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(g, "Ausgeschieden", "ausgeschieden", "ausgeschieden-pw");
        var site = await CreateSiteAsync(g, "Alte Baustelle");
        await g.PutAsJsonAsync($"/api/plan/{id}/2029-03-05", new object[] { new { type = "Baustelle", siteId = site } });
        var gone = await LoginAsync("ausgeschieden", "ausgeschieden-pw");

        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/employees/{id}")).StatusCode);

        // The entry stays in the plan, under their name.
        var plan = await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2029");
        Assert.Contains(plan.GetProperty("entries").EnumerateArray(), e => e.GetProperty("employeeId").GetInt32() == id);
        Assert.Contains(plan.GetProperty("employees").EnumerateArray(), e => e.GetProperty("id").GetInt32() == id);
        // At the end of both lists, as deleted; without login.
        var list = (await g.GetFromJsonAsync<JsonElement>("/api/employees")).EnumerateArray().ToList();
        Assert.Equal(id, list.Last(e => e.GetProperty("isDeleted").GetBoolean()).GetProperty("id").GetInt32());
        Assert.True(list.SkipWhile(e => !e.GetProperty("isDeleted").GetBoolean()).All(e => e.GetProperty("isDeleted").GetBoolean()));
        var deleted = list.Single(e => e.GetProperty("id").GetInt32() == id);
        Assert.Equal(JsonValueKind.Null, deleted.GetProperty("userName").ValueKind);
        Assert.False(deleted.GetProperty("isActive").GetBoolean());
        var overview = (await g.GetFromJsonAsync<JsonElement>("/api/employees/overview")).EnumerateArray().ToList();
        Assert.True(overview.Single(e => e.GetProperty("id").GetInt32() == id).GetProperty("isDeleted").GetBoolean());
        // Signed out at once, and no longer to be changed.
        Assert.Equal(HttpStatusCode.Unauthorized, (await gone.GetAsync("/api/auth/me")).StatusCode);
        var change = await g.PutAsJsonAsync($"/api/employees/{id}", new
        {
            name = "Wieder da", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30, role = "Handwerker",
        });
        Assert.Equal(HttpStatusCode.BadRequest, change.StatusCode);

        // Nobody deletes themselves.
        var me = (await g.GetFromJsonAsync<JsonElement>("/api/auth/me")).GetProperty("id").GetInt32();
        Assert.Equal(HttpStatusCode.BadRequest, (await g.DeleteAsync($"/api/employees/{me}")).StatusCode);
    }

    [Fact]
    public async Task A_deleted_employee_deleted_for_good_appears_nowhere_any_more()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(g, "Ganz weg", null, null);
        var site = await CreateSiteAsync(g, "Baustelle von Ganz weg");
        await g.PutAsJsonAsync($"/api/plan/{id}/2029-04-03", new object[] { new { type = "Baustelle", siteId = site } });
        await g.PostAsJsonAsync("/api/plan/notes", new { employeeId = id, date = "2029-04-04", title = "Notiz", text = "" });

        // First deleted, then for good; not at once.
        Assert.Equal(HttpStatusCode.BadRequest, (await g.DeleteAsync($"/api/employees/{id}/permanently")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/employees/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/employees/{id}/permanently")).StatusCode);

        // In no list, not in the plan, without entries and notes; the site stays.
        bool Has(JsonElement list) => list.EnumerateArray().Any(e => e.GetProperty("id").GetInt32() == id);
        Assert.False(Has(await g.GetFromJsonAsync<JsonElement>("/api/employees")));
        Assert.False(Has(await g.GetFromJsonAsync<JsonElement>("/api/employees/overview")));
        var plan = await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2029");
        Assert.False(Has(plan.GetProperty("employees")));
        Assert.DoesNotContain(plan.GetProperty("entries").EnumerateArray(), e => e.GetProperty("employeeId").GetInt32() == id);
        Assert.DoesNotContain(plan.GetProperty("notes").EnumerateArray(), n => n.GetProperty("employeeId").GetInt32() == id);
        Assert.Equal(HttpStatusCode.OK, (await g.GetAsync($"/api/sites/{site}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await g.DeleteAsync($"/api/employees/{id}/permanently")).StatusCode);
    }

    [Fact]
    public async Task Planer_G_enters_a_date_of_birth_and_everybody_sees_the_birthday()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var id = await CreateEmployeeAsync(g, "Geburtstagskind", "geburtstagskind", "Geburtstag-2026!");
        var input = new
        {
            name = "Geburtstagskind", sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName = "geburtstagskind", role = "Handwerker", password = (string?)null, birthDate = "1974-07-05",
        };
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync($"/api/employees/{id}", input)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await g.PutAsJsonAsync($"/api/employees/{id}", input with { birthDate = "2999-01-01" })).StatusCode);

        // Planer G keeps the whole date.
        var full = (await g.GetFromJsonAsync<JsonElement>("/api/employees")).EnumerateArray()
            .Single(e => e.GetProperty("id").GetInt32() == id);
        Assert.Equal("1974-07-05", full.GetProperty("birthDate").GetString());

        // Craftsmen: no birthdays in the list of employees, day and month in the plan.
        var h = await LoginAsync("geburtstagskind", "Geburtstag-2026!");
        var listed = (await h.GetFromJsonAsync<JsonElement>("/api/employees/overview")).EnumerateArray()
            .Single(e => e.GetProperty("id").GetInt32() == id);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("birthday").ValueKind);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("birthDate").ValueKind);
        var theirs = await h.GetFromJsonAsync<JsonElement>("/api/plan?year=2027");
        // The birthdays of everybody active (planners as well) come with the plan.
        Assert.Contains(theirs.GetProperty("birthdays").EnumerateArray(),
            b => b.GetProperty("employeeId").GetInt32() == id && b.GetProperty("birthday").GetString() == "07-05");
        Assert.Equal("07-05", theirs.GetProperty("employees").EnumerateArray()
            .Single(e => e.GetProperty("id").GetInt32() == id).GetProperty("birthday").GetString());
        // Planners (A as G) see the year in the list as well.
        var planned = (await g.GetFromJsonAsync<JsonElement>("/api/employees/overview")).EnumerateArray()
            .Single(e => e.GetProperty("id").GetInt32() == id);
        Assert.Equal("1974-07-05", planned.GetProperty("birthDate").GetString());
        var plan = await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2027");
        Assert.Equal("07-05", plan.GetProperty("employees").EnumerateArray()
            .Single(e => e.GetProperty("id").GetInt32() == id).GetProperty("birthday").GetString());
    }

    [Fact]
    public async Task An_appointment_not_confirmed_yet_becomes_a_service_call_or_a_site_when_confirmed()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var craftsman = await CreateEmployeeAsync(g, "Terminhandwerker", null, null, mainActivity: "Fliesen");
        async Task<JsonElement> Tentative(string client)
        {
            var created = await g.PostAsJsonAsync("/api/sites", new { client, nameSource = "Auftraggeber", isTentative = true });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var site = await created.Content.ReadFromJsonAsync<JsonElement>();
            await g.PutAsJsonAsync($"/api/plan/{craftsman}/2029-05-08",
                new object[] { new { type = "Baustelle", siteId = site.GetProperty("id").GetInt32() } });
            return site;
        }

        var winter = await Tentative("Winter");
        Assert.Equal("? Winter", winter.GetProperty("name").GetString());
        Assert.True(winter.GetProperty("isTentative").GetBoolean());
        Assert.Equal("Angebot", winter.GetProperty("status").GetString());

        // Confirmed as a service call: "SE:", in the Bauphase from its day, the day with the activity of the craftsman.
        var id = winter.GetProperty("id").GetInt32();
        var service = await (await g.PostAsJsonAsync($"/api/sites/{id}/confirm", new { asService = true }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("SE: Winter", service.GetProperty("name").GetString());
        Assert.False(service.GetProperty("isTentative").GetBoolean());
        Assert.True(service.GetProperty("isService").GetBoolean());
        Assert.Equal("Bauphase", service.GetProperty("status").GetString());
        Assert.Equal("2029-05-08", service.GetProperty("plannedStart").GetString());
        var plan = await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2029");
        Assert.Equal("Fliesen", plan.GetProperty("entries").EnumerateArray()
            .Single(e => e.GetProperty("siteId").GetInt32() == id).GetProperty("activity").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/sites/{id}/confirm", new { asService = false })).StatusCode);

        // Confirmed as a site: its plain name.
        var sommer = (await Tentative("Sommer")).GetProperty("id").GetInt32();
        var site = await (await g.PostAsJsonAsync($"/api/sites/{sommer}/confirm", new { asService = false }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Sommer", site.GetProperty("name").GetString());
        Assert.False(site.GetProperty("isService").GetBoolean());

        // Deleted from the plan before it was confirmed: gone from the sites as well.
        var herbst = (await Tentative("Herbst")).GetProperty("id").GetInt32();
        await g.PutAsJsonAsync($"/api/plan/{craftsman}/2029-05-08", Array.Empty<object>());
        Assert.Equal(HttpStatusCode.NotFound, (await g.GetAsync($"/api/sites/{herbst}")).StatusCode);
        // A confirmed one stays when its day is emptied.
        Assert.Equal(HttpStatusCode.OK, (await g.GetAsync($"/api/sites/{sommer}")).StatusCode);
    }

    [Fact]
    public async Task A_company_closure_can_be_changed_and_its_vacation_moves_along()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var craftsman = await CreateEmployeeAsync(g, "Verschiebehandwerker", null, null);
        var site = await CreateSiteAsync(g, "Nach der Pause");
        // Monday 4 to Wednesday 6 September 2028; Friday 8 is planned.
        var created = await g.PostAsJsonAsync("/api/schoolholidays",
            new { name = "Pause", kind = "Betriebsferien", startDate = "2028-09-04", endDate = "2028-09-06" });
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        await g.PutAsJsonAsync($"/api/plan/{craftsman}/2028-09-08", new object[] { new { type = "Baustelle", siteId = site } });

        async Task<List<(string Date, string Type)>> DaysOf() =>
            (await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2028")).GetProperty("entries").EnumerateArray()
                .Where(e => e.GetProperty("employeeId").GetInt32() == craftsman)
                .Select(e => (e.GetProperty("date").GetString()!, e.GetProperty("type").GetString()!)).ToList();

        // Moved to Wednesday 6 to Friday 8: the vacation leaves Monday and Tuesday and takes the planned Friday.
        var changed = await g.PutAsJsonAsync($"/api/schoolholidays/{id}",
            new { name = "Spätsommerpause", kind = "Betriebsferien", startDate = "2028-09-06", endDate = "2028-09-08" });
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("Spätsommerpause", (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("name").GetString());
        Assert.Equal([("2028-09-06", "Urlaub"), ("2028-09-07", "Urlaub"), ("2028-09-08", "Urlaub")], await DaysOf());

        // Wrong days are refused and change nothing.
        var wrong = await g.PutAsJsonAsync($"/api/schoolholidays/{id}",
            new { name = "Pause", kind = "Betriebsferien", startDate = "2028-09-08", endDate = "2028-09-01" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal(3, (await DaysOf()).Count);

        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/schoolholidays/{id}")).StatusCode);
        Assert.Empty(await DaysOf());
    }

    [Fact]
    public async Task A_craftsman_added_later_gets_the_company_closure_once_and_it_counts_as_vacation()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        // Monday 1 to Friday 5 July 2030, entered before the craftsman came.
        var created = await g.PostAsJsonAsync("/api/schoolholidays",
            new { name = "Sommerpause", kind = "Betriebsferien", startDate = "2030-07-01", endDate = "2030-07-05" });
        var closure = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var late = await CreateEmployeeAsync(g, "Spaeter Handwerker", "spaeter", "spaeter-pw");

        async Task<List<string>> VacationOf() =>
            (await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2030")).GetProperty("entries").EnumerateArray()
                .Where(e => e.GetProperty("employeeId").GetInt32() == late && e.GetProperty("type").GetString() == "Urlaub")
                .Select(e => e.GetProperty("date").GetString()!).ToList();
        Assert.Equal(["2030-07-01", "2030-07-02", "2030-07-03", "2030-07-04", "2030-07-05"], await VacationOf());

        // A planner takes a day back: it does not come again.
        await g.PutAsJsonAsync($"/api/plan/{late}/2030-07-03", Array.Empty<object>());
        Assert.Equal(["2030-07-01", "2030-07-02", "2030-07-04", "2030-07-05"], await VacationOf());

        // Four days of the closure, and half a day each for 24 and 31 December 2030 (Tuesdays).
        var me = await LoginAsync("spaeter", "spaeter-pw");
        var vacation = await me.GetFromJsonAsync<JsonElement>("/api/me/vacation?year=2030");
        Assert.Equal(5m, vacation.GetProperty("used").GetDecimal());
        Assert.Equal(vacation.GetProperty("entitlement").GetInt32() - 5m, vacation.GetProperty("remaining").GetDecimal());

        Assert.Equal(HttpStatusCode.NoContent, (await g.DeleteAsync($"/api/schoolholidays/{closure}")).StatusCode);
        Assert.Empty(await VacationOf());
    }

    [Fact]
    public async Task Public_holidays_are_no_vacation_even_when_not_loaded()
    {
        Assert.Equal(new DateOnly(2027, 3, 28), Wego.Api.Data.BerlinHolidays.EasterSunday(2027));
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);

        // A Feiertag is one day: a closure entered as Feiertag by mistake is refused.
        var wrong = await g.PostAsJsonAsync("/api/schoolholidays",
            new { name = "Betriebsferien", kind = "Feiertag", startDate = "2031-12-22", endDate = "2032-01-02" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);

        // No holidays loaded for 2031/32: 25 and 26 December and 1 January are free all the same.
        var created = await g.PostAsJsonAsync("/api/schoolholidays",
            new { name = "Winterpause", kind = "Betriebsferien", startDate = "2031-12-22", endDate = "2032-01-02" });
        var closure = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
        var id = await CreateEmployeeAsync(g, "Feiertagsprüfer", "feiertag", "feiertag-pw");
        var dates = new List<string>();
        foreach (var year in new[] { 2031, 2032 })
            dates.AddRange((await g.GetFromJsonAsync<JsonElement>($"/api/plan?year={year}")).GetProperty("entries").EnumerateArray()
                .Where(e => e.GetProperty("employeeId").GetInt32() == id).Select(e => e.GetProperty("date").GetString()!));
        Assert.Equal(["2031-12-22", "2031-12-23", "2031-12-24", "2031-12-29", "2031-12-30", "2031-12-31", "2032-01-02"], dates);

        // Vacation entered on Neujahr anyway does not count: 2 January, and the halves of 24 and 31 December 2032.
        await g.PutAsJsonAsync($"/api/plan/{id}/2032-01-01", new object[] { new { type = "Urlaub" } });
        var me = await LoginAsync("feiertag", "feiertag-pw");
        var vacation = await me.GetFromJsonAsync<JsonElement>("/api/me/vacation?year=2032");
        Assert.Equal(2m, vacation.GetProperty("used").GetDecimal());
        // Nor does the plan show it as Urlaub.
        Assert.DoesNotContain((await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2032")).GetProperty("entries").EnumerateArray(),
            e => e.GetProperty("employeeId").GetInt32() == id && e.GetProperty("date").GetString() == "2032-01-01");

        // The plan shows them as Feiertage, too.
        var holidays = (await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2032")).GetProperty("schoolHolidays").EnumerateArray()
            .Where(h => h.GetProperty("kind").GetString() == "Feiertag").Select(h => (h.GetProperty("startDate").GetString(), h.GetProperty("name").GetString())).ToList();
        Assert.Contains(("2032-01-01", "Neujahr"), holidays);
        Assert.Contains(("2032-03-26", "Karfreitag"), holidays);

        await g.DeleteAsync($"/api/schoolholidays/{closure}");
    }

    private static async Task<HttpResponseMessage> PlanStepAsync(HttpClient planer, int siteId, string activity, int employeeId,
        string date, string start = "09:00", string end = "10:00") =>
        await planer.PostAsJsonAsync($"/api/offers/{siteId}/steps",
            new { activity, employeeIds = new[] { employeeId }, date, startTime = start, endTime = end });

    private static List<JsonElement> StepsOf(JsonElement offers, int siteId) =>
        offers.GetProperty("steps").EnumerateArray().Where(s => s.GetProperty("siteId").GetInt32() == siteId).ToList();

    [Fact]
    public async Task An_enquiry_keeps_what_the_customer_would_like_done()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var response = await g.PostAsJsonAsync("/api/sites", new
        {
            client = "Umfang Kunde", nameSource = "Auftraggeber", scope = new[] { "Sonstiges", "Gäste-WC" }, salutation = "Frau",
        });
        var site = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Frau", site.GetProperty("salutation").GetString());
        // In the order of the list.
        Assert.Equal(new[] { "Gäste-WC", "Sonstiges" }, site.GetProperty("scope").EnumerateArray().Select(x => x.GetString()!).ToArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync("/api/sites", new
        {
            client = "Umfang falsch", nameSource = "Auftraggeber", scope = new[] { "Swimmingpool" },
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync("/api/sites", new
        {
            client = "Anrede falsch", nameSource = "Auftraggeber", salutation = "Majestät",
        })).StatusCode);
        // A company as customer: "Firma".
        var company = await (await g.PostAsJsonAsync("/api/sites", new
        {
            client = "Bau GmbH", nameSource = "Auftraggeber", salutation = "Firma",
        })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Firma", company.GetProperty("salutation").GetString());

        // Told of the costs of the visit: agreed; left out when changed, it stays; "Offen" again takes it back.
        Assert.True(company.GetProperty("visitFeeConsent").ValueKind == JsonValueKind.Null);
        var companyId = company.GetProperty("id").GetInt32();
        object Input(string? fee) => new { client = "Bau GmbH", nameSource = "Auftraggeber", salutation = "Firma", visitFeeConsent = fee };
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync($"/api/sites/{companyId}", Input("Zugestimmt"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync($"/api/sites/{companyId}", Input(null))).StatusCode);
        Assert.Equal("Zugestimmt", (await g.GetFromJsonAsync<JsonElement>($"/api/sites/{companyId}")).GetProperty("visitFeeConsent").GetString());
        Assert.Equal(HttpStatusCode.OK, (await g.PutAsJsonAsync($"/api/sites/{companyId}", Input("Offen"))).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await g.GetFromJsonAsync<JsonElement>($"/api/sites/{companyId}")).GetProperty("visitFeeConsent").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PutAsJsonAsync($"/api/sites/{companyId}", Input("Vielleicht"))).StatusCode);
    }

    [Fact]
    public async Task The_steps_of_an_offer_come_in_their_order_each_once()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var planner = await CreateEmployeeAsync(g, "Schritt Planer", null, null, "PlanerA");
        var craftsman = await CreateEmployeeAsync(g, "Schritt Handwerker", null, null);
        var site = await CreateSiteAsync(g, "Schritt Kunde");

        // Objektauswahl before the Besichtigung: no.
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanStepAsync(g, site, "Objektauswahl", planner, "2030-03-05")).StatusCode);
        // A craftsman without Besichtigungen: no.
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanStepAsync(g, site, "Besichtigung", craftsman, "2030-03-04")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, site, "Besichtigung", planner, "2030-03-04")).StatusCode);
        // Planned again, it moves: still one.
        var moved = await (await PlanStepAsync(g, site, "Besichtigung", planner, "2030-03-06", "11:00", "12:00"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var steps = StepsOf(moved, site);
        Assert.Single(steps);
        Assert.Equal("2030-03-06", steps[0].GetProperty("date").GetString());

        // Not before the Besichtigung; after it, yes.
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanStepAsync(g, site, "Objektauswahl", planner, "2030-03-05")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, site, "Objektauswahl", planner, "2030-03-10")).StatusCode);
        // The Besichtigung cannot move behind the Objektauswahl.
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanStepAsync(g, site, "Besichtigung", planner, "2030-03-11")).StatusCode);
        // Nor behind it on the same day (the Objektauswahl 09:00–10:00), nor into it.
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanStepAsync(g, site, "Besichtigung", planner, "2030-03-10", "10:30", "11:30")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PlanStepAsync(g, site, "Besichtigung", planner, "2030-03-10", "08:30", "09:30")).StatusCode);
        // Not over another appointment of the same employee.
        var other = await CreateSiteAsync(g, "Schritt Anderer");
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PlanStepAsync(g, other, "Besichtigung", planner, "2030-03-10", "09:30", "10:30")).StatusCode);

        // A second Objektauswahl when one is not enough; a second Besichtigung no (it moves).
        Task<HttpResponseMessage> Another(string activity, string date, string? from = null) =>
            g.PostAsJsonAsync($"/api/offers/{site}/steps", new
            {
                activity, employeeIds = new[] { planner }, date, startTime = "14:00", endTime = "15:00",
                another = from is null, from,
            });
        Assert.Equal(HttpStatusCode.BadRequest, (await Another("Besichtigung", "2030-03-07")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Another("Objektauswahl", "2030-03-17")).StatusCode);
        // Moving one of them moves that one only.
        var two = await (await Another("Objektauswahl", "2030-03-18", from: "2030-03-17")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "2030-03-06", "2030-03-10", "2030-03-18" },
            StepsOf(two, site).Select(s => s.GetProperty("date").GetString()!).ToArray());

        // In the plan the same order: no Objektauswahl before the Besichtigung (06.03.), after it yes.
        Task<HttpResponseMessage> InPlan(string date) => g.PutAsJsonAsync($"/api/plan/{planner}/{date}", new[]
        {
            new { type = "Baustelle", siteId = (int?)site, activity = "Objektauswahl", startTime = "09:00", endTime = "10:00", note = (string?)null, noteImportant = false },
        });
        var early = await InPlan("2030-03-04");
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.Contains("Besichtigung", await early.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await InPlan("2030-03-25")).StatusCode);
        // Not without the step before it: no Angebotsübergabe on a site without Objektauswahl.
        var bare = await CreateSiteAsync(g, "Schritt Ohne");
        await PlanStepAsync(g, bare, "Besichtigung", planner, "2030-04-01");
        var skipped = await g.PutAsJsonAsync($"/api/plan/{planner}/2030-04-08", new[]
        {
            new { type = "Baustelle", siteId = (int?)bare, activity = "Angebotsuebergabe", startTime = "09:00", endTime = "10:00", note = (string?)null, noteImportant = false },
        });
        Assert.Equal(HttpStatusCode.BadRequest, skipped.StatusCode);
        Assert.Contains("Objektauswahl", await skipped.Content.ReadAsStringAsync());
        // The Besichtigung of the first site goes only after its Objektauswahl.
        var gone = await g.PutAsJsonAsync($"/api/plan/{planner}/2030-03-06", Array.Empty<object>());
        Assert.Equal(HttpStatusCode.BadRequest, gone.StatusCode);
        Assert.Contains("erst", await gone.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_customer_says_no_with_a_reason_or_yes_with_the_start()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var planner = await CreateEmployeeAsync(g, "Entscheid Planer", null, null, "PlanerA");
        await CreateEmployeeAsync(g, "Entscheid Leser", "entscheid.leser", "entscheid-pw");
        var craftsman = await LoginAsync("entscheid.leser", "entscheid-pw");

        var no = await CreateSiteAsync(g, "Sagt Nein");
        await PlanStepAsync(g, no, "Besichtigung", planner, "2030-04-02");
        // "Sonstiges" needs a few words; an unknown reason is none.
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{no}/decline", new { reason = "Sonstiges" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{no}/decline", new { reason = "Wetter" })).StatusCode);
        // The visit still ahead: the reasons of the visit, not those of the offer.
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{no}/decline", new { reason = "Preis zu hoch" })).StatusCode);
        var declined = await (await g.PostAsJsonAsync($"/api/offers/{no}/decline", new { reason = "Kein Interesse mehr" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        // Out of the offers, among the decided; the appointment ahead is gone; craftsmen do not see it.
        Assert.DoesNotContain(declined.GetProperty("sites").EnumerateArray(), s => s.GetProperty("id").GetInt32() == no);
        var decided = declined.GetProperty("decided").EnumerateArray().Single(d => d.GetProperty("siteId").GetInt32() == no);
        Assert.Equal("Abgelehnt", decided.GetProperty("status").GetString());
        Assert.Equal(("Kein Interesse mehr", "Besichtigung"), (decided.GetProperty("declineReason").GetString(), decided.GetProperty("declineStep").GetString()));
        var plan = await g.GetFromJsonAsync<JsonElement>("/api/plan?year=2030");
        Assert.DoesNotContain(plan.GetProperty("entries").EnumerateArray(), e => e.TryGetProperty("siteId", out var s) && s.ValueKind == JsonValueKind.Number && s.GetInt32() == no);
        Assert.Equal(HttpStatusCode.NotFound, (await craftsman.GetAsync($"/api/sites/{no}")).StatusCode);

        var yes = await CreateSiteAsync(g, "Sagt Ja");
        var accepted = await (await g.PostAsJsonAsync($"/api/offers/{yes}/accept", new { plannedStart = "2030-05-04" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(accepted.GetProperty("decided").EnumerateArray(),
            d => d.GetProperty("siteId").GetInt32() == yes && d.GetProperty("status").GetString() == "Bauphase");
        var site = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{yes}");
        Assert.Equal("Bauphase", site.GetProperty("status").GetString());
        Assert.Equal("2030-05-04", site.GetProperty("plannedStart").GetString());
        Assert.NotEmpty(site.GetProperty("tasks").EnumerateArray());
        // Decided once: not again.
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{yes}/decline", new { reason = "Preis zu hoch" })).StatusCode);
    }

    [Fact]
    public async Task A_customer_says_yes_without_a_start_and_waits_in_the_list_until_it_is_fixed()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var site = await CreateSiteAsync(g, "Termin Offen");
        static JsonElement? Waiting(JsonElement offers, int id) => offers.GetProperty("unscheduled").EnumerateArray()
            .Where(u => u.GetProperty("site").GetProperty("id").GetInt32() == id).Select(u => (JsonElement?)u).SingleOrDefault();

        // Still an offer: no start to fix.
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{site}/start", new { plannedStart = "2030-05-04" })).StatusCode);

        var yes = await g.PostAsJsonAsync($"/api/offers/{site}/accept", new { plannedStart = (string?)null, note = "ab März" });
        Assert.Equal(HttpStatusCode.OK, yes.StatusCode);
        var offers = await yes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(offers.GetProperty("sites").EnumerateArray(), s => s.GetProperty("id").GetInt32() == site);
        var waiting = Waiting(offers, site);
        Assert.NotNull(waiting);
        Assert.Equal("ab März", waiting.Value.GetProperty("note").GetString());
        Assert.Equal("Bauphase", waiting.Value.GetProperty("site").GetProperty("status").GetString());

        var fixedStart = await g.PostAsJsonAsync($"/api/offers/{site}/start", new { plannedStart = "2030-05-04" });
        Assert.Equal(HttpStatusCode.OK, fixedStart.StatusCode);
        Assert.Null(Waiting(await fixedStart.Content.ReadFromJsonAsync<JsonElement>(), site));
        Assert.Equal("2030-05-04", (await g.GetFromJsonAsync<JsonElement>($"/api/sites/{site}")).GetProperty("plannedStart").GetString());
        // Fixed once: changed from then on at the site.
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{site}/start", new { plannedStart = "2030-06-04" })).StatusCode);
    }

    [Fact]
    public async Task A_visit_done_waits_for_its_invoice_unless_the_customer_ordered()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var visitor = await CreateEmployeeAsync(g, "Rechnung Besichtiger", null, null, "PlanerA");
        var today = DateOnly.FromDateTime(DateTime.Today);
        string Day(int days) => today.AddDays(days).ToString("yyyy-MM-dd");
        var done = await CreateSiteAsync(g, "Rechnung Erledigt");
        var ahead = await CreateSiteAsync(g, "Rechnung Später");
        var old = await CreateSiteAsync(g, "Rechnung Alt");
        var ordered = await CreateSiteAsync(g, "Rechnung Auftrag");
        var declined = await CreateSiteAsync(g, "Rechnung Absage");
        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, done, "Besichtigung", visitor, Day(-1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, ahead, "Besichtigung", visitor, Day(1))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, old, "Besichtigung", visitor, "2026-11-20")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, ordered, "Besichtigung", visitor, Day(-2))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PlanStepAsync(g, declined, "Besichtigung", visitor, Day(-3))).StatusCode);

        static JsonElement? Of(JsonElement offers, int id) => offers.GetProperty("visitInvoices").EnumerateArray()
            .Where(v => v.GetProperty("site").GetProperty("id").GetInt32() == id).Select(v => (JsonElement?)v).SingleOrDefault();
        static bool Open(JsonElement offers, int id) => Of(offers, id) is { } v && v.GetProperty("doneAt").ValueKind == JsonValueKind.Null;

        var offers = await g.GetFromJsonAsync<JsonElement>("/api/offers");
        Assert.True(Open(offers, done));
        Assert.Equal(Day(-1), Of(offers, done)!.Value.GetProperty("visitDate").GetString());
        Assert.Equal(["Rechnung Besichtiger"], Of(offers, done)!.Value.GetProperty("visitors").EnumerateArray().Select(v => v.GetString()!).ToArray());
        // Not before it took place, nor from before the list began.
        Assert.Null(Of(offers, ahead));
        Assert.Null(Of(offers, old));
        // The oldest first.
        var order = offers.GetProperty("visitInvoices").EnumerateArray().Select(v => v.GetProperty("site").GetProperty("id").GetInt32())
            .Where(id => id == done || id == ordered || id == declined).ToArray();
        Assert.Equal([declined, ordered, done], order);

        // Ordered: no invoice. Declined: the visit is invoiced all the same.
        Assert.Equal(HttpStatusCode.OK, (await g.PostAsJsonAsync($"/api/offers/{ordered}/accept", new { plannedStart = (string?)null })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await g.PostAsJsonAsync($"/api/offers/{declined}/decline", new { reason = "Anderer Anbieter beauftragt", note = (string?)null })).StatusCode);
        offers = await g.GetFromJsonAsync<JsonElement>("/api/offers");
        Assert.Null(Of(offers, ordered));
        Assert.True(Open(offers, declined));

        // Written: out of the list (kept for the card of the enquiry, with who), and back when it was a mistake.
        var written = await (await g.PostAsJsonAsync($"/api/offers/{done}/visit-invoice", new { done = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(Open(written, done));
        Assert.False(string.IsNullOrEmpty(Of(written, done)!.Value.GetProperty("doneBy").GetString()));
        var again = await (await g.PostAsJsonAsync($"/api/offers/{done}/visit-invoice", new { done = false })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(Open(again, done));
        // A declined one written leaves the list altogether.
        var gone = await (await g.PostAsJsonAsync($"/api/offers/{declined}/visit-invoice", new { done = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Null(Of(gone, declined));
    }

    [Fact]
    public async Task A_customer_who_said_no_is_taken_up_again_where_he_left_off()
    {
        var g = await LoginAsync(WegoApiFactory.PlanerUserName, WegoApiFactory.PlanerPassword);
        var planner = await CreateEmployeeAsync(g, "Zurück Planer", null, null, "PlanerA");
        var site = await CreateSiteAsync(g, "Kommt Zurück");
        // The visit was (in the past), the Objektauswahl still ahead when he said no.
        var visited = DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd");
        await PlanStepAsync(g, site, "Besichtigung", planner, visited);
        await PlanStepAsync(g, site, "Objektauswahl", planner, DateTime.Today.AddDays(10).ToString("yyyy-MM-dd"));
        var reasons = await g.GetFromJsonAsync<JsonElement>($"/api/offers/{site}/decline-reasons");
        var reason = reasons.GetProperty("reasons").EnumerateArray().First(r => r.GetString() != "Sonstiges").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await g.PostAsJsonAsync($"/api/offers/{site}/decline", new { reason, note = "erst mal nicht" })).StatusCode);

        // Only a declined site comes back; once back, not again.
        var other = await CreateSiteAsync(g, "Nie Abgesagt");
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{other}/reopen", new { note = (string?)null })).StatusCode);
        var back = await g.PostAsJsonAsync($"/api/offers/{site}/reopen", new { note = "hat sich nach dem Urlaub gemeldet" });
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await g.PostAsJsonAsync($"/api/offers/{site}/reopen", new { note = (string?)null })).StatusCode);

        // In the offers again with the visit done (the Objektauswahl taken out with the no is to plan anew), no longer
        // among the declined.
        var offers = await back.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(offers.GetProperty("sites").EnumerateArray(), s => s.GetProperty("id").GetInt32() == site);
        Assert.Equal(new[] { "Besichtigung" }, StepsOf(offers, site).Select(s => s.GetProperty("activity").GetString()!).ToArray());
        Assert.DoesNotContain(offers.GetProperty("decided").EnumerateArray(), d => d.GetProperty("siteId").GetInt32() == site);
        var now = await g.GetFromJsonAsync<JsonElement>($"/api/sites/{site}");
        Assert.Equal("Angebot", now.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, now.GetProperty("declineReason").ValueKind);

        // The history keeps the no with its reason, and who took him up again with the note.
        var history = (await g.GetFromJsonAsync<JsonElement>($"/api/sites/{site}/history")).EnumerateArray().ToList();
        var no = history.Single(h => h.GetProperty("to").GetString() == "Abgelehnt");
        Assert.Equal($"{reason} – erst mal nicht", no.GetProperty("note").GetString());
        var again = history.Last();
        Assert.Equal(("Abgelehnt", "Angebot"), (again.GetProperty("from").GetString(), again.GetProperty("to").GetString()));
        Assert.Equal("hat sich nach dem Urlaub gemeldet", again.GetProperty("note").GetString());
    }

    private static async Task<int> CreateEmployeeAsync(HttpClient planer, string name, string? userName,
        string? password, string role = "Handwerker", string? mainActivity = null)
    {
        var response = await planer.PostAsJsonAsync("/api/employees", new
        {
            name, sortOrder = 0, isActive = true, showInPlan = true, vacationDaysPerYear = 30,
            userName, role, password, mainActivity,
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();
    }
}
