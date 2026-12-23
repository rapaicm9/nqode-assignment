using System.Globalization;
using System.Text.RegularExpressions;
using NqodeAssignment.Models;

namespace NqodeAssignment.Ai;

/// <summary>
/// Keyword and regex heuristics standing in for the model when <c>--mock</c> is passed, so the
/// pipeline can be exercised end to end without spending API requests, and so the run can still
/// be finished if Gemini is unavailable.
/// </summary>
/// <remarks>
/// Deliberately weaker than the real analyzer: it extracts no line items and cannot tell a
/// business lunch from a private one. It reports <c>MANUAL_REVIEW</c> as its suggestion so the
/// rule engine always writes the reasoning itself rather than quoting a heuristic.
/// <para>
/// All term matching is on whole words. Substring matching looks harmless and is not: "ale"
/// occurs in "dealership", "bus" in "business", "gin" in "engine" and "rum" in "forum".
/// </para>
/// </remarks>
public sealed partial class MockAnalyzer : IExpenseAnalyzer
{
    private static readonly (ExpenseCategory Category, Regex Pattern)[] CategoryPatterns =
    [
        (ExpenseCategory.Meal, Words("lunch", "dinner", "breakfast", "restaurant", "pub", "cafe", "café", "cafeteria", "coffee", "meal", "food", "pizza", "burger", "bistro", "tavern", "grill")),
        (ExpenseCategory.Transport, Words("taxi", "bus", "train", "metro", "tram", "transport", "transportation", "fare", "ride", "ticket", "transit", "parking", "fuel", "flight")),
        // "room" is deliberately absent: it collides with day-rate room hire, which is a
        // service, and hotel documents already score on "hotel" and "night".
        (ExpenseCategory.Accommodation, Words("hotel", "hostel", "apartment", "night", "accommodation", "guesthouse", "lodging")),
        (ExpenseCategory.Software, Words("license", "licence", "subscription", "software", "saas", "plan", "tool")),
        (ExpenseCategory.Equipment, Words("mouse", "keyboard", "laptop", "monitor", "cable", "charger", "headset", "hardware", "printer", "dock", "webcam", "adapter")),
        (ExpenseCategory.Services, Words("printing", "consulting", "service", "venue", "catering", "translation", "design", "training", "conference", "workshop", "repair", "coworking")),
    ];

    private static readonly Regex AlcoholPattern = Words(
        "beer", "wine", "brandy", "rakija", "vodka", "whisky", "whiskey", "prosecco", "champagne",
        "pivo", "vino", "cocktail", "gin", "rum", "liqueur", "spirit", "aperol", "lager", "ale");

    private static readonly Regex PublicTransportPattern = Words("bus", "train", "metro", "tram", "transit", "pass", "ticket");

    private static readonly Regex TaxiPattern = Words("taxi", "cab");

    private static readonly Regex PersonalPattern = Words("personal", "private", "gift", "birthday");

    public string Name => "mock (keyword heuristics, no network)";

    public Task<AnalysisResult> AnalyzeAsync(Claim claim, string documentText, CancellationToken cancellationToken)
    {
        var description = claim.Description;
        var haystack = description + "\n" + documentText;

        var category = PickCategory(description, documentText);
        var isPersonal = PersonalPattern.IsMatch(haystack);

        var facts = new ExtractedFacts
        {
            Category = category.ToCsv(),
            DocumentTotal = FindTotal(documentText) ?? claim.AmountEur,
            Currency = "EUR",
            StatedEurTotal = null,
            IsCreditNote = claim.AmountEur < 0 || CreditNotePattern().IsMatch(haystack),
            LineItems = [],
            ContainsAlcohol = AlcoholPattern.IsMatch(haystack),
            AlcoholAmount = 0m,
            IsClientMeal = ClientPattern().IsMatch(haystack),
            ClientName = ExtractClientName(description),
            TransportType = PickTransportType(haystack, category),
            // Counted from the document alone. The description often repeats the night count,
            // and adding the two together halves the per-night rate.
            Nights = CountNights(documentText, category),
            IsPersonal = isPersonal,
            HasBusinessPurpose = !isPersonal,
            BusinessPurpose = description.Trim(),
            SuggestedDecision = "MANUAL_REVIEW",
            Reasoning = "",
        };

        return Task.FromResult(AnalysisResult.Success(facts));
    }

