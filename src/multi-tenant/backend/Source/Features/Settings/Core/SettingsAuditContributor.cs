using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Backend.Features.Audit.Core;
using Backend.Features.Settings.Core.Entities;
using Microsoft.AspNetCore.DataProtection;

namespace Backend.Features.Settings.Core;

/// <summary>
/// Records a stored setting property by property: each overridden property is a field of the entry, named
/// as the API names it.
/// </summary>
/// <remarks>
/// A <see cref="SecretSettingAttribute"/> property says only that it changed, and so does a stored
/// property its class no longer declares, because it may have been a secret. Every save encrypts the
/// secrets again, and the same secret never encrypts to the same text twice, so the decrypted values
/// decide whether one changed. Neither form is ever put in an entry.
/// </remarks>
/// <param name="catalogue">Says what each setting declares.</param>
/// <param name="dataProtectionProvider">Decrypts the secrets to compare them.</param>
sealed class SettingsAuditContributor(ISettingDefinitionCatalogue catalogue, IDataProtectionProvider dataProtectionProvider)
    : IAuditContributor
{
    /// <inheritdoc />
    public Task ContributeAsync(AuditSave save, CancellationToken cancellationToken)
    {
        foreach (var draft in save.Of<SettingValue>())
        {
            if (draft.Row is not { } row)
            {
                continue;
            }

            var values = row.Property(nameof(SettingValue.Values));
            var old = draft.Action == AuditAction.Created ? null : (string?)values.OriginalValue;
            var current = draft.Action == AuditAction.Deleted ? null : (string?)values.CurrentValue;

            // The row's own columns say nothing more: its name and tenant are the entry's.
            draft.Fields.Clear();
            draft.Fields.AddRange(Expand(((SettingValue)row.Entity).Name, Properties(old), Properties(current)));
        }

        return Task.CompletedTask;
    }

    private IEnumerable<AuditFieldChange> Expand(string setting, Dictionary<string, JsonNode?> old, Dictionary<string, JsonNode?> current)
    {
        var definition = catalogue.GetOrNull(setting);
        foreach (var name in old.Keys.Union(current.Keys, StringComparer.OrdinalIgnoreCase))
        {
            var wasSet = old.TryGetValue(name, out var oldValue);
            var isSet = current.TryGetValue(name, out var newValue);
            var property = definition?.FindProperty(name);
            var isUnchanged = wasSet == isSet
                              && (JsonNode.DeepEquals(oldValue, newValue)
                                  || (property is { IsSecret: true } && IsSameSecret(definition!, property, oldValue, newValue)));
            if (isUnchanged)
            {
                continue;
            }

            yield return property is { IsSecret: false }
                ? AuditFieldChange.Value(property.Name, oldValue, newValue)
                : AuditFieldChange.Withheld(property?.Name ?? name);
        }
    }

    /// <summary>
    /// Whether two stored secrets decrypt to the same text. One that does not decrypt counts as changed.
    /// </summary>
    private bool IsSameSecret(SettingDefinition definition, SettingPropertyDefinition property, JsonNode? old, JsonNode? current)
    {
        if (old?.GetValueKind() != JsonValueKind.String || current?.GetValueKind() != JsonValueKind.String)
        {
            return false;
        }

        var protector = dataProtectionProvider.CreateProtector(
            SettingValueService.SecretProtectionPurpose, definition.Name, property.Name);
        try
        {
            return protector.Unprotect(old.GetValue<string>()) == protector.Unprotect(current.GetValue<string>());
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException)
        {
            return false;
        }
    }

    /// <summary>The stored properties by name, matched as a read matches them, ignoring case.</summary>
    private static Dictionary<string, JsonNode?> Properties(string? values)
    {
        var properties = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in SettingJson.ParseObject(values) ?? [])
        {
            properties[name] = value;
        }

        return properties;
    }
}
