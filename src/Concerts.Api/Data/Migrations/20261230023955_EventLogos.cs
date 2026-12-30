using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Concerts.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class EventLogos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LogoLookedUpAt",
                table: "Tours",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LogoUpdatedAt",
                table: "Tours",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LogoLookedUpAt",
                table: "Festivals",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LogoUpdatedAt",
                table: "Festivals",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EventLogos",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    TourId = table.Column<int>(type: "INTEGER", nullable: true),
                    FestivalId = table.Column<int>(type: "INTEGER", nullable: true),
                    ContentType = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    Data = table.Column<byte[]>(type: "BLOB", nullable: false),
                    SourceUrl = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EventLogos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EventLogos_Festivals_FestivalId",
                        column: x => x.FestivalId,
                        principalTable: "Festivals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_EventLogos_Tours_TourId",
                        column: x => x.TourId,
                        principalTable: "Tours",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EventLogos_FestivalId",
                table: "EventLogos",
                column: "FestivalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EventLogos_TourId",
                table: "EventLogos",
                column: "TourId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EventLogos");

            migrationBuilder.DropColumn(
                name: "LogoLookedUpAt",
                table: "Tours");

            migrationBuilder.DropColumn(
                name: "LogoUpdatedAt",
                table: "Tours");

            migrationBuilder.DropColumn(
                name: "LogoLookedUpAt",
                table: "Festivals");

            migrationBuilder.DropColumn(
                name: "LogoUpdatedAt",
                table: "Festivals");
        }
    }
}
