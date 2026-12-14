using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CreoSpace.Data.Migrations
{
    /// <inheritdoc />
    public partial class WorkingDaysList : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Convert the old bit-flag integer (Sunday = 1, Monday = 2, …) into an array of DayOfWeek values (0 = Sunday … 6 = Saturday).
            migrationBuilder.Sql("""
                ALTER TABLE "Members" ADD COLUMN "WorkingDaysNew" integer[] NOT NULL DEFAULT '{1,2,3,4,5,6}';
                UPDATE "Members" SET "WorkingDaysNew" = ARRAY(SELECT d FROM generate_series(0, 6) AS d WHERE ("WorkingDays" & (1 << d)) <> 0);
                ALTER TABLE "Members" DROP COLUMN "WorkingDays";
                ALTER TABLE "Members" RENAME COLUMN "WorkingDaysNew" TO "WorkingDays";
                ALTER TABLE "Members" ALTER COLUMN "WorkingDays" DROP DEFAULT;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Members" ADD COLUMN "WorkingDaysOld" integer NOT NULL DEFAULT 126;
                UPDATE "Members" SET "WorkingDaysOld" = (SELECT COALESCE(SUM(1 << d), 0) FROM unnest("WorkingDays") AS d);
                ALTER TABLE "Members" DROP COLUMN "WorkingDays";
                ALTER TABLE "Members" RENAME COLUMN "WorkingDaysOld" TO "WorkingDays";
                ALTER TABLE "Members" ALTER COLUMN "WorkingDays" DROP DEFAULT;
                """);
        }
    }
}
