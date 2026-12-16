using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216193656_JobPhoneSearchAndNoteKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "pk_job_notes",
            table: "job_notes");

        migrationBuilder.AddColumn<string>(
            name: "customer_phone_normalized_at_intake",
            table: "jobs",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "");

        // Existing jobs get the digits of the phone they were opened with, so search finds them too.
        // FORCE ROW LEVEL SECURITY binds the table owner, so it is lifted for this transaction only;
        // otherwise a migrator that is not a superuser would update no rows.
        migrationBuilder.Sql(
            """
            ALTER TABLE jobs NO FORCE ROW LEVEL SECURITY;
            UPDATE jobs SET customer_phone_normalized_at_intake = regexp_replace(customer_phone_at_intake, '[^0-9]', '', 'g');
            ALTER TABLE jobs FORCE ROW LEVEL SECURITY;
            """);

        migrationBuilder.AddPrimaryKey(
            name: "pk_job_notes",
            table: "job_notes",
            columns: new[] { "workshop_id", "id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "pk_job_notes",
            table: "job_notes");

        migrationBuilder.DropColumn(
            name: "customer_phone_normalized_at_intake",
            table: "jobs");

        migrationBuilder.AddPrimaryKey(
            name: "pk_job_notes",
            table: "job_notes",
            column: "id");
    }
}
