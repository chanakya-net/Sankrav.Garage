using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217101319_EstimatesWorkAndHandover : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "approval_link_days",
            table: "workshop_document_settings",
            type: "integer",
            nullable: false,
            defaultValue: 3);

        migrationBuilder.AddColumn<bool>(
            name: "hide_prices_from_mechanics",
            table: "workshop_document_settings",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "approval_state",
            table: "jobs",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "None");

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "completed_at",
            table: "jobs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "delivered_at",
            table: "jobs",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "difference_reason",
            table: "jobs",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "external_bill_number",
            table: "jobs",
            type: "character varying(40)",
            maxLength: 40,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "approval_requests",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                token_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                recipient_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                recipient_email_masked = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                identity_check_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                email_status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                email_queued_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                first_opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                failed_identity_checks = table.Column<int>(type: "integer", nullable: false),
                locked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                sent_by = table.Column<Guid>(type: "uuid", nullable: false),
                sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                language = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                estimated_total_paise = table.Column<long>(type: "bigint", nullable: false),
                sender_changed_contact = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_approval_requests", x => x.id);
                table.UniqueConstraint("ak_approval_requests_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_approval_requests_document_versions",
                    columns: x => new { x.workshop_id, x.document_id },
                    principalTable: "document_versions",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_approval_requests_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_approval_requests_sent_by",
                    columns: x => new { x.workshop_id, x.sent_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "customer_changes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                field = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                from_masked = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                to_masked = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_customer_changes", x => x.id);
                table.ForeignKey(
                    name: "fk_customer_changes_customers",
                    columns: x => new { x.workshop_id, x.customer_id },
                    principalTable: "customers",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_customer_changes_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "favourites",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                reason_needed = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                impact_if_not_done = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                unit_price_paise = table.Column<long>(type: "bigint", nullable: false),
                created_by = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_favourites", x => x.id);
                table.UniqueConstraint("ak_favourites_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_favourites_created_by",
                    columns: x => new { x.workshop_id, x.created_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_favourites_workshop",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "staff_alerts",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                approved_count = table.Column<int>(type: "integer", nullable: true),
                declined_count = table.Column<int>(type: "integer", nullable: true),
                customer_comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                estimate_version = table.Column<int>(type: "integer", nullable: true),
                request_id = table.Column<Guid>(type: "uuid", nullable: true),
                approval_id = table.Column<Guid>(type: "uuid", nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                read_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_staff_alerts", x => x.id);
                table.ForeignKey(
                    name: "fk_staff_alerts_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_staff_alerts_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "approval_view_sessions",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                request_id = table.Column<Guid>(type: "uuid", nullable: false),
                session_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_approval_view_sessions", x => x.id);
                table.ForeignKey(
                    name: "fk_approval_view_sessions_requests",
                    columns: x => new { x.workshop_id, x.request_id },
                    principalTable: "approval_requests",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "approvals",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                request_id = table.Column<Guid>(type: "uuid", nullable: true),
                decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                approved_by_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                method = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                customer_comment = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                evidence_note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                recipient_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                client_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                client_agent = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                concern = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                recorded_by = table.Column<Guid>(type: "uuid", nullable: true),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_approvals", x => x.id);
                table.UniqueConstraint("ak_approvals_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_approvals_document_versions",
                    columns: x => new { x.workshop_id, x.document_id },
                    principalTable: "document_versions",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_approvals_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_approvals_recorded_by",
                    columns: x => new { x.workshop_id, x.recorded_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_approvals_requests",
                    columns: x => new { x.workshop_id, x.request_id },
                    principalTable: "approval_requests",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "job_lines",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                reason_needed = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                impact_if_not_done = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                planned_quantity = table.Column<decimal>(type: "numeric(8,3)", nullable: false),
                unit_price_paise = table.Column<long>(type: "bigint", nullable: true),
                proposed_by = table.Column<Guid>(type: "uuid", nullable: false),
                favourite_id = table.Column<Guid>(type: "uuid", nullable: true),
                attention = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                removed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_lines", x => x.id);
                table.UniqueConstraint("ak_job_lines_workshop_id_id", x => new { x.workshop_id, x.id });
                table.CheckConstraint("ck_job_lines_price", "unit_price_paise IS NULL OR unit_price_paise >= 0");
                table.CheckConstraint("ck_job_lines_quantity", "planned_quantity > 0");
                table.ForeignKey(
                    name: "fk_job_lines_favourites",
                    columns: x => new { x.workshop_id, x.favourite_id },
                    principalTable: "favourites",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_lines_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_lines_proposed_by",
                    columns: x => new { x.workshop_id, x.proposed_by },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "approval_lines",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                approval_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                quantity = table.Column<decimal>(type: "numeric(8,3)", nullable: false),
                unit_price_paise = table.Column<long>(type: "bigint", nullable: false),
                wording_hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                customer_note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_approval_lines", x => new { x.workshop_id, x.approval_id, x.job_line_id });
                table.ForeignKey(
                    name: "fk_approval_lines_approvals",
                    columns: x => new { x.workshop_id, x.approval_id },
                    principalTable: "approvals",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_approval_lines_job_lines",
                    columns: x => new { x.workshop_id, x.job_line_id },
                    principalTable: "job_lines",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "estimate_lines",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                document_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                sort_order = table.Column<int>(type: "integer", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                unit = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                quantity = table.Column<decimal>(type: "numeric(8,3)", nullable: false),
                unit_price_paise = table.Column<long>(type: "bigint", nullable: false),
                total_paise = table.Column<long>(type: "bigint", nullable: false),
                reason_needed = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                impact_if_not_done = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                needs_approval = table.Column<bool>(type: "boolean", nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                change = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                wording_hash = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_estimate_lines", x => new { x.workshop_id, x.document_id, x.job_line_id });
                table.ForeignKey(
                    name: "fk_estimate_lines_document_versions",
                    columns: x => new { x.workshop_id, x.document_id },
                    principalTable: "document_versions",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_estimate_lines_job_lines",
                    columns: x => new { x.workshop_id, x.job_line_id },
                    principalTable: "job_lines",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "work_entries",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                quantity = table.Column<decimal>(type: "numeric(8,3)", nullable: false),
                kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                on_declined_line = table.Column<bool>(type: "boolean", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_work_entries", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_work_entries_job_lines",
                    columns: x => new { x.workshop_id, x.job_line_id },
                    principalTable: "job_lines",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_entries_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_work_entries_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_approval_lines_workshop_job_line",
            table: "approval_lines",
            columns: new[] { "workshop_id", "job_line_id" });

        migrationBuilder.CreateIndex(
            name: "ix_approval_requests_expires_at_open",
            table: "approval_requests",
            column: "expires_at",
            filter: "status IN ('Sent', 'Opened')");

        migrationBuilder.CreateIndex(
            name: "ix_approval_requests_workshop_document",
            table: "approval_requests",
            columns: new[] { "workshop_id", "document_id" });

        migrationBuilder.CreateIndex(
            name: "ix_approval_requests_workshop_job_sent",
            table: "approval_requests",
            columns: new[] { "workshop_id", "job_id", "sent_at" });

        migrationBuilder.CreateIndex(
            name: "ix_approval_requests_workshop_sent_by",
            table: "approval_requests",
            columns: new[] { "workshop_id", "sent_by" });

        migrationBuilder.CreateIndex(
            name: "ux_approval_requests_one_open_per_job",
            table: "approval_requests",
            columns: new[] { "workshop_id", "job_id" },
            unique: true,
            filter: "status IN ('Sent', 'Opened')");

        migrationBuilder.CreateIndex(
            name: "ux_approval_requests_token_hash",
            table: "approval_requests",
            column: "token_hash",
            unique: true,
            filter: "token_hash IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_approval_view_sessions_expires_at",
            table: "approval_view_sessions",
            column: "expires_at");

        migrationBuilder.CreateIndex(
            name: "ix_approval_view_sessions_workshop_request",
            table: "approval_view_sessions",
            columns: new[] { "workshop_id", "request_id" });

        migrationBuilder.CreateIndex(
            name: "ux_approval_view_sessions_session_hash",
            table: "approval_view_sessions",
            column: "session_hash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_approvals_workshop_job_at",
            table: "approvals",
            columns: new[] { "workshop_id", "job_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_approvals_workshop_recorded_by",
            table: "approvals",
            columns: new[] { "workshop_id", "recorded_by" });

        migrationBuilder.CreateIndex(
            name: "ux_approvals_workshop_document",
            table: "approvals",
            columns: new[] { "workshop_id", "document_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_approvals_workshop_request",
            table: "approvals",
            columns: new[] { "workshop_id", "request_id" },
            unique: true,
            filter: "request_id IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "ix_customer_changes_workshop_customer_at",
            table: "customer_changes",
            columns: new[] { "workshop_id", "customer_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_customer_changes_workshop_member",
            table: "customer_changes",
            columns: new[] { "workshop_id", "member_id" });

        migrationBuilder.CreateIndex(
            name: "ix_estimate_lines_workshop_job_line",
            table: "estimate_lines",
            columns: new[] { "workshop_id", "job_line_id" });

        migrationBuilder.CreateIndex(
            name: "ix_favourites_workshop_created_by",
            table: "favourites",
            columns: new[] { "workshop_id", "created_by" });

        migrationBuilder.CreateIndex(
            name: "ix_favourites_workshop_description_live",
            table: "favourites",
            columns: new[] { "workshop_id", "description" },
            filter: "removed_at IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_job_lines_workshop_favourite",
            table: "job_lines",
            columns: new[] { "workshop_id", "favourite_id" });

        migrationBuilder.CreateIndex(
            name: "ix_job_lines_workshop_job_order",
            table: "job_lines",
            columns: new[] { "workshop_id", "job_id", "sort_order" });

        migrationBuilder.CreateIndex(
            name: "ix_job_lines_workshop_proposed_by",
            table: "job_lines",
            columns: new[] { "workshop_id", "proposed_by" });

        migrationBuilder.CreateIndex(
            name: "ix_staff_alerts_workshop_job",
            table: "staff_alerts",
            columns: new[] { "workshop_id", "job_id" });

        migrationBuilder.CreateIndex(
            name: "ix_staff_alerts_workshop_member_created",
            table: "staff_alerts",
            columns: new[] { "workshop_id", "member_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_work_entries_workshop_job_created",
            table: "work_entries",
            columns: new[] { "workshop_id", "job_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_work_entries_workshop_job_line",
            table: "work_entries",
            columns: new[] { "workshop_id", "job_line_id" });

        migrationBuilder.CreateIndex(
            name: "ix_work_entries_workshop_member",
            table: "work_entries",
            columns: new[] { "workshop_id", "member_id" });

        // Row-level security for every new workshop table. Frozen records (estimate lines, approvals, approval lines,
        // work entries) and the customer change log get only SELECT and INSERT policies, so PostgreSQL itself refuses
        // updates and deletes; scripts/db/local-garage-role.sql also revokes UPDATE and DELETE on them.
        // Approval requests and their view sessions are also readable by token hash (or, for the expiry worker, by
        // a cutoff) while no workshop is set, exactly like document links.
        migrationBuilder.Sql(
            """
            ALTER TABLE workshop_document_settings
                ADD CONSTRAINT ck_workshop_document_settings_approval_link_days CHECK (approval_link_days BETWEEN 1 AND 14);
            ALTER TABLE estimate_lines
                ADD CONSTRAINT ck_estimate_lines_quantity CHECK (quantity > 0),
                ADD CONSTRAINT ck_estimate_lines_amounts CHECK (unit_price_paise >= 0 AND total_paise >= 0);
            ALTER TABLE approval_lines
                ADD CONSTRAINT ck_approval_lines_amounts CHECK (quantity > 0 AND unit_price_paise >= 0);
            ALTER TABLE work_entries
                ADD CONSTRAINT ck_work_entries_quantity CHECK (quantity <> 0),
                ADD CONSTRAINT ck_work_entries_used_positive CHECK (kind <> 'Used' OR quantity > 0),
                ADD CONSTRAINT ck_work_entries_correction_reason CHECK (kind <> 'Correction' OR reason IS NOT NULL);
            ALTER TABLE approval_requests
                ADD CONSTRAINT ck_approval_requests_failures CHECK (failed_identity_checks BETWEEN 0 AND 5);
            ALTER TABLE favourites
                ADD CONSTRAINT ck_favourites_price CHECK (unit_price_paise >= 0);

            ALTER TABLE job_lines ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_lines FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_lines_workshop_isolation ON job_lines
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE favourites ENABLE ROW LEVEL SECURITY;
            ALTER TABLE favourites FORCE ROW LEVEL SECURITY;
            CREATE POLICY favourites_workshop_isolation ON favourites
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE estimate_lines ENABLE ROW LEVEL SECURITY;
            ALTER TABLE estimate_lines FORCE ROW LEVEL SECURITY;
            CREATE POLICY estimate_lines_select ON estimate_lines
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY estimate_lines_insert ON estimate_lines
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE approval_requests ENABLE ROW LEVEL SECURITY;
            ALTER TABLE approval_requests FORCE ROW LEVEL SECURITY;
            CREATE POLICY approval_requests_select ON approval_requests
                FOR SELECT
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND (
                            (
                                token_hash IS NOT NULL
                                AND token_hash = decode(nullif(current_setting('app.approval_token_hash', true), ''), 'hex')
                            )
                            OR (
                                status IN ('Sent', 'Opened')
                                AND expires_at <= nullif(current_setting('app.approval_expiry_cutoff', true), '')::timestamptz
                            )
                            OR (
                                status IN ('Sent', 'Opened')
                                AND email_status = 'Queued'
                                AND email_queued_at
                                    <= nullif(current_setting('app.approval_email_stale_cutoff', true), '')::timestamptz
                            )
                        )
                    )
                );
            CREATE POLICY approval_requests_insert ON approval_requests
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY approval_requests_update ON approval_requests
                FOR UPDATE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY approval_requests_delete ON approval_requests
                FOR DELETE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE approval_view_sessions ENABLE ROW LEVEL SECURITY;
            ALTER TABLE approval_view_sessions FORCE ROW LEVEL SECURITY;
            CREATE POLICY approval_view_sessions_select ON approval_view_sessions
                FOR SELECT
                USING (
                    workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid
                    OR (
                        nullif(current_setting('app.workshop_id', true), '') IS NULL
                        AND expires_at <= nullif(current_setting('app.approval_expiry_cutoff', true), '')::timestamptz
                    )
                );
            CREATE POLICY approval_view_sessions_insert ON approval_view_sessions
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY approval_view_sessions_update ON approval_view_sessions
                FOR UPDATE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY approval_view_sessions_delete ON approval_view_sessions
                FOR DELETE
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE approvals ENABLE ROW LEVEL SECURITY;
            ALTER TABLE approvals FORCE ROW LEVEL SECURITY;
            CREATE POLICY approvals_select ON approvals
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY approvals_insert ON approvals
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE approval_lines ENABLE ROW LEVEL SECURITY;
            ALTER TABLE approval_lines FORCE ROW LEVEL SECURITY;
            CREATE POLICY approval_lines_select ON approval_lines
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY approval_lines_insert ON approval_lines
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE work_entries ENABLE ROW LEVEL SECURITY;
            ALTER TABLE work_entries FORCE ROW LEVEL SECURITY;
            CREATE POLICY work_entries_select ON work_entries
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY work_entries_insert ON work_entries
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE staff_alerts ENABLE ROW LEVEL SECURITY;
            ALTER TABLE staff_alerts FORCE ROW LEVEL SECURITY;
            CREATE POLICY staff_alerts_workshop_isolation ON staff_alerts
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE customer_changes ENABLE ROW LEVEL SECURITY;
            ALTER TABLE customer_changes FORCE ROW LEVEL SECURITY;
            CREATE POLICY customer_changes_select ON customer_changes
                FOR SELECT
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            CREATE POLICY customer_changes_insert ON customer_changes
                FOR INSERT
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "approval_lines");

        migrationBuilder.DropTable(
            name: "approval_view_sessions");

        migrationBuilder.DropTable(
            name: "customer_changes");

        migrationBuilder.DropTable(
            name: "estimate_lines");

        migrationBuilder.DropTable(
            name: "staff_alerts");

        migrationBuilder.DropTable(
            name: "work_entries");

        migrationBuilder.DropTable(
            name: "approvals");

        migrationBuilder.DropTable(
            name: "job_lines");

        migrationBuilder.DropTable(
            name: "approval_requests");

        migrationBuilder.DropTable(
            name: "favourites");

        migrationBuilder.DropColumn(
            name: "approval_link_days",
            table: "workshop_document_settings");

        migrationBuilder.DropColumn(
            name: "hide_prices_from_mechanics",
            table: "workshop_document_settings");

        migrationBuilder.DropColumn(
            name: "approval_state",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "completed_at",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "delivered_at",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "difference_reason",
            table: "jobs");

        migrationBuilder.DropColumn(
            name: "external_bill_number",
            table: "jobs");
    }
}
