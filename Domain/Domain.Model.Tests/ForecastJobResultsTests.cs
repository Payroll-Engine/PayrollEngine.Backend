using System;
using System.Collections.Generic;
using System.Linq;
using PayrollEngine.Domain.Model.Repository;
using Xunit;

namespace PayrollEngine.Domain.Model.Tests;

public class ForecastJobResultsTests
{
    private const string JobForecast = "Budget";
    private static readonly DateTime January = new(2026, 1, 1);
    private static readonly DateTime February = new(2026, 2, 1);
    private static readonly DateTime March = new(2026, 3, 1);
    private static readonly DateTime April = new(2026, 4, 1);

    private static DateTime Day(int day) => January.AddDays(day);

    private static WageTypeResult WageType(int id, int createdDay, decimal value, string forecast = null,
        DateTime? start = null, decimal number = 101m, List<string> tags = null) =>
        new()
        {
            Id = id,
            Created = Day(createdDay),
            WageTypeNumber = number,
            Start = start ?? January,
            End = (start ?? January).AddMonths(1).AddDays(-1),
            Value = value,
            Forecast = forecast,
            Tags = tags ?? []
        };

    private static CollectorResult Collector(int id, int createdDay, decimal value, string forecast = null,
        string name = "Gross") =>
        new()
        {
            Id = id,
            Created = Day(createdDay),
            CollectorName = name,
            Start = January,
            End = February.AddDays(-1),
            Value = value,
            Forecast = forecast,
            Tags = []
        };

    private static WageTypeCustomResult WageTypeCustom(int id, int createdDay, decimal value, string source,
        string forecast = null) =>
        new()
        {
            Id = id,
            Created = Day(createdDay),
            WageTypeNumber = 101m,
            Source = source,
            Start = January,
            End = February.AddDays(-1),
            Value = value,
            Forecast = forecast,
            Tags = []
        };

    private static CollectorCustomResult CollectorCustom(int id, int createdDay, decimal value, string source,
        string forecast = null) =>
        new()
        {
            Id = id,
            Created = Day(createdDay),
            CollectorName = "Gross",
            Source = source,
            Start = January,
            End = February.AddDays(-1),
            Value = value,
            Forecast = forecast,
            Tags = []
        };

    /// <summary>
    /// Result store with the filters of the result procedures: the exact job status (none for a query without
    /// status), the results without forecast and the results of the given forecast name (case-sensitive),
    /// the newest result per key for a consolidated read, the tags after the consolidation
    /// </summary>
    private sealed class Store<T>(Func<T, string> resultForecast, Func<T, object> consolidationKey = null,
        string requiredTag = null)
        where T : DomainObjectBase, ITagObject
    {
        private readonly List<(T Result, PayrunJobStatus Status)> results = [];

        public List<(string Forecast, PayrunJobStatus? Status)> Calls { get; } = [];

        public Store<T> Add(PayrunJobStatus status, params T[] values)
        {
            results.AddRange(values.Select(x => (x, status)));
            return this;
        }

        public System.Threading.Tasks.Task<IEnumerable<T>> Fetch(string forecast, PayrunJobStatus? status)
        {
            Calls.Add((forecast, status));
            var values = results
                .Where(x => status == null || x.Status == status)
                .Where(x => string.IsNullOrEmpty(resultForecast(x.Result)) ||
                            string.Equals(resultForecast(x.Result), forecast, StringComparison.Ordinal))
                .Select(x => x.Result)
                .OrderBy(x => x.Created)
                .ToList();
            if (consolidationKey != null)
            {
                values = values
                    .GroupBy(consolidationKey)
                    .Select(group => group.OrderByDescending(x => x.Created).ThenByDescending(x => x.Id).First())
                    .ToList();
            }
            if (requiredTag != null)
            {
                values = values.Where(x => x.Tags.Contains(requiredTag)).ToList();
            }
            return System.Threading.Tasks.Task.FromResult<IEnumerable<T>>(values);
        }
    }

