using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

/// <inheritdoc />
public partial class _20261224180450_AddAuditLog : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "audit");

        migrationBuilder.AddColumn<Guid>(
            name: "DeletedBy",
            schema: "tenancy",
            table: "Tenants",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "DeletedBy",
            schema: "tenancy",
            table: "TenantMemberships",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "DeletedBy",
            schema: "identity",
            table: "Roles",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "DeletedBy",
            schema: "notifications",
            table: "Notifications",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "DeletedBy",
            schema: "tenancy",
            table: "Editions",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AuditLogs",
            schema: "audit",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                TenantId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Action = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                EntityType = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                EntityId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                EntityName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                Changes = table.Column<string>(type: "jsonb", nullable: true),
                ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                ActorName = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                ActorIsPlatform = table.Column<bool>(type: "boolean", nullable: false),
                IpAddress = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                UserAgent = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuditLogs", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_CreatedAt",
            schema: "audit",
            table: "AuditLogs",
            column: "CreatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_AuditLogs_TenantId_CreatedAt_Id",
            schema: "audit",
            table: "AuditLogs",
            columns: new[] { "TenantId", "CreatedAt", "Id" },
            descending: new[] { false, true, true });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuditLogs",
            schema: "audit");

        migrationBuilder.DropColumn(
            name: "DeletedBy",
            schema: "tenancy",
            table: "Tenants");

        migrationBuilder.DropColumn(
            name: "DeletedBy",
            schema: "tenancy",
            table: "TenantMemberships");

        migrationBuilder.DropColumn(
            name: "DeletedBy",
            schema: "identity",
            table: "Roles");

        migrationBuilder.DropColumn(
            name: "DeletedBy",
            schema: "notifications",
            table: "Notifications");

        migrationBuilder.DropColumn(
            name: "DeletedBy",
            schema: "tenancy",
            table: "Editions");
    }
}
