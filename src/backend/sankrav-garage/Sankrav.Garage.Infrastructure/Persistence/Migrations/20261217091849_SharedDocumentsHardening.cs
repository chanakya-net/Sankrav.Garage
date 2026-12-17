using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217091849_SharedDocumentsHardening : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "code_queued_at",
            table: "document_links",
            type: "timestamp with time zone",
            nullable: false,
            defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "first_opened_at",
            table: "document_links",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_document_links_queued_active",
            table: "document_links",
            column: "code_queued_at",
            filter: "ended_at IS NULL AND code_email_status = 'Queued'");

        migrationBuilder.Sql(
            """
            UPDATE document_links SET code_queued_at = created_at WHERE code_queued_at = '-infinity'::timestamptz OR code_queued_at < '1970-01-01'::timestamptz;

            -- Enforce document immutability in EVERY environment via FORCE ROW LEVEL SECURITY:
            -- only SELECT and INSERT policies exist (no UPDATE or DELETE policy), so PostgreSQL
            -- itself rejects updates/deletes for every non-BYPASSRLS role regardless of role grants.
            DROP POLICY IF EXISTS document_versions_workshop_isolation ON document_versions;
            CREATE POLICY document_versions_select ON document_versions
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY document_versions_insert ON document_versions
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            DROP POLICY IF EXISTS document_photos_workshop_isolation ON document_photos;
            CREATE POLICY document_photos_select ON document_photos
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY document_photos_insert ON document_photos
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            DROP POLICY IF EXISTS document_links_select ON document_links;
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
                            OR (
                                ended_at IS NULL
                                AND code_email_status = 'Queued'
                                AND code_queued_at <= nullif(current_setting('app.document_cleanup_cutoff', true), '')::timestamptz
                            )
                        )
                    )
                );
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP POLICY IF EXISTS document_versions_select ON document_versions;
            DROP POLICY IF EXISTS document_versions_insert ON document_versions;
            CREATE POLICY document_versions_workshop_isolation ON document_versions
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            DROP POLICY IF EXISTS document_photos_select ON document_photos;
            DROP POLICY IF EXISTS document_photos_insert ON document_photos;
            CREATE POLICY document_photos_workshop_isolation ON document_photos
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            DROP POLICY IF EXISTS document_links_select ON document_links;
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
            """);

        migrationBuilder.DropIndex(
            name: "ix_document_links_queued_active",
            table: "document_links");

        migrationBuilder.DropColumn(
            name: "code_queued_at",
            table: "document_links");

        migrationBuilder.DropColumn(
            name: "first_opened_at",
            table: "document_links");
    }
}
