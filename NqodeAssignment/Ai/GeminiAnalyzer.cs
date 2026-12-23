using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NqodeAssignment.Models;
using NqodeAssignment.Policy;

namespace NqodeAssignment.Ai;

/// <summary>
/// Extracts facts from a document with Gemini's <c>generateContent</c> endpoint, constrained by
/// a response schema so the reply is always JSON in the shape the rule engine expects.
/// </summary>
/// <remarks>
/// Transport-level failures (429, 5xx, timeouts) are retried by the resilience handler
/// configured on the HttpClient. This class handles the application-level failures: a blocked
/// prompt, a truncated answer, or JSON that will not deserialize. All of them are reported as
/// <see cref="AnalysisResult.Failure"/> so the claim becomes a manual review instead of
/// ending the run.
/// </remarks>
public sealed class GeminiAnalyzer(
    HttpClient httpClient,
    IOptions<GeminiOptions> options,
    PolicyDocument policy,
    ILogger<GeminiAnalyzer> logger) : IExpenseAnalyzer, IDisposable
{
    private static readonly JsonSerializerOptions FactsSerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private readonly GeminiOptions settings = options.Value;

    /// <summary>Serializes requests and spaces them out; the free tier is per project, not per thread.</summary>
    private readonly SemaphoreSlim throttle = new(1, 1);

    private DateTimeOffset nextAllowedStart = DateTimeOffset.MinValue;

    public string Name => $"Gemini {settings.Model} (temperature {settings.Temperature})";

    public async Task<AnalysisResult> AnalyzeAsync(Claim claim, string documentText, CancellationToken cancellationToken)
    {
        // One re-ask when the model returns something unparseable, as planned; transport
        // failures are already retried a layer below.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            await WaitForSlotAsync(cancellationToken);

            var result = await SendAsync(claim, documentText, cancellationToken);
            if (result.Facts is not null || !result.CanRetry || attempt == 2)
            {
                return result;
            }

            logger.LogWarning("Claim {Id}: {Error}. Asking once more.", claim.Id, result.Error);
        }

        return AnalysisResult.Failure("AI processing failed after a repeated attempt");
    }

    private async Task<AnalysisResult> SendAsync(Claim claim, string documentText, CancellationToken cancellationToken)
    {
        var request = new
        {
            systemInstruction = new { parts = new[] { new { text = GeminiPrompt.SystemInstruction(policy) } } },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = new[]
                    {
                        new { text = GeminiPrompt.ClaimContent(claim, documentText, settings.MaxDocumentCharacters) },
                    },
                },
            },
            generationConfig = new
            {
                temperature = settings.Temperature,
                responseMimeType = "application/json",
                responseSchema = JsonNode.Parse(GeminiPrompt.ResponseSchemaJson),
            },
        };

        var url = $"{settings.Endpoint.TrimEnd('/')}/models/{settings.Model}:generateContent";

        using var response = await httpClient.PostAsJsonAsync(url, request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            // The body carries Google's error message; the key travels in a header, not here.
            return AnalysisResult.Failure(
                $"the model returned HTTP {(int)response.StatusCode} ({Summarize(body)})");
        }

        return ParseResponse(body);
    }

    private static AnalysisResult ParseResponse(string body)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            return AnalysisResult.Failure($"the model's response was not valid JSON ({ex.Message})", canRetry: true);
        }

        using (document)
        {
            var root = document.RootElement;

            if (root.TryGetProperty("promptFeedback", out var feedback)
                && feedback.TryGetProperty("blockReason", out var blockReason))
            {
                return AnalysisResult.Failure($"the request was blocked by the model ({blockReason.GetString()})");
            }

            if (!root.TryGetProperty("candidates", out var candidates)
                || candidates.ValueKind != JsonValueKind.Array
                || candidates.GetArrayLength() == 0)
            {
                return AnalysisResult.Failure("the model returned no candidates");
            }

            var candidate = candidates[0];

            if (candidate.TryGetProperty("finishReason", out var finishReason)
                && finishReason.GetString() is { } reason
                && !reason.Equals("STOP", StringComparison.OrdinalIgnoreCase))
            {
                // MAX_TOKENS or SAFETY: whatever text exists is incomplete and must not be trusted.
                return AnalysisResult.Failure($"the model stopped early ({reason})");
            }

            var json = CollectText(candidate);
            if (string.IsNullOrWhiteSpace(json))
            {
                return AnalysisResult.Failure("the model returned an empty answer", canRetry: true);
            }

            try
            {
                var facts = JsonSerializer.Deserialize<ExtractedFacts>(json, FactsSerializerOptions);
                return facts is null
                    ? AnalysisResult.Failure("the model's answer deserialized to nothing", canRetry: true)
                    : AnalysisResult.Success(facts);
            }
            catch (JsonException ex)
            {
                return AnalysisResult.Failure(
                    $"the model's answer did not match the expected shape ({ex.Message})",
                    canRetry: true);
            }
        }
    }

    /// <summary>
    /// Joins the text parts of the answer, skipping any part flagged as a thought so reasoning
    /// output can never be concatenated into the JSON.
    /// </summary>
    private static string CollectText(JsonElement candidate)
    {
        if (!candidate.TryGetProperty("content", out var content)
            || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array)
        {
            return "";
        }

        var builder = new System.Text.StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("thought", out var thought)
                && thought.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            if (part.TryGetProperty("text", out var text) && text.GetString() is { } value)
            {
                builder.Append(value);
            }
        }

        return builder.ToString();
    }

    /// <summary>Holds every caller until the next request is due, keeping the run under the per-minute cap.</summary>
    private async Task WaitForSlotAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromSeconds(60.0 / Math.Max(1, settings.RequestsPerMinute));

        await throttle.WaitAsync(cancellationToken);
        try
        {
            var wait = nextAllowedStart - DateTimeOffset.UtcNow;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, cancellationToken);
            }

            nextAllowedStart = DateTimeOffset.UtcNow + interval;
        }
        finally
        {
            throttle.Release();
        }
    }

    /// <summary>Keeps an error body short enough for one log line and one CSV cell.</summary>
    private static string Summarize(string body)
    {
        var collapsed = string.Join(' ', body.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= 200 ? collapsed : collapsed[..200] + "...";
    }

    public void Dispose() => throttle.Dispose();
}
