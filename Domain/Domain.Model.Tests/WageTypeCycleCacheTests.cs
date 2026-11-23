using System;
using System.Collections.Generic;
using System.Linq;
using PayrollEngine.Domain.Model.Repository;
using Xunit;

namespace PayrollEngine.Domain.Model.Tests;

public class WageTypeCycleCacheTests
{
    // -------------------------------------------------------------------------
    // Test data helpers
    // -------------------------------------------------------------------------

    private static readonly DateTime CycleStart = new(2026, 1, 1);
    private static readonly DateTime PreviousPeriodEnd = new(2026, 2, 28); // March payrun → prev end = Feb 28

    private static WageTypeResult MakeResult(decimal number, DateTime periodStart, decimal value = 100m) =>
        new()
        {
            WageTypeNumber = number,
            WageTypeName = $"WT{number}",
            Start = periodStart,
            End = periodStart.AddMonths(1).AddDays(-1),
            Value = value
        };

    private static WageTypeCycleCache BuildCache(
        IEnumerable<decimal> numbers, IEnumerable<WageTypeResult> results) =>
        new(CycleStart, PreviousPeriodEnd, numbers, results);

    // -------------------------------------------------------------------------
    // CanServe — range checks
    // -------------------------------------------------------------------------

    [Fact]
    public void CanServe_ReturnsFalse_WhenStartDoesNotMatchCycleStart()
    {
        var cache = BuildCache([5150m], [MakeResult(5150m, CycleStart)]);
        var wrongStart = CycleStart.AddDays(1);

        var result = cache.CanServe([5150m], wrongStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete);

        Assert.False(result);
    }

    [Fact]
    public void CanServe_ReturnsFalse_WhenEndDoesNotMatchPreviousPeriodEnd()
    {
        var cache = BuildCache([5150m], [MakeResult(5150m, CycleStart)]);
        var wrongEnd = PreviousPeriodEnd.AddDays(1);

        var result = cache.CanServe([5150m], CycleStart, wrongEnd, null, PayrunJobStatus.Complete);

        Assert.False(result);
    }

    [Fact]
    public void CanServe_ReturnsFalse_WhenWageTypeNotPreloaded()
    {
        var cache = BuildCache([5150m], [MakeResult(5150m, CycleStart)]);

        var result = cache.CanServe([8100m], CycleStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete);

        Assert.False(result);
    }

    [Fact]
    public void CanServe_ReturnsFalse_WhenAnyRequestedNumberNotPreloaded()
    {
        var cache = BuildCache([5150m, 8100m],
        [
            MakeResult(5150m, CycleStart),
            MakeResult(8100m, CycleStart)
        ]);

        var result = cache.CanServe([5150m, 8100m, 9999m], CycleStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete);

        Assert.False(result);
    }

    [Fact]
    public void CanServe_ReturnsTrue_WhenExactMatch()
    {
        var cache = BuildCache([5150m, 8100m],
        [
            MakeResult(5150m, CycleStart),
            MakeResult(8100m, CycleStart)
        ]);

        var result = cache.CanServe([5150m, 8100m], CycleStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete);

        Assert.True(result);
    }

    [Fact]
    public void CanServe_ReturnsTrue_WhenRequestedNumbersAreSubsetOfPreloaded()
    {
        var cache = BuildCache([5150m, 8100m, 5100m],
        [
            MakeResult(5150m, CycleStart),
            MakeResult(8100m, CycleStart),
            MakeResult(5100m, CycleStart)
        ]);

        var result = cache.CanServe([5150m, 8100m], CycleStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete);

        Assert.True(result);
    }

    // -------------------------------------------------------------------------
    // Get — result retrieval
    // -------------------------------------------------------------------------

    [Fact]
    public void Get_ReturnsEmpty_WhenNoResultsStoredForNumber()
    {
        var cache = BuildCache([5150m], []);

        var results = cache.Get([5150m]);

        Assert.Empty(results);
    }

    [Fact]
    public void Get_ReturnsSingleResult_ForSinglePeriod()
    {
        var expected = MakeResult(5150m, CycleStart, 1234.56m);
        var cache = BuildCache([5150m], [expected]);

        var results = cache.Get([5150m]);

        Assert.Single(results);
        Assert.Equal(expected.WageTypeNumber, results[0].WageTypeNumber);
        Assert.Equal(expected.Start, results[0].Start);
        Assert.Equal(expected.Value, results[0].Value);
    }

