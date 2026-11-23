using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using PayrollEngine.Api.Core;
using PayrollEngine.Domain.Application.Service;
using Xunit;
using IDbContext = PayrollEngine.Domain.Model.IDbContext;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>Rebuild of a script object, permitted only for an object of the route parent</summary>
public class ScriptObjectRebuildTests
{
    private const int TenantId = 1;
    private const int RegulationId = 10;
    private const int WageTypeId = 110;
    private const int OtherRegulationWageTypeId = 310;

    private readonly List<string> serviceCalls = [];

    [Fact]
    public async Task A_script_object_of_another_parent_is_not_rebuilt()
    {
        var result = await NewController().RebuildWageTypeAsync(TenantId, RegulationId, OtherRegulationWageTypeId);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.DoesNotContain("IWageTypeService.RebuildAsync", serviceCalls);
    }

    [Fact]
    public async Task A_script_object_of_the_parent_is_rebuilt()
    {
        var result = await NewController().RebuildWageTypeAsync(TenantId, RegulationId, WageTypeId);

        Assert.IsType<OkResult>(result);
        Assert.Contains("IWageTypeService.RebuildAsync", serviceCalls);
    }

    private WageTypeController NewController()
    {
        var dbContext = ServiceFake.Create<IDbContext>((name, _) => throw new NotSupportedException(name), []);
        var runtime = ServiceFake.Create<IControllerRuntime>((name, _) => name switch
        {
            "get_DbContext" => dbContext,
            _ => throw new NotSupportedException(name)
        }, []);
        var regulationService = ServiceFake.Create<IRegulationService>((name, _) => throw new NotSupportedException(name), []);
        var wageTypeService = ServiceFake.Create<IWageTypeService>((name, args) => name switch
        {
            // both wage types exist, each in its own regulation
            nameof(IWageTypeService.ExistsAsync) when args.Length == 2 => true,
            nameof(IWageTypeService.ExistsAsync) => (int)args[1] == RegulationId && (int)args[2] == WageTypeId,
            nameof(IWageTypeService.RebuildAsync) => Task.CompletedTask,
            _ => throw new NotSupportedException(name)
        }, serviceCalls);
        return new(regulationService, wageTypeService, runtime);
    }
}
