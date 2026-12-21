using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221074215_GarageAccount : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$ BEGIN
              IF EXISTS (SELECT FROM staff_users) THEN
                RAISE EXCEPTION 'Garage Account requires an empty database';
              END IF;
            END $$;
            DROP POLICY staff_invitations_workshop_isolation ON staff_invitations;
            """);
        migrationBuilder.DropTable(
            name: "auth_verification_codes");

        migrationBuilder.DropIndex(
            name: "ix_staff_users_email_normalized",
            table: "staff_users");

        migrationBuilder.DropIndex(
            name: "ux_staff_invitations_token_hash",
            table: "staff_invitations");

        migrationBuilder.DropColumn(
            name: "code_cooldown_until",
            table: "staff_users");

        migrationBuilder.DropColumn(
            name: "failed_code_attempts",
            table: "staff_users");

        migrationBuilder.DropColumn(
            name: "password_hash",
            table: "staff_users");

        migrationBuilder.DropColumn(
            name: "token_hash",
            table: "staff_invitations");

        migrationBuilder.AddColumn<bool>(
            name: "centrally_blocked",
            table: "staff_users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<long>(
            name: "minimum_revision",
            table: "staff_users",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<string>(
            name: "channel",
            table: "staff_sessions",
            type: "text",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<Guid>(
            name: "identity_link_id",
            table: "staff_sessions",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        migrationBuilder.AddColumn<Guid>(
            name: "installation_id",
            table: "staff_sessions",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "provider_expires_at",
            table: "staff_sessions",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

        migrationBuilder.AddColumn<long>(
            name: "provider_revision",
            table: "staff_sessions",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<string>(
            name: "provider_sid",
            table: "staff_sessions",
            type: "text",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<bool>(
            name: "second_factor",
            table: "staff_sessions",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "status_verified_at",
            table: "staff_sessions",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

        migrationBuilder.AddColumn<int>(
            name: "attempts",
            table: "staff_invitations",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "challenge_id",
            table: "staff_invitations",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "delivery_state",
            table: "staff_invitations",
            type: "text",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "masked_email",
            table: "staff_invitations",
            type: "text",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "next_attempt",
            table: "staff_invitations",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "version",
            table: "staff_invitations",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.CreateTable(
            name: "identity_links",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                staff_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                issuer = table.Column<string>(type: "text", nullable: false),
                subject = table.Column<string>(type: "text", nullable: false),
                linked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                link_acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                protection_acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                retired = table.Column<bool>(type: "boolean", nullable: false),
                profile_version = table.Column<long>(type: "bigint", nullable: false),
                contact_version = table.Column<long>(type: "bigint", nullable: false),
                projected_at = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_identity_links", x => x.id);
                table.ForeignKey(
                    name: "fk_identity_links_staff_users_staff_user_id",
                    column: x => x.staff_user_id,
                    principalTable: "staff_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "identity_streams",
            columns: table => new
            {
                issuer = table.Column<string>(type: "text", nullable: false),
                position = table.Column<long>(type: "bigint", nullable: false),
                uncertain = table.Column<bool>(type: "boolean", nullable: false),
                quarantined = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_identity_streams", x => x.issuer);
            });

        migrationBuilder.CreateIndex(
            name: "ix_staff_users_email_normalized",
            table: "staff_users",
            column: "email_normalized",
            filter: "email_normalized IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_staff_sessions_identity_link_id",
            table: "staff_sessions",
            column: "identity_link_id");

        migrationBuilder.CreateIndex(
            name: "ix_staff_sessions_provider_sid",
            table: "staff_sessions",
            column: "provider_sid",
            filter: "revoked_at IS NULL AND consumed_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_staff_invitations_next_attempt",
            table: "staff_invitations",
            column: "next_attempt",
            filter: "next_attempt IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_identity_links_issuer_subject",
            table: "identity_links",
            columns: new[] { "issuer", "subject" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_identity_links_staff_user_id",
            table: "identity_links",
            column: "staff_user_id",
            unique: true,
            filter: "NOT retired");

        migrationBuilder.AddForeignKey(
            name: "fk_staff_sessions_identity_links_identity_link_id",
            table: "staff_sessions",
            column: "identity_link_id",
            principalTable: "identity_links",
            principalColumn: "id",
            onDelete: ReferentialAction.Cascade);
        migrationBuilder.Sql("""
            CREATE POLICY staff_invitations_workshop_isolation ON staff_invitations
              USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY staff_invitations_delivery_scan ON staff_invitations FOR SELECT USING (
              nullif(current_setting('app.workshop_id', true), '') IS NULL AND
              next_attempt <= nullif(current_setting('app.invitation_cutoff', true), '')::timestamptz);
            CREATE POLICY staff_sessions_evidence ON staff_sessions FOR UPDATE USING (
              nullif(current_setting('app.workshop_id', true), '') IS NULL AND
              staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid AND
              provider_sid = nullif(current_setting('app.evidence_sid', true), ''));
            CREATE TABLE identity_attempts (
              handle text PRIMARY KEY, payload text, expires timestamptz NOT NULL, phase smallint NOT NULL DEFAULT 0);
            CREATE INDEX ON identity_attempts(expires);
            CREATE TABLE identity_app_attempts (
              handle text PRIMARY KEY, challenge text NOT NULL, channel text NOT NULL, installation uuid NOT NULL,
              fresh boolean NOT NULL, expires timestamptz NOT NULL, bound timestamptz, payload text,
              code text UNIQUE, staged_until timestamptz, consumed timestamptz);
            CREATE INDEX ON identity_app_attempts(expires);
            CREATE TABLE identity_bindings (
              issuer text NOT NULL, sid text NOT NULL, subject text NOT NULL, PRIMARY KEY(issuer,sid));
            CREATE TABLE identity_event_inbox (
              issuer text NOT NULL, event_id text NOT NULL, position bigint NOT NULL, digest text NOT NULL,
              payload text NOT NULL, received timestamptz NOT NULL, applied timestamptz,
              PRIMARY KEY(issuer,event_id), UNIQUE(issuer,position));
            CREATE TABLE identity_logout_inbox (
              issuer text NOT NULL, notice text NOT NULL, digest text NOT NULL, received timestamptz NOT NULL,
              PRIMARY KEY(issuer,notice));
            CREATE TABLE identity_tombstones (
              issuer text NOT NULL, subject text NOT NULL, sid text NOT NULL, retain_until timestamptz NOT NULL,
              PRIMARY KEY(issuer,subject,sid));
            CREATE TABLE identity_signals (
              link_id uuid REFERENCES identity_links NOT NULL, kind text NOT NULL, id uuid UNIQUE NOT NULL,
              attempts int NOT NULL DEFAULT 0, due timestamptz, PRIMARY KEY(link_id,kind));
            CREATE INDEX ON identity_signals(due) WHERE due IS NOT NULL;
            CREATE TABLE identity_terminations (
              issuer text NOT NULL, subject text NOT NULL, sid text NOT NULL, attempts int NOT NULL DEFAULT 0,
              due timestamptz, PRIMARY KEY(issuer,subject,sid));
            CREATE INDEX ON identity_terminations(due) WHERE due IS NOT NULL;
            CREATE TABLE identity_reviews (issuer text NOT NULL, subject text NOT NULL, case_id text NOT NULL,
              created timestamptz NOT NULL, PRIMARY KEY(issuer,case_id));
            CREATE TABLE identity_join_audit (invitation_id uuid PRIMARY KEY, link_id uuid REFERENCES identity_links NOT NULL,
              accepted timestamptz NOT NULL);
            CREATE TABLE identity_lease (id int PRIMARY KEY, holder uuid NOT NULL, expires timestamptz NOT NULL);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Account cutover requires a fresh database. Do not restore local credentials.");
}
