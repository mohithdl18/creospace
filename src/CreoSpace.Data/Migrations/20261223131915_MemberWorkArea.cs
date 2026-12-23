using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CreoSpace.Data.Migrations
{
    /// <inheritdoc />
    /// <summary>Adds each member's role (Production, Post-production, both, or Management).</summary>
    public partial class MemberWorkArea : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "WorkArea",
                table: "Members",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "WorkArea",
                table: "Invitations",
                type: "integer",
                nullable: false,
                defaultValue: 0);
            // Existing people: tier 3 start as "Both" (nothing they have breaks; set exact roles on the Team page),
            // owners and managers are Management. Pending tier 3 invitations also default to Both.
            migrationBuilder.Sql("""
                UPDATE "Members" SET "WorkArea" = CASE WHEN "Tier" = 3 THEN 3 ELSE 4 END;
                UPDATE "Invitations" SET "WorkArea" = CASE WHEN "Tier" = 3 THEN 3 ELSE 4 END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "WorkArea",
                table: "Members");

            migrationBuilder.DropColumn(
                name: "WorkArea",
                table: "Invitations");
        }
    }
}
