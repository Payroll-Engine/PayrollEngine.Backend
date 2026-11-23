using System;
using System.Collections.Generic;
using System.Linq;

namespace PayrollEngine.Domain.Model.Repository;

/// <summary>
/// Per-employee in-memory cache for WageType cycle results.
/// Pre-loaded once at PayrunEmployeeStart for all WageTypes tagged via the payroll
/// ClusterSet referenced by <c>Payroll.ClusterSet.ClusterSetWageTypeCycle</c>.
/// Serves <c>GetWageTypeResults(cycleStart, previousPeriodEnd)</c> calls from memory,
/// eliminating one DB round-trip per qualifying WageType per employee.
/// Works for any calendar cycle type (annual, quarterly, monthly, etc.).
/// The pre-load reads the completed results without forecast name (see <see cref="ForecastJobResults"/>).
/// A cache of a forecast job holds all pre-loaded results of a period and serves the same results as the query.
/// A cache of a legal job keeps the newest result per period and serves the queries without checking the
/// forecast name and the job status.
/// </summary>
public sealed class WageTypeCycleCache
{
    // (wageTypeNumber, periodStart) → WageTypeResults of the period
    private readonly Dictionary<(decimal Number, DateTime PeriodStart), List<WageTypeResult>> cache = new();

    /// <summary>The cycle start date this cache covers (inclusive lower bound).</summary>
    public DateTime CycleStart { get; }

    /// <summary>
    /// The inclusive upper bound of the pre-loaded date range.
    /// Equals the last day of the previous period (<c>PayrunJob.PeriodStart.AddDays(-1)</c>).
    /// </summary>
    public DateTime PreviousPeriodEnd { get; }

    /// <summary>The WageType numbers pre-loaded into this cache.</summary>
    public IReadOnlyCollection<decimal> WageTypeNumbers { get; }

    /// <summary>The forecast name of the job (empty for a legal job).</summary>
    public string Forecast { get; }

    private bool IsForecast => !string.IsNullOrWhiteSpace(Forecast);

    /// <summary>
    /// Initialises the cache from the bulk-loaded results.
    /// </summary>
    /// <param name="cycleStart">Inclusive lower bound of the covered date range.</param>
    /// <param name="previousPeriodEnd">Inclusive upper bound (<c>PeriodStart - 1 day</c>).</param>
    /// <param name="wageTypeNumbers">The WageType numbers that were pre-loaded.</param>
    /// <param name="results">The DB results to populate the cache from, ordered by creation date.</param>
    /// <param name="forecast">The forecast name of the job (empty for a legal job).</param>
    public WageTypeCycleCache(DateTime cycleStart, DateTime previousPeriodEnd,
        IEnumerable<decimal> wageTypeNumbers, IEnumerable<WageTypeResult> results, string forecast = null)
    {
        CycleStart = cycleStart;
        PreviousPeriodEnd = previousPeriodEnd;
        WageTypeNumbers = wageTypeNumbers.ToList().AsReadOnly();
        Forecast = forecast;

        foreach (var r in results)
        {
            var key = (r.WageTypeNumber, r.Start);
            if (IsForecast && cache.TryGetValue(key, out var periodResults))
            {
                periodResults.Add(r);
            }
            else
            {
                cache[key] = [r];
            }
        }
    }

    /// <summary>
    /// Returns <c>true</c> when this cache can fully serve the given query without a DB call.
    /// The <paramref name="start"/>/<paramref name="end"/> range must match exactly and all
    /// requested numbers must be among the pre-loaded WageType numbers.
    /// A cache of a forecast job serves only queries with the parameters of the pre-load:
    /// no <paramref name="forecast"/> name and the <paramref name="jobStatus"/> <see cref="PayrunJobStatus.Complete"/>.
    /// </summary>
    public bool CanServe(IList<decimal> numbers, DateTime start, DateTime end, string forecast, PayrunJobStatus? jobStatus)
    {
        if (start != CycleStart || end != PreviousPeriodEnd)
        {
            return false;
        }

        if (IsForecast && (!string.IsNullOrWhiteSpace(forecast) || jobStatus != PayrunJobStatus.Complete))
        {
            return false;
        }

        return numbers.All(n => WageTypeNumbers.Contains(n));
    }

    /// <summary>
    /// Returns the cached results for the given WageType numbers.
    /// The results of a forecast job cache are ordered by creation date, then by id, across all WageType numbers.
    /// Only call after <see cref="CanServe"/> returns <c>true</c>.
    /// </summary>
    public IList<WageTypeResult> Get(IList<decimal> numbers)
    {
        if (IsForecast)
        {
            return cache.Where(e => numbers.Contains(e.Key.Number))
                .SelectMany(e => e.Value)
                .OrderBy(x => x.Created).ThenBy(x => x.Id)
                .ToList();
        }

        var results = new List<WageTypeResult>();
        foreach (var number in numbers)
        {
            foreach (var kv in cache.Where(e => e.Key.Number == number))
            {
                results.AddRange(kv.Value);
            }
        }
        return results;
    }
}
