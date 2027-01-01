using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Concerts.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class PhotoActs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ActId",
                table: "Photos",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Photos_ActId",
                table: "Photos",
                column: "ActId");

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_Acts_ActId",
                table: "Photos",
                column: "ActId",
                principalTable: "Acts",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Photos_Acts_ActId",
                table: "Photos");

            migrationBuilder.DropIndex(
                name: "IX_Photos_ActId",
                table: "Photos");

            migrationBuilder.DropColumn(
                name: "ActId",
                table: "Photos");
        }
    }
}
