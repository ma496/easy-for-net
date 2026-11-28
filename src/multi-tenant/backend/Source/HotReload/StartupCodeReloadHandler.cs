using System.Reflection;
using System.Reflection.Metadata;
using Backend.Features.Settings.Core;
using Backend.HotReload;
using Backend.Middleware;
using Backend.Settings;
using Hangfire.Dashboard;
using Microsoft.EntityFrameworkCore.Design;

[assembly: MetadataUpdateHandler(typeof(StartupCodeReloadHandler))]

namespace Backend.HotReload;

/// <summary>
/// Asks the development launcher to restart the API when a hot-reload update touched code that ran once
/// while the host started, and so changes nothing until it runs again.
/// </summary>
/// <remarks>
/// <para>
/// <c>dotnet watch</c> restarts the process by itself only for a rude edit. An edit it can apply - a line
/// added to a feature's <c>AddServices</c>, an endpoint's <c>Configure</c>, an entity configuration - is
/// reported as applied and silently has no effect, because the code it changed has already run. The
/// runtime calls <see cref="UpdateApplication"/> after every applied update, and when the update reached a
/// startup-only type this writes <see cref="Sentinel"/> to standard output; the launcher
/// (<c>scripts/serve-api.mjs</c>) restarts <c>dotnet watch</c> when it sees that line.
/// </para>
/// <para>
/// The runtime calls a metadata update handler only under hot reload, and this one does nothing unless
/// <c>DOTNET_WATCH</c> is <c>1</c> as well, so no other host ever writes the line.
/// </para>
/// </remarks>
static class StartupCodeReloadHandler
{
    /// <summary>The prefix of the line the launcher restarts the API on.</summary>
    public const string Sentinel = "EFN_HOT_RELOAD_RESTART:";

    /// <summary>The number of type names a restart line lists before it ends in an ellipsis.</summary>
    private const int MaxNamedTypes = 5;

    /// <summary>
    /// Called by the runtime to clear cached metadata after an update. Nothing here caches any.
    /// </summary>
    /// <param name="updatedTypes">The types the update changed, or <c>null</c> when unknown.</param>
    public static void ClearCache(Type[]? updatedTypes)
    {
    }

    /// <summary>
    /// Called by the runtime once an update has been applied: writes the restart line when the update
    /// reached startup-only code.
    /// </summary>
    /// <param name="updatedTypes">The types the update changed, or <c>null</c> when unknown.</param>
    public static void UpdateApplication(Type[]? updatedTypes) =>
        Report(updatedTypes, Environment.GetEnvironmentVariable("DOTNET_WATCH"), Console.Out);

    /// <summary>
    /// Writes the restart line to <paramref name="output"/> when <paramref name="dotnetWatch"/> is
    /// <c>1</c> and the update cannot take effect without a restart: its types are unknown, or one of them
    /// is startup-only. Never throws.
    /// </summary>
    /// <param name="updatedTypes">The types the update changed, or <c>null</c> when unknown.</param>
    /// <param name="dotnetWatch">The value of the <c>DOTNET_WATCH</c> environment variable.</param>
    /// <param name="output">Where the line is written.</param>
    internal static void Report(Type[]? updatedTypes, string? dotnetWatch, TextWriter output)
    {
        if (dotnetWatch != "1")
        {
            return;
        }

        string? reason;
        try
        {
            reason = RestartReason(updatedTypes);
        }
        catch (Exception)
        {
            reason = "the update could not be classified";
        }

        if (reason is null)
        {
            return;
        }

        try
        {
            output.WriteLine($"{Sentinel} {reason}");
            output.Flush();
        }
        catch (Exception)
        {
            // Nothing is left to tell: the output the launcher reads is itself gone.
        }
    }

    /// <summary>
    /// The reason a restart is needed for an update to <paramref name="updatedTypes"/>, or <c>null</c>
    /// when hot reload alone puts the update into effect.
    /// </summary>
    /// <param name="updatedTypes">The types the update changed, or <c>null</c> when unknown.</param>
    internal static string? RestartReason(Type[]? updatedTypes)
    {
        if (updatedTypes is null)
        {
            return "the updated types are unknown";
        }

        var startupTypes = StartupOnlyTypes(updatedTypes);
        if (startupTypes.Count == 0)
        {
            return null;
        }

        var names = startupTypes.Take(MaxNamedTypes).Select(type => type.Name).ToList();
        if (startupTypes.Count > MaxNamedTypes)
        {
            names.Add("…");
        }

        return $"startup code changed ({string.Join(", ", names)})";
    }

