using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CreoSpace.Data.Migrations
{
    /// <inheritdoc />
    public partial class TaskPeopleLinksPriority : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(name: "FK_Tasks_Members_AssigneeId", table: "Tasks");
            migrationBuilder.DropIndex(name: "IX_Tasks_AssigneeId_DueDate", table: "Tasks");

            migrationBuilder.AddColumn<List<Guid>>(name: "AssigneeIds", table: "Tasks", type: "uuid[]", nullable: false, defaultValueSql: "'{}'");
            migrationBuilder.AddColumn<List<string>>(name: "Links", table: "Tasks", type: "text[]", nullable: false, defaultValueSql: "'{}'");

            // Keep existing people and links; old Low/Medium/High/Urgent (0–3) become P4/P3/P2/P1;
            // keys "T-007" become "T07" (three digits and more stay as they are: "T-142" → "T142").
            migrationBuilder.Sql("""
                UPDATE "Tasks" SET "AssigneeIds" = ARRAY["AssigneeId"] WHERE "AssigneeId" IS NOT NULL;
                UPDATE "Tasks" SET "Links" = ARRAY["Link"] WHERE "Link" IS NOT NULL AND "Link" <> '';
                UPDATE "Tasks" SET "Priority" = 4 - "Priority" WHERE "Priority" BETWEEN 0 AND 3;
                UPDATE "Tasks" SET "Key" = 'T' || CASE WHEN n < 100 THEN lpad(n::text, 2, '0') ELSE n::text END
                FROM (SELECT "Id" AS id, substring("Key" from 3)::int AS n FROM "Tasks" WHERE "Key" ~ '^T-[0-9]+$') k
                WHERE "Tasks"."Id" = k.id;
                """);

            migrationBuilder.DropColumn(name: "AssigneeId", table: "Tasks");
            migrationBuilder.DropColumn(name: "Link", table: "Tasks");

            migrationBuilder.CreateIndex(name: "IX_Tasks_AssigneeIds", table: "Tasks", column: "AssigneeIds")
                .Annotation("Npgsql:IndexMethod", "gin");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Tasks_AssigneeIds",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "AssigneeIds",
                table: "Tasks");

            migrationBuilder.DropColumn(
                name: "Links",
                table: "Tasks");

            migrationBuilder.AddColumn<Guid>(
                name: "AssigneeId",
                table: "Tasks",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Link",
                table: "Tasks",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tasks_AssigneeId_DueDate",
                table: "Tasks",
                columns: new[] { "AssigneeId", "DueDate" });

            migrationBuilder.AddForeignKey(
                name: "FK_Tasks_Members_AssigneeId",
                table: "Tasks",
                column: "AssigneeId",
                principalTable: "Members",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
