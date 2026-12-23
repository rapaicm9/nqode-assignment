namespace NqodeAssignment.Ai;

/// <summary>Gemini endpoint and request behaviour, bound from the <c>Gemini</c> section of appsettings.json.</summary>
/// <remarks>The API key is deliberately absent: it comes from the GEMINI_API_KEY environment
/// variable or from user-secrets, never from a file in the repository.</remarks>
public sealed class GeminiOptions
{
    public const string SectionName = "Gemini";

    public string Endpoint { get; set; } = "https://generativelanguage.googleapis.com/v1beta";

    /// <summary>Pinned rather than an alias, so a rerun reproduces the committed results.</summary>
    public string Model { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>Zero: extraction should be repeatable, not creative.</summary>
    public double Temperature { get; set; }

    /// <summary>Kept under the free tier's 15/minute.</summary>
    public int RequestsPerMinute { get; set; } = 12;

    /// <summary>Total attempts per claim, including the first.</summary>
    public int MaxAttempts { get; set; } = 5;

    public int TimeoutSeconds { get; set; } = 60;

    public int RetryBaseDelaySeconds { get; set; } = 2;

    /// <summary>Caps the backoff so one long Retry-After cannot stall the whole run.</summary>
    public int MaxRetryDelaySeconds { get; set; } = 60;

    /// <summary>Guard against a malformed document producing an enormous request.</summary>
    public int MaxDocumentCharacters { get; set; } = 20000;
}
