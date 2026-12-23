using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NqodeAssignment;
using NqodeAssignment.Ai;
using NqodeAssignment.Io;
using NqodeAssignment.Pdf;
using NqodeAssignment.Policy;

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
    ["--model"] = "Gemini:Model",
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

builder.Services.AddSingleton<ClaimsReader>();
builder.Services.AddSingleton<PdfTextExtractor>();
builder.Services.AddSingleton<PolicyEngine>();
builder.Services.AddSingleton<Pipeline>();

builder.Services.AddSingleton<IExpenseAnalyzer, MockAnalyzer>();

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
