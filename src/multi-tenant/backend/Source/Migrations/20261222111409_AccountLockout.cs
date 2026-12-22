using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

/// <inheritdoc />
public partial class _20261222111409_AccountLockout : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "AccessFailedCount",
            schema: "identity",
            table: "Users",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "ConsecutiveLockouts",
            schema: "identity",
            table: "Users",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "LockoutEnd",
            schema: "identity",
            table: "Users",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AccessFailedCount",
            schema: "identity",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "ConsecutiveLockouts",
            schema: "identity",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "LockoutEnd",
            schema: "identity",
            table: "Users");
    }
}
