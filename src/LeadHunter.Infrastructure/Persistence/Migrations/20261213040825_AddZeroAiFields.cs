using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeadHunter.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddZeroAiFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CnpjOwnerName",
                table: "Leads",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlaceTypes",
                table: "Leads",
                type: "TEXT",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PrimaryType",
                table: "Leads",
                type: "TEXT",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CnpjOwnerName",
                table: "Leads");

            migrationBuilder.DropColumn(
                name: "PlaceTypes",
                table: "Leads");

            migrationBuilder.DropColumn(
                name: "PrimaryType",
                table: "Leads");
        }
    }
}
