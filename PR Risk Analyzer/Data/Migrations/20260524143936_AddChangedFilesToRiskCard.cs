using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PR_Risk_Analyzer.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddChangedFilesToRiskCard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ChangedFiles",
                table: "RiskCards",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ChangedFiles",
                table: "RiskCards");
        }
    }
}
