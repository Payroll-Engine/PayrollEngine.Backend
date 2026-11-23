using System;
using System.Collections.Generic;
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
/// A route tenant id other than a positive decimal number is rejected as invalid tenant.
/// A reading action below a regulation route is permitted only for a regulation visible to the route tenant:
/// a regulation of the tenant, or a shared regulation with a regulation share for the tenant.
/// A changing action below a regulation route is permitted only for a regulation of the route tenant:
/// a consumer of a shared regulation may read it, but never change the objects of the provider tenant.
/// The regulation objects of the route (<see cref="RegulationObjectRouteKeys"/>) must belong
/// to their parent route object, up to the route regulation.
/// <para>Skipped when the action is decorated with <see cref="SkipTenantAuthAttribute"/>.</para>
/// </summary>
public class TenantAuthorizationFilter(IControllerRuntime runtime, IRegulationService regulationService,
    ICaseService caseService, ICaseFieldService caseFieldService, ICaseRelationService caseRelationService,
    ICollectorService collectorService, ILookupService lookupService, ILookupValueService lookupValueService,
    IReportService reportService, IReportParameterService reportParameterService,
    IReportTemplateService reportTemplateService, IScriptService scriptService,
    IWageTypeService wageTypeService) : IAsyncActionFilter
{
    private const string TenantIdRouteKey = "tenantId";
    private const string RegulationIdRouteKey = "regulationId";
    private const string CaseIdRouteKey = "caseId";
    private const string CaseFieldIdRouteKey = "fieldId";
    private const string CaseRelationIdRouteKey = "relationId";
    private const string CollectorIdRouteKey = "collectorId";
    private const string LookupIdRouteKey = "lookupId";
    private const string LookupValueIdRouteKey = "lookupValueId";
    private const string ReportIdRouteKey = "reportId";
    private const string ReportParameterIdRouteKey = "parameterId";
    private const string ReportTemplateIdRouteKey = "templateId";
    private const string ScriptIdRouteKey = "scriptId";
    private const string WageTypeIdRouteKey = "wageTypeId";

    // regulation objects with the route key of the parent object, parents first
    private static readonly (string RouteKey, string ParentRouteKey)[] ObjectRouteKeys =
    [
        (CaseIdRouteKey, RegulationIdRouteKey),
        (CaseRelationIdRouteKey, RegulationIdRouteKey),
        (CollectorIdRouteKey, RegulationIdRouteKey),
        (LookupIdRouteKey, RegulationIdRouteKey),
        (ReportIdRouteKey, RegulationIdRouteKey),
        (ScriptIdRouteKey, RegulationIdRouteKey),
        (WageTypeIdRouteKey, RegulationIdRouteKey),
        (CaseFieldIdRouteKey, CaseIdRouteKey),
        (LookupValueIdRouteKey, LookupIdRouteKey),
        (ReportParameterIdRouteKey, ReportIdRouteKey),
        (ReportTemplateIdRouteKey, ReportIdRouteKey)
    ];

    /// <summary>
    /// Route keys of the regulation objects with routes below them: child routes (case fields,
    /// lookup values, report parameters and report templates), attribute, rebuild and audit routes
    /// </summary>
    public static IReadOnlyList<string> RegulationObjectRouteKeys { get; } =
        ObjectRouteKeys.Select(x => x.RouteKey).ToList();

    /// <summary>Get the route key of the parent object of a regulation object</summary>
    /// <param name="routeKey">The regulation object route key</param>
    /// <returns>The parent route key: the regulation or a regulation object</returns>
    public static string GetParentRouteKey(string routeKey) =>
        ObjectRouteKeys.Single(x => string.Equals(x.RouteKey, routeKey)).ParentRouteKey;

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
        var requestTenantId = GetTenantId(context);
        if (!requestTenantId.HasValue)
        {
            await next();
            return;
        }
        var tenantId = requestTenantId.Value;

        // tenant authorization header
        context.HttpContext.Request.Headers
            .TryGetValue(BackendSpecification.TenantAuthorizationHeader, out var authTenant);

        // validate tenant
        var tenant = tenantId > 0 ? await runtime.DbContext.GetTenantAsync(tenantId, authTenant) : null;
        if (tenant == null)
        {
            context.Result = new UnauthorizedObjectResult(
                $"Invalid tenant with id {GetRouteValue(context, TenantIdRouteKey) ?? tenantId}");
            return;
        }

        // actions below a regulation
        var regulationResult = await AuthorizeRegulationAsync(context, tenantId);
        if (regulationResult != null)
        {
            context.Result = regulationResult;
            return;
        }

        // apply tenant culture to the current async context
        if (!string.IsNullOrWhiteSpace(tenant.Culture) &&
            !string.Equals(CultureInfo.CurrentCulture.Name, tenant.Culture))
        {
            CultureInfo.CurrentCulture = new(tenant.Culture);
        }

        await next();
    }

    /// <summary>Authorize an action below a regulation route</summary>
    /// <param name="context">The action context</param>
    /// <param name="tenantId">The route tenant id</param>
    /// <returns>The result of a rejected action, null for a permitted action</returns>
    private async Task<IActionResult> AuthorizeRegulationAsync(ActionExecutingContext context, int tenantId)
    {
        var regulationId = GetRouteId(context, RegulationIdRouteKey);
        if (!regulationId.HasValue)
        {
            return null;
        }
        if (regulationId.Value <= 0)
        {
            return UnknownRegulationResult(context, tenantId);
        }

        if (ActionSemantic.IsRead(context))
        {
            // reading a regulation of the tenant or a shared regulation with a share for the tenant
            if (!await regulationService.IsVisibleAsync(runtime.DbContext, tenantId, regulationId.Value))
            {
                return UnknownRegulationResult(context, tenantId);
            }
        }
        else
        {
            // changes below a regulation of another tenant
            var regulationTenantId = await regulationService.GetParentIdAsync(runtime.DbContext, regulationId.Value);
            if (regulationTenantId.HasValue && regulationTenantId.Value != tenantId)
            {
                return UnknownRegulationResult(context, tenantId);
            }
        }

        // actions below an object of another parent
        foreach (var (routeKey, parentRouteKey) in ObjectRouteKeys)
        {
            var objectId = GetRouteId(context, routeKey);
            if (!objectId.HasValue)
            {
                continue;
            }
            // parent objects precede their children and are already checked
            var parentId = GetRouteId(context, parentRouteKey);
            if (objectId.Value <= 0 || !parentId.HasValue ||
                await GetObjectParentIdAsync(routeKey, objectId.Value) != parentId.Value)
            {
                return new NotFoundObjectResult(
                    $"Unknown {routeKey} {GetRouteValue(context, routeKey)} in {parentRouteKey} {GetRouteValue(context, parentRouteKey)}");
            }
        }
        return null;
    }

    private async Task<int?> GetObjectParentIdAsync(string routeKey, int objectId) =>
        routeKey switch
        {
            CaseIdRouteKey => await caseService.GetParentIdAsync(runtime.DbContext, objectId),
            CaseFieldIdRouteKey => await caseFieldService.GetParentIdAsync(runtime.DbContext, objectId),
            CaseRelationIdRouteKey => await caseRelationService.GetParentIdAsync(runtime.DbContext, objectId),
            CollectorIdRouteKey => await collectorService.GetParentIdAsync(runtime.DbContext, objectId),
            LookupIdRouteKey => await lookupService.GetParentIdAsync(runtime.DbContext, objectId),
            LookupValueIdRouteKey => await lookupValueService.GetParentIdAsync(runtime.DbContext, objectId),
            ReportIdRouteKey => await reportService.GetParentIdAsync(runtime.DbContext, objectId),
            ReportParameterIdRouteKey => await reportParameterService.GetParentIdAsync(runtime.DbContext, objectId),
            ReportTemplateIdRouteKey => await reportTemplateService.GetParentIdAsync(runtime.DbContext, objectId),
            ScriptIdRouteKey => await scriptService.GetParentIdAsync(runtime.DbContext, objectId),
            WageTypeIdRouteKey => await wageTypeService.GetParentIdAsync(runtime.DbContext, objectId),
            _ => throw new ArgumentOutOfRangeException(nameof(routeKey), routeKey, "Unknown regulation object route key")
        };

    private static NotFoundObjectResult UnknownRegulationResult(ActionExecutingContext context, int tenantId) =>
        new($"Unknown regulation with id {GetRouteValue(context, RegulationIdRouteKey)} in tenant {tenantId}");

    private static object GetRouteValue(ActionExecutingContext context, string key) =>
        context.RouteData.Values.TryGetValue(key, out var routeValue) ? routeValue : null;

    /// <summary>Get a route id</summary>
    /// <param name="context">The action context</param>
    /// <param name="key">The route key</param>
    /// <returns>The route id, null without route value, zero for a route value other than a positive decimal number</returns>
    private static int? GetRouteId(ActionExecutingContext context, string key)
    {
        if (!context.RouteData.Values.TryGetValue(key, out var routeValue))
        {
            return null;
        }
        // the model binder also converts hexadecimal, signed and padded numbers (e.g. 0x1F),
        // which must not pass this filter unchecked
        return routeValue is string routeString &&
               int.TryParse(routeString, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id
            : 0;
    }

    /// <summary>Get the tenant id</summary>
    /// <param name="context">The action context</param>
    /// <returns>The tenant id, null without tenant, zero for a route value other than a positive decimal number</returns>
    private static int? GetTenantId(ActionExecutingContext context)
    {
        // try route values first
        var routeTenantId = GetRouteId(context, TenantIdRouteKey);
        if (routeTenantId.HasValue)
        {
            return routeTenantId;
        }

        // try action arguments (for cases where tenantId is a method parameter)
        if (context.ActionArguments.TryGetValue(TenantIdRouteKey, out var argValue) && argValue is int id)
        {
            return id;
        }

        return null;
    }
}
