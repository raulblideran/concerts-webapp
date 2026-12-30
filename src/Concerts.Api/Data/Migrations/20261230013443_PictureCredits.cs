using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Concerts.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PictureCredits : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Credit",
                table: "BandImages",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreditUrl",
                table: "BandImages",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Credit",
                table: "BandImages");

            migrationBuilder.DropColumn(
                name: "CreditUrl",
                table: "BandImages");
        }
    }
}
