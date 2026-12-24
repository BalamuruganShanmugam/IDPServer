using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BoldIdp.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class ExportPerDestination : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_bold_export_jobs_document",
                table: "bold_export_jobs");

            migrationBuilder.CreateIndex(
                name: "ix_bold_export_jobs_document",
                table: "bold_export_jobs",
                column: "document_id");

            migrationBuilder.CreateIndex(
                name: "ux_bold_export_jobs_document_destination",
                table: "bold_export_jobs",
                columns: new[] { "document_id", "destination_id" },
                unique: true,
                filter: "destination_id <> ''");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bold_export_jobs_document",
                table: "bold_export_jobs");

            migrationBuilder.DropIndex(
                name: "ux_bold_export_jobs_document_destination",
                table: "bold_export_jobs");

            migrationBuilder.CreateIndex(
                name: "ux_bold_export_jobs_document",
                table: "bold_export_jobs",
                column: "document_id",
                unique: true);
        }
    }
}
