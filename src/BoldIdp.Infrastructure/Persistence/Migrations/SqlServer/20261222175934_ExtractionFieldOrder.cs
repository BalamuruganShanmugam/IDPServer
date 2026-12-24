using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BoldIdp.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class ExtractionFieldOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "field_order",
                table: "bold_document_extraction_fields",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "field_order",
                table: "bold_document_extraction_fields");
        }
    }
}
