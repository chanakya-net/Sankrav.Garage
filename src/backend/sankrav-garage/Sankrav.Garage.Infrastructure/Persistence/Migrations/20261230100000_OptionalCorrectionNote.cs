using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

[DbContext(typeof(GarageDbContext))]
[Migration("20261230100000_OptionalCorrectionNote")]
public sealed class OptionalCorrectionNote : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        ArgumentNullException.ThrowIfNull(migrationBuilder);
        migrationBuilder.Sql("ALTER TABLE work_entries DROP CONSTRAINT ck_work_entries_correction_reason");
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Retain corrections without notes when rolling back the service.");
}
