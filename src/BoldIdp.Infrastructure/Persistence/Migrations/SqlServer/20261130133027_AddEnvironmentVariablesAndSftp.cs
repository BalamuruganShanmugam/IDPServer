using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BoldIdp.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddEnvironmentVariablesAndSftp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bold_api_idempotency",
                columns: table => new
                {
                    source_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    idempotency_key = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    file_sha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    document_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    response_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_api_idempotency", x => new { x.source_id, x.idempotency_key });
                });

            migrationBuilder.CreateTable(
                name: "bold_api_requests",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    source_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    occurred_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    result_code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    http_status = table.Column<int>(type: "int", nullable: false),
                    file_name = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: true),
                    external_reference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    document_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    pages = table.Column<int>(type: "int", nullable: false),
                    caller_ip = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_api_requests", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_api_sources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    public_id = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    payload = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_api_sources", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_environment_variables",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    encrypted_value = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    created_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    created_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    updated_by = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    updated_at_utc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_environment_variables", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_requests_source_document",
                table: "bold_api_requests",
                columns: new[] { "source_id", "document_id" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_requests_source_time",
                table: "bold_api_requests",
                columns: new[] { "source_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_requests_tenant_time",
                table: "bold_api_requests",
                columns: new[] { "tenant_id", "occurred_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_sources_public_id",
                table: "bold_api_sources",
                column: "public_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_api_sources_tenant_id",
                table: "bold_api_sources",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ix_bold_environment_variables_tenant_name",
                table: "bold_environment_variables",
                columns: new[] { "tenant_id", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bold_api_idempotency");

            migrationBuilder.DropTable(
                name: "bold_api_requests");

            migrationBuilder.DropTable(
                name: "bold_api_sources");

            migrationBuilder.DropTable(
                name: "bold_environment_variables");
        }
    }
}
