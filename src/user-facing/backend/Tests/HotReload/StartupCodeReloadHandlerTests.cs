using System.Reflection;
using System.Runtime.CompilerServices;
using Backend.Features.Identity.Core;
using Backend.Features.Identity.Core.Entities;
using Backend.Features.Identity.Core.Entities.Configuration;
using Backend.Features.Identity.Endpoints.Users;
using Backend.Features.Localization.Core;
using Backend.Features.Notifications;
using Backend.HotReload;
using Backend.Middleware;
using Microsoft.Extensions.Configuration;

namespace Backend.Tests.HotReload;

/// <summary>
/// Tests which hot-reload updates <see cref="StartupCodeReloadHandler"/> asks the launcher to restart the
/// API for, and the line it writes.
/// </summary>
public class StartupCodeReloadHandlerTests
{
    /// <summary>
    /// Verifies that the types built or read once while the host starts are classified as startup-only.
    /// </summary>
    [Theory]
    [InlineData(typeof(NotificationsFeature))]
    [InlineData(typeof(IdentityPermissionsProvider))]
    [InlineData(typeof(UserCreateEndpoint))]
    [InlineData(typeof(UserCreateValidator))]
    [InlineData(typeof(UserConfiguration))]
    [InlineData(typeof(AppDbContext))]
    [InlineData(typeof(SessionStoreUnavailableMiddleware))]
    [InlineData(typeof(global::Program))]
    [InlineData(typeof(DataSeeder))]
    [InlineData(typeof(Helper))]
    [InlineData(typeof(Backend.Settings.PayloadSetting))]
    [InlineData(typeof(HangfireAuthorizationFilter))]
    public void Startup_Types_Are_Startup_Only(Type type)
    {
        StartupCodeReloadHandler.IsStartupOnly(type).Should().BeTrue();
    }

    /// <summary>
    /// Verifies that code whose methods run on every call - a scoped service, an entity, a DTO - is not.
    /// </summary>
    [Theory]
    [InlineData(typeof(LocalizationService))]
    [InlineData(typeof(User))]
    [InlineData(typeof(UserCreateResponse))]
    [InlineData(typeof(UserCreateRequest))]
    public void Per_Call_Types_Are_Not_Startup_Only(Type type)
    {
        StartupCodeReloadHandler.IsStartupOnly(type).Should().BeFalse();
    }

    /// <summary>
    /// Verifies that the compiler-generated types nested in an endpoint - its async state machines and
    /// lambda closures, which is what hot reload names when an endpoint body changes - are judged by the
    /// endpoint, and reported under its name.
    /// </summary>
    [Fact]
    public void Compiler_Generated_Types_Nested_In_An_Endpoint_Are_Startup_Only()
    {
        var generated = typeof(UserCreateEndpoint)
            .GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)
            .Where(type => type.IsDefined(typeof(CompilerGeneratedAttribute)))
            .ToArray();

