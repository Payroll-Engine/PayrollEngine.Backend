using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using PayrollEngine.Api.Core;
using PayrollEngine.Domain.Application.Service;
using Xunit;
using IDbContext = PayrollEngine.Domain.Model.IDbContext;
using Tenant = PayrollEngine.Domain.Model.Tenant;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>
/// Tenant and regulation checks of the tenant authorization filter: a tenant reads its own regulations and the shared
/// regulations with a share for the tenant, changes only its own regulations, and reaches the regulation objects
/// only through their parents
/// </summary>
public class TenantAuthorizationFilterTests
{
    private const int OwnTenantId = 1;
    private const int ProviderTenantId = 2;

    private const int OwnRegulationId = 10;
    private const int SharedRegulationId = 20;
    private const int ForeignRegulationId = 30;
    private const int UnknownRegulationId = 99;

    // regulation objects: the first digit is the regulation, the last digit the object level
    private const int OwnObjectId = 110;
    private const int SharedObjectId = 210;
    private const int ForeignObjectId = 310;
    private const int OwnChildId = 111;
    private const int SharedChildId = 211;
    private const int ForeignChildId = 311;
    private const int UnknownObjectId = 999;

    // regulation to tenant
    private static readonly Dictionary<int, int> RegulationTenants = new()
    {
        { OwnRegulationId, OwnTenantId },
        { SharedRegulationId, ProviderTenantId },
        { ForeignRegulationId, ProviderTenantId }
    };

    // regulation objects below the regulation
    private static readonly Dictionary<int, int> RegulationChildren = new()
    {
        { OwnObjectId, OwnRegulationId },
        { SharedObjectId, SharedRegulationId },
        { ForeignObjectId, ForeignRegulationId }
    };

    // regulation objects below another regulation object
    private static readonly Dictionary<int, int> ObjectChildren = new()
    {
        { OwnChildId, OwnObjectId },
        { SharedChildId, SharedObjectId },
        { ForeignChildId, ForeignObjectId }
    };

    // regulation object route key: parent route key and service
    private static readonly Dictionary<string, (string ParentRouteKey, string ServiceName)> RegulationObjects = new()
    {
        { "caseId", ("regulationId", nameof(ICaseService)) },
        { "relationId", ("regulationId", nameof(ICaseRelationService)) },
        { "collectorId", ("regulationId", nameof(ICollectorService)) },
        { "lookupId", ("regulationId", nameof(ILookupService)) },
        { "reportId", ("regulationId", nameof(IReportService)) },
        { "scriptId", ("regulationId", nameof(IScriptService)) },
        { "wageTypeId", ("regulationId", nameof(IWageTypeService)) },
        { "fieldId", ("caseId", nameof(ICaseFieldService)) },
        { "lookupValueId", ("lookupId", nameof(ILookupValueService)) },
        { "parameterId", ("reportId", nameof(IReportParameterService)) },
        { "templateId", ("reportId", nameof(IReportTemplateService)) }
    };

    private readonly List<string> runtimeCalls = [];
    private readonly List<string> serviceCalls = [];
    private bool executed;

    #region Test data

    public static TheoryData<string> ChangeMethods => ["POST", "PUT", "DELETE"];

    // method and read semantic of the reading and changing actions
    private static readonly (string Method, bool ReadSemantic)[] Actions =
    [
        ("GET", false), ("HEAD", false), ("POST", true), ("POST", false), ("PUT", false), ("DELETE", false)
    ];

    private static bool IsChildRouteKey(string routeKey) =>
        RegulationObjects[routeKey].ParentRouteKey != "regulationId";

    public static TheoryData<string, bool, string, int> ObjectsOfOtherParents
    {
        get
        {
            var data = new TheoryData<string, bool, string, int>();
            foreach (var (method, readSemantic) in Actions)
            {
                foreach (var routeKey in RegulationObjects.Keys)
                {
                    var objectIds = IsChildRouteKey(routeKey)
                        ? new[] { SharedChildId, ForeignChildId, UnknownObjectId }
                        : new[] { SharedObjectId, ForeignObjectId, UnknownObjectId };
                    foreach (var objectId in objectIds)
                    {
                        data.Add(method, readSemantic, routeKey, objectId);
                    }
                }
            }
            return data;
        }
    }