    [Fact]
    public void Get_ReturnsAllPeriodResults_ForSingleWageType()
    {
        var jan = MakeResult(5150m, new DateTime(2026, 1, 1), 500m);
        var feb = MakeResult(5150m, new DateTime(2026, 2, 1), 600m);
        var cache = BuildCache([5150m], [jan, feb]);

        var results = cache.Get([5150m]);

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public void Get_ReturnsResultsForAllRequestedWageTypes()
    {
        // ReSharper disable once RedundantArgumentDefaultValue
        var r1 = MakeResult(5150m, CycleStart, 100m);
        var r2 = MakeResult(8100m, CycleStart, 200m);
        var r3 = MakeResult(5100m, CycleStart, 300m);
        var cache = BuildCache([5150m, 8100m, 5100m], [r1, r2, r3]);

        var results = cache.Get([5150m, 8100m, 5100m]);

        Assert.Equal(3, results.Count);
    }

    [Fact]
    public void Get_ReturnsOnlyRequestedWageTypes_WhenSubsetRequested()
    {
        // ReSharper disable once RedundantArgumentDefaultValue
        var r1 = MakeResult(5150m, CycleStart, 100m);
        var r2 = MakeResult(8100m, CycleStart, 200m);
        var cache = BuildCache([5150m, 8100m], [r1, r2]);

        var results = cache.Get([5150m]);

        Assert.Single(results);
        Assert.Equal(5150m, results[0].WageTypeNumber);
    }

    [Fact]
    public void Get_PreservesOriginalResultObject()
    {
        var original = MakeResult(5150m, CycleStart, 777.77m);
        original.Tags = ["tag1", "tag2"];
        var cache = BuildCache([5150m], [original]);

        var results = cache.Get([5150m]);

        Assert.Same(original, results[0]);
    }

    // -------------------------------------------------------------------------
    // Metadata properties
    // -------------------------------------------------------------------------

    [Fact]
    public void CycleStart_MatchesConstructorArgument()
    {
        var cache = BuildCache([5150m], []);

        Assert.Equal(CycleStart, cache.CycleStart);
    }

    [Fact]
    public void PreviousPeriodEnd_MatchesConstructorArgument()
    {
        var cache = BuildCache([5150m], []);

        Assert.Equal(PreviousPeriodEnd, cache.PreviousPeriodEnd);
    }

    [Fact]
    public void WageTypeNumbers_ContainsAllPreloadedNumbers()
    {
        var cache = BuildCache([5150m, 8100m, 5100m], []);

        Assert.Contains(5150m, cache.WageTypeNumbers);
        Assert.Contains(8100m, cache.WageTypeNumbers);
        Assert.Contains(5100m, cache.WageTypeNumbers);
        Assert.Equal(3, cache.WageTypeNumbers.Count);
    }

    // -------------------------------------------------------------------------
    // Forecast job cache
    // -------------------------------------------------------------------------

    private static WageTypeResult MakeResult(int id, DateTime created, decimal number, DateTime periodStart,
        decimal value, string forecast = null)
    {
        var result = MakeResult(number, periodStart, value);
        result.Id = id;
        result.Created = created;
        result.Forecast = forecast;
        return result;
    }

    [Fact]
    public void Get_LegalJob_KeepsTheNewestResultOfAPeriod()
    {
        var january = new DateTime(2026, 1, 1);
        var cache = BuildCache([5150m],
        [
            MakeResult(1, january, 5150m, january, 100m),
            MakeResult(2, january.AddDays(40), 5150m, january, 110m)
        ]);

        Assert.Equal(110m, Assert.Single(cache.Get([5150m])).Value);
    }

    [Fact]
    public void Get_ForecastJob_KeepsAllResultsOfAPeriod()
    {
        var january = new DateTime(2026, 1, 1);
        var cache = new WageTypeCycleCache(CycleStart, PreviousPeriodEnd, [5150m],
        [
            MakeResult(1, january, 5150m, january, 100m, "Budget"),
            MakeResult(2, january.AddDays(40), 5150m, january, 110m, "Budget")
        ], "Budget");

        Assert.Equal([1, 2], cache.Get([5150m]).Select(x => x.Id));
    }

    [Fact]
    public void Get_ForecastJob_OrdersByCreationDateThenId()
    {
        var january = new DateTime(2026, 1, 1);
        var february = new DateTime(2026, 2, 1);
        var cache = new WageTypeCycleCache(CycleStart, PreviousPeriodEnd, [5150m],
        [
            MakeResult(1, january, 5150m, january, 100m, "Budget"),
            MakeResult(3, february, 5150m, february, 200m, "Budget"),
            MakeResult(2, february, 5150m, january, 110m, "Budget"),
            MakeResult(4, february.AddDays(10), 5150m, january, 120m, "Budget")
        ], "Budget");

        Assert.Equal([1, 2, 3, 4], cache.Get([5150m]).Select(x => x.Id));
    }

    [Fact]
    public void CanServe_ForecastJob_QueryWithThePreloadParameters_IsTrue()
    {
        var cache = new WageTypeCycleCache(CycleStart, PreviousPeriodEnd, [5150m], [], "Budget");

        Assert.True(cache.CanServe([5150m], CycleStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete));
        Assert.True(cache.CanServe([5150m], CycleStart, PreviousPeriodEnd, " ", PayrunJobStatus.Complete));
    }

    [Theory]
    [InlineData("Budget", PayrunJobStatus.Complete)]
    [InlineData("budget", PayrunJobStatus.Complete)]
    [InlineData("Other", PayrunJobStatus.Complete)]
    [InlineData(null, null)]
    [InlineData(null, PayrunJobStatus.Draft)]
    [InlineData(null, PayrunJobStatus.Forecast)]
    public void CanServe_ForecastJob_OtherQueryParameters_IsFalse(string forecast, PayrunJobStatus? jobStatus)
    {
        var cache = new WageTypeCycleCache(CycleStart, PreviousPeriodEnd, [5150m], [], "Budget");

        Assert.False(cache.CanServe([5150m], CycleStart, PreviousPeriodEnd, forecast, jobStatus));
    }

    [Theory]
    [InlineData("Other", PayrunJobStatus.Complete)]
    [InlineData(null, null)]
    [InlineData(null, PayrunJobStatus.Draft)]
    public void CanServe_LegalJob_IgnoresForecastAndStatus(string forecast, PayrunJobStatus? jobStatus)
    {
        var cache = BuildCache([5150m], []);

        Assert.True(cache.CanServe([5150m], CycleStart, PreviousPeriodEnd, forecast, jobStatus));
    }
}
