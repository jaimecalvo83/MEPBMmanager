using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MEPBMmanager.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveDisabledTemplates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "OriginalSupply",
                table: "MarketPrices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "OriginalUnitPrice",
                table: "MarketPrices",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Limpieza 2950-only: vacía las templates genéricas (el 2950 real
            // sale de map2950_initial.json) y borra los tipos 1650/pruebas,
            // salvo que una partida legacy aún los use.
            migrationBuilder.Sql(@"DELETE FROM ""NationTemplates"";");
            migrationBuilder.Sql(@"DELETE FROM ""GameTypes"" WHERE ""Code"" IN ('1650', 'pruebas') AND NOT EXISTS (SELECT 1 FROM ""Games"" WHERE ""Games"".""GameTypeId"" = ""GameTypes"".""Id"");");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Los DELETE de Up no se revierten (datos; el seed ya solo crea 2950).
            migrationBuilder.DropColumn(
                name: "OriginalSupply",
                table: "MarketPrices");

            migrationBuilder.DropColumn(
                name: "OriginalUnitPrice",
                table: "MarketPrices");
        }
    }
}
