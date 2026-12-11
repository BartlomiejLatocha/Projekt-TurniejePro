using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TurniejePro.Data.Migrations
{
    /// <inheritdoc />
    public partial class FractionalScoringPoints : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<decimal>(
                name: "ScoringRules_PointsForWin",
                table: "Tournaments",
                type: "TEXT",
                precision: 4,
                scale: 2,
                nullable: false,
                defaultValue: 3m,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldDefaultValue: 3);

            migrationBuilder.AlterColumn<decimal>(
                name: "ScoringRules_PointsForLoss",
                table: "Tournaments",
                type: "TEXT",
                precision: 4,
                scale: 2,
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldDefaultValue: 0);

            migrationBuilder.AlterColumn<decimal>(
                name: "ScoringRules_PointsForDraw",
                table: "Tournaments",
                type: "TEXT",
                precision: 4,
                scale: 2,
                nullable: false,
                defaultValue: 1m,
                oldClrType: typeof(int),
                oldType: "INTEGER",
                oldDefaultValue: 1);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "ScoringRules_PointsForWin",
                table: "Tournaments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3,
                oldClrType: typeof(decimal),
                oldType: "TEXT",
                oldPrecision: 4,
                oldScale: 2,
                oldDefaultValue: 3m);

            migrationBuilder.AlterColumn<int>(
                name: "ScoringRules_PointsForLoss",
                table: "Tournaments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(decimal),
                oldType: "TEXT",
                oldPrecision: 4,
                oldScale: 2,
                oldDefaultValue: 0m);

            migrationBuilder.AlterColumn<int>(
                name: "ScoringRules_PointsForDraw",
                table: "Tournaments",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1,
                oldClrType: typeof(decimal),
                oldType: "TEXT",
                oldPrecision: 4,
                oldScale: 2,
                oldDefaultValue: 1m);
        }
    }
}
