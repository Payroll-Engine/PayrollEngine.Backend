using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PayrollEngine.Domain.Model;

/// <summary>
/// Result reads of a forecast job.
/// A forecast job finishes in the status <see cref="PayrunJobStatus.Forecast"/> and carries a forecast name.
/// The result queries match the job status exactly and the forecast name only when it is given, so a script that asks
/// for the completed results without a forecast name (the default) never sees the earlier jobs of its own forecast.
/// For a forecast job this class applies two rules:
/// <list type="number">
///   <item>A query without forecast name uses the forecast name of the job
///   (<see cref="ResolveForecast"/>); the results without forecast stay visible.</item>
///   <item>A query for the status <see cref="PayrunJobStatus.Complete"/> also reads the jobs of the own forecast in the
///   status <see cref="PayrunJobStatus.Forecast"/> (<see cref="IncludesForecastJobs"/>); the two reads are merged
///   by <see cref="QueryAsync{T}"/>.</item>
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
    public static string ResolveForecast(string jobForecast, string forecast)
    {
        if (!string.IsNullOrWhiteSpace(forecast))
        {
            return forecast;
        }
        return string.IsNullOrWhiteSpace(jobForecast) ? forecast : jobForecast;
    }

    /// <summary>
    /// Test if a query for completed results also reads the forecast jobs of the own forecast
    /// </summary>
    /// <param name="jobForecast">The forecast name of the running job (empty for a legal job)</param>
    /// <param name="queryForecast">The resolved forecast name of the query</param>
    /// <param name="jobStatus">The job status of the query</param>
    public static bool IncludesForecastJobs(string jobForecast, string queryForecast, PayrunJobStatus? jobStatus) =>
        jobStatus == PayrunJobStatus.Complete &&
        !string.IsNullOrWhiteSpace(jobForecast) &&
        string.Equals(jobForecast, queryForecast, StringComparison.Ordinal);

    /// <summary>
    /// Reads the results of a query. When <paramref name="includeForecastJobs"/> is set, the query is executed for the
    /// status <see cref="PayrunJobStatus.Complete"/> and for the status <see cref="PayrunJobStatus.Forecast"/> and the
    /// two reads are merged; otherwise the query is executed once with <paramref name="jobStatus"/>.
    /// </summary>
    /// <param name="includeForecastJobs">Read the forecast jobs too, see <see cref="IncludesForecastJobs"/></param>
    /// <param name="jobStatus">The job status of the query</param>
    /// <param name="fetch">Executes the query for a job status</param>
    /// <param name="consolidationKey">The partition of a consolidated query: only the newest result (by creation date,
    /// then by id) of each key remains, as in the consolidated result procedures. Without key the reads are concatenated.</param>
    public static async Task<IList<T>> QueryAsync<T>(bool includeForecastJobs, PayrunJobStatus? jobStatus,
        Func<PayrunJobStatus?, Task<IEnumerable<T>>> fetch, Func<T, object> consolidationKey = null)
        where T : DomainObjectBase
    {
        if (fetch == null)
        {
            throw new ArgumentNullException(nameof(fetch));
        }

        if (!includeForecastJobs)
        {
            return (await fetch(jobStatus) ?? []).ToList();
        }

        var results = (await fetch(PayrunJobStatus.Complete) ?? []).ToList();
        results.AddRange(await fetch(PayrunJobStatus.Forecast) ?? []);
        if (consolidationKey == null)
        {
            return results;
        }

        return results
            .GroupBy(consolidationKey)
            .Select(group => group
                .OrderByDescending(x => x.Created)
                .ThenByDescending(x => x.Id)
                .First())
            .ToList();
    }
}
