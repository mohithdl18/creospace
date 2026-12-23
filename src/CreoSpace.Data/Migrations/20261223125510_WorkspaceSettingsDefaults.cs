using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CreoSpace.Data.Migrations
{
    /// <summary>
    /// Workspace settings saved before the redesign still had the old scheduling options and no reminder hour.
    /// Replace them with the current shape (keeping a reminder hour if one exists) so the reminders job can read them.
    /// </summary>
    public partial class WorkspaceSettingsDefaults : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "Organisations"
                SET "Settings" = jsonb_build_object('DailyReminderHour', COALESCE(("Settings" ->> 'DailyReminderHour')::int, 9));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
