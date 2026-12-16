using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <summary>
/// Registration numbers are shown in capitals everywhere. New and edited vehicles are saved that way by
/// <c>ContactNormalization.FormatRegistration</c>; this brings rows saved before it into the same form,
/// including the registration recorded on each job at intake.
/// </summary>
public partial class _20261216192022_UppercaseRegistrations : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            -- FORCE ROW LEVEL SECURITY binds the table owner too: with no workshop set, these updates would
            -- match no rows when the migrator is not a superuser. Lift it for this transaction only.
            ALTER TABLE vehicles NO FORCE ROW LEVEL SECURITY;
            ALTER TABLE jobs NO FORCE ROW LEVEL SECURITY;

            UPDATE vehicles
            SET registration_number = upper(regexp_replace(btrim(registration_number), '\s+', ' ', 'g'))
            WHERE registration_number <> upper(regexp_replace(btrim(registration_number), '\s+', ' ', 'g'));

            UPDATE jobs
            SET registration_at_intake = upper(regexp_replace(btrim(registration_at_intake), '\s+', ' ', 'g'))
            WHERE registration_at_intake <> upper(regexp_replace(btrim(registration_at_intake), '\s+', ' ', 'g'));

            ALTER TABLE vehicles FORCE ROW LEVEL SECURITY;
            ALTER TABLE jobs FORCE ROW LEVEL SECURITY;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The case each registration was first typed in is not kept, so there is nothing to restore.
    }
}
