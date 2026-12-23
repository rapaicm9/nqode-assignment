using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NqodeAssignment;
using NqodeAssignment.Ai;
using NqodeAssignment.Io;
using NqodeAssignment.Pdf;
using NqodeAssignment.Policy;
using Polly;
using Polly.Retry;
using Polly.Timeout;

// --mock and --fresh carry no value. CommandLineConfigurationProvider pairs each switch with
// the following token, so they are read and removed before the host sees the arguments, then
// fed back in as configuration.
var useMock = HasFlag("--mock");
var useFresh = HasFlag("--fresh");
var hostArgs = args.Where(argument => !IsFlag(argument)).ToArray();

var builder = Host.CreateApplicationBuilder(hostArgs);

// Registered explicitly: the default builder adds user secrets only in the Development
// environment, and the default environment is Production.
builder.Configuration.AddUserSecrets<Program>(optional: true);

builder.Configuration.AddCommandLine(hostArgs, new Dictionary<string, string>
{
    ["--claims"] = "Paths:Claims",
    ["--docs"] = "Paths:Documents",
    ["--policy"] = "Paths:Policy",
    ["--out"] = "Paths:Results",
    ["--limit"] = $"{PipelineOptions.SectionName}:{nameof(PipelineOptions.Limit)}",
    ["--model"] = $"{GeminiOptions.SectionName}:{nameof(GeminiOptions.Model)}",
});

var flagOverrides = new Dictionary<string, string?>();
if (useMock)
{
    flagOverrides[$"{PipelineOptions.SectionName}:{nameof(PipelineOptions.Mock)}"] = "true";
}

if (useFresh)
{
    flagOverrides[$"{PipelineOptions.SectionName}:{nameof(PipelineOptions.Fresh)}"] = "true";
}

if (flagOverrides.Count > 0)
{
    builder.Configuration.AddInMemoryCollection(flagOverrides);
}

builder.Services.Configure<PathOptions>(builder.Configuration.GetSection(PathOptions.SectionName));
builder.Services.Configure<PipelineOptions>(builder.Configuration.GetSection(PipelineOptions.SectionName));
builder.Services.Configure<PolicyOptions>(builder.Configuration.GetSection(PolicyOptions.SectionName));
builder.Services.Configure<GeminiOptions>(builder.Configuration.GetSection(GeminiOptions.SectionName));

builder.Services.AddSingleton<ClaimsReader>();
builder.Services.AddSingleton<PdfTextExtractor>();
builder.Services.AddSingleton<PolicyEngine>();
builder.Services.AddSingleton<Pipeline>();

// The policy is an input, loaded once and shared by the prompt and the startup log.
builder.Services.AddSingleton(provider =>
{
    var paths = provider.GetRequiredService<IOptions<PathOptions>>().Value;
    return PolicyDocument.Load(PathResolver.ResolveExisting(paths.Policy, "policy file"));
});

var analyzeWithMock = builder.Configuration.GetValue<bool>(
    $"{PipelineOptions.SectionName}:{nameof(PipelineOptions.Mock)}");

if (analyzeWithMock)
{
    builder.Services.AddSingleton<IExpenseAnalyzer, MockAnalyzer>();
}
else
{
    // Environment variable first, then user-secrets. The names differ, so this is read
    // explicitly rather than relying on configuration provider ordering.
    var apiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") is { Length: > 0 } fromEnvironment
        ? fromEnvironment
        : builder.Configuration[$"{GeminiOptions.SectionName}:ApiKey"];

    if (string.IsNullOrWhiteSpace(apiKey))
    {
        await Console.Error.WriteLineAsync(
            """
            No Gemini API key found.

            Set one of:
              $env:GEMINI_API_KEY="..."
              dotnet user-secrets set "Gemini:ApiKey" "..." --project NqodeAssignment

            Or run without the API using: --mock
            """);
        return 2;
    }

    var gemini = builder.Configuration.GetSection(GeminiOptions.SectionName).Get<GeminiOptions>() ?? new GeminiOptions();

    builder.Services.AddHttpClient<IExpenseAnalyzer, GeminiAnalyzer>(client =>
        {
            // Header, never the query string: the resilience handler logs request URIs on retry.
            client.DefaultRequestHeaders.Add("x-goog-api-key", apiKey);

            // Generous: the per-attempt timeout is enforced by the resilience pipeline below.
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
        .AddResilienceHandler("gemini", pipeline =>
        {
            // No circuit breaker on purpose. The standard handler bundles one, and on a run of
            // free-tier 429s it would open and fail-fast every remaining claim, turning a slow
            // run into a mostly unprocessed results.csv.
            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = Math.Max(1, gemini.MaxAttempts - 1),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = TimeSpan.FromSeconds(gemini.RetryBaseDelaySeconds),
                MaxDelay = TimeSpan.FromSeconds(gemini.MaxRetryDelaySeconds),
                ShouldRetryAfterHeader = true,
                ShouldHandle = arguments => ValueTask.FromResult(
                    arguments.Outcome.Exception is HttpRequestException or TimeoutRejectedException
                    || arguments.Outcome.Result?.StatusCode is HttpStatusCode.TooManyRequests
                        or HttpStatusCode.RequestTimeout
                        or HttpStatusCode.InternalServerError
                        or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable
                        or HttpStatusCode.GatewayTimeout),
            });

            pipeline.AddTimeout(TimeSpan.FromSeconds(gemini.TimeoutSeconds));
        });
}

using var host = builder.Build();
var logger = host.Services.GetRequiredService<ILogger<Program>>();

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    logger.LogWarning("Cancelling. Results written so far are kept; rerun to continue where this stopped.");
    cancellation.Cancel();
};

try
{
    await host.Services.GetRequiredService<Pipeline>().RunAsync(cancellation.Token);
    return 0;
}
catch (OperationCanceledException)
{
    return 130;
}
catch (Exception ex)
{
    logger.LogCritical(ex, "The pipeline could not complete");
    return 1;
}

static bool IsFlag(string argument) =>
    argument.Equals("--mock", StringComparison.OrdinalIgnoreCase)
    || argument.Equals("--fresh", StringComparison.OrdinalIgnoreCase);

bool HasFlag(string name) => args.Any(argument => argument.Equals(name, StringComparison.OrdinalIgnoreCase));