    /// <summary>
    /// The startup-only types <paramref name="updatedTypes"/> reached, each named once and in the order
    /// first seen: for a nested type, the outermost startup-only type it is nested in, so a lambda's
    /// closure or a state machine is reported as the class that declares it.
    /// </summary>
    /// <param name="updatedTypes">The types an update changed.</param>
    internal static IReadOnlyList<Type> StartupOnlyTypes(IEnumerable<Type> updatedTypes) =>
        [.. updatedTypes.Select(OutermostStartupOnly).OfType<Type>().Distinct()];

    /// <summary>
    /// Whether <paramref name="type"/>, or any type it is nested in, is built or read once while the host
    /// starts, so an edit hot reload applies to it changes nothing until the API restarts.
    /// </summary>
    /// <remarks>
    /// Nested types are judged by the types around them, because the compiler puts a lambda's closure
    /// (<c>&lt;&gt;c</c>, <c>&lt;&gt;c__DisplayClass</c>) and an async method's state machine in nested
    /// types of the class that declares them, and hot reload names those nested types. A type is
    /// startup-only when it is:
    /// <list type="bullet">
    /// <item>the <c>Program</c> type, top-level statements or the <c>Backend.Program</c> marker;</item>
    /// <item>a feature module (<see cref="IFeature"/>, its <c>AddServices</c> runs once), or
    /// <see cref="Helper"/>, which calls them;</item>
    /// <item>a static class holding a startup extension or helper, recognised by a static method whose
    /// first parameter is an <see cref="IServiceCollection"/>, <see cref="IApplicationBuilder"/>,
    /// <see cref="IEndpointRouteBuilder"/> or <see cref="IHostApplicationBuilder"/>;</item>
    /// <item>a permission, feature (entitlement) or setting definition provider
    /// (<see cref="IPermissionDefinitionProvider"/>, <see cref="IFeatureDefinitionProvider"/>,
    /// <see cref="ISettingDefinitionProvider"/>) - each catalogue is built once;</item>
    /// <item>an EF Core model type: a <see cref="DbContext"/>, an
    /// <see cref="IEntityTypeConfiguration{TEntity}"/> or an
    /// <see cref="IDesignTimeDbContextFactory{TContext}"/> - the model is built once per process;</item>
    /// <item><see cref="DataSeeder"/>, which runs once at startup;</item>
    /// <item>a FastEndpoints endpoint (<see cref="BaseEndpoint"/>, its <c>Configure</c> runs once), route
    /// group (<see cref="Group"/>), FluentValidation validator (<see cref="IValidator"/>, kept as a
    /// singleton by FastEndpoints), or pre/post processor (<see cref="IGlobalPreProcessor"/>,
    /// <see cref="IGlobalPostProcessor"/>, <see cref="IPreProcessor{TRequest}"/>,
    /// <see cref="IPostProcessor{TRequest,TResponse}"/>), registered once in <c>Program.cs</c>;</item>
    /// <item>ASP.NET middleware: a type under <c>Backend.Middleware</c>, an <see cref="IMiddleware"/>, or a
    /// class with an <c>Invoke</c>/<c>InvokeAsync</c> method taking an <see cref="HttpContext"/> first -
    /// built once when the pipeline is;</item>
    /// <item>a hosted service (<see cref="IHostedService"/>), started once, or an
    /// <see cref="IStartupFilter"/>;</item>
    /// <item>an options configurator or validator (<see cref="IConfigureOptions{TOptions}"/>,
    /// <see cref="IPostConfigureOptions{TOptions}"/>, <see cref="IValidateOptions{TOptions}"/>), and the
    /// options bound once from configuration under <c>Backend.Settings</c>;</item>
    /// <item>a Hangfire dashboard authorization filter (<see cref="IDashboardAuthorizationFilter"/>),
    /// constructed once in <c>Program.cs</c>.</item>
    /// </list>
    /// Types registered as singletons are deliberately not on the list: their methods run on every call,
    /// so hot reload does reach them.
    /// </remarks>
    /// <param name="type">An updated type.</param>
    internal static bool IsStartupOnly(Type type) => OutermostStartupOnly(type) is not null;

