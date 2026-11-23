using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PayrollEngine.Domain.Model.Tests;

public class ForecastJobResultsTests
{
    private static readonly DateTime Period = new(2026, 2, 1);

    private static WageTypeResult Result(int id, DateTime created, decimal value, decimal number = 5010m) =>
        new()
        {
            Id = id,
            Created = created,
            WageTypeNumber = number,
            Start = Period,
            Value = value
        };

    // fetch that returns the results of one status and counts the calls
    private sealed class Source(Dictionary<PayrunJobStatus, List<WageTypeResult>> byStatus)
    {
        public List<PayrunJobStatus?> Calls { get; } = [];

        public Task<IEnumerable<WageTypeResult>> Fetch(PayrunJobStatus? status)
        {
            Calls.Add(status);
            IEnumerable<WageTypeResult> results = status != null && byStatus.TryGetValue(status.Value, out var list)
                ? list
                : [];
            return System.Threading.Tasks.Task.FromResult(results);
        }
    }

    #region ResolveForecast

    [Fact]
    public void ResolveForecast_UsesTheForecastOfTheJob_WhenTheQueryHasNone()
    {
        Assert.Equal("pe-verify-1", ForecastJobResults.ResolveForecast("pe-verify-1", null));
        Assert.Equal("pe-verify-1", ForecastJobResults.ResolveForecast("pe-verify-1", ""));
        Assert.Equal("pe-verify-1", ForecastJobResults.ResolveForecast("pe-verify-1", "  "));
    }

    [Fact]
    public void ResolveForecast_KeepsAnExplicitForecast()
    {
        Assert.Equal("other", ForecastJobResults.ResolveForecast("pe-verify-1", "other"));
    }

    [Fact]
    public void ResolveForecast_LegalJob_IsNotChanged()
    {
        Assert.Null(ForecastJobResults.ResolveForecast(null, null));
        Assert.Null(ForecastJobResults.ResolveForecast("", null));
        Assert.Equal("", ForecastJobResults.ResolveForecast(null, ""));
        Assert.Equal("other", ForecastJobResults.ResolveForecast(null, "other"));
    }

    #endregion

    #region IncludesForecastJobs

    [Fact]
    public void IncludesForecastJobs_ForecastJobReadingCompleted_IsTrue()
    {
        Assert.True(ForecastJobResults.IncludesForecastJobs("f1", "f1", PayrunJobStatus.Complete));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(PayrunJobStatus.Draft)]
    [InlineData(PayrunJobStatus.Forecast)]
    public void IncludesForecastJobs_OtherStatus_IsFalse(PayrunJobStatus? status)
    {
        Assert.False(ForecastJobResults.IncludesForecastJobs("f1", "f1", status));
    }

    [Fact]
    public void IncludesForecastJobs_LegalJob_IsFalse()
    {
        Assert.False(ForecastJobResults.IncludesForecastJobs(null, null, PayrunJobStatus.Complete));
        Assert.False(ForecastJobResults.IncludesForecastJobs("", "", PayrunJobStatus.Complete));
    }

    [Fact]
    public void IncludesForecastJobs_ExplicitOtherForecast_IsFalse()
    {
        Assert.False(ForecastJobResults.IncludesForecastJobs("f1", "other", PayrunJobStatus.Complete));
        Assert.False(ForecastJobResults.IncludesForecastJobs("f1", null, PayrunJobStatus.Complete));
    }

    #endregion

    #region QueryAsync

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutForecastJobs_ReadsOnceWithTheGivenStatus()
    {
        var source = new Source(new() { [PayrunJobStatus.Complete] = [Result(1, Period, 10m)] });

        var results = await ForecastJobResults.QueryAsync(false, PayrunJobStatus.Complete, source.Fetch);

        Assert.Single(results);
        Assert.Equal([PayrunJobStatus.Complete], source.Calls);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutForecastJobs_PassesANullStatusThrough()
    {
        var source = new Source([]);

        await ForecastJobResults.QueryAsync(false, null, source.Fetch);

        Assert.Equal([null], source.Calls);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithForecastJobs_ReadsCompleteAndForecast()
    {
        var source = new Source(new()
        {
            [PayrunJobStatus.Complete] = [Result(1, Period, 10m)],
            [PayrunJobStatus.Forecast] = [Result(2, Period.AddHours(1), 20m)]
        });

        var results = await ForecastJobResults.QueryAsync(true, PayrunJobStatus.Complete, source.Fetch);

        Assert.Equal([PayrunJobStatus.Complete, PayrunJobStatus.Forecast], source.Calls);
        // range queries are concatenated, nothing is dropped
        Assert.Equal([1, 2], results.Select(x => x.Id).OrderBy(x => x));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_KeepsTheNewestResultOfEachKey()
    {
        var source = new Source(new()
        {
            [PayrunJobStatus.Complete] = [Result(1, Period, 10m), Result(3, Period, 30m, number: 5020m)],
            [PayrunJobStatus.Forecast] = [Result(2, Period.AddHours(1), 20m), Result(4, Period.AddHours(-1), 40m, number: 5020m)]
        });

        var results = await ForecastJobResults.QueryAsync(true, PayrunJobStatus.Complete, source.Fetch,
            x => (x.WageTypeNumber, x.Start));

        Assert.Equal(2, results.Count);
        // 5010: the forecast result is newer; 5020: the complete result is newer
        Assert.Equal(20m, results.Single(x => x.WageTypeNumber == 5010m).Value);
        Assert.Equal(30m, results.Single(x => x.WageTypeNumber == 5020m).Value);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_SameCreationDate_TheHigherIdWins()
    {
        var source = new Source(new()
        {
            [PayrunJobStatus.Complete] = [Result(7, Period, 10m)],
            [PayrunJobStatus.Forecast] = [Result(5, Period, 20m)]
        });

        var results = await ForecastJobResults.QueryAsync(true, PayrunJobStatus.Complete, source.Fetch,
            x => (x.WageTypeNumber, x.Start));

        Assert.Equal(10m, Assert.Single(results).Value);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_DifferentPeriodsAreNotMerged()
    {
        var january = new WageTypeResult { Id = 1, Created = Period, WageTypeNumber = 5010m, Start = Period.AddMonths(-1), Value = 1m };
        var source = new Source(new()
        {
            [PayrunJobStatus.Complete] = [january],
            [PayrunJobStatus.Forecast] = [Result(2, Period, 2m)]
        });

        var results = await ForecastJobResults.QueryAsync(true, PayrunJobStatus.Complete, source.Fetch,
            x => (x.WageTypeNumber, x.Start));

        Assert.Equal(2, results.Count);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_NullResults_AreHandled()
    {
        var results = await ForecastJobResults.QueryAsync(true, PayrunJobStatus.Complete,
            _ => System.Threading.Tasks.Task.FromResult<IEnumerable<WageTypeResult>>(null));

        Assert.Empty(results);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutFetch_Throws()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            ForecastJobResults.QueryAsync<WageTypeResult>(false, null, null));
    }

    #endregion
}
