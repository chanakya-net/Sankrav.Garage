using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261217185114_WorkshopCreationKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "workshop_creation_keys",
            columns: table => new
            {
                staff_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                key = table.Column<Guid>(type: "uuid", nullable: false),
                content_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                workshop_id = table.Column<Guid>(type: "uuid", nullable: false),
                created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_workshop_creation_keys", x => new { x.staff_user_id, x.key });
                table.ForeignKey(
                    name: "fk_workshop_creation_keys_staff_users_staff_user_id",
                    column: x => x.staff_user_id,
                    principalTable: "staff_users",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "fk_workshop_creation_keys_workshops_workshop_id",
                    column: x => x.workshop_id,
                    principalTable: "workshops",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_workshop_creation_keys_workshop_id",
            table: "workshop_creation_keys",
            column: "workshop_id");

        // Additive only: a new, empty table; no existing row or column changes, so it is safe on a live database.
        // The key is claimed before the workshop row is inserted in the same transaction, so the workshop foreign
        // key is checked at commit. The table belongs to the signed-in user (no workshop exists when a key is
        // claimed), so it is isolated by app.staff_user_id and is insert-only: SELECT and INSERT policies only,
        // plus REVOKE UPDATE, DELETE for the runtime role in scripts/db/local-garage-role.sql.
        migrationBuilder.Sql(
            """
            ALTER TABLE workshop_creation_keys
                ALTER CONSTRAINT fk_workshop_creation_keys_workshops_workshop_id DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE workshop_creation_keys ENABLE ROW LEVEL SECURITY;
            ALTER TABLE workshop_creation_keys FORCE ROW LEVEL SECURITY;
            CREATE POLICY workshop_creation_keys_select ON workshop_creation_keys
                FOR SELECT
                USING (staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid);
            CREATE POLICY workshop_creation_keys_insert ON workshop_creation_keys
                FOR INSERT
                WITH CHECK (staff_user_id = nullif(current_setting('app.staff_user_id', true), '')::uuid);
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "workshop_creation_keys");
    }
}