    /// <summary>Highest keyword score wins; terms in the claim description count double.</summary>
    private static ExpenseCategory PickCategory(string description, string documentText)
    {
        var best = ExpenseCategory.Other;
        var bestScore = 0;

        foreach (var (category, pattern) in CategoryPatterns)
        {
            var score = (pattern.Matches(description).Count * 2) + pattern.Matches(documentText).Count;
            if (score > bestScore)
            {
                bestScore = score;
                best = category;
            }
        }

        return best;
    }

    /// <summary>The figure after the word TOTAL, falling back to the largest money-shaped number.</summary>
    private static decimal? FindTotal(string text)
    {
        var labelled = TotalPattern().Match(text);
        if (labelled.Success && TryParseMoney(labelled.Groups[1].Value, out var total))
        {
            return total;
        }

        decimal? largest = null;
        foreach (Match match in MoneyPattern().Matches(text))
        {
            if (TryParseMoney(match.Groups[1].Value, out var value) && (largest is null || value > largest))
            {
                largest = value;
            }
        }

        return largest;
    }

    /// <summary>Takes the tail of "Lunch with client, Beta Ltd"; ignores tails like "1 night".</summary>
    private static string? ExtractClientName(string description)
    {
        var separator = description.LastIndexOf(',');
        if (separator < 0 || separator == description.Length - 1)
        {
            return null;
        }

        var candidate = description[(separator + 1)..].Trim();
        return candidate.Length > 1 && char.IsUpper(candidate[0]) ? candidate : null;
    }

    private static string PickTransportType(string haystack, ExpenseCategory category)
    {
        if (TaxiPattern.IsMatch(haystack))
        {
            return "taxi";
        }

        if (PublicTransportPattern.IsMatch(haystack))
        {
            return "public";
        }

        return category == ExpenseCategory.Transport ? "other" : "none";
    }

    /// <summary>
    /// Sums the night counts billed on the document: a two-night stay is normally two
    /// "1 night" lines rather than one "2 nights" line.
    /// </summary>
    private static int CountNights(string documentText, ExpenseCategory category)
    {
        var nights = 0;
        foreach (Match match in NightsPattern().Matches(documentText))
        {
            if (int.TryParse(match.Groups[1].Value, out var value) && value > 0)
            {
                nights += value;
            }
        }

        if (nights > 0)
        {
            return nights;
        }

        return category == ExpenseCategory.Accommodation ? 1 : 0;
    }

    private static bool TryParseMoney(string raw, out decimal value) =>
        decimal.TryParse(
            raw.Replace(',', '.'),
            NumberStyles.Number,
            CultureInfo.InvariantCulture,
            out value);

    /// <summary>Builds a whole-word, case-insensitive alternation, tolerating a plural suffix.</summary>
    private static Regex Words(params string[] terms) =>
        new(
            @"\b(?:" + string.Join('|', terms.Select(Regex.Escape)) + @")(?:s|es)?\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    [GeneratedRegex(@"TOTAL[^0-9\-]{0,40}(-?\d+(?:[.,]\d{2})?)", RegexOptions.IgnoreCase)]
    private static partial Regex TotalPattern();

    [GeneratedRegex(@"(-?\d+[.,]\d{2})")]
    private static partial Regex MoneyPattern();

    [GeneratedRegex(@"(\d+)\s*nights?\b", RegexOptions.IgnoreCase)]
    private static partial Regex NightsPattern();

    [GeneratedRegex(@"credit note|refund|cancel", RegexOptions.IgnoreCase)]
    private static partial Regex CreditNotePattern();

    [GeneratedRegex(@"\bclients?\b", RegexOptions.IgnoreCase)]
    private static partial Regex ClientPattern();
}