    private static Store<WageTypeResult> RangeStore() =>
        new(x => x.Forecast);

    private static Store<WageTypeResult> ConsolidatedStore(string requiredTag = null) =>
        new(x => x.Forecast, x => (x.WageTypeNumber, x.Start), requiredTag);

    private static System.Threading.Tasks.Task<IList<WageTypeResult>> RangeAsync(Store<WageTypeResult> store,
        string jobForecast, string forecast, PayrunJobStatus? jobStatus) =>
        ForecastJobResults.QueryAsync(jobForecast, forecast, jobStatus, store.Fetch,
            x => x.Forecast, x => (x.WageTypeNumber, x.Start));

    private static System.Threading.Tasks.Task<IList<WageTypeResult>> ConsolidatedAsync(Store<WageTypeResult> store,
        string jobForecast, string forecast, PayrunJobStatus? jobStatus) =>
        ForecastJobResults.QueryAsync(jobForecast, forecast, jobStatus, store.Fetch,
            x => x.Forecast, x => (x.WageTypeNumber, x.Start), consolidated: true);

    #region ResolveForecast

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ResolveForecast_QueryWithoutForecast_UsesTheForecastOfTheJob(string forecast)
    {
        Assert.Equal((JobForecast, true), ForecastJobResults.ResolveForecast(JobForecast, forecast));
    }

    [Theory]
    [InlineData("Other")]
    [InlineData(JobForecast)]
    [InlineData("budget")]
    public void ResolveForecast_ExplicitForecast_IsKept(string forecast)
    {
        Assert.Equal((forecast, false), ForecastJobResults.ResolveForecast(JobForecast, forecast));
    }

    [Fact]
    public void ResolveForecast_LegalJob_IsNotChanged()
    {
        Assert.Equal((null, false), ForecastJobResults.ResolveForecast(null, null));
        Assert.Equal((null, false), ForecastJobResults.ResolveForecast("", null));
        Assert.Equal(("", false), ForecastJobResults.ResolveForecast(null, ""));
        Assert.Equal(("Other", false), ForecastJobResults.ResolveForecast(null, "Other"));
    }

    #endregion

    #region IncludesForecastJobs

    [Theory]
    [InlineData(PayrunJobStatus.Complete)]
    [InlineData(null)]
    public void IncludesForecastJobs_DefaultForecast_CompleteOrWithoutStatus_IsTrue(PayrunJobStatus? jobStatus)
    {
        Assert.True(ForecastJobResults.IncludesForecastJobs(true, jobStatus));
    }

    [Theory]
    [InlineData(PayrunJobStatus.Draft)]
    [InlineData(PayrunJobStatus.Release)]
    [InlineData(PayrunJobStatus.Process)]
    [InlineData(PayrunJobStatus.Forecast)]
    [InlineData(PayrunJobStatus.Abort)]
    public void IncludesForecastJobs_DefaultForecast_OtherStatus_IsFalse(PayrunJobStatus? jobStatus)
    {
        Assert.False(ForecastJobResults.IncludesForecastJobs(true, jobStatus));
    }

    [Theory]
    [InlineData(PayrunJobStatus.Complete)]
    [InlineData(null)]
    public void IncludesForecastJobs_ExplicitForecastOrLegalJob_IsFalse(PayrunJobStatus? jobStatus)
    {
        Assert.False(ForecastJobResults.IncludesForecastJobs(false, jobStatus));
    }

    #endregion

    #region Legal job and explicit forecast name

