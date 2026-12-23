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
public sealed record AnalysisResult(ExtractedFacts? Facts, string? Error)
{
    public static AnalysisResult Success(ExtractedFacts facts) => new(facts, Error: null);

    public static AnalysisResult Failure(string error) => new(Facts: null, error);
}
