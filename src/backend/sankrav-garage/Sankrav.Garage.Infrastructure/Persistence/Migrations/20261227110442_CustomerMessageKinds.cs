using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Sankrav.Garage.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261227110442_CustomerMessageKinds : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "ux_job_messages_once",
            table: "job_messages");

        migrationBuilder.AlterColumn<string>(
            name: "kind",
            table: "job_messages",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "JobReceived",
            oldClrType: typeof(string),
            oldType: "character varying(32)",
            oldMaxLength: 32);

        migrationBuilder.AddColumn<DateOnly>(
            name: "handover_date",
            table: "job_messages",
            type: "date",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "subject",
            table: "job_messages",
            type: "character varying(32)",
            maxLength: 32,
            nullable: false,
            defaultValue: "JobReceived");

        migrationBuilder.CreateIndex(
            name: "ux_job_messages_delay_once",
            table: "job_messages",
            columns: new[] { "workshop_id", "job_id", "recipient_phone", "handover_date" },
            unique: true,
            filter: "subject = 'JobDelayed' AND status <> 'Failed'");

        migrationBuilder.CreateIndex(
            name: "ux_job_messages_once",
            table: "job_messages",
            columns: new[] { "workshop_id", "job_id", "subject", "recipient_phone" },
            unique: true,
            filter: "subject <> 'JobDelayed' AND status <> 'Failed'");
    }

    /// <inheritdoc />
    // The version before this one runs with these columns and indexes in place.
    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Keep the customer messages when rolling the application back.");
}
