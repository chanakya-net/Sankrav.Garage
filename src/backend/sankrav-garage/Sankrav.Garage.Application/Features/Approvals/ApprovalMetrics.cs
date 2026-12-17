using System.Diagnostics.Metrics;
using Sankrav.Garage.Domain.Enums;

namespace Sankrav.Garage.Application.Features.Approvals;

/// <summary>
/// Approval metrics. Time to answer runs from the request being sent to the answer being saved, so the pilot can see
/// how long customers take. The tags are the method and the decision only: nothing names a job, a customer or a link.
/// </summary>
public static class ApprovalMetrics
{
    public const string MeterName = "Sankrav.Garage.Approvals";
    public const string TimeToAnswerInstrument = "garage.approval.time_to_answer";

    private static readonly Meter Meter = new(MeterName);

    private static readonly Histogram<double> TimeToAnswer = Meter.CreateHistogram<double>(
        TimeToAnswerInstrument,
        unit: "s",
        description: "Time from an approval request being sent to the customer's answer being saved.");

    public static void RecordTimeToAnswer(TimeSpan elapsed, ApprovalMethod method, ApprovalDecision decision) =>
        TimeToAnswer.Record(
            Math.Max(0, elapsed.TotalSeconds),
            new KeyValuePair<string, object?>("approval.method", method.ToString()),
            new KeyValuePair<string, object?>("approval.decision", decision.ToString()));
}
