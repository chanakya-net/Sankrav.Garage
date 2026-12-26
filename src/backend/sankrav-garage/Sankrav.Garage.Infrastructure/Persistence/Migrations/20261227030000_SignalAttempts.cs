using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GarageDbContext))]
[Migration("20261227030000_SignalAttempts")]
public sealed class SignalAttempts : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("ALTER TABLE identity_signals ADD COLUMN background_attempts integer NOT NULL DEFAULT 0");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retain the signal retry history when rolling back the service.");
}
