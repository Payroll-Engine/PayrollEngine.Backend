using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using PayrollEngine.Api.Core;
using Xunit;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>
/// Tenant authorization of the backend controllers. The controllers are discovered as MVC does (all controller
/// assemblies the backend references) and the route of every action is built from the controller and action
/// route attributes, including absolute action templates and route constraints.
/// </summary>
public class TenantAuthorizationTests
{
    /// <summary>
    /// The actions that opt out of the tenant authorization with <see cref="SkipTenantAuthAttribute"/>:
    /// tenant management below the tenant list route and the backend information. A new opt-out must be
    /// added here on purpose.
    /// </summary>
    private static readonly string[] SkipTenantAuthActions =
    [
        "AdminController.GetBackendInformationAsync",
        "TenantController.CreateTenantAsync",
        "TenantController.DeleteTenantAsync",
        "TenantController.GetTenantAsync",
        "TenantController.QueryTenantsAsync",
        "TenantController.UpdateTenantAsync"
    ];

    /// <summary>The id parameters that are query values by design: they filter the result or identify the caller</summary>
    private static readonly string[] QueryIdParameters =
    [
        "PayrollConsolidatedResultController.GetConsolidatedCollectorResultsAsync.employeeId",
        "PayrollConsolidatedResultController.GetConsolidatedPayrollResultAsync.employeeId",
        "PayrollConsolidatedResultController.GetConsolidatedPayrunResultsAsync.employeeId",
        "PayrollConsolidatedResultController.GetConsolidatedWageTypeResultsAsync.employeeId",
        "PayrunJobController.ChangePayrunJobStatusAsync.userId"
    ];

    /// <summary>An action with its controller and the route templates it is reachable on</summary>
    private sealed record ControllerAction(Type Controller, MethodInfo Method, string Route)
    {
        public string Name => $"{Controller.Name}.{Method.Name}";
    }

    /// <summary>The backend assemblies that can hold controllers: the controller assembly and its references</summary>
    private static IEnumerable<Assembly> ControllerAssemblies()
    {
        var assemblies = new Dictionary<string, Assembly>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>();
        pending.Enqueue(typeof(TenantController).Assembly);
        while (pending.Count > 0)
        {
            var assembly = pending.Dequeue();
            var name = assembly.GetName().Name;
            if (name == null || !assemblies.TryAdd(name, assembly))
            {
                continue;
            }
            foreach (var reference in assembly.GetReferencedAssemblies()
                         .Where(x => x.Name?.StartsWith("PayrollEngine.", StringComparison.Ordinal) == true))
            {
                pending.Enqueue(Assembly.Load(reference));
            }
        }
        return assemblies.Values;
    }

    /// <summary>The controller types, as discovered by MVC in the controller assemblies</summary>
    private static IEnumerable<Type> Controllers
    {
        get
        {
            var manager = new ApplicationPartManager();
            foreach (var assembly in ControllerAssemblies())
            {
                manager.ApplicationParts.Add(new AssemblyPart(assembly));
            }
            manager.FeatureProviders.Add(new ControllerFeatureProvider());
            var feature = new ControllerFeature();
            manager.PopulateFeature(feature);
            return feature.Controllers.Select(x => x.AsType()).ToList();
        }
    }

    /// <summary>The actions of the controllers with all their routes</summary>
    private static IEnumerable<ControllerAction> Actions() =>
        ActionsOf(Controllers);

    private static IEnumerable<ControllerAction> ActionsOf(IEnumerable<Type> controllers)
    {
        foreach (var controller in controllers)
        {
            var controllerTemplates = TemplatesOf(controller.GetCustomAttributes(true));
            foreach (var method in controller.GetMethods(BindingFlags.Instance | BindingFlags.Public).Where(IsAction))
            {
                foreach (var route in RoutesOf(controllerTemplates, TemplatesOf(method.GetCustomAttributes(true))))
                {
                    yield return new(controller, method, route);
                }
            }
        }
    }

    private static List<string> TemplatesOf(IEnumerable<object> attributes) =>
        attributes.OfType<IRouteTemplateProvider>()
            .Where(x => x.Template != null)
            .Select(x => x.Template)
            .ToList();

    /// <summary>An action as MVC treats it: public instance method, not declared by the controller base</summary>
    private static bool IsAction(MethodInfo method) =>
        !method.IsStatic && !method.IsAbstract && !method.IsGenericMethod && !method.IsSpecialName &&
        method.Name != nameof(IDisposable.Dispose) &&
        method.GetBaseDefinition().DeclaringType is { } declaring &&
        declaring != typeof(object) && declaring != typeof(ControllerBase) &&
        method.GetCustomAttribute<NonActionAttribute>() == null;

