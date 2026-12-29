using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace VoltGrid.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MakeSessionTransactionUnique : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChargingSessions_StationId_TransactionId",
                table: "ChargingSessions");

            migrationBuilder.CreateIndex(
                name: "IX_ChargingSessions_StationId_TransactionId",
                table: "ChargingSessions",
                columns: new[] { "StationId", "TransactionId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ChargingSessions_StationId_TransactionId",
                table: "ChargingSessions");

            migrationBuilder.CreateIndex(
                name: "IX_ChargingSessions_StationId_TransactionId",
                table: "ChargingSessions",
                columns: new[] { "StationId", "TransactionId" });
        }
    }
}
