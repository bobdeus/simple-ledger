using Portage.Core;

namespace Portage.App.ViewModels;

public enum ResultKind { Success, Nothing, Problem }

/// <summary>One finished export type in the results grid.</summary>
public sealed record ResultRow(string Label, int Records, string Status, ExportFailure Failure = ExportFailure.None, OutputProblemKind? SaveProblem = null)
{
    public ResultKind Kind => KindOf(Status);

    /// <summary>What the user sees: "No records" and features that are off are normal, not failures.</summary>
    public string StatusText => Kind switch
    {
        ResultKind.Success => "Saved",
        _ when Status == ExportTypeResult.NoRecords => "None in QuickBooks",
        _ when Status == ExportTypeResult.Cancelled => "Skipped (cancelled)",
        _ when ExportTypeResult.IsFeatureNotEnabled(Status) => "Not turned on in QuickBooks",
        _ => Failure switch
        {
            ExportFailure.Rejected => "QuickBooks wouldn't accept the request",
            ExportFailure.Busy => "QuickBooks was busy with an open window",
            ExportFailure.BadReply => "QuickBooks sent a reply that couldn't be read",
            ExportFailure.Runaway => "Stopped: QuickBooks kept sending more",
            ExportFailure.SessionLost => "QuickBooks stopped answering",
            ExportFailure.Save => "Couldn't save the file: " + OutputProblems.Describe(SaveProblem ?? OutputProblemKind.Other).ToLowerInvariant(),
            ExportFailure.Unexpected => "Something went wrong",
            _ => "QuickBooks reported a problem",
        },
    };

    /// <summary>The exact status, for whoever helps over the phone.</summary>
    public string? StatusDetail => Kind == ResultKind.Problem ? Status : null;

    public static ResultRow From(ExportTypeResult r, string label) => new(label, r.Records, r.Status, r.Failure, r.SaveProblem);

    public static ResultKind KindOf(string status) =>
        status == ExportTypeResult.Ok ? ResultKind.Success
        : ExportTypeResult.IsProblem(status) ? ResultKind.Problem
        : ResultKind.Nothing;
}
