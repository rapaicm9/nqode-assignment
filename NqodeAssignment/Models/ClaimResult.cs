using CsvHelper.Configuration.Attributes;

namespace NqodeAssignment.Models;

/// <summary>
/// One row of results.csv. Column order and names are pinned by attribute so the output
/// format cannot drift: id, category, amount_eur, decision, reasoning.
/// </summary>
public sealed class ClaimResult
{
    /// <summary>Longest reasoning we will emit; keeps the CSV readable in a spreadsheet.</summary>
    private const int MaxReasoningLength = 300;

    [Index(0), Name("id")]
    public int Id { get; set; }

    [Index(1), Name("category")]
    public string Category { get; set; } = "other";

    /// <summary>Always the amount claimed in claims.csv. See policy.md: the pipeline never silently corrects a figure.</summary>
    [Index(2), Name("amount_eur"), Format("0.00")]
    public decimal AmountEur { get; set; }

    [Index(3), Name("decision")]
    public string Decision { get; set; } = "MANUAL_REVIEW";

    [Index(4), Name("reasoning")]
    public string Reasoning { get; set; } = "";

    public static ClaimResult Create(
        int id,
        ExpenseCategory category,
        decimal amountEur,
        Decision decision,
        string reasoning) => new()
        {
            Id = id,
            Category = category.ToCsv(),
            AmountEur = amountEur,
            Decision = decision.ToCsv(),
            Reasoning = Sanitize(reasoning, decision),
        };

    /// <summary>
    /// Collapses the model's whitespace to a single line and trims on a word boundary.
    /// A multi-line reasoning would survive CSV quoting but makes the file unpleasant to read.
    /// </summary>
    private static string Sanitize(string reasoning, Decision decision)
    {
        var collapsed = string.Join(
            ' ',
            (reasoning ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (collapsed.Length == 0)
        {
            return decision == Models.Decision.ManualReview
                ? "No reasoning was produced for this claim; review it manually."
                : "No reasoning was produced for this claim.";
        }

        if (collapsed.Length <= MaxReasoningLength)
        {
            return collapsed;
        }

        var cut = collapsed.LastIndexOf(' ', MaxReasoningLength - 4);
        var boundary = cut > MaxReasoningLength / 2 ? cut : MaxReasoningLength - 4;
        return string.Concat(collapsed.AsSpan(0, boundary).TrimEnd(), "...");
    }
}