    /// <summary>The routes of an action: an absolute action template stands alone, any other extends the controller route</summary>
    private static IEnumerable<string> RoutesOf(List<string> controllerTemplates, List<string> actionTemplates)
    {
        if (actionTemplates.Count == 0)
        {
            actionTemplates = [string.Empty];
        }
        foreach (var action in actionTemplates)
        {
            if (action.StartsWith('/') || action.StartsWith("~/", StringComparison.Ordinal))
            {
                yield return NormalizeRoute(action);
            }
            else if (controllerTemplates.Count == 0)
            {
                if (action.Length > 0)
                {
                    yield return NormalizeRoute(action);
                }
            }
            else
            {
                foreach (var controller in controllerTemplates)
                {
                    yield return NormalizeRoute(action.Length == 0 ? controller : $"{controller.TrimEnd('/')}/{action}");
                }
            }
        }
    }

    /// <summary>Remove the leading slash and the route constraints: <c>/api/{tenantId:int}</c> is <c>api/{tenantId}</c></summary>
    private static string NormalizeRoute(string template)
    {
        var route = template.StartsWith("~/", StringComparison.Ordinal) ? template[2..] : template.TrimStart('/');
        route = Regex.Replace(route, @"\{\*{0,2}(\w+)[^}]*\}", "{$1}");
        return route.TrimEnd('/');
    }

    /// <summary>A route below the tenant routes, or any route with a tenant id</summary>
    private static bool IsTenantRoute(string route) =>
        route.Equals("api/tenants", StringComparison.OrdinalIgnoreCase) ||
        route.StartsWith("api/tenants/", StringComparison.OrdinalIgnoreCase) ||
        route.Split('/').Any(x => x.Equals("{tenantId}", StringComparison.OrdinalIgnoreCase));

    private static bool IsTenantAuthorized(ControllerAction action) =>
        action.Controller.GetCustomAttributes<TenantAuthorizeAttribute>(true).Any() ||
        action.Method.GetCustomAttributes<TenantAuthorizeAttribute>(true).Any();

    private static List<string> WithoutTenantAuthorization(IEnumerable<ControllerAction> actions) =>
        actions
            .Where(x => IsTenantRoute(x.Route) && !IsTenantAuthorized(x))
            .Select(x => $"{x.Name} ({x.Route})")
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    private static List<string> SkippedTenantAuthorization(IEnumerable<ControllerAction> actions) =>
        actions
            .Where(x => x.Method.GetCustomAttributes<SkipTenantAuthAttribute>(true).Any())
            .Select(x => x.Name)
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

    [Fact]
    public void Controllers_are_discovered_in_the_controller_assemblies()
    {
        var assemblies = ControllerAssemblies().Select(x => x.GetName().Name).ToList();
        Assert.Contains("PayrollEngine.Backend.Controller", assemblies);
        Assert.Contains("PayrollEngine.Api.Core", assemblies);

        var controllers = Controllers.ToList();
        Assert.Contains(typeof(TenantController), controllers);
        Assert.Contains(typeof(AdminController), controllers);
        Assert.Contains(Actions(), x => x.Route == "api/tenants/{tenantId}/regulations/{regulationId}/cases/{caseId}/fields/{fieldId}");
    }

    [Fact]
    public void Every_action_below_a_tenant_route_authorizes_the_tenant()
    {
        var actions = Actions().ToList();
        Assert.Contains(actions, x => IsTenantRoute(x.Route));

        var missing = WithoutTenantAuthorization(actions);
        Assert.True(missing.Count == 0, $"Tenant actions without [TenantAuthorize]: {string.Join(", ", missing)}");
    }

    [Fact]
    public void Tenant_authorization_is_skipped_by_the_allowed_actions_only()
    {
        var skipped = SkippedTenantAuthorization(Actions());
        Assert.Equal(SkipTenantAuthActions, skipped.ToArray());
    }

    [Theory]
    [InlineData("api/tenants/{tenantId}/employees", "api/tenants/{tenantId}/employees")]
    [InlineData("/api/tenants/{tenantId:int}/employees", "api/tenants/{tenantId}/employees")]
    [InlineData("~/api/tenants/{tenantId:int}/employees/", "api/tenants/{tenantId}/employees")]
    [InlineData("api/{*path}/{id:int?}", "api/{path}/{id}")]
    public void Routes_are_normalized(string template, string expected) =>
        Assert.Equal(expected, NormalizeRoute(template));

