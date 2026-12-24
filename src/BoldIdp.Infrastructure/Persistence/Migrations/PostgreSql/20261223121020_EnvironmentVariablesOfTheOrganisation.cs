using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BoldIdp.Infrastructure.Persistence.Migrations.PostgreSql
{
    /// <inheritdoc />
    public partial class EnvironmentVariablesOfTheOrganisation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Work item 0001: variables were saved under the fixed integrations ID; they belong to the organisation.
            // A name the organisation already has keeps the organisation's value; the other row stays as it is, so nothing is lost.
            migrationBuilder.Sql(Move("00000000-0000-0000-0000-000000000001", "11111111-1111-1111-1111-111111111111"));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(Move("11111111-1111-1111-1111-111111111111", "00000000-0000-0000-0000-000000000001"));
        }

        private static string Move(string from, string to) =>
            $"UPDATE bold_environment_variables SET tenant_id = '{to}' WHERE tenant_id = '{from}' AND NOT EXISTS " +
            $"(SELECT 1 FROM bold_environment_variables o WHERE o.tenant_id = '{to}' AND o.name = bold_environment_variables.name);";
    }
}