    [Theory]
    [InlineData(PayrunJobStatus.Complete)]
    [InlineData(null)]
    public async System.Threading.Tasks.Task QueryAsync_LegalJob_ReadsOnceAndKeepsAllResults(PayrunJobStatus? jobStatus)
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m), WageType(2, 15, 1100m));

        var results = await RangeAsync(store, null, null, jobStatus);

        Assert.Equal([(null, jobStatus)], store.Calls);
        Assert.Equal([1, 2], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_LegalJob_KeepsTheOrderOfTheRead()
    {
        var unordered = new[] { WageType(2, 15, 1100m), WageType(1, 10, 1000m) };
        var results = await ForecastJobResults.QueryAsync(null, null, PayrunJobStatus.Complete,
            (_, _) => System.Threading.Tasks.Task.FromResult<IEnumerable<WageTypeResult>>(unordered),
            x => x.Forecast, x => (x.WageTypeNumber, x.Start));

        Assert.Equal([2, 1], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_ExplicitOwnForecast_Complete_ReadsOnlyCompleteJobs()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 40, 4000m, JobForecast, February));

        var results = await RangeAsync(store, JobForecast, JobForecast, PayrunJobStatus.Complete);

        Assert.Equal([(JobForecast, PayrunJobStatus.Complete)], store.Calls);
        Assert.Equal([1], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutForecast_Complete_ReadsCompleteAndForecastJobs()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 40, 4000m, JobForecast, February));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal([(JobForecast, PayrunJobStatus.Complete), (JobForecast, PayrunJobStatus.Forecast)], store.Calls);
        Assert.Equal([1, 2], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_ExplicitForecastOtherCase_IsAnExplicitForecast()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await RangeAsync(store, JobForecast, "budget", PayrunJobStatus.Complete);

        Assert.Equal([("budget", PayrunJobStatus.Complete)], store.Calls);
        Assert.Equal([1], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_DefaultForecast_OtherStatus_ReadsOnce()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Release, WageType(1, 20, 9100m));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Release);

        Assert.Equal([(JobForecast, PayrunJobStatus.Release)], store.Calls);
        Assert.Equal([1], results.Select(x => x.Id));
    }

    #endregion

    #region Range query

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_ForecastNewerInThePeriod_KeepsTheForecastResults()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal(4000m, results.Sum(x => x.Value));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_LegalNewerInThePeriod_KeepsTheLegalResults()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Forecast, WageType(1, 12, 4000m, JobForecast))
            .Add(PayrunJobStatus.Complete, WageType(2, 15, 1000m));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal([2], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_KeepsAllResultsOfTheForecastSource()
    {
        // forecast retro job: status Complete with the forecast name
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m), WageType(3, 20, 4500m, JobForecast))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal([2, 3], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_KeepsAllResultsOfTheLegalSource()
    {
        // legal retro job newer than the forecast job
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 5, 1000m), WageType(3, 15, 1100m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal([1, 3], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_PeriodsAndWageTypesAreDecidedSeparately()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete,
                WageType(1, 10, 1000m),
                WageType(4, 45, 2000m, start: February),
                WageType(5, 10, 3000m, number: 102m))
            .Add(PayrunJobStatus.Forecast,
                WageType(2, 12, 4000m, JobForecast),
                WageType(3, 40, 5000m, JobForecast, February),
                WageType(6, 5, 6000m, JobForecast, number: 102m));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        // January 101: forecast newer, February 101: legal newer, January 102: legal newer
        Assert.Equal([5, 2, 4], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_IsOrderedByCreationDateThenId()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete,
                WageType(1, 5, 1000m),
                WageType(3, 60, 3000m, start: March),
                WageType(5, 95, 5000m, JobForecast, April))
            .Add(PayrunJobStatus.Forecast,
                WageType(2, 35, 2000m, JobForecast, February),
                WageType(4, 95, 4000m, JobForecast, April));

        var results = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal([1, 2, 3, 4, 5], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_Collector_KeepsTheNewestSource()
    {
        var store = new Store<CollectorResult>(x => x.Forecast)
            .Add(PayrunJobStatus.Complete, Collector(1, 10, 1000m), Collector(3, 10, 300m, name: "Net"))
            .Add(PayrunJobStatus.Forecast, Collector(2, 12, 4000m, JobForecast), Collector(4, 8, 400m, JobForecast, "Net"));

        var results = await ForecastJobResults.QueryAsync(JobForecast, null, PayrunJobStatus.Complete, store.Fetch,
            x => x.Forecast, x => (x.CollectorName, x.Start));

        Assert.Equal([2, 3], results.Select(x => x.Id).OrderBy(x => x));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_WageTypeCustom_KeepsAllSourcesOfTheNewestSource()
    {
        var store = new Store<WageTypeCustomResult>(x => x.Forecast)
            .Add(PayrunJobStatus.Complete, WageTypeCustom(1, 10, 1000m, "Salary"), WageTypeCustom(2, 10, 100m, "Bonus"))
            .Add(PayrunJobStatus.Forecast, WageTypeCustom(3, 12, 4000m, "Salary", JobForecast),
                WageTypeCustom(4, 12, 400m, "Bonus", JobForecast));

        var results = await ForecastJobResults.QueryAsync(JobForecast, null, PayrunJobStatus.Complete, store.Fetch,
            x => x.Forecast, x => (x.WageTypeNumber, x.Start));

        Assert.Equal([3, 4], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Range_CollectorCustom_KeepsAllSourcesOfTheNewestSource()
    {
        var store = new Store<CollectorCustomResult>(x => x.Forecast)
            .Add(PayrunJobStatus.Complete, CollectorCustom(1, 15, 1000m, "Salary"), CollectorCustom(2, 15, 100m, "Bonus"))
            .Add(PayrunJobStatus.Forecast, CollectorCustom(3, 12, 4000m, "Salary", JobForecast),
                CollectorCustom(4, 12, 400m, "Bonus", JobForecast));

        var results = await ForecastJobResults.QueryAsync(JobForecast, null, PayrunJobStatus.Complete, store.Fetch,
            x => x.Forecast, x => (x.CollectorName, x.Start));

        Assert.Equal([1, 2], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutKey_ConcatenatesTheReads()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await ForecastJobResults.QueryAsync(JobForecast, null, PayrunJobStatus.Complete, store.Fetch,
            x => x.Forecast);

        Assert.Equal([1, 2], results.Select(x => x.Id));
    }

    #endregion

    #region Consolidated query

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_KeepsTheNewestResultOfEachKey()
    {
        var store = ConsolidatedStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m), WageType(3, 10, 3000m, number: 102m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast), WageType(4, 8, 6000m, JobForecast, number: 102m));

        var results = await ConsolidatedAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal(4000m, results.Single(x => x.WageTypeNumber == 101m).Value);
        Assert.Equal(3000m, results.Single(x => x.WageTypeNumber == 102m).Value);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_SameCreationDate_TheHigherIdWins()
    {
        var store = ConsolidatedStore()
            .Add(PayrunJobStatus.Complete, WageType(7, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(5, 10, 4000m, JobForecast));

        var results = await ConsolidatedAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal(1000m, Assert.Single(results).Value);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_TwoForecastResults_KeepsTheNewest()
    {
        var store = ConsolidatedStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m), WageType(3, 20, 4500m, JobForecast))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await ConsolidatedAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal(4500m, Assert.Single(results).Value);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_Collector_KeepsTheNewestResult()
    {
        var store = new Store<CollectorResult>(x => x.Forecast, x => (x.CollectorName, x.Start))
            .Add(PayrunJobStatus.Complete, Collector(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, Collector(2, 12, 4000m, JobForecast));

        var results = await ForecastJobResults.QueryAsync(JobForecast, null, PayrunJobStatus.Complete, store.Fetch,
            x => x.Forecast, x => (x.CollectorName, x.Start), consolidated: true);

        Assert.Equal(4000m, Assert.Single(results).Value);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_Consolidated_TagsAreAppliedBeforeTheMerge()
    {
        // the newer forecast result without tag does not hide the older legal result with tag
        var store = ConsolidatedStore(requiredTag: "Tax")
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m, tags: ["Tax"]))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        var results = await ConsolidatedAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.Equal(1000m, Assert.Single(results).Value);
    }

    #endregion

    #region Query without status

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutStatus_ReadsLegalResultsAndCompletedForecastJobs()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m), WageType(4, 70, 4000m, JobForecast, March))
            .Add(PayrunJobStatus.Draft, WageType(2, 40, 2000m, start: February), WageType(5, 100, 5000m, JobForecast, April))
            .Add(PayrunJobStatus.Forecast, WageType(3, 65, 3000m, JobForecast, March))
            .Add(PayrunJobStatus.Abort, WageType(6, 101, 6000m, JobForecast, April));

        var results = await RangeAsync(store, JobForecast, null, null);

        Assert.Equal([(null, null), (JobForecast, PayrunJobStatus.Complete), (JobForecast, PayrunJobStatus.Forecast)],
            store.Calls);
        // the draft and aborted results of the own forecast are not read
        Assert.Equal([1, 2, 3, 4], results.Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_WithoutStatus_ExplicitForecast_ReadsOnce()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Draft, WageType(1, 12, 4000m, JobForecast));

        var results = await RangeAsync(store, JobForecast, JobForecast, null);

        Assert.Equal([(JobForecast, null)], store.Calls);
        Assert.Equal([1], results.Select(x => x.Id));
    }

    /// <summary>
    /// One completed, one forecast and three newer legal correction jobs of the previous period
    /// (Release, Process, Draft), read by a later job of the forecast
    /// </summary>
    private static Store<WageTypeResult> AddCorrectionJobs(Store<WageTypeResult> store) =>
        store
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast))
            .Add(PayrunJobStatus.Release, WageType(3, 20, 9100m))
            .Add(PayrunJobStatus.Process, WageType(4, 25, 9200m))
            .Add(PayrunJobStatus.Draft, WageType(5, 28, 9000m));

    [Theory]
    [InlineData(PayrunJobStatus.Complete, 4000)]
    [InlineData(PayrunJobStatus.Release, 9100)]
    [InlineData(PayrunJobStatus.Draft, 9000)]
    [InlineData(null, 28300)]
    public async System.Threading.Tasks.Task QueryAsync_CorrectionJobs_Range(PayrunJobStatus? jobStatus, int expected)
    {
        var results = await RangeAsync(AddCorrectionJobs(RangeStore()), JobForecast, null, jobStatus);

        Assert.Equal(expected, results.Sum(x => x.Value));
    }

    [Theory]
    [InlineData(PayrunJobStatus.Complete, 4000)]
    [InlineData(PayrunJobStatus.Process, 9200)]
    [InlineData(null, 9000)]
    public async System.Threading.Tasks.Task QueryAsync_CorrectionJobs_Consolidated(PayrunJobStatus? jobStatus, int expected)
    {
        var results = await ConsolidatedAsync(AddCorrectionJobs(ConsolidatedStore()), JobForecast, null, jobStatus);

        Assert.Equal(expected, Assert.Single(results).Value);
    }

    #endregion

    #region Cycle cache

    private static readonly DateTime CycleStart = January;
    private static readonly DateTime PreviousPeriodEnd = new(2026, 4, 30);

    /// <summary>
    /// The cycle cache of a forecast job serves the same results as the direct query
    /// </summary>
    private static async System.Threading.Tasks.Task AssertCacheEqualsQueryAsync(Store<WageTypeResult> store,
        decimal[] numbers = null)
    {
        numbers ??= [101m];
        // pre-load and direct query use the same parameters: no forecast name, status Complete
        var preload = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);
        var cache = new WageTypeCycleCache(CycleStart, PreviousPeriodEnd, numbers, preload, JobForecast);
        var query = await RangeAsync(store, JobForecast, null, PayrunJobStatus.Complete);

        Assert.True(cache.CanServe(numbers, CycleStart, PreviousPeriodEnd, null, PayrunJobStatus.Complete));
        Assert.Equal(query.Select(x => x.Id), cache.Get(numbers).Select(x => x.Id));
    }

    [Fact]
    public async System.Threading.Tasks.Task CycleCache_ForecastNewer_EqualsQuery()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m))
            .Add(PayrunJobStatus.Forecast, WageType(2, 12, 4000m, JobForecast));

        await AssertCacheEqualsQueryAsync(store);
    }

    [Fact]
    public async System.Threading.Tasks.Task CycleCache_LegalNewer_EqualsQuery()
    {
        var store = RangeStore()
            .Add(PayrunJobStatus.Forecast, WageType(1, 12, 4000m, JobForecast))
            .Add(PayrunJobStatus.Complete, WageType(2, 15, 1000m));

        await AssertCacheEqualsQueryAsync(store);
    }

    [Fact]
    public async System.Threading.Tasks.Task CycleCache_SeveralResultsPerPeriod_EqualsQuery()
    {
        // retro results of January created after the February results
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete,
                WageType(1, 10, 1000m),
                WageType(4, 50, 4500m, JobForecast),
                WageType(5, 50, 2000m, start: February))
            .Add(PayrunJobStatus.Forecast,
                WageType(2, 12, 4000m, JobForecast),
                WageType(3, 40, 5000m, JobForecast, February));

        await AssertCacheEqualsQueryAsync(store);
    }

    [Fact]
    public async System.Threading.Tasks.Task CycleCache_SeveralWageTypes_EqualsQuery()
    {
        // the results of the wage types are created interleaved
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete,
                WageType(1, 10, 1000m, number: 101m),
                WageType(2, 11, 100m, number: 102m),
                WageType(5, 30, 2000m, start: February, number: 101m))
            .Add(PayrunJobStatus.Forecast,
                WageType(3, 12, 4000m, JobForecast, number: 101m),
                WageType(4, 13, 400m, JobForecast, number: 102m),
                WageType(6, 31, 500m, JobForecast, February, number: 102m));

        await AssertCacheEqualsQueryAsync(store, [102m, 101m]);
        await AssertCacheEqualsQueryAsync(store, [101m, 102m]);
    }

    #endregion

    #region Pre-load forecast

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void PreloadForecast_JobWithoutForecast_IsTheForecastOfTheJob(string jobForecast)
    {
        Assert.Equal(jobForecast, ForecastJobResults.PreloadForecast(jobForecast));
    }

    [Fact]
    public void PreloadForecast_ForecastJob_IsTheDefault()
    {
        Assert.Null(ForecastJobResults.PreloadForecast(JobForecast));
        Assert.True(ForecastJobResults.ResolveForecast(JobForecast, ForecastJobResults.PreloadForecast(JobForecast)).Defaulted);
    }

    [Fact]
    public async System.Threading.Tasks.Task PreloadForecast_JobWithWhitespaceForecast_ReadsItsResults()
    {
        const string jobForecast = "  ";
        var store = RangeStore()
            .Add(PayrunJobStatus.Complete, WageType(1, 10, 1000m, jobForecast));

        var results = await RangeAsync(store, jobForecast, ForecastJobResults.PreloadForecast(jobForecast),
            PayrunJobStatus.Complete);

        Assert.Equal([(jobForecast, PayrunJobStatus.Complete)], store.Calls);
        Assert.Equal([1], results.Select(x => x.Id));
    }

    #endregion

    #region Arguments

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_NullResults_AreHandled()
    {
        var results = await ForecastJobResults.QueryAsync(JobForecast, null, PayrunJobStatus.Complete,
            (_, _) => System.Threading.Tasks.Task.FromResult<IEnumerable<WageTypeResult>>(null),
            x => x.Forecast, x => (x.WageTypeNumber, x.Start));

        Assert.Empty(results);
    }

    [Fact]
    public async System.Threading.Tasks.Task QueryAsync_InvalidArguments_Throw()
    {
        var store = RangeStore();
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            ForecastJobResults.QueryAsync<WageTypeResult>(null, null, null, null, x => x.Forecast));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            ForecastJobResults.QueryAsync(null, null, null, store.Fetch, null));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            ForecastJobResults.QueryAsync(null, null, null, store.Fetch, x => x.Forecast, consolidated: true));
    }

    #endregion
}
