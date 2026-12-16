using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace JP.Api.Migrations
{
    /// <inheritdoc />
    public partial class AddOfferProposedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ProposedBy",
                table: "Offers",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                // Every offer made before counter-offers existed came from a buyer
                defaultValue: "Buyer");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProposedBy",
                table: "Offers");
        }
    }
}
