using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NqodeAssignment.Ai;
using NqodeAssignment.Io;
using NqodeAssignment.Models;
using NqodeAssignment.Pdf;
using NqodeAssignment.Policy;

namespace NqodeAssignment;

/// <summary>
/// Runs the claims through the pipeline: read inputs, detect duplicate documents, then for each
/// claim extract the document text, ask the analyzer what it contains, let the rule engine
/// decide, and append the row immediately.
/// </summary>
public sealed class Pipeline(
    IOptions<PathOptions> pathOptions,
    IOptions<PipelineOptions> pipelineOptions,
    ClaimsReader claimsReader,
    PdfTextExtractor pdfTextExtractor,
    PolicyEngine policyEngine,
    IExpenseAnalyzer analyzer,
    ILogger<Pipeline> logger)
{
    private readonly PathOptions paths = pathOptions.Value;
    private readonly PipelineOptions settings = pipelineOptions.Value;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var claimsPath = PathResolver.ResolveExisting(paths.Claims, "claims file");
        var documentsPath = PathResolver.ResolveExisting(paths.Documents, "documents directory");
        var policyPath = PathResolver.ResolveExisting(paths.Policy, "policy file");
        var resultsPath = PathResolver.ResolveOutput(paths.Results);

        var policy = PolicyDocument.Load(policyPath);
        var claims = claimsReader.Read(claimsPath);

        logger.LogInformation("Claims   : {Count} from {Path}", claims.Count, claimsPath);
        logger.LogInformation("Documents: {Path}", documentsPath);
        logger.LogInformation("Policy   : {Path} (sha256 {Hash})", policyPath, policy.ShortHash);
        logger.LogInformation("Analyzer : {Analyzer}", analyzer.Name);
        logger.LogInformation("Results  : {Path}", resultsPath);

        // Every document is read up front, for all claims, even when --limit is in force: a
        // duplicate whose twin sits outside the window would otherwise go unnoticed.
        var documents = ExtractDocuments(claims, documentsPath);
        var duplicates = FindDuplicates(claims, documents);

        var alreadyDone = settings.Fresh
            ? new HashSet<int>()
            : (IReadOnlySet<int>)ResultsWriter.ReadCompletedIds(resultsPath);

        if (alreadyDone.Count > 0)
        {
            logger.LogInformation("Resuming: {Count} claims already in results.csv will be skipped", alreadyDone.Count);
        }

        var queue = claims.Where(claim => !alreadyDone.Contains(claim.Id)).ToList();
        if (settings.Limit > 0 && queue.Count > settings.Limit)
        {
            logger.LogInformation("Limiting this run to {Limit} of {Count} outstanding claims", settings.Limit, queue.Count);
            queue = queue.Take(settings.Limit).ToList();
        }

        if (queue.Count == 0)
        {
            logger.LogInformation("Nothing to do: every claim already has a result. Use --fresh to start over.");
            return;
        }

        var tally = new Dictionary<string, int>(StringComparer.Ordinal);

        using (var writer = new ResultsWriter(resultsPath))
        {
            writer.Open(settings.Fresh);

            foreach (var claim in queue)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var result = await ProcessAsync(claim, documents[claim.Id], duplicates, cancellationToken);

                writer.Write(result);
                tally[result.Decision] = tally.GetValueOrDefault(result.Decision) + 1;

                logger.LogInformation(
                    "#{Id,-3} {Document,-20} -> {Category,-13} {Amount,9} {Decision}",
                    result.Id,
                    claim.Document,
                    result.Category,
                    result.AmountEur.ToString("0.00", CultureInfo.InvariantCulture),
                    result.Decision);
            }

            // Resuming appends the missing claims after the ones already written, so the file
            // is ordered by run rather than by claim until this runs.
            writer.SortById();
        }

        var summary = string.Join(
            ", ",
            tally.OrderBy(entry => entry.Key, StringComparer.Ordinal).Select(entry => $"{entry.Value} {entry.Key}"));

        logger.LogInformation("Wrote {Count} rows to {Path} ({Summary})", queue.Count, resultsPath, summary);
    }

    private async Task<ClaimResult> ProcessAsync(
        Claim claim,
        DocumentText document,
        IReadOnlyDictionary<int, DuplicateInfo> duplicates,
        CancellationToken cancellationToken)
    {
        var duplicate = duplicates.TryGetValue(claim.Id, out var info) ? info : DuplicateInfo.None;

        if (!document.IsUsable)
        {
            return policyEngine.Decide(claim, facts: null, duplicate, document.Error);
        }

        try
        {
            var analysis = await analyzer.AnalyzeAsync(claim, document.Text, cancellationToken);
            return policyEngine.Decide(claim, analysis.Facts, duplicate, analysis.Error);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // One claim must never end the run; it becomes a manual review and we carry on.
            logger.LogError(ex, "Claim {Id} could not be analyzed", claim.Id);
            return policyEngine.Decide(
                claim,
                facts: null,
                duplicate,
                $"AI processing failed ({ex.GetType().Name}: {ex.Message})");
        }
    }

    /// <summary>Reads every claim's document once, reusing the text when two claims share a file name.</summary>
    private Dictionary<int, DocumentText> ExtractDocuments(IReadOnlyList<Claim> claims, string documentsDirectory)
    {
        var byFileName = new Dictionary<string, DocumentText>(StringComparer.OrdinalIgnoreCase);
        var byClaim = new Dictionary<int, DocumentText>();

        foreach (var claim in claims)
        {
            if (!byFileName.TryGetValue(claim.Document, out var document))
            {
                document = pdfTextExtractor.Extract(documentsDirectory, claim.Document);
                byFileName[claim.Document] = document;
            }

            byClaim[claim.Id] = document;
        }

        var unreadable = byFileName.Values.Count(document => !document.IsUsable);
        logger.LogInformation(
            "Extracted text from {Readable} of {Total} distinct documents",
            byFileName.Count - unreadable,
            byFileName.Count);

        return byClaim;
    }

    /// <summary>
    /// Policy rule 9. Claims are grouped both by document file name and by the hash of the
    /// extracted text, because the same document can be attached twice under different names.
    /// </summary>
    private static Dictionary<int, DuplicateInfo> FindDuplicates(
        IReadOnlyList<Claim> claims,
        IReadOnlyDictionary<int, DocumentText> documents)
    {
        var siblings = claims.ToDictionary(claim => claim.Id, _ => new HashSet<int>());

        void Link(IEnumerable<IGrouping<string, Claim>> groups)
        {
            foreach (var group in groups.Where(group => !string.IsNullOrWhiteSpace(group.Key) && group.Count() > 1))
            {
                foreach (var claim in group)
                {
                    foreach (var other in group.Where(candidate => candidate.Id != claim.Id))
                    {
                        siblings[claim.Id].Add(other.Id);
                    }
                }
            }
        }

        Link(claims.GroupBy(claim => claim.Document, StringComparer.OrdinalIgnoreCase));
        Link(claims.Where(claim => documents[claim.Id].IsUsable)
                   .GroupBy(claim => documents[claim.Id].TextHash, StringComparer.Ordinal));

        return siblings.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.Count == 0
                ? DuplicateInfo.None
                : new DuplicateInfo(true, entry.Value.Order().ToList()));
    }
}
