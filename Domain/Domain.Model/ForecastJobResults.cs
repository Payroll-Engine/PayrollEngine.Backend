using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PayrollEngine.Domain.Model;

/// <summary>
/// Result reads of a forecast job.
/// A forecast job carries a forecast name and finishes in the status <see cref="PayrunJobStatus.Forecast"/>, unless
/// another completed job status is requested. The result queries match the job status exactly and return the results
/// without forecast and the results of the given forecast name, so a script that asks for the completed results without
/// a forecast name (the default) would never see the earlier jobs of its own forecast.
/// For a forecast job this class applies the following rules:
/// <list type="number">
///   <item>A query without forecast name uses the forecast name of the job (<see cref="ResolveForecast"/>). Only this
///   default includes the forecast jobs; a query with an explicit forecast name, also the own one, reads as before.</item>
///   <item>A query for the status <see cref="PayrunJobStatus.Complete"/> reads the jobs in the status
///   <see cref="PayrunJobStatus.Complete"/> and the jobs in the status <see cref="PayrunJobStatus.Forecast"/>.</item>
///   <item>A query without status reads the results without forecast in any status and the results of the own forecast
///   in the status <see cref="PayrunJobStatus.Complete"/> or <see cref="PayrunJobStatus.Forecast"/>; results of the own
///   forecast in another status (e.g. <see cref="PayrunJobStatus.Draft"/> or <see cref="PayrunJobStatus.Abort"/>)
///   are not read.</item>
///   <item>A consolidated query keeps the newest result (by creation date, then by id) of each key, as the consolidated
///   result procedures do.</item>
///   <item>A range query keeps for each key the results of the source (results without forecast or results of the
///   forecast) that holds the newest result of the key (by creation date, then by id). All results of this source
///   remain, a period can have several results (e.g. from retro jobs).</item>
///   <item>The results are ordered by creation date, then by id.</item>
///   <item>Tags are applied by each read, before the merge: the merge compares only results that match the tags. A newer
///   result of the other source without the tags does not hide an older result with the tags.</item>
///   <item>Forecast names are case-sensitive: the forecast jobs are included only with the forecast name of the job as
///   default. An explicit forecast name, also one that differs from the job's name only in case, is passed to the
///   result queries unchanged; whether it matches the stored results depends on the database collation.</item>
/// </list>
/// Legal jobs and queries with an explicit forecast name are not changed.
/// </summary>
public static class ForecastJobResults
{
    /// <summary>
    /// The forecast name of a result query: the given name, or the forecast name of the job when none is given
    /// </summary>
    /// <param name="jobForecast">The forecast name of the running job (empty for a legal job)</param>
    /// <param name="forecast">The forecast name of the query</param>
    /// <returns>The forecast name of the query and whether it is the default forecast name of the job</returns>
    public static (string Forecast, bool Defaulted) ResolveForecast(string jobForecast, string forecast)
    {
        if (!string.IsNullOrWhiteSpace(forecast))
        {
            return (forecast, false);
        }
        return string.IsNullOrWhiteSpace(jobForecast) ? (forecast, false) : (jobForecast, true);
    }

    /// <summary>
    /// Test if a query also reads the forecast jobs of the own forecast:
    /// a query with the default forecast name for the status <see cref="PayrunJobStatus.Complete"/> or without status
    /// </summary>
    /// <param name="forecastDefaulted">The forecast name of the query is the default forecast name of the job,
    /// see <see cref="ResolveForecast"/></param>
    /// <param name="jobStatus">The job status of the query</param>
    public static bool IncludesForecastJobs(bool forecastDefaulted, PayrunJobStatus? jobStatus) =>
        forecastDefaulted && (jobStatus == null || jobStatus == PayrunJobStatus.Complete);

    /// <summary>
    /// The forecast name of a pre-load query of the running job: a forecast job uses its forecast name as default,
    /// a job without forecast name queries with its own (empty) forecast name, as its results were stored with it
    /// </summary>
    /// <param name="jobForecast">The forecast name of the running job (empty for a legal job)</param>
    public static string PreloadForecast(string jobForecast) =>
        string.IsNullOrWhiteSpace(jobForecast) ? jobForecast : null;

