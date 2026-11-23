using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using PayrollEngine.Api.Core;
using PayrollEngine.Domain.Application.Service;
using Xunit;
using IDbContext = PayrollEngine.Domain.Model.IDbContext;
using WageType = PayrollEngine.Domain.Model.WageType;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>Regulation checks of the report queries, invoked without the tenant authorization filter</summary>
public class QueryServiceTests
{
    private const int OwnTenantId = 1;
    private const int OwnRegulationId = 10;
    private const int SharedRegulationId = 20;
    private const int ForeignRegulationId = 30;
    private const string QueryMethod = "QueryWageTypes";

    private readonly List<string> serviceCalls = [];

    [Theory]
    [InlineData(ForeignRegulationId)]
    [InlineData(99)]
    [InlineData(0)]
    public async Task A_query_on_a_regulation_not_visible_to_the_tenant_is_rejected(int regulationId)
    {
        await Assert.ThrowsAsync<QueryException>(() => ExecuteQueryAsync(regulationId));
        await Assert.ThrowsAsync<QueryException>(() => ExecuteReportQueryAsync(regulationId));
        Assert.Throws<QueryException>(() => ExecuteQuery(regulationId));

        Assert.DoesNotContain("IWageTypeService.QueryAsync", serviceCalls);
    }

    [Theory]
    [InlineData(OwnRegulationId)]
    [InlineData(SharedRegulationId)]
    public async Task A_query_on_a_regulation_visible_to_the_tenant_is_executed(int regulationId)
    {
        await ExecuteQueryAsync(regulationId);

        Assert.Equal(new[] { "IRegulationService.IsVisibleAsync", "IRegulationService.ExistsAsync", "IWageTypeService.QueryAsync" },
            serviceCalls);
    }

    #region Helpers

    private static Dictionary<string, string> Parameters(int regulationId) =>
        new() { { "RegulationId", regulationId.ToString() } };

    private Task ExecuteQueryAsync(int regulationId) =>
        new QueryService(new ServiceCollection().BuildServiceProvider()).ExecuteQueryAsync(
            OwnTenantId, QueryMethod, null, Parameters(regulationId), new ControllerContextFake(NewController()));

    private Task ExecuteReportQueryAsync(int regulationId) =>
        new QueryService(new ServiceCollection().BuildServiceProvider()).ExecuteQueryAsync(
            OwnTenantId, "WageTypes", QueryMethod, null, Parameters(regulationId), null, new ControllerContextFake(NewController()));

    private void ExecuteQuery(int regulationId) =>
        new QueryService(new ServiceCollection().BuildServiceProvider()).ExecuteQuery(
            OwnTenantId, QueryMethod, null, Parameters(regulationId), new ControllerContextFake(NewController()));

    private WageTypeController NewController()
    {
        var dbContext = ServiceFake.Create<IDbContext>((name, _) => throw new NotSupportedException(name), []);
        var runtime = ServiceFake.Create<IControllerRuntime>((name, _) => name switch
        {
            "get_DbContext" => dbContext,
            _ => throw new NotSupportedException(name)
        }, []);
        var regulationService = ServiceFake.Create<IRegulationService>((name, args) => name switch
        {
            nameof(IRegulationService.IsVisibleAsync) => (int)args[1] == OwnTenantId &&
                                                         (int)args[2] is OwnRegulationId or SharedRegulationId,
            nameof(IRegulationService.ExistsAsync) => true,
            _ => throw new NotSupportedException(name)
        }, serviceCalls);
        var wageTypeService = ServiceFake.Create<IWageTypeService>((name, _) => name switch
        {
            nameof(IWageTypeService.QueryAsync) => Array.Empty<WageType>(),
            _ => throw new NotSupportedException(name)
        }, serviceCalls);

        var services = new ServiceCollection()
            .AddSingleton(regulationService)
            .AddSingleton(dbContext)
            .BuildServiceProvider();
        return new(regulationService, wageTypeService, runtime)
        {
            ControllerContext = new() { HttpContext = new DefaultHttpContext { RequestServices = services } }
        };
    }

    private sealed class ControllerContextFake(ControllerBase controller) : IApiControllerContext
    {
        public object Activate(Type targetType) => controller;
    }

    #endregion
}