    [Fact]
    public void Action_routes_follow_the_route_attributes()
    {
        var actions = ActionsOf([typeof(RouteVariantsController)]).ToDictionary(x => x.Method.Name, x => x.Route);

        Assert.Equal("api/tenants/{tenantId}/items", actions[nameof(RouteVariantsController.Items)]);
        Assert.Equal("api/tenants/{tenantId}/items/{itemId}", actions[nameof(RouteVariantsController.Item)]);
        Assert.Equal("api/tenants/{tenantId}/absolute", actions[nameof(RouteVariantsController.Absolute)]);
        Assert.Equal("api/tenants/{tenantId}/tilde", actions[nameof(RouteVariantsController.Tilde)]);
    }

    [Fact]
    public void Tenant_actions_without_authorization_are_found_in_every_route_form()
    {
        var missing = WithoutTenantAuthorization(ActionsOf([typeof(RouteVariantsController), typeof(UnauthorizedController)]));

        // the controller route with a constraint, the action routes with a leading slash, a tilde and the action authorization
        Assert.Equal(
            new[]
            {
                "RouteVariantsController.Absolute (api/tenants/{tenantId}/absolute)",
                "RouteVariantsController.Item (api/tenants/{tenantId}/items/{itemId})",
                "RouteVariantsController.Items (api/tenants/{tenantId}/items)",
                "RouteVariantsController.Tilde (api/tenants/{tenantId}/tilde)",
                "UnauthorizedController.Get (api/tenants/{tenantId}/unauthorized)",
                "UnauthorizedController.Other (api/other/{tenantId}/unauthorized)"
            },
            missing.ToArray());
    }

    [Fact]
    public void Authorization_on_the_action_is_accepted()
    {
        var missing = WithoutTenantAuthorization(ActionsOf([typeof(ActionAuthorizedController)]));
        Assert.Empty(missing);
    }

    /// <summary>Test controller without authorization, routes with constraint, leading slash and tilde</summary>
    [Route("api/tenants/{tenantId:int}/items")]
    private sealed class RouteVariantsController : ControllerBase
    {
        [HttpGet]
        public IActionResult Items() => Ok();

        [HttpGet("{itemId:int}")]
        public IActionResult Item(int itemId) => Ok(itemId);

        [HttpGet("/api/tenants/{tenantId:int}/absolute")]
        public IActionResult Absolute() => Ok();

        [HttpGet("~/api/tenants/{tenantId:int}/tilde")]
        public IActionResult Tilde() => Ok();
    }

    /// <summary>Test controller without authorization on a route below the tenant routes and on another tenant route</summary>
    [Route("api/tenants/{tenantId}/unauthorized")]
    private sealed class UnauthorizedController : ControllerBase
    {
        [HttpGet]
        public IActionResult Get() => Ok();

        [HttpGet("/api/other/{tenantId:int}/unauthorized")]
        public IActionResult Other() => Ok();
    }

    /// <summary>Test controller with the authorization on the action only</summary>
    [Route("api/tenants/{tenantId}/action")]
    private sealed class ActionAuthorizedController : ControllerBase
    {
        [HttpGet]
        [TenantAuthorize]
        public IActionResult Get() => Ok();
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
                    .Where(checkedKeys.Contains)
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
    public void Id_parameters_of_the_tenant_actions_are_route_values()
    {
        // an id parameter missing in the route template (e.g. renamed in the route only) binds from the query string
        var missing = Actions()
            .Where(x => IsTenantRoute(x.Route))
            .SelectMany(x => x.Method.GetParameters()
                .Where(parameter => parameter.ParameterType == typeof(int) &&
                                    parameter.Name != null &&
                                    parameter.Name.EndsWith("Id", StringComparison.Ordinal) &&
                                    !parameter.GetCustomAttributes(true).OfType<IBindingSourceMetadata>().Any() &&
                                    !Regex.IsMatch(x.Route, $@"\{{{parameter.Name}\}}", RegexOptions.IgnoreCase))
                .Select(parameter => $"{x.Name}.{parameter.Name}"))
            .Except(QueryIdParameters)
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, $"Id parameters outside the route: {string.Join(", ", missing)}");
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
        foreach (var action in Actions())
        {
            if (action.Route.Contains("/regulations/{regulationId", StringComparison.OrdinalIgnoreCase))
            {
                yield return (action.Route, action.Method);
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
        var misplaced = Actions()
            .Select(x => x.Method)
            .Distinct()
            .Where(x => x.GetCustomAttribute<ReadSemanticAttribute>() != null &&
                        !x.GetCustomAttributes<HttpMethodAttribute>().Any(y => y.HttpMethods.Contains("POST")))
            .Select(x => $"{x.DeclaringType?.Name}.{x.Name}")
            .ToList();
        Assert.True(misplaced.Count == 0, $"[ReadSemantic] on actions other than POST: {string.Join(", ", misplaced)}");
    }
}