    /// <summary>
    /// Reads the results of a query with the rules of this class.
    /// A legal job and a query with an explicit forecast name execute the query once with the given forecast name and
    /// status, the results are returned unchanged.
    /// </summary>
    /// <param name="jobForecast">The forecast name of the running job (empty for a legal job)</param>
    /// <param name="forecast">The forecast name of the query</param>
    /// <param name="jobStatus">The job status of the query</param>
    /// <param name="fetch">Executes the query for a forecast name and a job status</param>
    /// <param name="resultForecast">The forecast name of a result (empty for a result without forecast)</param>
    /// <param name="periodKey">The key of the results of a period: for a consolidated query the partition of the
    /// consolidated result procedure, for a range query the same partition. Without key the reads are concatenated.</param>
    /// <param name="consolidated">The query is consolidated: keep only the newest result of each key</param>
    public static async Task<IList<T>> QueryAsync<T>(string jobForecast, string forecast, PayrunJobStatus? jobStatus,
        Func<string, PayrunJobStatus?, Task<IEnumerable<T>>> fetch, Func<T, string> resultForecast,
        Func<T, object> periodKey = null, bool consolidated = false)
        where T : DomainObjectBase
    {
        if (fetch == null)
        {
            throw new ArgumentNullException(nameof(fetch));
        }
        if (resultForecast == null)
        {
            throw new ArgumentNullException(nameof(resultForecast));
        }
        if (consolidated && periodKey == null)
        {
            throw new ArgumentException("A consolidated query requires a period key.", nameof(periodKey));
        }

        var (queryForecast, defaulted) = ResolveForecast(jobForecast, forecast);
        if (!defaulted)
        {
            return await ReadAsync(fetch, queryForecast, jobStatus);
        }

        List<T> results;
        if (!IncludesForecastJobs(true, jobStatus))
        {
            results = await ReadAsync(fetch, queryForecast, jobStatus);
        }
        else if (jobStatus == PayrunJobStatus.Complete)
        {
            results = await ReadAsync(fetch, queryForecast, PayrunJobStatus.Complete);
            results.AddRange(await ReadAsync(fetch, queryForecast, PayrunJobStatus.Forecast));
        }
        else
        {
            // the given forecast name without the job forecast reads only the results without forecast
            results = await ReadAsync(fetch, forecast, null);
            results.AddRange((await ReadAsync(fetch, queryForecast, PayrunJobStatus.Complete))
                .Where(x => IsForecastResult(x, resultForecast)));
            results.AddRange((await ReadAsync(fetch, queryForecast, PayrunJobStatus.Forecast))
                .Where(x => IsForecastResult(x, resultForecast)));
        }

        if (periodKey != null)
        {
            results = consolidated
                ? KeepNewestResult(results, periodKey)
                : KeepNewestSource(results, periodKey, resultForecast);
        }
        return results
            .OrderBy(x => x.Created)
            .ThenBy(x => x.Id)
            .ToList();
    }

    private static async Task<List<T>> ReadAsync<T>(Func<string, PayrunJobStatus?, Task<IEnumerable<T>>> fetch,
        string forecast, PayrunJobStatus? jobStatus) =>
        (await fetch(forecast, jobStatus) ?? []).ToList();

    private static bool IsForecastResult<T>(T result, Func<T, string> resultForecast) =>
        !string.IsNullOrWhiteSpace(resultForecast(result));

    private static T Newest<T>(IEnumerable<T> results) where T : DomainObjectBase =>
        results
            .OrderByDescending(x => x.Created)
            .ThenByDescending(x => x.Id)
            .First();

    private static List<T> KeepNewestResult<T>(List<T> results, Func<T, object> periodKey)
        where T : DomainObjectBase =>
        results
            .GroupBy(periodKey)
            .Select(Newest)
            .ToList();

    private static List<T> KeepNewestSource<T>(List<T> results, Func<T, object> periodKey,
        Func<T, string> resultForecast)
        where T : DomainObjectBase
    {
        var forecastSources = results
            .GroupBy(periodKey)
            .ToDictionary(group => group.Key, group => IsForecastResult(Newest(group), resultForecast));
        return results
            .Where(x => IsForecastResult(x, resultForecast) == forecastSources[periodKey(x)])
            .ToList();
    }
}
