using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Concerts.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class VenuePlaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LookedUpAt",
                table: "Venues",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LookedUpAt",
                table: "Venues");
        }
    }
}