    public static TheoryData<string, bool, string> ObjectsOfTheOwnRegulation
    {
        get
        {
            var data = new TheoryData<string, bool, string>();
            foreach (var (method, readSemantic) in Actions)
            {
                foreach (var routeKey in RegulationObjects.Keys)
                {
                    data.Add(method, readSemantic, routeKey);
                }
            }
            return data;
        }
    }

    public static TheoryData<string> RouteKeys
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var routeKey in RegulationObjects.Keys)
            {
                data.Add(routeKey);
            }
            return data;
        }
    }

    #endregion

    #region Tenant

    [Theory]
    [InlineData("0x2")]
    [InlineData("#2")]
    [InlineData("+2")]
    [InlineData(" 2")]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("abc")]
    public async Task A_route_tenant_id_other_than_a_positive_decimal_number_is_rejected(string tenantId)
    {
        var context = NewContext("GET", new() { { "tenantId", tenantId } });

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        Assert.IsType<UnauthorizedObjectResult>(context.Result);
        Assert.False(executed);
        Assert.Empty(runtimeCalls);
    }

    [Fact]
    public async Task A_route_tenant_id_as_positive_decimal_number_is_validated()
    {
        var context = NewContext("GET", new() { { "tenantId", ProviderTenantId.ToString() } });

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        AssertPassed(context);
        Assert.Contains("IDbContext.GetTenantAsync", runtimeCalls);
    }

    [Fact]
    public async Task An_unknown_route_tenant_is_rejected()
    {
        var context = NewContext("GET", new() { { "tenantId", "3" } });

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        Assert.IsType<UnauthorizedObjectResult>(context.Result);
        Assert.False(executed);
    }

    [Theory]
    [InlineData(OwnTenantId, true)]
    [InlineData(3, false)]
    [InlineData(0, false)]
    public async Task A_tenant_id_action_argument_is_validated(int tenantId, bool valid)
    {
        var context = NewContext("GET", new(), arguments: new() { { "tenantId", tenantId } });

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        if (valid)
        {
            AssertPassed(context);
        }
        else
        {
            Assert.IsType<UnauthorizedObjectResult>(context.Result);
            Assert.False(executed);
        }
    }

    [Fact]
    public async Task An_action_without_tenant_is_not_checked()
    {
        var context = NewContext("GET", new());

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        AssertPassed(context);
        Assert.Empty(runtimeCalls);
    }

    #endregion

    #region Regulation

    [Theory]
    [InlineData("GET", false)]
    [InlineData("HEAD", false)]
    [InlineData("POST", true)]
    [InlineData("POST", false)]
    [InlineData("PUT", false)]
    [InlineData("DELETE", false)]
    public async Task A_regulation_of_another_tenant_without_share_is_not_found(string method, bool readSemantic)
    {
        var context = await ExecuteAsync(method, ForeignRegulationId, readSemantic);

        Assert.IsType<NotFoundObjectResult>(context.Result);
        Assert.False(executed);
    }

    [Theory]
    [InlineData("GET", false)]
    [InlineData("HEAD", false)]
    [InlineData("POST", true)]
    public async Task A_shared_regulation_with_share_is_readable(string method, bool readSemantic)
    {
        var context = await ExecuteAsync(method, SharedRegulationId, readSemantic);

        AssertPassed(context);
    }

    [Theory]
    [MemberData(nameof(ChangeMethods))]
    public async Task A_shared_regulation_with_share_is_not_changeable(string method)
    {
        var regulationContext = await ExecuteAsync(method, SharedRegulationId);
        var caseFieldContext = await ExecuteAsync(method, SharedRegulationId, ("caseId", SharedObjectId.ToString()));

        Assert.IsType<NotFoundObjectResult>(regulationContext.Result);
        Assert.IsType<NotFoundObjectResult>(caseFieldContext.Result);
        Assert.False(executed);
    }

    [Theory]
    [InlineData("GET", false)]
    [InlineData("HEAD", false)]
    [InlineData("POST", true)]
    [InlineData("POST", false)]
    [InlineData("PUT", false)]
    [InlineData("DELETE", false)]
    public async Task An_own_regulation_is_readable_and_changeable(string method, bool readSemantic)
    {
        var context = await ExecuteAsync(method, OwnRegulationId, readSemantic);

        AssertPassed(context);
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("PUT")]
    public async Task An_unknown_regulation_is_not_found_on_reading_and_left_to_the_controller_on_changes(string method)
    {
        var context = await ExecuteAsync(method, UnknownRegulationId);

        if (method == "GET")
        {
            Assert.IsType<NotFoundObjectResult>(context.Result);
        }
        else
        {
            // a change below an unknown regulation is rejected by the controller
            AssertPassed(context);
        }
    }

    [Theory]
    [InlineData("GET", "0x1E")]
    [InlineData("PUT", "0x1E")]
    [InlineData("PUT", "#1E")]
    [InlineData("PUT", "+30")]
    [InlineData("PUT", " 30")]
    [InlineData("PUT", "0")]
    [InlineData("PUT", "-30")]
    [InlineData("GET", "abc")]
    public async Task A_regulation_route_id_other_than_a_positive_decimal_number_is_not_found(string method, string regulationId)
    {
        var context = await ExecuteAsync(method, regulationId, false);

        Assert.IsType<NotFoundObjectResult>(context.Result);
        Assert.Empty(serviceCalls);
    }

    #endregion

    #region Regulation objects

    [Fact]
    public void Every_regulation_object_route_key_is_tested()
    {
        Assert.Equal(TenantAuthorizationFilter.RegulationObjectRouteKeys.Order(), RegulationObjects.Keys.Order());
    }

    [Theory]
    [MemberData(nameof(RouteKeys))]
    public void A_regulation_object_is_checked_against_its_parent(string routeKey)
    {
        Assert.Equal(RegulationObjects[routeKey].ParentRouteKey, TenantAuthorizationFilter.GetParentRouteKey(routeKey));
    }

    [Theory]
    [MemberData(nameof(ObjectsOfOtherParents))]
    public async Task An_object_of_another_parent_below_an_own_regulation_is_not_found(
        string method, bool readSemantic, string routeKey, int objectId)
    {
        var context = await ExecuteAsync(method, OwnRegulationId, readSemantic, ObjectRoute(routeKey, objectId, OwnObjectId));

        Assert.IsType<NotFoundObjectResult>(context.Result);
        Assert.False(executed);
    }

    [Theory]
    [MemberData(nameof(ObjectsOfTheOwnRegulation))]
    public async Task An_object_of_the_own_regulation_passes(string method, bool readSemantic, string routeKey)
    {
        var objectId = IsChildRouteKey(routeKey) ? OwnChildId : OwnObjectId;
        var context = await ExecuteAsync(method, OwnRegulationId, readSemantic, ObjectRoute(routeKey, objectId, OwnObjectId));

        AssertPassed(context);
        // one query for the regulation, one for each regulation object of the route
        var expectedCalls = new List<string>
        {
            IsReadAction(method, readSemantic) ? "IRegulationService.IsVisibleAsync" : "IRegulationService.GetParentIdAsync"
        };
        if (IsChildRouteKey(routeKey))
        {
            expectedCalls.Add($"{RegulationObjects[RegulationObjects[routeKey].ParentRouteKey].ServiceName}.GetParentIdAsync");
        }
        expectedCalls.Add($"{RegulationObjects[routeKey].ServiceName}.GetParentIdAsync");
        Assert.Equal(expectedCalls, serviceCalls);
    }

    [Theory]
    [MemberData(nameof(RouteKeys))]
    public async Task An_object_of_a_shared_regulation_with_share_is_readable(string routeKey)
    {
        var objectId = IsChildRouteKey(routeKey) ? SharedChildId : SharedObjectId;

        var getContext = await ExecuteAsync("GET", SharedRegulationId, false, ObjectRoute(routeKey, objectId, SharedObjectId));
        Assert.Null(getContext.Result);
        var postContext = await ExecuteAsync("POST", SharedRegulationId, true, ObjectRoute(routeKey, objectId, SharedObjectId));
        Assert.Null(postContext.Result);
    }

    [Theory]
    [MemberData(nameof(RouteKeys))]
    public async Task An_object_of_another_regulation_below_a_shared_regulation_is_not_found(string routeKey)
    {
        var ownContext = await ExecuteAsync("GET", SharedRegulationId, false,
            ObjectRoute(routeKey, IsChildRouteKey(routeKey) ? OwnChildId : OwnObjectId, SharedObjectId));
        var foreignContext = await ExecuteAsync("GET", SharedRegulationId, false,
            ObjectRoute(routeKey, IsChildRouteKey(routeKey) ? ForeignChildId : ForeignObjectId, SharedObjectId));

        Assert.IsType<NotFoundObjectResult>(ownContext.Result);
        Assert.IsType<NotFoundObjectResult>(foreignContext.Result);
        Assert.False(executed);
    }

    [Theory]
    [InlineData("fieldId")]
    [InlineData("lookupValueId")]
    [InlineData("parameterId")]
    [InlineData("templateId")]
    public async Task A_child_object_without_its_parent_in_the_route_is_not_found(string routeKey)
    {
        var context = await ExecuteAsync("GET", OwnRegulationId, false, (routeKey, OwnChildId.ToString()));

        Assert.IsType<NotFoundObjectResult>(context.Result);
        Assert.False(executed);
    }

    [Theory]
    [InlineData("caseId", "0x136")]
    [InlineData("lookupId", "+320")]
    [InlineData("reportId", "0")]
    [InlineData("wageTypeId", " 110")]
    [InlineData("fieldId", "-111")]
    public async Task An_object_route_id_other_than_a_positive_decimal_number_is_not_found(string routeKey, string objectId)
    {
        var route = new List<(string Key, string Value)> { (routeKey, objectId) };
        if (IsChildRouteKey(routeKey))
        {
            route.Add((RegulationObjects[routeKey].ParentRouteKey, OwnObjectId.ToString()));
        }
        var readContext = await ExecuteAsync("GET", OwnRegulationId, false, route.ToArray());
        var changeContext = await ExecuteAsync("PUT", OwnRegulationId, false, route.ToArray());

        Assert.IsType<NotFoundObjectResult>(readContext.Result);
        Assert.IsType<NotFoundObjectResult>(changeContext.Result);
        Assert.False(executed);
    }

    #endregion

    [Fact]
    public async Task An_action_without_tenant_authorization_is_not_checked()
    {
        var context = NewContext("PUT", new() { { "tenantId", OwnTenantId.ToString() }, { "regulationId", ForeignRegulationId.ToString() } },
            metadata: [new SkipTenantAuthAttribute()]);

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        AssertPassed(context);
        Assert.Empty(serviceCalls);
    }

    [Fact]
    public async Task A_route_without_regulation_is_not_checked()
    {
        var context = NewContext("PUT", new() { { "tenantId", OwnTenantId.ToString() }, { "caseId", ForeignObjectId.ToString() } });

        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));

        AssertPassed(context);
        Assert.Empty(serviceCalls);
    }

    #region Helpers

    private void AssertPassed(ActionExecutingContext context)
    {
        Assert.Null(context.Result);
        Assert.True(executed);
    }

    private static bool IsReadAction(string method, bool readSemantic) =>
        method is "GET" or "HEAD" || (method == "POST" && readSemantic);

    /// <summary>Route values of a regulation object, including the parent object of a child</summary>
    private static (string Key, string Value)[] ObjectRoute(string routeKey, int objectId, int parentId)
    {
        var parentRouteKey = RegulationObjects[routeKey].ParentRouteKey;
        return IsChildRouteKey(routeKey)
            ? [(parentRouteKey, parentId.ToString()), (routeKey, objectId.ToString())]
            : [(routeKey, objectId.ToString())];
    }

    private Task<ActionExecutingContext> ExecuteAsync(string method, int regulationId,
        params (string Key, string Value)[] routeValues) =>
        ExecuteAsync(method, regulationId.ToString(), false, routeValues);

    private Task<ActionExecutingContext> ExecuteAsync(string method, int regulationId, bool readSemantic,
        params (string Key, string Value)[] routeValues) =>
        ExecuteAsync(method, regulationId.ToString(), readSemantic, routeValues);

    private async Task<ActionExecutingContext> ExecuteAsync(string method, string regulationId, bool readSemantic,
        params (string Key, string Value)[] routeValues)
    {
        var route = new Dictionary<string, string>
        {
            { "tenantId", OwnTenantId.ToString() },
            { "regulationId", regulationId }
        };
        foreach (var (key, value) in routeValues)
        {
            route[key] = value;
        }
        var context = readSemantic
            ? NewContext(method, route, metadata: [new ReadSemanticAttribute()])
            : NewContext(method, route);
        await NewFilter().OnActionExecutionAsync(context, NextAsync(context));
        return context;
    }

    private static ActionExecutingContext NewContext(string method, Dictionary<string, string> route,
        Dictionary<string, object> arguments = null, params object[] metadata)
    {
        var httpContext = new DefaultHttpContext
        {
            Request =
            {
                Method = method
            }
        };
        var routeData = new RouteData();
        foreach (var (key, value) in route)
        {
            routeData.Values[key] = value;
        }
        var actionContext = new ActionContext(httpContext, routeData,
            new ActionDescriptor { EndpointMetadata = metadata.ToList() });
        return new(actionContext, new List<IFilterMetadata>(), arguments ?? new Dictionary<string, object>(), new object());
    }

    private ActionExecutionDelegate NextAsync(ActionExecutingContext context) =>
        () =>
        {
            executed = true;
            return Task.FromResult(new ActionExecutedContext(context, context.Filters, context.Controller));
        };

    private TenantAuthorizationFilter NewFilter()
    {
        var dbContext = ServiceFake.Create<IDbContext>((name, args) => name switch
        {
            nameof(IDbContext.GetTenantAsync) => (int)args[0] is OwnTenantId or ProviderTenantId
                ? new Tenant { Id = (int)args[0] }
                : null,
            _ => throw new System.NotSupportedException(name)
        }, runtimeCalls);
        var runtime = ServiceFake.Create<IControllerRuntime>((name, _) => name switch
        {
            "get_DbContext" => dbContext,
            _ => throw new System.NotSupportedException(name)
        }, []);

        var regulationService = ServiceFake.Create<IRegulationService>((name, args) => name switch
        {
            nameof(IRegulationService.GetParentIdAsync) =>
                RegulationTenants.TryGetValue((int)args[1], out var tenantId) ? tenantId : null,
            nameof(IRegulationService.IsVisibleAsync) => IsVisible((int)args[1], (int)args[2]),
            _ => throw new System.NotSupportedException(name)
        }, serviceCalls);

        return new(runtime, regulationService,
            NewObjectService<ICaseService>(RegulationChildren),
            NewObjectService<ICaseFieldService>(ObjectChildren),
            NewObjectService<ICaseRelationService>(RegulationChildren),
            NewObjectService<ICollectorService>(RegulationChildren),
            NewObjectService<ILookupService>(RegulationChildren),
            NewObjectService<ILookupValueService>(ObjectChildren),
            NewObjectService<IReportService>(RegulationChildren),
            NewObjectService<IReportParameterService>(ObjectChildren),
            NewObjectService<IReportTemplateService>(ObjectChildren),
            NewObjectService<IScriptService>(RegulationChildren),
            NewObjectService<IWageTypeService>(RegulationChildren));
    }

    private T NewObjectService<T>(Dictionary<int, int> objectParents) where T : class =>
        ServiceFake.Create<T>((name, args) => name switch
        {
            "GetParentIdAsync" => objectParents.TryGetValue((int)args[1], out var parentId) ? parentId : (int?)null,
            _ => throw new System.NotSupportedException(name)
        }, serviceCalls);

    // own regulation, or the shared regulation with a share for the own tenant
    private static bool IsVisible(int tenantId, int regulationId) =>
        RegulationTenants.TryGetValue(regulationId, out var regulationTenantId) &&
        (regulationTenantId == tenantId || (regulationId == SharedRegulationId && tenantId == OwnTenantId));

    #endregion
}
