using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

/// <inheritdoc />
public partial class _20261221233822_PendingEmail : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PendingEmail",
            schema: "identity",
            table: "Users",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PendingEmailNormalized",
            schema: "identity",
            table: "Users",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Target",
            schema: "identity",
            table: "Tokens",
            type: "text",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PendingEmail",
            schema: "identity",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "PendingEmailNormalized",
            schema: "identity",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "Target",
            schema: "identity",
            table: "Tokens");
    }
}
