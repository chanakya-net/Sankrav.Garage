using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221080254_GarageAccountDeliveryPolicy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE identity_app_attempts ADD COLUMN shared_device boolean NOT NULL DEFAULT false;
            ALTER TABLE identity_signals ADD COLUMN retry_after timestamptz, ADD COLUMN failed boolean NOT NULL DEFAULT false;
            ALTER TABLE identity_terminations ADD COLUMN failed boolean NOT NULL DEFAULT false, ADD COLUMN finished_at timestamptz;
            UPDATE identity_terminations SET finished_at=now() WHERE due IS NULL;
            ALTER TABLE identity_bindings ADD COLUMN recorded_at timestamptz NOT NULL DEFAULT now();
            ALTER TABLE identity_streams ADD COLUMN revoked_through uuid;
            CREATE INDEX ON identity_event_inbox(received) WHERE applied IS NOT NULL;
            CREATE INDEX ON identity_logout_inbox(received);
            CREATE INDEX ON identity_tombstones(retain_until);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Recreate the development database to revert account admission.");
}
