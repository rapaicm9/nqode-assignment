using CsvHelper.Configuration.Attributes;

namespace NqodeAssignment.Models;

/// <summary>One row of claims.csv. Column names are mapped explicitly rather than by convention.</summary>
public sealed class Claim
{
    [Name("id")]
    public int Id { get; set; }

    [Name("employee")]
    public string Employee { get; set; } = "";

    /// <summary>Kept as text: the pipeline never does date arithmetic, so parsing would only add a failure mode.</summary>
    [Name("submitted_date")]
    public string SubmittedDate { get; set; } = "";

    [Name("amount_eur")]
    public decimal AmountEur { get; set; }

    [Name("description")]
    public string Description { get; set; } = "";

    /// <summary>File name of the PDF in the documents directory.</summary>
    [Name("document")]
    public string Document { get; set; } = "";
}
