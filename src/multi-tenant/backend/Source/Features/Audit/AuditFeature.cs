using Backend.Features.Audit.Core;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Backend.Features.Audit;

/// <summary>
/// Feature module that registers the audit log's recording and retention with the DI container.
/// </summary>
[BypassNoDirectUse]
public class AuditFeature : IFeature
{
    public static void AddServices(IServiceCollection services, ConfigurationManager configuration)
    {
        // Every slice may contribute to how its own kinds are recorded, so contributors are discovered
        // across the whole assembly. They are singletons because the interceptor is one.
        var contributors = typeof(AuditFeature).Assembly.GetTypes()
            .Where(t => typeof(IAuditContributor).IsAssignableFrom(t) && !t.IsAbstract && !t.IsInterface);
        foreach (var contributor in contributors)
        {
            services.AddSingleton(typeof(IAuditContributor), contributor);
        }

        // Program.cs adds every registered IInterceptor to AppDbContext.
        services.AddSingleton<IInterceptor, AuditInterceptor>();

        services.AddSingleton<AuditEventScopes>();
        services.AddScoped<IAuditRecorder, AuditRecorder>();
        services.AddScoped<IAuditRetentionService, AuditRetentionService>();
    }
}
