namespace NqodeAssignment.Models;

/// <summary>The seven categories allowed in the <c>category</c> column of results.csv.</summary>
public enum ExpenseCategory
{
    Meal,
    Transport,
    Accommodation,
    Equipment,
    Software,
    Services,
    Other,
}

/// <summary>The three decisions allowed in the <c>decision</c> column of results.csv.</summary>
public enum Decision
{
    Approved,
    Rejected,
    ManualReview,
}

/// <summary>
/// Conversions between the enums and the exact strings results.csv must contain.
/// Keeping them here means the CSV vocabulary is defined in one place.
/// </summary>
public static class EnumText
{
    public static string ToCsv(this ExpenseCategory category) => category switch
    {
        ExpenseCategory.Meal => "meal",
        ExpenseCategory.Transport => "transport",
        ExpenseCategory.Accommodation => "accommodation",
        ExpenseCategory.Equipment => "equipment",
        ExpenseCategory.Software => "software",
        ExpenseCategory.Services => "services",
        _ => "other",
    };

    public static string ToCsv(this Decision decision) => decision switch
    {
        Decision.Approved => "APPROVED",
        Decision.Rejected => "REJECTED",
        _ => "MANUAL_REVIEW",
    };

    /// <summary>Anything the model sends that is not one of the seven becomes <c>other</c>.</summary>
    public static ExpenseCategory ParseCategory(string? value) =>
        Enum.TryParse<ExpenseCategory>(value?.Trim(), ignoreCase: true, out var parsed)
            ? parsed
            : ExpenseCategory.Other;

    /// <summary>Anything the model sends that is not APPROVED or REJECTED becomes MANUAL_REVIEW.</summary>
    public static Decision ParseDecision(string? value) => value?.Trim().ToUpperInvariant() switch
    {
        "APPROVED" => Decision.Approved,
        "REJECTED" => Decision.Rejected,
        _ => Decision.ManualReview,
    };
}
