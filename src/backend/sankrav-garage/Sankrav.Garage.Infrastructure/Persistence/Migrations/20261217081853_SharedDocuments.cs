using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217081853_SharedDocuments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<Guid>(
            name: "member_id",
            table: "job_events",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<string>(
            name: "email",
            table: "customers",
            type: "character varying(254)",
            maxLength: 254,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "document_versions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                version = table.Column<int>(type: "integer", nullable: false),
                schema_version = table.Column<int>(type: "integer", nullable: false),
                content = table.Column<string>(type: "jsonb", nullable: false),
                content_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                language = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_versions", x => x.id);
                table.UniqueConstraint("ak_document_versions_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_document_versions_created_by",
                    columns: x => new { x.workshop_id, x.created_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_versions_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "workshop_document_settings",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                link_default_days = table.Column<int>(type: "integer", nullable: false),
                delete_after_delivery_default = table.Column<bool>(type: "boolean", nullable: false),
                delete_after_delivery_days = table.Column<int>(type: "integer", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_workshop_document_settings", x => x.workshop_id);
                table.ForeignKey(
                    name: "fk_workshop_document_settings_workshop",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "document_links",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                recipient_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                recipient_email_masked = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                access_code_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                code_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                code_email_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                failed_attempts = table.Column<int>(type: "integer", nullable: false),
                daily_failed_attempts = table.Column<int>(type: "integer", nullable: false),
                daily_failed_window_start = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                locked_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                locked_until_resend = table.Column<bool>(type: "boolean", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                delete_after_delivery_days = table.Column<int>(type: "integer", nullable: true),
                ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                end_reason = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_links", x => x.id);
                table.UniqueConstraint("ak_document_links_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_document_links_created_by",
                    columns: x => new { x.workshop_id, x.created_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_links_document_versions",
                    columns: x => new { x.workshop_id, x.document_id },
                    principalTable: "document_versions",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_document_links_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document_photos",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                source_photo_id = table.Column<Guid>(type: "uuid", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                blob_path = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                content_hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                bytes = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_photos", x => new { x.workshop_id, x.document_id, x.source_photo_id });
                table.ForeignKey(
                    name: "fk_document_photos_document_versions",
                    columns: x => new { x.workshop_id, x.document_id },
                    principalTable: "document_versions",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "document_view_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                link_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_document_view_sessions", x => x.id);
                table.ForeignKey(
                    name: "fk_document_view_sessions_links",
                    columns: x => new { x.workshop_id, x.link_id },
                    principalTable: "document_links",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_document_links_ends_at_active",
            table: "document_links",
            column: "ends_at",
            filter: "ended_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_document_links_workshop_created_by",
            table: "document_links",
            columns: new[] { "workshop_id", "created_by" });

        migrationBuilder.CreateIndex(
            name: "ix_document_links_workshop_document_created",
            table: "document_links",
            columns: new[] { "workshop_id", "document_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_document_links_workshop_job",
            table: "document_links",
            columns: new[] { "workshop_id", "job_id" });

        migrationBuilder.CreateIndex(
            name: "ux_document_links_token_hash",
            table: "document_links",
            column: "token_hash",
            unique: true,
            filter: "token_hash IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_document_photos_workshop_document_order",
            table: "document_photos",
            columns: new[] { "workshop_id", "document_id", "sort_order" });

        migrationBuilder.CreateIndex(
            name: "ix_document_versions_workshop_created_by",
            table: "document_versions",
            columns: new[] { "workshop_id", "created_by" });

        migrationBuilder.CreateIndex(
            name: "ix_document_versions_workshop_job_created",
            table: "document_versions",
            columns: new[] { "workshop_id", "job_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ux_document_versions_workshop_job_kind_version",
            table: "document_versions",
            columns: new[] { "workshop_id", "job_id", "kind", "version" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_document_view_sessions_expires_at",
            table: "document_view_sessions",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ix_document_view_sessions_workshop_link",
            table: "document_view_sessions",
            columns: new[] { "workshop_id", "link_id" });

        migrationBuilder.CreateIndex(
            name: "ux_document_view_sessions_session_hash",
            table: "document_view_sessions",
            column: "session_hash",
            unique: true);

        migrationBuilder.Sql(
            """
            ALTER TABLE workshop_document_settings
                ADD CONSTRAINT ck_workshop_document_settings_link_days
                    CHECK (link_default_days BETWEEN 1 AND 60),
                ADD CONSTRAINT ck_workshop_document_settings_delivery_days
                    CHECK (delete_after_delivery_days BETWEEN 1 AND 60);

            ALTER TABLE document_links
                ADD CONSTRAINT ck_document_links_delivery_days
                    CHECK (delete_after_delivery_days IS NULL OR delete_after_delivery_days BETWEEN 1 AND 60),
                ADD CONSTRAINT ck_document_links_ends_before_expires
                    CHECK (ends_at <= expires_at);

            ALTER TABLE workshop_document_settings ENABLE ROW LEVEL SECURITY;
            ALTER TABLE workshop_document_settings FORCE ROW LEVEL SECURITY;
            CREATE POLICY workshop_document_settings_workshop_isolation ON workshop_document_settings
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE document_versions ENABLE ROW LEVEL SECURITY;
            ALTER TABLE document_versions FORCE ROW LEVEL SECURITY;
            CREATE POLICY document_versions_workshop_isolation ON document_versions
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE document_photos ENABLE ROW LEVEL SECURITY;
            ALTER TABLE document_photos FORCE ROW LEVEL SECURITY;
            CREATE POLICY document_photos_workshop_isolation ON document_photos
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE document_links ENABLE ROW LEVEL SECURITY;
            ALTER TABLE document_links FORCE ROW LEVEL SECURITY;
            CREATE POLICY document_links_select ON document_links
                FOR SELECT
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (
                            (
                                token_hash IS NOT NULL
                                AND token_hash = decode(nullif(current_setting('app.document_link_token_hash', true), ''), 'hex')
                            )
                            OR (
                                ended_at IS NULL
                                AND ends_at <= nullif(current_setting('app.document_cleanup_cutoff', true), '')::timestamptz
                            )
                        )
                    )
                );
            CREATE POLICY document_links_insert ON document_links
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY document_links_update ON document_links
                FOR UPDATE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY document_links_delete ON document_links
                FOR DELETE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE document_view_sessions ENABLE ROW LEVEL SECURITY;
            ALTER TABLE document_view_sessions FORCE ROW LEVEL SECURITY;
            CREATE POLICY document_view_sessions_select ON document_view_sessions
                FOR SELECT
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND expires_at <= nullif(current_setting('app.document_cleanup_cutoff', true), '')::timestamptz
                    )
                );
            CREATE POLICY document_view_sessions_insert ON document_view_sessions
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY document_view_sessions_update ON document_view_sessions
                FOR UPDATE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY document_view_sessions_delete ON document_view_sessions
                FOR DELETE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "document_photos");

        migrationBuilder.DropTable(
            name: "document_view_sessions");

        migrationBuilder.DropTable(
            name: "workshop_document_settings");

        migrationBuilder.DropTable(
            name: "document_links");

        migrationBuilder.DropTable(
            name: "document_versions");

        migrationBuilder.DropColumn(
            name: "email",
            table: "customers");

        migrationBuilder.AlterColumn<Guid>(
            name: "member_id",
            table: "job_events",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);
    }
}
