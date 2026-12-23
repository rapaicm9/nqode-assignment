namespace NqodeAssignment.Models;

/// <summary>
/// What the AI reads out of one document. Deserialized with
/// <see cref="System.Text.Json.JsonNamingPolicy.SnakeCaseLower"/>, so <c>DocumentTotal</c>
/// maps to <c>document_total</c> and matches the responseSchema sent to Gemini.
/// </summary>
/// <remarks>
/// These are facts and judgements, not decisions. The <c>SuggestedDecision</c> is advisory:
/// PolicyEngine makes the call and overrides it whenever the rules disagree.
/// </remarks>
public sealed class ExtractedFacts
{
    /// <summary>Category of the document as a whole, used when no line items were extracted.</summary>
    public string Category { get; set; } = "other";

    /// <summary>Total printed on the document, in <see cref="Currency"/>.</summary>
    public decimal DocumentTotal { get; set; }

    public string Currency { get; set; } = "EUR";

    /// <summary>A EUR conversion stated on the document itself. Null when the document does not give one.</summary>
    public decimal? StatedEurTotal { get; set; }

    public bool IsCreditNote { get; set; }

    public List<LineItem> LineItems { get; set; } = [];

    public bool ContainsAlcohol { get; set; }

    public decimal AlcoholAmount { get; set; }

    public bool IsClientMeal { get; set; }

    /// <summary>Policy rule 1 grants the higher meal limit only when the client is actually named.</summary>
    public string? ClientName { get; set; }

    /// <summary>One of: public, taxi, other, none.</summary>
    public string TransportType { get; set; } = "none";

    /// <summary>Nights billed on an accommodation document; 0 when not applicable.</summary>
    public int Nights { get; set; }

    public bool IsPersonal { get; set; }

    public bool HasBusinessPurpose { get; set; }

    public string? BusinessPurpose { get; set; }

    /// <summary>Advisory only. One of: APPROVED, REJECTED, MANUAL_REVIEW.</summary>
    public string SuggestedDecision { get; set; } = "MANUAL_REVIEW";

    public string Reasoning { get; set; } = "";
}

/// <summary>A single billed line. Categories across line items decide the claim's category.</summary>
public sealed class LineItem
{
    public string Description { get; set; } = "";

    public decimal Amount { get; set; }

    public string Category { get; set; } = "other";
}
