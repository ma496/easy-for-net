using System.Reflection;
using System.Text.Json;
using Backend.Features.Audit.Core;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Localization.Core;
using Backend.Features.Settings.Core;
using Backend.Features.Settings.Core.Entities;
using Backend.ShareData.Entities.Base;

namespace Backend.Tests.Features.Audit.Core;

/// <summary>
/// Checks that what the log stores as a code has a text for its screen, so an action, a kind or a field added
/// later is not left to its humanized name. The resource tests keep the other languages in step with English.
/// </summary>
public class AuditLogWordingTests(App app) : AppTestsBase(app)
{
    /// <summary>Kinds that get no entry of their own: they are folded into the account and the role.</summary>
    private static readonly Type[] _foldedKinds = [typeof(UserRole), typeof(RolePermission)];

    private ILocalizationResourceStore ResourceStore => Service<ILocalizationResourceStore>();

    [Fact]
    public void Every_Action_Has_A_Text()
        => AssertWorded("actions", Enum.GetNames<AuditAction>());

    [Fact]
    public void Every_Recorded_Kind_Has_A_Text()
        => AssertWorded("kinds", RecordedKinds().Select(type => type.Name));

    [Fact]
    public void Every_Recorded_Field_Has_A_Text()
    {
        // A setting is recorded property by property, in place of its one column.
        var columns = RecordedKinds()
            .Where(type => type != typeof(SettingValue))
            .SelectMany(type => DbContext.Model.FindEntityType(type)!.GetProperties())
            .Where(property => !property.IsPrimaryKey()
                               && property.PropertyInfo is { } info
                               && !info.IsDefined(typeof(AuditIgnoredAttribute)))
            .Select(property => property.Name);
        var settings = Service<ISettingDefinitionCatalogue>().GetAll()
            .Where(setting => setting.Type.Assembly == typeof(AppDbContext).Assembly)
            .SelectMany(setting => setting.Properties)
            .Select(property => property.Name);

        AssertWorded("fields", [.. columns, .. settings, IdentityAuditContributor.RolesField, IdentityAuditContributor.PermissionsField, SessionAuditFields.Tenant]);
    }

    [Fact]
    public void Every_Reason_Of_A_Refused_Sign_In_Has_A_Text()
        => AssertWorded("reasons",
        [
            SignInFailureReasons.UnknownAccount, SignInFailureReasons.WrongPassword,
            ErrorCodes.UserNotActive.Value, ErrorCodes.EmailNotVerified.Value, ErrorCodes.SessionAccessChanged.Value,
            ErrorCodes.TenantSuspended.Value, ErrorCodes.NotTenantMember.Value, ErrorCodes.TenantRequired.Value,
            ErrorCodes.TenantHostMismatch.Value, ErrorCodes.TenantHostRequired.Value, ErrorCodes.TenantNotFound.Value,
            ErrorCodes.SignInTicketInvalid.Value
        ]);

    /// <summary>Verifies that no two columns of the export share a header, since its rows are keyed by them.</summary>
    [Fact]
    public void The_Export_Headers_Differ_In_Every_Language()
    {
        string[] headers =
        [
            "table.columns.date", "page.auditLog.columns.action", "page.auditLog.columns.kind", "page.auditLog.columns.record",
            "page.auditLog.columns.recordId", "page.auditLog.columns.actor", "page.auditLog.columns.reason",
            "page.auditLog.columns.changes", "page.auditLog.columns.ipAddress", "page.auditLog.columns.browser"
        ];

        foreach (var culture in ResourceStore.ShippedCultures)
        {
            var texts = ResourceStore.GetResources(culture)!;
            headers.Select(header => texts[header]).Should().OnlyHaveUniqueItems($"a column would be lost from the export in '{culture}'");
        }
    }

    private IEnumerable<Type> RecordedKinds()
        => DbContext.Model.GetEntityTypes()
            .Select(entity => entity.ClrType)
            .Where(type => type.GetCustomAttribute<AuditedAttribute>(inherit: false) is not null && !_foldedKinds.Contains(type));

    private void AssertWorded(string group, IEnumerable<string> codes)
        => codes.Select(code => $"page.auditLog.{group}.{JsonNamingPolicy.CamelCase.ConvertName(code)}")
            .Except(ResourceStore.EnglishResources.Keys)
            .Should().BeEmpty("the audit log screen words them");
}
