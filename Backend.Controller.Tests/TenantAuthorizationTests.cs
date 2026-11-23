using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using PayrollEngine.Api.Core;
using Xunit;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>Tenant authorization of the backend controllers, checked on the declared attributes</summary>
public class TenantAuthorizationTests
{
    private const string TenantRoute = "api/tenants/{tenantId}/";

    private static IEnumerable<Type> Controllers =>
        typeof(TenantController).Assembly.GetTypes()
            .Where(x => x is { IsClass: true, IsAbstract: false } && typeof(ControllerBase).IsAssignableFrom(x));

    private static string RouteOf(Type controller) =>
        controller.GetCustomAttribute<RouteAttribute>()?.Template;

    [Fact]
    public void Every_controller_below_a_tenant_route_authorizes_the_tenant()
    {
        var tenantControllers = Controllers
            .Where(x => RouteOf(x)?.StartsWith(TenantRoute, StringComparison.OrdinalIgnoreCase) == true)
            .ToList();
        Assert.NotEmpty(tenantControllers);

        var missing = tenantControllers
            .Where(x => x.GetCustomAttribute<TenantAuthorizeAttribute>() == null)
            .Select(x => x.Name)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();
        Assert.True(missing.Count == 0, $"Controllers without [TenantAuthorize]: {string.Join(", ", missing)}");
    }

    [Theory]
    [InlineData("{reportId}/execute")]
    [InlineData("sets/{reportId}")]
    public void A_consumer_of_a_shared_regulation_reads_reports_by_post(string template)
    {
        // without the read semantic the tenant filter treats the post as a change of the provider regulation (404)
        var action = typeof(ReportController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .SingleOrDefault(x => x.GetCustomAttributes<HttpPostAttribute>().Any(y => y.Template == template));

        Assert.NotNull(action);
        Assert.NotNull(action.GetCustomAttribute<ReadSemanticAttribute>());
    }

    [Fact]
    public void Read_semantic_is_used_on_post_actions_only()
    {
        var misplaced = Controllers
            .SelectMany(x => x.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            .Where(x => x.GetCustomAttribute<ReadSemanticAttribute>() != null &&
                        !x.GetCustomAttributes<HttpMethodAttribute>().Any(y => y.HttpMethods.Contains("POST")))
            .Select(x => $"{x.DeclaringType?.Name}.{x.Name}")
            .ToList();
        Assert.True(misplaced.Count == 0, $"[ReadSemantic] on actions other than POST: {string.Join(", ", misplaced)}");
    }
}
