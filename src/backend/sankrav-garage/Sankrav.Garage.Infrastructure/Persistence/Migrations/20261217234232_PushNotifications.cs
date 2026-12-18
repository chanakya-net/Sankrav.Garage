using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217234232_PushNotifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "push_pending",
            table: "staff_alerts",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        // The principal key of push_deliveries' composite (workshop_id, alert_id) foreign key.
        migrationBuilder.AddUniqueConstraint(
            name: "ak_staff_alerts_workshop_id_id",
            table: "staff_alerts",
            columns: new[] { "workshop_id", "id" });

        migrationBuilder.CreateTable(
            name: "device_push_tokens",
            columns: table => new
            {
                binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                staff_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_family_id = table.Column<Guid>(type: "uuid", nullable: false),
                installation_id = table.Column<Guid>(type: "uuid", nullable: false),
                token = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                platform = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_device_push_tokens", x => x.binding_id);
                table.ForeignKey(
                    name: "fk_device_push_tokens_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "push_deliveries",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                alert_id = table.Column<Guid>(type: "uuid", nullable: false),
                binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                attempts = table.Column<int>(type: "integer", nullable: false),
                next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_push_deliveries", x => new { x.workshop_id, x.alert_id, x.binding_id });
                table.ForeignKey(
                    name: "fk_push_deliveries_staff_alerts",
                    columns: x => new { x.workshop_id, x.alert_id },
                    principalTable: "staff_alerts",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_staff_alerts_push_pending",
            table: "staff_alerts",
            columns: new[] { "workshop_id", "created_at" },
            filter: "push_pending");

        migrationBuilder.CreateIndex(
            name: "ix_device_push_tokens_session_family",
            table: "device_push_tokens",
            column: "session_family_id");

        migrationBuilder.CreateIndex(
            name: "ix_device_push_tokens_staff_user",
            table: "device_push_tokens",
            column: "staff_user_id");

        migrationBuilder.CreateIndex(
            name: "ix_device_push_tokens_workshop_member",
            table: "device_push_tokens",
            columns: new[] { "workshop_id", "member_id" });

        migrationBuilder.CreateIndex(
            name: "ux_device_push_tokens_installation",
            table: "device_push_tokens",
            column: "installation_id",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_device_push_tokens_token_hash",
            table: "device_push_tokens",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_push_deliveries_sending",
            table: "push_deliveries",
            columns: new[] { "workshop_id", "updated_at" },
            filter: "status = 'Sending'");

        migrationBuilder.CreateIndex(
            name: "ix_push_deliveries_due",
            table: "push_deliveries",
            columns: new[] { "workshop_id", "next_attempt_at" },
            filter: "status = 'Pending'");

        // Additive only: two new, empty tables and one column whose default (false) keeps every existing alert from
        // being pushed. The runtime role gets SELECT, INSERT, UPDATE, DELETE on both tables from the grants stage of
        // scripts/db/local-garage-role.sql (ON ALL TABLES); no DDL.
        //
        // device_push_tokens is workshop data. Inside a workshop transaction only that workshop's bindings are visible.
        // With no workshop set, a transaction sees only the bindings it names through a transaction-local setting:
        // its own staff user (sign-out, password reset, unregister), its session family (sign-out, refresh reuse),
        // or one installation / one token hash (a registration replacing the earlier binding in any workshop).
        // Inserts and updates always need the workshop.
        //
        // push_deliveries and staff_alerts also get a read-only scan policy for the push dispatcher: with no workshop
        // set and app.push_dispatch_cutoff set, it can list which workshops have alerts to plan, pushes due or claims
        // abandoned mid-send (Sending rows, which the dispatcher then narrows to those past its lease); all
        // planning, claiming and recording then happens inside each workshop's own scope.
        migrationBuilder.Sql(
            """
            ALTER TABLE device_push_tokens ENABLE ROW LEVEL SECURITY;
            ALTER TABLE device_push_tokens FORCE ROW LEVEL SECURITY;
            CREATE POLICY device_push_tokens_select ON device_push_tokens
                FOR SELECT
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (
                            staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                            OR session_family_id = nullif(current_setting('app.session_family_id', true), '')::uuid
                            OR installation_id = nullif(current_setting('app.push_installation_id', true), '')::uuid
                            OR token_hash = decode(nullif(current_setting('app.push_token_hash', true), ''), 'hex')
                        )
                    )
                );
            CREATE POLICY device_push_tokens_insert ON device_push_tokens
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY device_push_tokens_update ON device_push_tokens
                FOR UPDATE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY device_push_tokens_delete ON device_push_tokens
                FOR DELETE
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (
                            staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                            OR session_family_id = nullif(current_setting('app.session_family_id', true), '')::uuid
                            OR installation_id = nullif(current_setting('app.push_installation_id', true), '')::uuid
                            OR token_hash = decode(nullif(current_setting('app.push_token_hash', true), ''), 'hex')
                        )
                    )
                );

            ALTER TABLE push_deliveries ENABLE ROW LEVEL SECURITY;
            ALTER TABLE push_deliveries FORCE ROW LEVEL SECURITY;
            CREATE POLICY push_deliveries_workshop_isolation ON push_deliveries
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY push_deliveries_dispatch_scan ON push_deliveries
                FOR SELECT
                USING (
                    nullif(current_setting('app.workshop_id', true), '') IS NULL
                    AND status IN ('Pending', 'Sending')
                    AND next_attempt_at <= nullif(current_setting('app.push_dispatch_cutoff', true), '')::timestamptz
                );

            CREATE POLICY staff_alerts_push_scan ON staff_alerts
                FOR SELECT
                USING (
                    nullif(current_setting('app.workshop_id', true), '') IS NULL
                    AND push_pending
                    AND created_at <= nullif(current_setting('app.push_dispatch_cutoff', true), '')::timestamptz
                );
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP POLICY IF EXISTS staff_alerts_push_scan ON staff_alerts;");

        migrationBuilder.DropTable(
            name: "device_push_tokens");

        migrationBuilder.DropTable(
            name: "push_deliveries");

        migrationBuilder.DropUniqueConstraint(
            name: "ak_staff_alerts_workshop_id_id",
            table: "staff_alerts");

        migrationBuilder.DropIndex(
            name: "ix_staff_alerts_push_pending",
            table: "staff_alerts");

        migrationBuilder.DropColumn(
            name: "push_pending",
            table: "staff_alerts");
    }
}
