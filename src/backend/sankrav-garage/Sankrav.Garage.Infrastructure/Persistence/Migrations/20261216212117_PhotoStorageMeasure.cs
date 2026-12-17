using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216212117_PhotoStorageMeasure : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "purged_at",
            table: "job_photos",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "workshop_storage_days",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                day = table.Column<DateOnly>(type: "date", nullable: false),
                photos_added = table.Column<int>(type: "integer", nullable: false),
                bytes_added = table.Column<long>(type: "bigint", nullable: false),
                photos_deleted = table.Column<int>(type: "integer", nullable: false),
                bytes_deleted = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_workshop_storage_days", x => new { x.workshop_id, x.day });
                table.ForeignKey(
                    name: "fk_workshop_storage_days_workshop",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.Sql(
            """
            ALTER TABLE workshop_storage_days ENABLE ROW LEVEL SECURITY;
            ALTER TABLE workshop_storage_days FORCE ROW LEVEL SECURITY;
            CREATE POLICY workshop_storage_days_workshop_isolation ON workshop_storage_days
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "workshop_storage_days");

        migrationBuilder.DropColumn(
            name: "purged_at",
            table: "job_photos");
    }
}
