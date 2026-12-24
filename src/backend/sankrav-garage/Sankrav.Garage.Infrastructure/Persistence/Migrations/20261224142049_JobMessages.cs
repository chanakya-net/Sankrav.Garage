using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261224142049_JobMessages : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "job_messages",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                dispatch_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                recipient_phone = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                template_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                locale = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                body = table.Column<string>(type: "jsonb", nullable: false),
                requested_by = table.Column<Guid>(type: "uuid", nullable: false),
                requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                next_action_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                attempts = table.Column<int>(type: "integer", nullable: false),
                delivery_version = table.Column<long>(type: "bigint", nullable: false),
                outcome = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_messages", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_job_messages_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_messages_member",
                    columns: x => new { x.workshop_id, x.requested_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_job_messages_due",
            table: "job_messages",
            columns: new[] { "workshop_id", "next_action_at" },
            filter: "next_action_at IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_job_messages_workshop_member",
            table: "job_messages",
            columns: new[] { "workshop_id", "requested_by" });

        migrationBuilder.CreateIndex(
            name: "ux_job_messages_dispatch",
            table: "job_messages",
            column: "dispatch_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_job_messages_once",
            table: "job_messages",
            columns: new[] { "workshop_id", "job_id", "kind", "recipient_phone" },
            unique: true,
            filter: "status <> 'Failed'");

        // One new, empty table. The runtime role gets its rights from the grants stage of
        // scripts/db/local-garage-role.sql (ON ALL TABLES). The scan policy is read-only: with no workshop set and
        // app.message_dispatch_cutoff set, the dispatcher sees due rows to learn which workshops have work. It then
        // claims and records inside each workshop's own scope.
        migrationBuilder.Sql(
            """
            ALTER TABLE job_messages ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_messages FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_messages_workshop_isolation ON job_messages
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY job_messages_dispatch_scan ON job_messages
                FOR SELECT
                USING (
                    nullif(current_setting('app.workshop_id', true), '') IS NULL
                    AND next_action_at <= nullif(current_setting('app.message_dispatch_cutoff', true), '')::timestamptz
                );
            """);
    }

    /// <inheritdoc />
    // Additive only, so an older application runs with this table in place, and it records what customers were sent.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Keep job_messages when rolling the application back.");
}
