using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Wego.Api.Data;

#nullable disable

namespace Wego.Api.Migrations
{
    /// <summary>
    /// The activity "Baubesprechung" of the construction phase (e.g. Tsonyo's meetings on a site, without other work):
    /// planned like any activity, on the site and with its time. Added after the others of the construction phase,
    /// unless it is there already (e.g. entered under Verwaltung); its colour can be changed there.
    /// </summary>
    [DbContext(typeof(WegoDbContext))]
    [Migration("20261230080000_Baubesprechung")]
    public partial class Baubesprechung : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                INSERT INTO "Activities" ("Key", "Label", "Phase", "SortOrder", "Color")
                SELECT 'Baubesprechung', 'Baubesprechung', 'Bauphase', COALESCE(MAX("SortOrder"), 0) + 1, '#7fb3d5'
                FROM "Activities"
                WHERE NOT EXISTS (SELECT 1 FROM "Activities" WHERE "Key" = 'Baubesprechung' OR lower("Label") = 'baubesprechung');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
