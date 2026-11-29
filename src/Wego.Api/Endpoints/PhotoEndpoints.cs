using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Wego.Api.Data;

namespace Wego.Api.Endpoints;

/// <summary>
/// The photos of a service call: added by a planner (when entering the call or later) or by a craftsman with the
/// call in his plan (e.g. of the damage, or after the work), seen by both. Only service calls have photos.
/// </summary>
public static class PhotoEndpoints
{
    public record PhotoInput(string ContentBase64, string ContentType, string ClientKey, string? Caption = null);
    public record CaptionInput(string? Caption);
    public record PhotoDto(int Id, int SiteId, string Caption, DateTime CreatedAt, string? CreatedBy, bool MayChange);

    /// <summary>The browser makes a photo smaller before sending it; this is far above that.</summary>
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxPhotosPerSite = 40;
    private const int MaxCaption = 200;

    private static bool IsPlanner(ClaimsPrincipal user) => Roles.CanPlan(user.FindFirstValue(ClaimTypes.Role) ?? "");

    /// <summary>The planners, and a craftsman with the service call in his plan.</summary>
    private static async Task<bool> MayUseAsync(ClaimsPrincipal user, int siteId, WegoDbContext db)
    {
        if (IsPlanner(user)) return true;
        var me = user.EmployeeId();
        return await db.PlanEntries.AnyAsync(e => e.EmployeeId == me && e.SiteId == siteId);
    }

    /// <summary>A planner changes or deletes any photo, a craftsman his own.</summary>
    private static bool MayChange(ClaimsPrincipal user, SitePhoto photo) =>
        IsPlanner(user) || (photo.CreatedById is { } by && by == user.EmployeeId());

    private static PhotoDto ToDto(SitePhoto p, ClaimsPrincipal user) =>
        new(p.Id, p.SiteId, p.Caption, p.CreatedAt, p.CreatedBy, MayChange(user, p));

    /// <summary>The type the bytes say, not the one the browser claims: JPEG, PNG or WebP.</summary>
    private static string? ImageType(byte[] b) =>
        b.Length > 12 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : b.Length > 12 && b[0] == 0x89 && b[1] == 'P' && b[2] == 'N' && b[3] == 'G' ? "image/png"
        : b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P' ? "image/webp"
        : null;

    private static string Clean(string? caption)
    {
        var text = (caption ?? "").Trim();
        return text.Length > MaxCaption ? text[..MaxCaption] : text;
    }

    public static void MapPhotoEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/sites");

        group.MapGet("/{id:int}/photos", async (int id, ClaimsPrincipal user, WegoDbContext db) =>
        {
            if (!await MayUseAsync(user, id, db)) return Results.Forbid();
            var photos = await db.SitePhotos.AsNoTracking().Where(p => p.SiteId == id).OrderBy(p => p.CreatedAt).ThenBy(p => p.Id)
                .Select(p => new { p.Id, p.SiteId, p.Caption, p.CreatedAt, p.CreatedBy, p.CreatedById }).ToListAsync();
            var me = user.EmployeeId();
            var planner = IsPlanner(user);
            return Results.Ok(photos.Select(p =>
                new PhotoDto(p.Id, p.SiteId, p.Caption, p.CreatedAt, p.CreatedBy, planner || p.CreatedById == me)));
        });

        group.MapPost("/{id:int}/photos", async (int id, PhotoInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var site = await db.Sites.FindAsync(id);
            if (site is null) return Results.NotFound();
            if (!await MayUseAsync(user, id, db)) return Results.Forbid();
            if (!site.IsService) return ApiErrors.BadRequest("Bilder gibt es nur bei Serviceaufträgen.");
            if (string.IsNullOrWhiteSpace(input.ClientKey) || input.ClientKey.Length > 100)
                return ApiErrors.BadRequest("Der Schlüssel des Bildes fehlt.");

            // Sent once more (the answer got lost): the one kept already.
            var known = await db.SitePhotos.AsNoTracking().FirstOrDefaultAsync(p => p.SiteId == id && p.ClientKey == input.ClientKey);
            if (known is not null) return Results.Ok(ToDto(known, user));

            byte[] content;
            try { content = Convert.FromBase64String(input.ContentBase64 ?? ""); }
            catch (FormatException) { return ApiErrors.BadRequest("Das Bild ist beschädigt."); }
            if (content.Length == 0 || content.Length > MaxBytes) return ApiErrors.BadRequest("Das Bild ist leer oder zu groß.");
            if (ImageType(content) is not { } type) return ApiErrors.BadRequest("Nur Bilder (JPEG, PNG oder WebP).");
            if (await db.SitePhotos.CountAsync(p => p.SiteId == id) >= MaxPhotosPerSite)
                return ApiErrors.BadRequest($"Höchstens {MaxPhotosPerSite} Bilder je Serviceauftrag.");

            var me = await db.Employees.AsNoTracking().Where(e => e.Id == user.EmployeeId()).Select(e => e.Name).FirstOrDefaultAsync();
            var photo = new SitePhoto
            {
                SiteId = id, Content = content, ContentType = type, Caption = Clean(input.Caption), CreatedAt = DateTime.UtcNow,
                CreatedById = user.EmployeeId(), CreatedBy = me ?? user.Identity?.Name, ClientKey = input.ClientKey,
            };
            db.SitePhotos.Add(photo);
            await db.SaveChangesAsync();
            return Results.Created($"/api/sites/photos/{photo.Id}", ToDto(photo, user));
        });

        // The photo itself, for an <img>: it never changes, so the browser keeps it.
        group.MapGet("/photos/{photoId:int}", async (int photoId, ClaimsPrincipal user, HttpContext http, WegoDbContext db) =>
        {
            var photo = await db.SitePhotos.AsNoTracking().FirstOrDefaultAsync(p => p.Id == photoId);
            if (photo is null) return Results.NotFound();
            if (!await MayUseAsync(user, photo.SiteId, db)) return Results.Forbid();
            http.Response.Headers.CacheControl = "private, max-age=2592000, immutable";
            return Results.File(photo.Content, photo.ContentType);
        });

        group.MapPut("/photos/{photoId:int}", async (int photoId, CaptionInput input, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var photo = await db.SitePhotos.FirstOrDefaultAsync(p => p.Id == photoId);
            if (photo is null) return Results.NotFound();
            if (!await MayUseAsync(user, photo.SiteId, db) || !MayChange(user, photo)) return Results.Forbid();
            photo.Caption = Clean(input.Caption);
            await db.SaveChangesAsync();
            return Results.Ok(ToDto(photo, user));
        });

        group.MapDelete("/photos/{photoId:int}", async (int photoId, ClaimsPrincipal user, WegoDbContext db) =>
        {
            var photo = await db.SitePhotos.FirstOrDefaultAsync(p => p.Id == photoId);
            if (photo is null) return Results.NotFound();
            if (!await MayUseAsync(user, photo.SiteId, db) || !MayChange(user, photo)) return Results.Forbid();
            db.SitePhotos.Remove(photo);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }
}
