using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CreoSpace.Data.Migrations
{
    /// <inheritdoc />
    public partial class ReminderKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Key",
                table: "Reminders",
                type: "character varying(24)",
                maxLength: 24,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "ReminderSequence",
                table: "Organisations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Number existing reminders R01, R02 … in the order they were created.
            migrationBuilder.Sql("""
                UPDATE "Reminders" SET "Key" = 'R' || CASE WHEN n < 100 THEN lpad(n::text, 2, '0') ELSE n::text END
                FROM (SELECT "Id" AS id, row_number() OVER (PARTITION BY "OrganisationId" ORDER BY "CreatedAtUtc", "Id") AS n FROM "Reminders") k
                WHERE "Reminders"."Id" = k.id;
                UPDATE "Organisations" o SET "ReminderSequence" = (SELECT count(*) FROM "Reminders" r WHERE r."OrganisationId" = o."Id");
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Reminders_OrganisationId_Key",
                table: "Reminders",
                columns: new[] { "OrganisationId", "Key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Reminders_OrganisationId_Key",
                table: "Reminders");

            migrationBuilder.DropColumn(
                name: "Key",
                table: "Reminders");

            migrationBuilder.DropColumn(
                name: "ReminderSequence",
                table: "Organisations");
        }
    }
}
