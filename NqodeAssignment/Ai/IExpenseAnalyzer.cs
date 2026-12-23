using NqodeAssignment.Models;

namespace NqodeAssignment.Ai;

/// <summary>
/// Reads one document and reports what it contains. Implemented by GeminiAnalyzer and by
/// MockAnalyzer, so the pipeline and the rule engine are identical either way.
/// </summary>
public interface IExpenseAnalyzer
{
    /// <summary>Shown in the startup log so a run states which analyzer produced it.</summary>
    string Name { get; }

    Task<AnalysisResult> AnalyzeAsync(Claim claim, string documentText, CancellationToken cancellationToken);
}

/// <summary>
/// Either the extracted facts or a reason they could not be produced. Analyzers report
/// failure rather than throwing, so one bad claim cannot end the run.
/// </summary>
/// <param name="CanRetry">
/// True only when asking again could plausibly help, which means the model answered but the
/// answer was unusable. An HTTP error is not retried here: transient statuses were already
/// retried by the resilience handler, and a hard status such as 404 will never succeed.
/// </param>
public sealed record AnalysisResult(ExtractedFacts? Facts, string? Error, bool CanRetry = false)
{
    public static AnalysisResult Success(ExtractedFacts facts) => new(facts, Error: null);

    public static AnalysisResult Failure(string error, bool canRetry = false) =>
        new(Facts: null, error, canRetry);
}
