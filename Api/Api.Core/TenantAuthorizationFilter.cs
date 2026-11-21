using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using PayrollEngine.Domain.Application.Service;

namespace PayrollEngine.Api.Core;

/// <summary>
/// Action filter that performs tenant authorization.
/// Extracts the tenant id from the route, validates the Auth-Tenant header,
/// and applies the tenant culture to the current async context.
/// A changing action below a regulation route is permitted only for a regulation of the route tenant:
/// a consumer of a shared regulation may read it, but never change the objects of the provider tenant.
/// <para>Skipped when the action is decorated with <see cref="SkipTenantAuthAttribute"/>.</para>
/// </summary>
public class TenantAuthorizationFilter(IControllerRuntime runtime, IRegulationService regulationService) : IAsyncActionFilter
{
    private const string RegulationIdRouteKey = "regulationId";

    /// <inheritdoc />
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        // skip when action is decorated with [SkipTenantAuth]
        if (context.ActionDescriptor.EndpointMetadata.OfType<SkipTenantAuthAttribute>().Any())
        {
            await next();
            return;
        }

        // resolve tenantId from route or action arguments
        if (!TryGetTenantId(context, out var tenantId))
        {
            await next();
            return;
        }

        // tenant authorization header
        context.HttpContext.Request.Headers
            .TryGetValue(BackendSpecification.TenantAuthorizationHeader, out var authTenant);

        // validate tenant
        var tenant = await runtime.DbContext.GetTenantAsync(tenantId, authTenant);
        if (tenant == null)
        {
            context.Result = new UnauthorizedObjectResult($"Invalid tenant with id {tenantId}");
            return;
        }

        // changes below a regulation of another tenant
        if (!ActionSemantic.IsRead(context) &&
            TryGetRouteId(context, RegulationIdRouteKey, out var regulationId))
        {
            var regulationTenantId = await regulationService.GetParentIdAsync(runtime.DbContext, regulationId);
            if (regulationTenantId.HasValue && regulationTenantId.Value != tenantId)
            {
                context.Result = new NotFoundObjectResult($"Unknown regulation with id {regulationId} in tenant {tenantId}");
                return;
            }
        }

        // apply tenant culture to the current async context
        if (!string.IsNullOrWhiteSpace(tenant.Culture) &&
            !string.Equals(CultureInfo.CurrentCulture.Name, tenant.Culture))
        {
            CultureInfo.CurrentCulture = new(tenant.Culture);
        }

        await next();
    }

    private static bool TryGetRouteId(ActionExecutingContext context, string key, out int id)
    {
        id = 0;
        return context.RouteData.Values.TryGetValue(key, out var routeValue) &&
               routeValue is string routeString && int.TryParse(routeString, out id) && id > 0;
    }

    private static bool TryGetTenantId(ActionExecutingContext context, out int tenantId)
    {
        tenantId = 0;

        // try route values first
        if (context.RouteData.Values.TryGetValue("tenantId", out var routeValue))
        {
            return routeValue is string routeString && int.TryParse(routeString, out tenantId);
        }

        // try action arguments (for cases where tenantId is a method parameter)
        if (context.ActionArguments.TryGetValue("tenantId", out var argValue) && argValue is int id)
        {
            tenantId = id;
            return true;
        }

        return false;
    }
}
