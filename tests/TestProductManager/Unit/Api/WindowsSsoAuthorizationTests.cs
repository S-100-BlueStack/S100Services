using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProductCatalogueAPI.Controllers;
using ProductCatalogueAPI;

namespace TestProductCatalogueAPI.Unit.Api;

public sealed class WindowsSsoAuthorizationTests : IDisposable
{
    private const string Access = "productmanager:access";
    private const string Manage = "productmanager:manage";
    private const string Distribute = "productmanager:distribute";
    private const string Producer = "productmanager:producer";
    private const string Execute = "productmanager:execute";
    private const string ExecuteSid = "S-1-5-21-1-2-3-1004";
    private const string AccessSid = "S-1-5-21-1-2-3-1001";
    private const string ManageSid = "S-1-5-21-1-2-3-1002";
    private const string DistributeSid = "S-1-5-21-1-2-3-1003";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"pc-windows-sso-{Guid.NewGuid():N}");

    [Fact]
    public async Task WindowsSsoRegistersNegotiateAndAnAccessRestrictedFallback() {
        using var services = CreateProvider();
        var schemes = services.GetRequiredService<IAuthenticationSchemeProvider>();
        Assert.Equal(NegotiateDefaults.AuthenticationScheme, (await schemes.GetDefaultAuthenticateSchemeAsync())?.Name);
        Assert.Equal(NegotiateDefaults.AuthenticationScheme, (await schemes.GetDefaultChallengeSchemeAsync())?.Name);
        var policies = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var fallback = await policies.GetFallbackPolicyAsync();
        Assert.NotNull(fallback);
        var authorization = services.GetRequiredService<IAuthorizationService>();

        Assert.True((await authorization.AuthorizeAsync(Principal(ClaimTypes.GroupSid, AccessSid), null, fallback!)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(Principal(ClaimTypes.GroupSid, ManageSid), null, fallback!)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(new ClaimsPrincipal(new ClaimsIdentity([], "Negotiate")), null, fallback!)).Succeeded);
    }

    [Theory]
    [InlineData(Access, ClaimTypes.GroupSid, AccessSid)]
    [InlineData(Manage, ClaimTypes.GroupSid, ManageSid)]
    [InlineData(Distribute, ClaimTypes.PrimarySid, DistributeSid)]
    [InlineData(Execute, ClaimTypes.PrimarySid, ExecuteSid)]
    [InlineData(Producer, ClaimTypes.GroupSid, ManageSid)]
    public async Task PoliciesRequireAnAuthenticatedPrincipalAndTheConfiguredSidClaim(string policy, string claimType, string sid) {
        using var services = CreateProvider();
        var authorization = services.GetRequiredService<IAuthorizationService>();

        Assert.True((await authorization.AuthorizeAsync(Principal(claimType, sid), null, policy)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(Principal(claimType, sid, authenticated: false), null, policy)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(Principal(claimType, "S-1-5-21-1-2-3-9999"), null, policy)).Succeeded);
        var wrongType = claimType == ClaimTypes.PrimarySid ? ClaimTypes.GroupSid : ClaimTypes.PrimarySid;
        Assert.False((await authorization.AuthorizeAsync(Principal(wrongType, sid), null, policy)).Succeeded);
    }

    [Fact]
    public async Task ExecutionSidCannotUseExternalProducerMutationEvenIfItAlsoHasManage() {
        using var services = CreateProvider();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var user = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.PrimarySid, ExecuteSid), new Claim(ClaimTypes.GroupSid, ManageSid)
        ], "Negotiate"));
        Assert.True((await authorization.AuthorizeAsync(user, null, Execute)).Succeeded);
        Assert.True((await authorization.AuthorizeAsync(user, null, Manage)).Succeeded);
        Assert.False((await authorization.AuthorizeAsync(user, null, Producer)).Succeeded);
    }

    [Fact]
    public async Task EveryControllerRouteRejectsAnonymousAndRequiresItsOperationPolicyIncludingLegacyAliases() {
        using var services = CreateProvider();
        var policies = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var controllers = typeof(Program).Assembly.GetTypes()
            .Where(type => !type.IsAbstract && typeof(ControllerBase).IsAssignableFrom(type)).ToArray();
        var routeCount = 0;
        foreach (var controller in controllers) {
            Assert.Empty(controller.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>());
            foreach (var action in controller.GetMethods(BindingFlags.Public | BindingFlags.Instance)) {
                var routes = action.GetCustomAttributes<HttpMethodAttribute>(inherit: true).ToArray();
                if (routes.Length == 0)
                    continue;
                Assert.Empty(action.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>());
                var data = controller.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>()
                    .Concat(action.GetCustomAttributes(inherit: true).OfType<IAuthorizeData>()).ToArray();
                var expected = ExpectedPolicy(controller, action);
                Assert.Contains(data, item => item.Policy == expected);
                var combined = await AuthorizationPolicy.CombineAsync(policies, data);
                Assert.NotNull(combined);
                var claimType = expected is Distribute or Execute ? ClaimTypes.PrimarySid : ClaimTypes.GroupSid;
                var sid = expected switch { Access => AccessSid, Manage or Producer => ManageSid, Execute => ExecuteSid, _ => DistributeSid };
                Assert.True((await authorization.AuthorizeAsync(Principal(claimType, sid), null, combined!)).Succeeded);
                Assert.False((await authorization.AuthorizeAsync(Principal(claimType, sid, authenticated: false), null, combined!)).Succeeded);
                if (expected != Access)
                    Assert.False((await authorization.AuthorizeAsync(Principal(ClaimTypes.GroupSid, AccessSid), null, combined!)).Succeeded);
                routeCount += routes.Sum(route => route.HttpMethods.Count());
            }
        }

        // A new route/controller must be deliberately included in the security review.
        Assert.Equal(13, controllers.Length);
        Assert.Equal(71, routeCount);
    }

    [Fact]
    public void MissingPolicyPathFailsBeforeAuthenticationIsRegistered() {
        var services = new ServiceCollection();

        var error = Assert.Throws<InvalidOperationException>(() => Program.ConfigureWindowsSso(services, new ConfigurationManager()));

        Assert.Contains("Policies", error.Message);
        Assert.DoesNotContain(services, descriptor => descriptor.ServiceType == typeof(IAuthenticationService));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"productmanager:access\":[]}")]
    [InlineData("{\"productmanager:access\":null}")]
    [InlineData("{\"productmanager:access\":[\" \"],\"productmanager:manage\":[\"M\"],\"productmanager:distribute\":[\"D\"]}")]
    [InlineData("{\"productmanager:access\":[\"A\"],\"productmanager:manage\":[\"M\"],\"productmanager:distribute\":[\"D\"],\"unknown\":[\"X\"]}")]
    public void MissingEmptyOrUnknownPoliciesFailAtStartup(string json) {
        Assert.Throws<InvalidOperationException>(() => CreateProvider(json));
    }

    private ServiceProvider CreateProvider(string? json = null) {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "policies.json");
        File.WriteAllText(path, json ?? $$"""
            {
                // Keep support for the existing external policy-file format.
                "{{Access}}": ["{{AccessSid}}"],
                "{{Manage}}": ["{{ManageSid}}"],
                "{{Distribute}}": ["{{DistributeSid}}"],
                "{{Execute}}": ["{{ExecuteSid}}"],
            }
            """);
        using var configuration = new ConfigurationManager();
        configuration["Policies"] = path;
        var services = new ServiceCollection();
        services.AddLogging();
        Program.ConfigureWindowsSso(services, configuration);
        return services.BuildServiceProvider();
    }

    private static ClaimsPrincipal Principal(string claimType, string sid, bool authenticated = true) =>
        new(new ClaimsIdentity([new Claim(claimType, sid)], authenticated ? "Negotiate" : null));

    private static string ExpectedPolicy(Type controller, MethodInfo action) {
        if (controller == typeof(UploadController)) return Distribute;
        if (controller == typeof(ExportController)) return Manage;
        if (controller == typeof(EncPackageActionsController))
            return action.Name switch {
                nameof(EncPackageActionsController.GetActions) or nameof(EncPackageActionsController.GetDiscardJob)
                    or nameof(EncPackageActionsController.GetSendJob) => Access,
                nameof(EncPackageActionsController.Send) => Distribute,
                _ => Manage
            };
        if (controller == typeof(BathymetricSurfacesController))
            return action.Name switch {
                nameof(BathymetricSurfacesController.ReportChanges) or nameof(BathymetricSurfacesController.CompleteExport) => Producer,
                nameof(BathymetricSurfacesController.RetireStaleExport) => Manage,
                _ => Distribute
            };
        if (controller == typeof(ValidationEmailsController)) return Distribute;
        if (controller == typeof(ScheduledJobsController))
            return action.Name switch {
                nameof(ScheduledJobsController.ListAsync) or nameof(ScheduledJobsController.GetAsync) => Access,
                nameof(ScheduledJobsController.CancelAsync) => Manage,
                _ => Execute
            };
        if (controller == typeof(EncExecutionController) || controller == typeof(MailboxExecutionController) ||
            controller == typeof(CatalogueMaintenanceController)) return Execute;
        if (controller == typeof(ArtifactController)) return Manage;
        if (controller == typeof(ElectronicProductsController) || controller == typeof(LookupController) || controller == typeof(JobsController))
            return Access;
        throw new InvalidOperationException("Unreviewed controller authorization: " + controller.FullName);
    }

    public void Dispose() {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }
}
