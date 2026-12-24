using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CreoSpace.Data.Migrations
{
    /// <inheritdoc />
    public partial class ShootCrewDaysPostDate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_Shoots_Members_CinematographerId", table: "Shoots");
            migrationBuilder.DropIndex(name: "IX_Shoots_CinematographerId", table: "Shoots");

            migrationBuilder.AddColumn<DateOnly>(name: "PostDate", table: "Tasks", type: "date", nullable: true);
            migrationBuilder.AddColumn<List<Guid>>(name: "CinematographerIds", table: "Shoots", type: "uuid[]", nullable: false, defaultValueSql: "'{}'");
            migrationBuilder.AddColumn<List<string>>(name: "MoodboardUrls", table: "Shoots", type: "text[]", nullable: false, defaultValueSql: "'{}'");
            migrationBuilder.AddColumn<int>(name: "Days", table: "Shoots", type: "integer", nullable: false, defaultValue: 1);
            migrationBuilder.AddColumn<DateOnly>(name: "EndDate", table: "Shoots", type: "date", nullable: false, defaultValue: new DateOnly(1, 1, 1));
            migrationBuilder.AddColumn<string>(name: "Key", table: "Shoots", type: "character varying(24)", maxLength: 24, nullable: false, defaultValue: "");
            migrationBuilder.AddColumn<int>(name: "ShootSequence", table: "Organisations", type: "integer", nullable: false, defaultValue: 0);

            // Keep the cinematographer and moodboard; existing shoots are one day; number them P01, P02 … in the order they were created.
            migrationBuilder.Sql("""
                UPDATE "Shoots" SET "CinematographerIds" = ARRAY["CinematographerId"] WHERE "CinematographerId" IS NOT NULL;
                UPDATE "Shoots" SET "MoodboardUrls" = ARRAY["MoodboardUrl"] WHERE "MoodboardUrl" IS NOT NULL AND "MoodboardUrl" <> '';
                UPDATE "Shoots" SET "EndDate" = "Date", "Days" = 1;
                UPDATE "Shoots" SET "Key" = 'P' || CASE WHEN n < 100 THEN lpad(n::text, 2, '0') ELSE n::text END
                FROM (SELECT "Id" AS id, row_number() OVER (PARTITION BY "OrganisationId" ORDER BY "CreatedAtUtc", "Id") AS n FROM "Shoots") k
                WHERE "Shoots"."Id" = k.id;
                UPDATE "Organisations" o SET "ShootSequence" = (SELECT count(*) FROM "Shoots" s WHERE s."OrganisationId" = o."Id");
                """);

            migrationBuilder.DropColumn(name: "CinematographerId", table: "Shoots");
            migrationBuilder.DropColumn(name: "EndTime", table: "Shoots");
            migrationBuilder.DropColumn(name: "MoodboardUrl", table: "Shoots");

            migrationBuilder.CreateIndex(name: "IX_Shoots_CinematographerIds", table: "Shoots", column: "CinematographerIds")
                .Annotation("Npgsql:IndexMethod", "gin");
            migrationBuilder.CreateIndex(name: "IX_Shoots_OrganisationId_Key", table: "Shoots", columns: new[] { "OrganisationId", "Key" }, unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Shoots_CinematographerIds",
                table: "Shoots");

            migrationBuilder.DropIndex(
                name: "IX_Shoots_OrganisationId_Key",
                table: "Shoots");

            migrationBuilder.DropColumn(
                name: "PostDate",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "CinematographerIds",
                table: "Shoots");

            migrationBuilder.DropColumn(
                name: "Days",
                table: "Shoots");

            migrationBuilder.DropColumn(
                name: "EndDate",
                table: "Shoots");

            migrationBuilder.DropColumn(
                name: "Key",
                table: "Shoots");

            migrationBuilder.DropColumn(
                name: "MoodboardUrls",
                table: "Shoots");

            migrationBuilder.DropColumn(
                name: "ShootSequence",
                table: "Organisations");

            migrationBuilder.AddColumn<Guid>(
                name: "CinematographerId",
                table: "Shoots",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<TimeOnly>(
                name: "EndTime",
                table: "Shoots",
                type: "time without time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MoodboardUrl",
                table: "Shoots",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Shoots_CinematographerId",
                table: "Shoots",
                column: "CinematographerId");

            migrationBuilder.AddForeignKey(
                name: "FK_Shoots_Members_CinematographerId",
                table: "Shoots",
                column: "CinematographerId",
                principalTable: "Members",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
