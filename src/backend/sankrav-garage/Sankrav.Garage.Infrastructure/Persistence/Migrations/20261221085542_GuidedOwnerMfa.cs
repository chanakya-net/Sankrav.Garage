using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261221085542_GuidedOwnerMfa : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "require_mfa",
            table: "identity_app_attempts",
            type: "boolean",
            nullable: false,
            defaultValue: false);
    }

    /// <inheritdoc />
    // Keep the additive column when rolling the application back. Dropping it could silently
    // downgrade an unexpired app attempt, or partially roll back a refused credential cutover.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Preserve MFA requirements on in-flight app sign-ins.");
}
