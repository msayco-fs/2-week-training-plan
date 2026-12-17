using Hangfire.States;

namespace InvoiceReporting.Api.Reporting;

/// <summary>
/// The Hangfire queue for the jobs that write report temp files: the scheduler,
/// <see cref="QuarterlyReportJob"/> and the temp file cleanup. Email jobs stay
/// on the default queue. Hangfire queue names must be lowercase letters,
/// digits, underscores or dashes.
/// </summary>
/// <remarks>
/// Deploy notes:
/// <list type="bullet">
/// <item>Every Hangfire server that shares this storage must list this queue
/// in its <c>Queues</c>, or report jobs queued on it never run there.</item>
/// <item>Report jobs queued on <c>default</c> before this queue existed are not
/// counted by <see cref="IQuarterlyReportActivity.HasPendingReportWork"/>. They
/// still run. Deploy away from a quarter start (1 Jan, Apr, Jul, Oct), or check
/// the Hangfire dashboard first. The stale-file age check keeps their CSVs safe.</item>
/// <item>Processing and scheduled jobs are still read from every queue, because
/// Hangfire cannot filter them by queue. Both lists are short.</item>
/// </list>
/// </remarks>
public static class ReportQueue
{
    public const string Name = "reports";

    /// <summary>
    /// Queues this server works on. Hangfire serves only <c>default</c> unless told
    /// otherwise, so a job on <see cref="Name"/> would never run without this.
    /// Order is priority order.
    /// </summary>
    public static readonly string[] ServerQueues = [Name, EnqueuedState.DefaultQueue];
}
