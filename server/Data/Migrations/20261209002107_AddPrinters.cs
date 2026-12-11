using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Klippyface.Server.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPrinters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Printers",
                columns: table => new
                {
                    Id = table.Column<string>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    UseTls = table.Column<bool>(type: "INTEGER", nullable: false),
                    ApiKey = table.Column<string>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Printers", x => x.Id);
                });

            // The one saved Moonraker connection becomes the first (default) printer; nodes
            // keep PrinterId null, so they follow it
            migrationBuilder.Sql("""
                INSERT INTO "Printers" ("Id", "Name", "Host", "Port", "UseTls", "ApiKey", "CreatedAt", "UpdatedAt")
                SELECT lower(hex(randomblob(4)) || '-' || hex(randomblob(2)) || '-4' || substr(hex(randomblob(2)), 2) || '-'
                             || substr('89ab', 1 + (abs(random()) % 4), 1) || substr(hex(randomblob(2)), 2) || '-' || hex(randomblob(6))),
                       'Printer', "Host", "Port", "UseTls", "ApiKey", "UpdatedAt", "UpdatedAt"
                FROM "MoonrakerSettings"
                WHERE "Id" = 1 AND trim("Host") <> '';
                """);

            migrationBuilder.AddColumn<string>(
                name: "PrinterId",
                table: "Nodes",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Nodes_PrinterId",
                table: "Nodes",
                column: "PrinterId");

            migrationBuilder.AddForeignKey(
                name: "FK_Nodes_Printers_PrinterId",
                table: "Nodes",
                column: "PrinterId",
                principalTable: "Printers",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.DropTable(
                name: "MoonrakerSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Nodes_Printers_PrinterId",
                table: "Nodes");

            migrationBuilder.DropIndex(
                name: "IX_Nodes_PrinterId",
                table: "Nodes");

            migrationBuilder.DropColumn(
                name: "PrinterId",
                table: "Nodes");

            migrationBuilder.CreateTable(
                name: "MoonrakerSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ApiKey = table.Column<string>(type: "TEXT", nullable: false),
                    Host = table.Column<string>(type: "TEXT", nullable: false),
                    Port = table.Column<int>(type: "INTEGER", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UseTls = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MoonrakerSettings", x => x.Id);
                });

            // Keep the default (oldest) printer as the one connection
            migrationBuilder.Sql("""
                INSERT INTO "MoonrakerSettings" ("Id", "ApiKey", "Host", "Port", "UpdatedAt", "UseTls")
                SELECT 1, "ApiKey", "Host", "Port", "UpdatedAt", "UseTls"
                FROM "Printers"
                ORDER BY "CreatedAt", "Id"
                LIMIT 1;
                """);

            migrationBuilder.DropTable(
                name: "Printers");
        }
    }
}
