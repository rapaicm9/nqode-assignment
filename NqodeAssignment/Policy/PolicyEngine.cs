using System.Globalization;
using Microsoft.Extensions.Options;
using NqodeAssignment.Models;

namespace NqodeAssignment.Policy;

/// <summary>Whether this claim's document is also attached to other claims, and which.</summary>
public sealed record DuplicateInfo(bool IsDuplicate, IReadOnlyList<int> OtherClaimIds)
{
    public static readonly DuplicateInfo None = new(false, []);
}

/// <summary>
/// Applies the expense policy to the facts the AI extracted. This is the deterministic half
/// of the pipeline: a pure function of its inputs, with no I/O, no clock and no network, so
/// the same inputs always produce the same decision.
/// </summary>
/// <remarks>
/// Precedence follows policy.md section 3 exactly, first match wins. The AI's
/// <see cref="ExtractedFacts.SuggestedDecision"/> is never trusted as the outcome; it only
/// decides whose wording ends up in the reasoning column.
/// </remarks>
public sealed class PolicyEngine(IOptions<PolicyOptions> options)
{
    /// <summary>
    /// How far the line items may drift from the claimed total before they are treated as an
    /// incomplete reading of the document. Looser than the claim-to-document tolerance because
    /// several individually rounded lines accumulate error.
    /// </summary>
    private const decimal LineItemReconciliationTolerance = 0.05m;

    private readonly PolicyOptions limits = options.Value;

    public ClaimResult Decide(Claim claim, ExtractedFacts? facts, DuplicateInfo duplicate, string? failureReason)
    {
        var category = PickCategory(facts);

        // 1. The same document submitted more than once (policy rule 9).
        if (duplicate.IsDuplicate)
        {
            var others = string.Join(", ", duplicate.OtherClaimIds);
            var plural = duplicate.OtherClaimIds.Count > 1 ? "claims" : "claim";
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                $"The same document is also attached to {plural} {others}. Check which submission is the valid one before reimbursing either.");
        }

