using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BoldIdp.Infrastructure.Persistence.Migrations.SqlServer
{
    /// <inheritdoc />
    public partial class AddIdentityTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "bold_admin_audit_events",
                columns: table => new
                {
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    occurred_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    category = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    action = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    actor_name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    target_type = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    target_id = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    target_name = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    details = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_admin_audit_events", x => x.sequence);
                });

            migrationBuilder.CreateTable(
                name: "bold_auth_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    user_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    token_hash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    expires_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    revoked = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_auth_sessions", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "bold_users",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    email = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    normalized_email = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    status = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    roles_json = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    password_hash = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    invitation_token_hash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    invitation_expires_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    invited_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    password_reset_token_hash = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    password_reset_expires_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    password_reset_issued_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    accepted_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    last_login_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    created_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    updated_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    is_deleted = table.Column<bool>(type: "bit", nullable: false),
                    deleted_on = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_bold_users", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bold_admin_audit_events_tenant_occurred",
                table: "bold_admin_audit_events",
                columns: new[] { "tenant_id", "occurred_on" });

            migrationBuilder.CreateIndex(
                name: "ux_bold_admin_audit_events_id",
                table: "bold_admin_audit_events",
                column: "id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_auth_sessions_user_id",
                table: "bold_auth_sessions",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ux_bold_auth_sessions_token_hash",
                table: "bold_auth_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_bold_users_invitation_token_hash",
                table: "bold_users",
                column: "invitation_token_hash");

            migrationBuilder.CreateIndex(
                name: "ix_bold_users_password_reset_token_hash",
                table: "bold_users",
                column: "password_reset_token_hash");

            migrationBuilder.CreateIndex(
                name: "ux_bold_users_tenant_email",
                table: "bold_users",
                columns: new[] { "tenant_id", "normalized_email" },
                unique: true,
                filter: "is_deleted = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "bold_admin_audit_events");

            migrationBuilder.DropTable(
                name: "bold_auth_sessions");

            migrationBuilder.DropTable(
                name: "bold_users");
        }
    }
}
