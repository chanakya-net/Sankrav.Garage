using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216162124_Baseline : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "rate_limit_buckets",
            columns: table => new
            {
                policy_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                bucket_key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                window_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                window_seconds = table.Column<int>(type: "integer", nullable: false),
                count = table.Column<int>(type: "integer", nullable: false),
                blocked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_rate_limit_buckets", x => new { x.policy_id, x.bucket_key });
            });

        migrationBuilder.CreateTable(
            name: "staff_users",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                display_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                email_normalized = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                email_verified = table.Column<bool>(type: "boolean", nullable: false),
                phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                phone_verified = table.Column<bool>(type: "boolean", nullable: false),
                password_hash = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                security_version = table.Column<long>(type: "bigint", nullable: false),
                is_active = table.Column<bool>(type: "boolean", nullable: false),
                failed_code_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                code_cooldown_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_staff_users", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "workshops",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                address = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                document_language = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_workshops", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "auth_verification_codes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                staff_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                purpose = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                code_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                attempt_count = table.Column<int>(type: "integer", nullable: false),
                pending_display_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                pending_phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_auth_verification_codes", x => x.id);
                table.ForeignKey(
                    name: "fk_auth_verification_codes_staff_users_staff_user_id",
                    column: x => x.staff_user_id,
                    principalTable: "staff_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "staff_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                family_id = table.Column<Guid>(type: "uuid", nullable: false),
                staff_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: true),
                security_version = table.Column<long>(type: "bigint", nullable: false),
                refresh_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                parent_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                consumed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                revocation_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_staff_sessions", x => x.id);
                table.ForeignKey(
                    name: "fk_staff_sessions_staff_users_staff_user_id",
                    column: x => x.staff_user_id,
                    principalTable: "staff_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_staff_sessions_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "workshop_members",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                staff_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_workshop_members", x => x.id);
                table.ForeignKey(
                    name: "fk_workshop_members_staff_users_staff_user_id",
                    column: x => x.staff_user_id,
                    principalTable: "staff_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_workshop_members_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "staff_invitations",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                invited_by_member_id = table.Column<Guid>(type: "uuid", nullable: false),
                email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                email_normalized = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                role = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                accepted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                accepted_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_staff_invitations", x => x.id);
                table.ForeignKey(
                    name: "fk_staff_invitations_workshop_members_invited_by_member_id",
                    column: x => x.invited_by_member_id,
                    principalTable: "workshop_members",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_staff_invitations_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_auth_verification_codes_user_purpose_created",
            table: "auth_verification_codes",
            columns: new[] { "staff_user_id", "purpose", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_rate_limit_buckets_expires_at",
            table: "rate_limit_buckets",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ix_staff_invitations_invited_by_member_id",
            table: "staff_invitations",
            column: "invited_by_member_id");

        migrationBuilder.CreateIndex(
            name: "ix_staff_invitations_workshop_expires",
            table: "staff_invitations",
            columns: new[] { "workshop_id", "expires_at" });

        migrationBuilder.CreateIndex(
            name: "ux_staff_invitations_token_hash",
            table: "staff_invitations",
            column: "token_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_staff_sessions_family_id",
            table: "staff_sessions",
            column: "family_id");

        migrationBuilder.CreateIndex(
            name: "ix_staff_sessions_user_revoked",
            table: "staff_sessions",
            columns: new[] { "staff_user_id", "revoked_at" });

        migrationBuilder.CreateIndex(
            name: "ix_staff_sessions_workshop_user",
            table: "staff_sessions",
            columns: new[] { "workshop_id", "staff_user_id" });

        migrationBuilder.CreateIndex(
            name: "ux_staff_sessions_refresh_hash",
            table: "staff_sessions",
            column: "refresh_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_staff_users_email_normalized",
            table: "staff_users",
            column: "email_normalized",
            unique: true,
            filter: "email_normalized IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_workshop_members_user_status",
            table: "workshop_members",
            columns: new[] { "staff_user_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ix_workshop_members_workshop_status",
            table: "workshop_members",
            columns: new[] { "workshop_id", "status" });

        migrationBuilder.CreateIndex(
            name: "ux_workshop_members_active_pair",
            table: "workshop_members",
            columns: new[] { "workshop_id", "staff_user_id" },
            unique: true,
            filter: "status = 'Active'");

        migrationBuilder.Sql("""
            ALTER TABLE workshops ENABLE ROW LEVEL SECURITY;
            ALTER TABLE workshops FORCE ROW LEVEL SECURITY;
            CREATE POLICY workshops_workshop_isolation ON workshops
                USING (
                    id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND EXISTS (
                            SELECT 1
                            FROM workshop_members wm
                            WHERE wm.workshop_id = workshops.id
                              AND wm.staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                              AND wm.status = 'Active'
                        )
                    )
                )
                WITH CHECK (
                    id = nullif(current_setting('app.workshop_id', true), '')::uuid
                );

            ALTER TABLE workshop_members ENABLE ROW LEVEL SECURITY;
            ALTER TABLE workshop_members FORCE ROW LEVEL SECURITY;
            CREATE POLICY workshop_members_workshop_isolation ON workshop_members
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                    )
                )
                WITH CHECK (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                );

            ALTER TABLE staff_invitations ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staff_invitations FORCE ROW LEVEL SECURITY;
            CREATE POLICY staff_invitations_workshop_isolation ON staff_invitations
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND token_hash = decode(nullif(current_setting('app.invitation_token_hash', true), ''), 'hex')
                    )
                )
                WITH CHECK (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND token_hash = decode(nullif(current_setting('app.invitation_token_hash', true), ''), 'hex')
                    )
                );

            ALTER TABLE staff_sessions ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staff_sessions FORCE ROW LEVEL SECURITY;
            CREATE POLICY staff_sessions_select ON staff_sessions
                FOR SELECT
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (
                            staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                            OR refresh_hash = decode(nullif(current_setting('app.session_refresh_hash', true), ''), 'hex')
                            OR family_id = nullif(current_setting('app.session_family_id', true), '')::uuid
                        )
                    )
                );
            CREATE POLICY staff_sessions_insert ON staff_sessions
                FOR INSERT
                WITH CHECK (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        workshop_id IS NULL
                        AND nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                    )
                );
            CREATE POLICY staff_sessions_update ON staff_sessions
                FOR UPDATE
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (
                            staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                            OR refresh_hash = decode(nullif(current_setting('app.session_refresh_hash', true), ''), 'hex')
                            OR family_id = nullif(current_setting('app.session_family_id', true), '')::uuid
                        )
                    )
                )
                WITH CHECK (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        workshop_id IS NULL
                        AND nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                    )
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (revoked_at IS NOT NULL OR consumed_at IS NOT NULL)
                        AND (
                            staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid
                            OR refresh_hash = decode(nullif(current_setting('app.session_refresh_hash', true), ''), 'hex')
                            OR family_id = nullif(current_setting('app.session_family_id', true), '')::uuid
                        )
                    )
                );
            CREATE POLICY staff_sessions_delete ON staff_sessions
                FOR DELETE
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                );
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "auth_verification_codes");

        migrationBuilder.DropTable(
            name: "rate_limit_buckets");

        migrationBuilder.DropTable(
            name: "staff_invitations");

        migrationBuilder.DropTable(
            name: "staff_sessions");

        migrationBuilder.DropTable(
            name: "workshop_members");

        migrationBuilder.DropTable(
            name: "staff_users");

        migrationBuilder.DropTable(
            name: "workshops");
    }
}