        generated.Should().NotBeEmpty();
        generated.Should().OnlyContain(type => StartupCodeReloadHandler.IsStartupOnly(type));
        StartupCodeReloadHandler.StartupOnlyTypes(generated).Should().Equal(typeof(UserCreateEndpoint));
    }

    /// <summary>
    /// Verifies that a type nested in a startup-only type is startup-only, and that one nested in a plain
    /// type is not.
    /// </summary>
    [Fact]
    public void Nested_Types_Are_Judged_By_The_Types_Around_Them()
    {
        StartupCodeReloadHandler.IsStartupOnly(typeof(NestedInFeature.Inner.Innermost)).Should().BeTrue();
        StartupCodeReloadHandler.IsStartupOnly(typeof(NestedInPlainType.Inner)).Should().BeFalse();
        StartupCodeReloadHandler.StartupOnlyTypes([typeof(NestedInFeature.Inner.Innermost), typeof(NestedInPlainType.Inner)])
            .Should().Equal(typeof(NestedInFeature));
    }

    /// <summary>
    /// Verifies that an update whose types are unknown asks for a restart.
    /// </summary>
    [Fact]
    public void Unknown_Update_Writes_The_Sentinel()
    {
        Report(null).Should().Be("EFN_HOT_RELOAD_RESTART: the updated types are unknown");
    }

    /// <summary>
    /// Verifies that an update reaching startup code asks for a restart naming each outermost type once.
    /// </summary>
    [Fact]
    public void Startup_Update_Writes_The_Sentinel_Naming_The_Types()
    {
        var stateMachine = typeof(UserCreateEndpoint).GetNestedTypes(BindingFlags.NonPublic).First();

        Report([typeof(NotificationsFeature), stateMachine, typeof(UserCreateEndpoint), typeof(LocalizationService)])
            .Should().Be("EFN_HOT_RELOAD_RESTART: startup code changed (NotificationsFeature, UserCreateEndpoint)");
    }

    /// <summary>
    /// Verifies that a restart line names at most five types before it ends in an ellipsis.
    /// </summary>
    [Fact]
    public void Startup_Update_Names_At_Most_Five_Types()
    {
        Report([typeof(NotificationsFeature), typeof(IdentityPermissionsProvider), typeof(UserCreateEndpoint),
                typeof(UserCreateValidator), typeof(UserConfiguration), typeof(AppDbContext)])
            .Should().Be("EFN_HOT_RELOAD_RESTART: startup code changed (NotificationsFeature, IdentityPermissionsProvider, " +
                         "UserCreateEndpoint, UserCreateValidator, UserConfiguration, …)");
    }

    /// <summary>
    /// Verifies that an update to code that runs on every call writes nothing, since hot reload applies it.
    /// </summary>
    [Fact]
    public void Plain_Service_Update_Writes_Nothing()
    {
        Report([typeof(LocalizationService), typeof(User)]).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that nothing is written outside <c>dotnet watch</c>, whatever the update.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("true")]
    public void Outside_Dotnet_Watch_Writes_Nothing(string? dotnetWatch)
    {
        Report(null, dotnetWatch).Should().BeEmpty();
        Report([typeof(NotificationsFeature)], dotnetWatch).Should().BeEmpty();
    }

    /// <summary>
    /// Verifies that a type the classification cannot inspect still asks for a restart rather than
    /// throwing out of the handler.
    /// </summary>
    [Fact]
    public void Unclassifiable_Update_Writes_The_Sentinel()
    {
        Report([new UnclassifiableType()]).Should().Be("EFN_HOT_RELOAD_RESTART: the update could not be classified");
    }

    /// <summary>
    /// Runs the handler's report for <paramref name="updatedTypes"/> and returns what it wrote, trimmed.
    /// </summary>
    private static string Report(Type[]? updatedTypes, string? dotnetWatch = "1")
    {
        using var output = new StringWriter();
        StartupCodeReloadHandler.Report(updatedTypes, dotnetWatch, output);
        return output.ToString().TrimEnd();
    }

    /// <summary>A feature module with types nested two levels deep.</summary>
    private sealed class NestedInFeature : IFeature
    {
        /// <inheritdoc/>
        public static void AddServices(IServiceCollection services, ConfigurationManager configuration)
        {
        }

        /// <summary>A type nested in the feature module.</summary>
        public static class Inner
        {
            /// <summary>A type nested in the nested type.</summary>
            public sealed class Innermost;
        }
    }

    /// <summary>A plain type with a type nested in it.</summary>
    private static class NestedInPlainType
    {
        /// <summary>A type nested in the plain type.</summary>
        public sealed class Inner;
    }

    /// <summary>A type whose reflection fails, standing in for one the runtime cannot describe.</summary>
    private sealed class UnclassifiableType() : TypeDelegator(typeof(object))
    {
        /// <inheritdoc/>
        public override Type[] GetInterfaces() => throw new TypeLoadException("unclassifiable");
    }
}