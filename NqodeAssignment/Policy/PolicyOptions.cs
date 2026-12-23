namespace NqodeAssignment.Policy;

/// <summary>
/// The numeric thresholds from policy.md, bound from the <c>Policy</c> section of
/// appsettings.json. The prose in policy.md is the narrative source of truth and goes to the
/// model; these are the machine-readable projection of the same numbers, used by PolicyEngine.
/// </summary>
public sealed class PolicyOptions
{
    public const string SectionName = "Policy";

    /// <summary>Policy rule 1: a meal is reimbursed up to this amount.</summary>
    public decimal MealLimit { get; set; } = 30m;

    /// <summary>Policy rule 1: a meal with a named client is reimbursed up to this amount.</summary>
    public decimal ClientMealLimit { get; set; } = 80m;

    /// <summary>Policy rule 3: accommodation is reimbursed up to this amount per night.</summary>
    public decimal AccommodationPerNight { get; set; } = 120m;

    /// <summary>Policy rule 4: equipment, software and services are approved up to and including this amount.</summary>
    public decimal ApprovalCeiling { get; set; } = 200m;

    /// <summary>policy.md section 3.2: how far the claim may differ from the document total.</summary>
    public decimal AmountTolerance { get; set; } = 0.01m;
}
