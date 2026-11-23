using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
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
    public void Every_regulation_object_with_routes_below_is_checked()
    {
        var checkedKeys = TenantAuthorizationFilter.RegulationObjectRouteKeys;
        var missing = RegulationRoutes()
            .SelectMany(route => RouteKeys(route).Skip(1)
                .Where(x => x.Parent && !checkedKeys.Contains(x.Key))
                .Select(x => $"{route} ({x.Key})"))
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, $"Routes below an unchecked regulation object: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Every_checked_regulation_object_follows_its_parent_in_the_route()
    {
        var checkedKeys = TenantAuthorizationFilter.RegulationObjectRouteKeys;
        var missing = RegulationRoutes()
            .SelectMany(route =>
            {
                var keys = RouteKeys(route).Select(x => x.Key).ToList();
                return keys
                    .Where(key => checkedKeys.Contains(key))
                    .Where(key => keys.IndexOf(TenantAuthorizationFilter.GetParentRouteKey(key)) is var parentIndex &&
                                  (parentIndex < 0 || parentIndex >= keys.IndexOf(key)))
                    .Select(key => $"{route} ({key})");
            })
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, $"Regulation objects without their parent route object: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Regulation_object_ids_of_the_actions_are_route_values()
    {
        // an id parameter missing in the route template binds from the query string, unchecked by the tenant filter
        var checkedKeys = TenantAuthorizationFilter.RegulationObjectRouteKeys.Append("regulationId").ToList();
        var missing = RegulationActions()
            .SelectMany(x => x.Action.GetParameters()
                .Where(parameter => checkedKeys.Contains(parameter.Name) &&
                                    RouteKeys(x.Route).All(key => key.Key != parameter.Name))
                .Select(parameter => $"{x.Route} ({parameter.Name})"))
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, $"Regulation object ids outside the route: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Routes_below_regulation_objects_are_found()
    {
        var routes = RegulationRoutes().ToList();

        Assert.Contains("api/tenants/{tenantId}/regulations/{regulationId}/cases/{caseId}/fields/{fieldId}", routes);
        Assert.Contains("api/tenants/{tenantId}/regulations/{regulationId}/lookups/{lookupId}/values", routes);
        Assert.Contains("api/tenants/{tenantId}/regulations/{regulationId}/reports/{reportId}/attributes/{attributeName}", routes);
        Assert.Contains("api/tenants/{tenantId}/regulations/{regulationId}/wagetypes/{wageTypeId}/rebuild", routes);
        Assert.Contains("api/tenants/{tenantId}/regulations/{regulationId}/wagetypes/{wageTypeId}/audits", routes);
        Assert.Contains("api/tenants/{tenantId}/regulations/{regulationId}/lookups/{lookupId}/values/{lookupValueId}/audits/{auditId}", routes);
    }

    /// <summary>Route templates of the actions below a regulation</summary>
    private static IEnumerable<string> RegulationRoutes() =>
        RegulationActions().Select(x => x.Route);

    /// <summary>Actions below a regulation, with their route template</summary>
    private static IEnumerable<(string Route, MethodInfo Action)> RegulationActions()
    {
        foreach (var controller in Controllers)
        {
            var controllerRoute = RouteOf(controller);
            if (controllerRoute == null)
            {
                continue;
            }
            foreach (var action in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly))
            {
                foreach (var httpMethod in action.GetCustomAttributes<HttpMethodAttribute>())
                {
                    var route = string.IsNullOrEmpty(httpMethod.Template)
                        ? controllerRoute
                        : $"{controllerRoute.TrimEnd('/')}/{httpMethod.Template}";
                    if (route.Contains("/regulations/{regulationId", StringComparison.OrdinalIgnoreCase))
                    {
                        yield return (route, action);
                    }
                }
            }
        }
    }

    /// <summary>Route parameters from the regulation down, and whether further route segments follow</summary>
    private static IEnumerable<(string Key, bool Parent)> RouteKeys(string route)
    {
        var segments = route.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var regulationIndex = Array.FindIndex(segments, x => x.StartsWith("{regulationId", StringComparison.Ordinal));
        for (var i = regulationIndex; i < segments.Length; i++)
        {
            var match = Regex.Match(segments[i], @"^\{(\w+)");
            if (match.Success)
            {
                yield return (match.Groups[1].Value, i < segments.Length - 1);
            }
        }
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
