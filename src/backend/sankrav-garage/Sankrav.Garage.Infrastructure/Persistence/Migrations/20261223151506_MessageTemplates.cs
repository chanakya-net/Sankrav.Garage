using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261223151506_MessageTemplates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "message_templates",
            columns: table => new
            {
                key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                locale = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                variant = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                number = table.Column<int>(type: "integer", nullable: false),
                definition = table.Column<string>(type: "jsonb", nullable: false),
                downloaded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("pk_message_templates", x => new { x.key, x.locale, x.variant, x.number });
            });
    }

    /// <inheritdoc />
    // Additive only, so an older application runs with this table in place. Dropping it could partially roll back
    // a refused credential cutover.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Keep message_templates when rolling the application back.");
}