    /// <summary>
    /// The namespace of the middleware outside the feature slices, read off a type in it so that a
    /// generated project's renamed root namespace is followed.
    /// </summary>
    private static readonly string? _middlewareNamespace = typeof(SessionStoreUnavailableMiddleware).Namespace;

    /// <summary>The namespace of the options bound once from configuration, read off a type in it.</summary>
    private static readonly string? _settingsNamespace = typeof(PayloadSetting).Namespace;

    /// <summary>The marker interfaces whose implementers are startup-only.</summary>
    private static readonly Type[] _startupInterfaces =
    [
        typeof(IFeature),
        typeof(IPermissionDefinitionProvider),
        typeof(IFeatureDefinitionProvider),
        typeof(ISettingDefinitionProvider),
        typeof(IValidator),
        typeof(IGlobalPreProcessor),
        typeof(IGlobalPostProcessor),
        typeof(IMiddleware),
        typeof(IHostedService),
        typeof(IStartupFilter),
        typeof(IDashboardAuthorizationFilter),
    ];

    /// <summary>The open generic interfaces whose implementers are startup-only.</summary>
    private static readonly Type[] _startupGenericInterfaces =
    [
        typeof(IEntityTypeConfiguration<>),
        typeof(IDesignTimeDbContextFactory<>),
        typeof(IPreProcessor<>),
        typeof(IPostProcessor<,>),
        typeof(IConfigureOptions<>),
        typeof(IPostConfigureOptions<>),
        typeof(IValidateOptions<>),
    ];

    /// <summary>The base classes whose subclasses are startup-only.</summary>
    private static readonly Type[] _startupBaseClasses =
    [
        typeof(DbContext),
        typeof(BaseEndpoint),
        typeof(Group),
    ];

    /// <summary>The first parameter types that make a static class's method a startup extension.</summary>
    private static readonly Type[] _startupBuilderTypes =
    [
        typeof(IServiceCollection),
        typeof(IApplicationBuilder),
        typeof(IEndpointRouteBuilder),
        typeof(IHostApplicationBuilder),
    ];

    /// <summary>Whether <paramref name="type"/> itself, ignoring the types it is nested in, is startup-only.</summary>
    private static bool IsStartupOnlyItself(Type type)
    {
        if (type == typeof(global::Program) || type == typeof(Program) ||
            type == typeof(Helper) || type == typeof(DataSeeder))
        {
            return true;
        }

        if (type.Namespace == _middlewareNamespace || type.Namespace == _settingsNamespace)
        {
            return true;
        }

        if (_startupInterfaces.Any(contract => contract.IsAssignableFrom(type)) ||
            _startupBaseClasses.Any(baseClass => baseClass.IsAssignableFrom(type)))
        {
            return true;
        }

        if (type.GetInterfaces().Any(contract => contract.IsGenericType &&
                                                 _startupGenericInterfaces.Contains(contract.GetGenericTypeDefinition())))
        {
            return true;
        }

        return IsMiddlewareByConvention(type) || IsStartupExtensionClass(type);
    }

    /// <summary>
    /// Whether <paramref name="type"/> is convention-based middleware: a class with an <c>Invoke</c> or
    /// <c>InvokeAsync</c> method whose first parameter is the <see cref="HttpContext"/>.
    /// </summary>
    private static bool IsMiddlewareByConvention(Type type) =>
        type.IsClass &&
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Any(method => method.Name is "Invoke" or "InvokeAsync" &&
                           method.GetParameters() is [{ ParameterType: var first }, ..] &&
                           first == typeof(HttpContext));

    /// <summary>
    /// Whether <paramref name="type"/> is a static class with a static method taking a service collection,
    /// an application builder or another startup builder first.
    /// </summary>
    private static bool IsStartupExtensionClass(Type type) =>
        type is { IsAbstract: true, IsSealed: true } &&
        type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Any(method => method.GetParameters() is [{ ParameterType: var first }, ..] &&
                           _startupBuilderTypes.Any(builder => builder.IsAssignableFrom(first)));

    /// <summary>
    /// The outermost of <paramref name="type"/> and the types it is nested in that is startup-only itself,
    /// or <c>null</c> when none is.
    /// </summary>
    private static Type? OutermostStartupOnly(Type type)
    {
        Type? found = null;
        for (Type? current = type; current is not null; current = current.DeclaringType)
        {
            if (IsStartupOnlyItself(current))
            {
                found = current;
            }
        }

        return found;
    }
}