using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MiniMes.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddLotEventsEquipmentIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LotEvents_EquipmentId",
                table: "LotEvents");

            migrationBuilder.CreateIndex(
                name: "IX_LotEvents_EquipmentId_Type_Timestamp",
                table: "LotEvents",
                columns: new[] { "EquipmentId", "Type", "Timestamp" })
                .Annotation("SqlServer:Include", new[] { "Measurement", "Result" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_LotEvents_EquipmentId_Type_Timestamp",
                table: "LotEvents");

            migrationBuilder.CreateIndex(
                name: "IX_LotEvents_EquipmentId",
                table: "LotEvents",
                column: "EquipmentId");
        }
    }
}
