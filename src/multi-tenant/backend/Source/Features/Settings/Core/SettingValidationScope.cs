namespace Backend.Features.Settings.Core;

/// <summary>
/// What a setting's validator is told about the write it judges: which scope is saving - a tenant or the
/// platform - and which properties that scope sets itself, as opposed to inheriting from a layer below.
/// Read with <see cref="Of{T}"/>; absent when the validator runs with no write behind it (the default
/// checked at startup).
/// </summary>
/// <remarks>
/// A rule that only a tenant's own choice must satisfy - a host every tenant administrator chooses must
/// not be an internal address, while the platform's is the operator's configuration - applies when
/// <see cref="IsTenantOverride"/> holds, so a tenant saving its sender name is not refused for a server
/// it inherits. <see cref="Services"/> is the request's service provider, for a rule that needs a
/// service (a resolver) that a validator built in a provider cannot be given.
/// </remarks>
[AllowOutside]
public sealed class SettingValidationScope
{
    /// <summary>The key the scope is stored under in FluentValidation's root context data.</summary>
    internal const string ContextKey = "Backend.Features.Settings.ValidationScope";

    private readonly IReadOnlySet<string> _ownProperties;

    internal SettingValidationScope(Guid? tenantId, IReadOnlySet<string> ownProperties, IServiceProvider services)
    {
        TenantId = tenantId;
        _ownProperties = ownProperties;
        Services = services;
    }

    /// <summary>The tenant whose overrides are being written, or <see langword="null"/> for the platform's.</summary>
    public Guid? TenantId { get; }

    /// <summary>The service provider of the request making the write.</summary>
    public IServiceProvider Services { get; }

    /// <summary>
    /// Whether a tenant is writing and sets <paramref name="propertyName"/> itself - the C# property name,
    /// written with <c>nameof</c>.
    /// </summary>
    public bool IsTenantOverride(string propertyName) => TenantId is not null && _ownProperties.Contains(propertyName);

    /// <summary>The scope of the write <paramref name="context"/> validates, or <see langword="null"/> when there is none.</summary>
    public static SettingValidationScope? Of<T>(FluentValidation.ValidationContext<T> context)
        => context.RootContextData.TryGetValue(ContextKey, out var scope) ? scope as SettingValidationScope : null;
}
