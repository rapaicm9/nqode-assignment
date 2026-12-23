namespace NqodeAssignment;

/// <summary>Input and output locations, bound from the <c>Paths</c> section of appsettings.json.</summary>
/// <remarks>Values are repo-root-relative and resolved by <see cref="PathResolver"/>.</remarks>
public sealed class PathOptions
{
    public const string SectionName = "Paths";

    public string Claims { get; set; } = "claims.csv";

    public string Documents { get; set; } = "documents";

    /// <summary>The expense policy, loaded as an input and passed to the model.</summary>
    public string Policy { get; set; } = "policy.md";

    public string Results { get; set; } = "results.csv";
}

/// <summary>Run behaviour, bound from the <c>Pipeline</c> section and overridden by CLI flags.</summary>
public sealed class PipelineOptions
{
    public const string SectionName = "Pipeline";

    /// <summary>Process at most this many claims; 0 means all of them. Set by <c>--limit</c>.</summary>
    public int Limit { get; set; }

    /// <summary>Ignore and overwrite any existing results.csv instead of resuming. Set by <c>--fresh</c>.</summary>
    public bool Fresh { get; set; }

    /// <summary>Use the offline heuristic analyzer instead of Gemini. Set by <c>--mock</c>.</summary>
    public bool Mock { get; set; }
}
