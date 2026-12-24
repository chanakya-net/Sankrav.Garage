using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261224210511_CustomerConsent : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "consent_answer_id",
            table: "job_messages",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "consent_answered_at",
            table: "job_messages",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "consent_notice",
            table: "job_messages",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "held_back",
            table: "job_messages",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<bool>(
            name: "messages_allowed",
            table: "customers",
            type: "boolean",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "messages_answer_id",
            table: "customers",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "messages_answered_at",
            table: "customers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "messages_answered_by",
            table: "customers",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "messages_notice",
            table: "customers",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "ix_customers_messages_answered_by",
            table: "customers",
            columns: new[] { "workshop_id", "messages_answered_by" });

        migrationBuilder.AddForeignKey(
            name: "fk_customers_messages_answered_by",
            table: "customers",
            columns: new[] { "workshop_id", "messages_answered_by" },
            principalTable: "workshop_members",
            principalColumns: new[] { "workshop_id", "id" },
            onDelete: ReferentialAction.Restrict);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Keep the customers' answers about messages when rolling the application back.");
}
