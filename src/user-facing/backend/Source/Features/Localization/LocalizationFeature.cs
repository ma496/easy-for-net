using Backend.Features.Localization.Core;

namespace Backend.Features.Localization;

/// <summary>
/// Feature module that registers the localization services with the DI container. The resource store
/// is a singleton - the shipped locale files are parsed once, and in development reloaded from the
/// source folder when one is saved - while the resolution service is scoped, because it reads the
/// database through <see cref="AppDbContext"/>, itself scoped per request or job.
/// </summary>
[BypassNoDirectUse]
public class LocalizationFeature : IFeature
{
    public static void AddServices(IServiceCollection services, ConfigurationManager configuration)
    {
        services.AddSingleton<ILocalizationResourceStore>(CreateResourceStore);
        services.AddScoped<ILocalizationService, LocalizationService>();
        services.AddScoped<IErrorMessageLocalizer, ErrorMessageLocalizer>();
        services.AddSingleton<ICultureCatalog, CultureCatalog>();
        services.AddScoped<ILanguageProvider, LanguageProvider>();
    }

    /// <summary>
    /// In Development, with the source folder beside the content root, the store reads the locale
    /// files from there and reloads them on save; everywhere else - Production, Testing, a published
    /// build with no source folder - it reads the files embedded in the assembly.
    /// </summary>
    private static ILocalizationResourceStore CreateResourceStore(IServiceProvider serviceProvider)
    {
        var environment = serviceProvider.GetRequiredService<IWebHostEnvironment>();
        var directory = Path.Combine(environment.ContentRootPath, "Features", "Localization", "Core", "Resources");

        if (environment.IsDevelopment() && File.Exists(Path.Combine(directory, "en.json")))
        {
            return new DiskLocalizationResourceStore(directory, serviceProvider.GetRequiredService<ILogger<DiskLocalizationResourceStore>>());
        }

        return new LocalizationResourceStore();
    }
}