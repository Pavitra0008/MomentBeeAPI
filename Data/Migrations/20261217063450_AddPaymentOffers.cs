using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MomentBee.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddPaymentOffers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "OfferCode",
                table: "payment_orders",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_payment_orders_PhotographerId_OfferCode",
                table: "payment_orders",
                columns: new[] { "PhotographerId", "OfferCode" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_payment_orders_PhotographerId_OfferCode",
                table: "payment_orders");

            migrationBuilder.DropColumn(
                name: "OfferCode",
                table: "payment_orders");
        }
    }
}
