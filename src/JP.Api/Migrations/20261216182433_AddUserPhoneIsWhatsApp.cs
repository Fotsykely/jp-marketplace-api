using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JP.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddUserPhoneIsWhatsApp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "PhoneIsWhatsApp",
                table: "AspNetUsers",
                type: "boolean",
                nullable: false,
                defaultValue: true); // a number is on WhatsApp unless the user says otherwise
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PhoneIsWhatsApp",
                table: "AspNetUsers");
        }
    }
}
