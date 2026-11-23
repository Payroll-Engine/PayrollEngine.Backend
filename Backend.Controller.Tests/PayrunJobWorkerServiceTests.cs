using PayrollEngine.Api.Core;
using Xunit;

namespace PayrollEngine.Backend.Controller.Tests;

/// <summary>Status of a payrun job finalized by the background worker</summary>
public class PayrunJobWorkerServiceTests
{
    [Fact]
    public void Forecast_job_without_requested_status_ends_in_forecast()
    {
        Assert.Equal(PayrunJobStatus.Forecast, PayrunJobWorkerService.GetCompletedJobStatus(null, "Budget"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Legal_job_without_requested_status_stays_draft(string forecast)
    {
        Assert.Null(PayrunJobWorkerService.GetCompletedJobStatus(null, forecast));
    }

    [Theory]
    [InlineData(PayrunJobStatus.Complete, "Budget")]
    [InlineData(PayrunJobStatus.Draft, "Budget")]
    [InlineData(PayrunJobStatus.Release, "Budget")]
    [InlineData(PayrunJobStatus.Forecast, "Budget")]
    [InlineData(PayrunJobStatus.Complete, null)]
    [InlineData(PayrunJobStatus.Forecast, null)]
    public void Requested_status_is_kept(PayrunJobStatus requestedStatus, string forecast)
    {
        Assert.Equal(requestedStatus, PayrunJobWorkerService.GetCompletedJobStatus(requestedStatus, forecast));
    }

    [Fact]
    public void Requested_abort_is_ignored()
    {
        Assert.Null(PayrunJobWorkerService.GetCompletedJobStatus(PayrunJobStatus.Abort, null));
        Assert.Equal(PayrunJobStatus.Forecast, PayrunJobWorkerService.GetCompletedJobStatus(PayrunJobStatus.Abort, "Budget"));
    }
}
