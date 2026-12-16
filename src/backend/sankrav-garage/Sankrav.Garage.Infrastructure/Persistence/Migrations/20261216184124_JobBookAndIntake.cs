using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261216184124_JobBookAndIntake : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "job_ageing_days",
            table: "workshops",
            type: "integer",
            nullable: false,
            defaultValue: 7);

        migrationBuilder.AddUniqueConstraint(
            name: "ak_workshop_members_workshop_id_id",
            table: "workshop_members",
            columns: new[] { "workshop_id", "id" });

        migrationBuilder.CreateTable(
            name: "customers",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                phone = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                phone_normalized = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_customers", x => x.id);
                table.UniqueConstraint("ak_customers_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_customers_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "job_number_counters",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                last_value = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_number_counters", x => x.workshop_id);
                table.ForeignKey(
                    name: "fk_job_number_counters_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "request_keys",
            columns: table => new
            {
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                scope = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                key = table.Column<Guid>(type: "uuid", nullable: false),
                content_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                result_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_request_keys", x => new { x.workshop_id, x.scope, x.key });
                table.ForeignKey(
                    name: "fk_request_keys_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "vehicles",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                registration_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                registration_normalized = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                make_model = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_vehicles", x => x.id);
                table.UniqueConstraint("ak_vehicles_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_vehicles_customers",
                    columns: x => new { x.workshop_id, x.customer_id },
                    principalTable: "customers",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "jobs",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                work_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                delay_reason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                revision = table.Column<int>(type: "integer", nullable: false),
                expected_handover = table.Column<DateOnly>(type: "date", nullable: true),
                opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                vehicle_id = table.Column<Guid>(type: "uuid", nullable: false),
                customer_name_at_intake = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                customer_phone_at_intake = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                registration_at_intake = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                registration_normalized_at_intake = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                make_model_at_intake = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                assigned_member_id = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_jobs", x => x.id);
                table.UniqueConstraint("ak_jobs_workshop_id_id", x => new { x.workshop_id, x.id });
                table.ForeignKey(
                    name: "fk_jobs_assigned_member",
                    columns: x => new { x.workshop_id, x.assigned_member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_jobs_customers",
                    columns: x => new { x.workshop_id, x.customer_id },
                    principalTable: "customers",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_jobs_vehicles",
                    columns: x => new { x.workshop_id, x.vehicle_id },
                    principalTable: "vehicles",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "job_events",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                change = table.Column<string>(type: "jsonb", nullable: false),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_events", x => x.id);
                table.ForeignKey(
                    name: "fk_job_events_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_events_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "job_intakes",
            columns: table => new
            {
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                odometer_km = table.Column<int>(type: "integer", nullable: true),
                fuel_level = table.Column<int>(type: "integer", nullable: true),
                complaint = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                requested_work = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                belongings = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                existing_damage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_intakes", x => x.job_id);
                table.ForeignKey(
                    name: "fk_job_intakes_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "job_notes",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                job_id = table.Column<Guid>(type: "uuid", nullable: false),
                body = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                member_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_job_notes", x => x.id);
                table.ForeignKey(
                    name: "fk_job_notes_jobs",
                    columns: x => new { x.workshop_id, x.job_id },
                    principalTable: "jobs",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "fk_job_notes_member",
                    columns: x => new { x.workshop_id, x.member_id },
                    principalTable: "workshop_members",
                    principalColumns: new[] { "workshop_id", "id" },
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "ix_customers_workshop_name",
            table: "customers",
            columns: new[] { "workshop_id", "name" });

        migrationBuilder.CreateIndex(
            name: "ix_customers_workshop_phone",
            table: "customers",
            columns: new[] { "workshop_id", "phone_normalized" });

        migrationBuilder.CreateIndex(
            name: "ix_job_events_workshop_job_at",
            table: "job_events",
            columns: new[] { "workshop_id", "job_id", "at" });

        migrationBuilder.CreateIndex(
            name: "ix_job_events_workshop_member",
            table: "job_events",
            columns: new[] { "workshop_id", "member_id" });

        migrationBuilder.CreateIndex(
            name: "ux_job_intakes_workshop_job",
            table: "job_intakes",
            columns: new[] { "workshop_id", "job_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_job_notes_workshop_job_created",
            table: "job_notes",
            columns: new[] { "workshop_id", "job_id", "created_at" });

        migrationBuilder.CreateIndex(
            name: "ix_job_notes_workshop_member",
            table: "job_notes",
            columns: new[] { "workshop_id", "member_id" });

        migrationBuilder.CreateIndex(
            name: "ix_jobs_workshop_assigned_member",
            table: "jobs",
            columns: new[] { "workshop_id", "assigned_member_id" });

        migrationBuilder.CreateIndex(
            name: "ix_jobs_workshop_customer",
            table: "jobs",
            columns: new[] { "workshop_id", "customer_id" });

        migrationBuilder.CreateIndex(
            name: "ix_jobs_workshop_status_opened",
            table: "jobs",
            columns: new[] { "workshop_id", "work_status", "opened_at" });

        migrationBuilder.CreateIndex(
            name: "ix_jobs_workshop_vehicle_opened",
            table: "jobs",
            columns: new[] { "workshop_id", "vehicle_id", "opened_at" });

        migrationBuilder.CreateIndex(
            name: "ux_jobs_workshop_job_number",
            table: "jobs",
            columns: new[] { "workshop_id", "job_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_vehicles_workshop_customer",
            table: "vehicles",
            columns: new[] { "workshop_id", "customer_id" });

        migrationBuilder.CreateIndex(
            name: "ix_vehicles_workshop_registration",
            table: "vehicles",
            columns: new[] { "workshop_id", "registration_normalized" });

        // Every job-book table is workshop data: FORCE row-level security, scoped by the transaction-local
        // app.workshop_id setting. An unset setting matches nothing (fail closed).
        migrationBuilder.Sql("""
            ALTER TABLE customers ENABLE ROW LEVEL SECURITY;
            ALTER TABLE customers FORCE ROW LEVEL SECURITY;
            CREATE POLICY customers_workshop_isolation ON customers
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE vehicles ENABLE ROW LEVEL SECURITY;
            ALTER TABLE vehicles FORCE ROW LEVEL SECURITY;
            CREATE POLICY vehicles_workshop_isolation ON vehicles
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE jobs ENABLE ROW LEVEL SECURITY;
            ALTER TABLE jobs FORCE ROW LEVEL SECURITY;
            CREATE POLICY jobs_workshop_isolation ON jobs
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE job_intakes ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_intakes FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_intakes_workshop_isolation ON job_intakes
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE job_notes ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_notes FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_notes_workshop_isolation ON job_notes
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE job_events ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_events FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_events_workshop_isolation ON job_events
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE job_number_counters ENABLE ROW LEVEL SECURITY;
            ALTER TABLE job_number_counters FORCE ROW LEVEL SECURITY;
            CREATE POLICY job_number_counters_workshop_isolation ON job_number_counters
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);

            ALTER TABLE request_keys ENABLE ROW LEVEL SECURITY;
            ALTER TABLE request_keys FORCE ROW LEVEL SECURITY;
            CREATE POLICY request_keys_workshop_isolation ON request_keys
                USING (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid)
                WITH CHECK (workshop_id = nullif(current_setting('app.workshop_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "job_events");

        migrationBuilder.DropTable(
            name: "job_intakes");

        migrationBuilder.DropTable(
            name: "job_notes");

        migrationBuilder.DropTable(
            name: "job_number_counters");

        migrationBuilder.DropTable(
            name: "request_keys");

        migrationBuilder.DropTable(
            name: "jobs");

        migrationBuilder.DropTable(
            name: "vehicles");

        migrationBuilder.DropTable(
            name: "customers");

        migrationBuilder.DropUniqueConstraint(
            name: "ak_workshop_members_workshop_id_id",
            table: "workshop_members");

        migrationBuilder.DropColumn(
            name: "job_ageing_days",
            table: "workshops");
    }
}