        // 2. Credit note (policy rule 10). The negative amount alone is enough; no AI needed.
        if (claim.AmountEur < 0 || facts?.IsCreditNote == true)
        {
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                "This is a credit note for a negative amount. Check that the original expense was reimbursed before offsetting it.");
        }

        // 3. Operational failure: the document could not be read, or the AI did not answer
        //    (policy.md section 4). Never a policy decision, always a human's problem.
        if (failureReason is not null)
        {
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                $"{Capitalize(failureReason)}. Process this claim manually.");
        }

        if (facts is null)
        {
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                "No facts could be extracted from the document. Process this claim manually.");
        }

        // 4. Non-EUR document with no conversion stated on it (policy.md section 3.3).
        var documentTotal = facts.StatedEurTotal ?? facts.DocumentTotal;
        if (!IsEur(facts.Currency) && facts.StatedEurTotal is null)
        {
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                $"The document totals {Money(facts.DocumentTotal)} {facts.Currency.Trim().ToUpperInvariant()} and states no EUR conversion. Convert it at the rate for {claim.SubmittedDate} and check the claimed amount.");
        }

        // 5. The claim must match the document (policy rule 8, tolerance from policy.md 3.2).
        if (Math.Abs(claim.AmountEur - documentTotal) > limits.AmountTolerance)
        {
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                $"The claim states {Money(claim.AmountEur)} EUR but the document totals {Money(documentTotal)} EUR. Check which figure is correct.");
        }

        // 6. Alcohol is not reimbursed (policy rule 5). policy.md 3.1: the whole claim goes.
        if (facts.ContainsAlcohol)
        {
            var alcohol = facts.AlcoholAmount > 0
                ? $" ({Money(facts.AlcoholAmount)} EUR of the total)"
                : "";
            return Judged(
                claim,
                category,
                Decision.Rejected,
                facts,
                $"The document includes alcohol{alcohol}, which is not reimbursed under any circumstances.");
        }

        // 7. Personal expenses are not reimbursed (policy rule 6).
        if (facts.IsPersonal)
        {
            return Judged(
                claim,
                category,
                Decision.Rejected,
                facts,
                "The document is a personal expense, which is not reimbursed.");
        }

        // 8. Every claim needs a clear business purpose (policy rule 7). A taxi that is not
        //    for business lands here too (policy.md 3.5).
        if (!facts.HasBusinessPurpose)
        {
            var reason = IsTaxi(facts.TransportType)
                ? "This is a taxi fare with no business purpose stated; a taxi is reimbursed only when it is for business."
                : "No clear business purpose is stated for this expense.";
            return Judged(claim, category, Decision.Rejected, facts, reason);
        }

        // 9-13. Category limits.
        return ApplyLimits(claim, category, facts);
    }

    /// <summary>
    /// Tests each category present on the document against that category's own limit
    /// (policy.md 3.9). A hotel bill carrying a dinner and parking is judged on its room rate,
    /// its meal and its transport separately, rather than on the invoice total.
    /// </summary>
    private ClaimResult ApplyLimits(Claim claim, ExpenseCategory category, ExtractedFacts facts)
    {
        // policy.md 3.7: nothing in the policy approves an expense that fits no category.
        if (category == ExpenseCategory.Other)
        {
            return Mechanical(
                claim,
                category,
                Decision.ManualReview,
                "The expense does not fall into a category the policy covers. Confirm what was bought and decide manually.");
        }

        var subtotals = Subtotals(claim, facts, category);
        var mixed = subtotals.Count > 1;

        // Rejections outrank manual review, so every category is checked for a breach of a
        // hard limit before any is checked against the approval ceiling.
        foreach (var (itemCategory, amount) in subtotals.OrderBy(entry => entry.Key))
        {
            var breach = CheckHardLimit(itemCategory, amount, facts, mixed);
            if (breach is not null)
            {
                return Mechanical(claim, category, Decision.Rejected, breach);
            }
        }

        foreach (var (itemCategory, amount) in subtotals.OrderBy(entry => entry.Key))
        {
            var breach = CheckApprovalCeiling(itemCategory, amount, mixed);
            if (breach is not null)
            {
                return Mechanical(claim, category, Decision.ManualReview, breach);
            }
        }

        return Approve(claim, category, facts, subtotals);
    }

    /// <summary>
    /// Amount per category. Falls back to treating the claim as a single amount in the
    /// dominant category when there are no line items, or when they fail to account for the
    /// claimed total: trusting partial line items would test the limits against too little.
    /// </summary>
    private static Dictionary<ExpenseCategory, decimal> Subtotals(
        Claim claim,
        ExtractedFacts facts,
        ExpenseCategory dominant)
    {
        var itemised = facts.LineItems
            .Where(item => item.Amount != 0)
            .GroupBy(item => EnumText.ParseCategory(item.Category))
            .ToDictionary(group => group.Key, group => group.Sum(item => Math.Abs(item.Amount)));

        var reconciles = itemised.Count > 0
            && Math.Abs(itemised.Values.Sum() - claim.AmountEur) <= LineItemReconciliationTolerance;

        return reconciles
            ? itemised
            : new Dictionary<ExpenseCategory, decimal> { [dominant] = claim.AmountEur };
    }

    /// <summary>Limits whose breach is a rejection: meals (rule 1) and accommodation (rule 3).</summary>
    private string? CheckHardLimit(ExpenseCategory category, decimal amount, ExtractedFacts facts, bool mixed)
    {
        switch (category)
        {
            case ExpenseCategory.Meal:
            {
                var clientNamed = facts.IsClientMeal && !string.IsNullOrWhiteSpace(facts.ClientName);
                var limit = clientNamed ? limits.ClientMealLimit : limits.MealLimit;
                if (amount <= limit)
                {
                    return null;
                }

                // policy.md 3.4: the limits read "at most", so over-limit is a rejection.
                if (clientNamed)
                {
                    return $"A client meal with {facts.ClientName!.Trim()} at {Money(amount)} EUR exceeds the {Money(limit)} EUR limit for client meals.";
                }

                if (facts.IsClientMeal)
                {
                    return $"The claim is for a client meal but the document names no client, so the {Money(limit)} EUR meal limit applies and {Money(amount)} EUR exceeds it.";
                }

                var subject = mixed ? "The meal on this document costs" : "The meal costs";
                return $"{subject} {Money(amount)} EUR, above the {Money(limit)} EUR limit for a meal.";
            }

            case ExpenseCategory.Accommodation:
            {
                var nights = Math.Max(1, facts.Nights);
                var perNight = decimal.Round(amount / nights, 2, MidpointRounding.AwayFromZero);
                if (perNight <= limits.AccommodationPerNight)
                {
                    return null;
                }

                var nightsText = nights == 1 ? "1 night" : $"{nights} nights";
                return $"Accommodation at {Money(perNight)} EUR per night over {nightsText} exceeds the {Money(limits.AccommodationPerNight)} EUR per-night limit.";
            }

            default:
                // Transport has no ceiling: public transport is always approved (rule 2), and a
                // taxi without a business purpose was already rejected at step 8.
                return null;
        }
    }

    /// <summary>Policy rule 4: over the ceiling is explicitly a manual review, not a rejection.</summary>
    private string? CheckApprovalCeiling(ExpenseCategory category, decimal amount, bool mixed)
    {
        if (category is not (ExpenseCategory.Equipment or ExpenseCategory.Software or ExpenseCategory.Services))
        {
            return null;
        }

        if (amount <= limits.ApprovalCeiling)
        {
            return null;
        }

        var subject = mixed ? $"the {category.ToCsv()} on this document" : "this";
        return $"At {Money(amount)} EUR {subject} is above the {Money(limits.ApprovalCeiling)} EUR limit for {category.ToCsv()}. Confirm the purchase was authorised before approving it.";
    }

    private static ClaimResult Approve(
        Claim claim,
        ExpenseCategory category,
        ExtractedFacts facts,
        IReadOnlyDictionary<ExpenseCategory, decimal> subtotals)
    {
        var purpose = string.IsNullOrWhiteSpace(facts.BusinessPurpose)
            ? ""
            : $" Business purpose: {facts.BusinessPurpose!.Trim()}.";

        if (subtotals.Count > 1)
        {
            var breakdown = string.Join(
                ", ",
                subtotals.OrderByDescending(entry => entry.Value)
                         .Select(entry => $"{entry.Key.ToCsv()} {Money(entry.Value)} EUR"));

            return Judged(
                claim,
                category,
                Decision.Approved,
                facts,
                $"The document covers {breakdown}, and each part is within its own policy limit.{purpose}");
        }

        return Judged(
            claim,
            category,
            Decision.Approved,
            facts,
            $"The claimed amount matches the document and is within the policy limits for {category.ToCsv()}.{purpose}");
    }

    /// <summary>
    /// The category with the largest summed line-item total wins, as required when a document
    /// spans several categories. Falls back to the document-level category.
    /// </summary>
    private static ExpenseCategory PickCategory(ExtractedFacts? facts)
    {
        if (facts is null)
        {
            return ExpenseCategory.Other;
        }

        if (facts.LineItems.Count > 0)
        {
            var largest = facts.LineItems
                .GroupBy(item => EnumText.ParseCategory(item.Category))
                .Select(group => new { Category = group.Key, Total = group.Sum(item => Math.Abs(item.Amount)) })
                .OrderByDescending(entry => entry.Total)
                .ThenBy(entry => entry.Category)
                .First();

            if (largest.Total > 0)
            {
                return largest.Category;
            }
        }

        return EnumText.ParseCategory(facts.Category);
    }

    /// <summary>
    /// A decision the rules made on their own. The engine owns the wording, so the text can
    /// never contradict the outcome.
    /// </summary>
    private static ClaimResult Mechanical(Claim claim, ExpenseCategory category, Decision decision, string reasoning) =>
        ClaimResult.Create(claim.Id, category, claim.AmountEur, decision, reasoning);

    /// <summary>
    /// A decision that rested on the AI's judgement. Keeps the model's own sentence when it
    /// reached the same outcome, since it has the document detail; otherwise the engine's.
    /// </summary>
    private static ClaimResult Judged(
        Claim claim,
        ExpenseCategory category,
        Decision decision,
        ExtractedFacts facts,
        string fallback)
    {
        var agrees = EnumText.ParseDecision(facts.SuggestedDecision) == decision
                     && !string.IsNullOrWhiteSpace(facts.Reasoning);

        return ClaimResult.Create(claim.Id, category, claim.AmountEur, decision, agrees ? facts.Reasoning : fallback);
    }

    private static bool IsEur(string? currency) =>
        string.IsNullOrWhiteSpace(currency) || currency.Trim().Equals("EUR", StringComparison.OrdinalIgnoreCase);

    private static bool IsTaxi(string? transportType) =>
        transportType?.Trim().Equals("taxi", StringComparison.OrdinalIgnoreCase) == true;

    private static string Money(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Capitalize(string text) =>
        text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];
}
