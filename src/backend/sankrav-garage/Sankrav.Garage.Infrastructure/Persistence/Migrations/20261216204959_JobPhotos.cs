using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216204959_JobPhotos : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "job_photos",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<short>(type: "smallint", nullable: false),
                content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                bytes = table.Column<int>(type: "integer", nullable: false),
                width = table.Column<int>(type: "integer", nullable: false),
                height = table.Column<int>(type: "integer", nullable: false),
                preview_bytes = table.Column<int>(type: "integer", nullable: false),
                taken_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                taken_at_source = table.Column<short>(type: "smallint", nullable: false),
                latitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                longitude = table.Column<decimal>(type: "numeric(9,6)", precision: 9, scale: 6, nullable: true),
                location_accuracy_m = table.Column<decimal>(type: "numeric(8,1)", precision: 8, scale: 1, nullable: true),
                location_source = table.Column<short>(type: "smallint", nullable: false),
                uploaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                removed_by_member_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_photos", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_job_photos_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_photos_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_photos_removed_by",
                    columns: x => new { x.workshop_id, x.removed_by_member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_job_photos_workshop_job_uploaded",
            table: "job_photos",
            columns: new[] { "workshop_id", "job_id", "uploaded_at" });

        migrationBuilder.CreateIndex(
            name: "ix_job_photos_workshop_member",
            table: "job_photos",
            columns: new[] { "workshop_id", "member_id" });

        migrationBuilder.CreateIndex(
            name: "ix_job_photos_workshop_removed_by",
            table: "job_photos",
            columns: new[] { "workshop_id", "removed_by_member_id" });

        migrationBuilder.Sql(
            """
            ALTER TABLE job_photos ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_photos FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_photos_workshop_isolation ON job_photos
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "job_photos");
    }
}
