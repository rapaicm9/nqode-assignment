# Expense processing pipeline

A .NET console pipeline that reads employee expense claims and their PDF documents, decides a
category, a EUR amount and a decision (`APPROVED` / `REJECTED` / `MANUAL_REVIEW`) for each, and
writes `results.csv` with a short explanation a person can read.

Three inputs, one output:

| | |
|---|---|
| `claims.csv` | 40 claims: `id, employee, submitted_date, amount_eur, description, document` |
| `documents/` | 40 PDF invoices and receipts, one per claim |
| `policy.md` | the expense policy, loaded as an input rather than hard-coded |
| → `results.csv` | `id, category, amount_eur, decision, reasoning` |

---

## Running the pipeline

Requires the .NET 10 SDK. All commands run from the repository root.

### Set the API key

The key is never stored in the repository. Use either source; the environment variable wins.

```powershell
# Option 1 - user secrets (stored outside the repo, under %APPDATA%)
dotnet user-secrets set "Gemini:ApiKey" "YOUR_KEY" --project NqodeAssignment

# Option 2 - environment variable
$env:GEMINI_API_KEY="YOUR_KEY"
```

If no key is found the pipeline exits with code 2 and prints both commands, rather than failing
with an opaque 403 part-way through a run.

### Run it

```powershell
dotnet build

# Full run: 40 claims, about 4 minutes at the throttled request rate
dotnet run --project NqodeAssignment

# Start over rather than resuming
dotnet run --project NqodeAssignment -- --fresh

# First few claims only, for checking a prompt or model change cheaply
dotnet run --project NqodeAssignment -- --fresh --limit 3

# No API requests at all - keyword heuristics instead of the model
dotnet run --project NqodeAssignment -- --mock --fresh
```

### Options

| Option | Effect |
|---|---|
| `--limit N` | Process at most N outstanding claims |
| `--fresh` | Ignore and overwrite an existing `results.csv` instead of resuming |
| `--mock` | Use the offline heuristic analyzer; no network, no key required |
| `--claims` `--docs` `--policy` `--out` | Override the input and output paths |
| `--model` | Override the model id |

Everything above also has a default in `NqodeAssignment/appsettings.json`, including the policy
thresholds, so limits can be changed without touching code.

**Resuming.** Each row is written and flushed as soon as it is decided, and on start the
pipeline reads the ids already in `results.csv` and skips them. An interrupted run therefore
costs only the claims it had not reached, which matters on a free tier with a daily request cap.
Paths are resolved by walking up from both the working directory and the binary's directory, so
the inputs are found whether you run from the repository root or from the project folder.

---

## AI model / service

Claude Code.

---

## How the pipeline arrives at its results

### The split: the AI extracts, the code decides

The model is asked only for things that require reading a document. Every rule that is
mechanical is applied in C#.

| Decided by the model | Decided by C# |
|---|---|
| Is any line item alcohol? | Does the claim match the document total? |
| Is this a personal purchase? | Is the document attached to another claim? |
| Is there a clear business purpose? | Is the amount negative (a credit note)? |
| Is a taxi ride for business? | Every category limit and threshold |
| What are the line items, and what category is each? | Which category has the largest total |
| How many nights does this invoice bill? | The final decision, always |

The model also returns a `suggested_decision`, which is **never** used as the outcome. It only
decides whose wording reaches the `reasoning` column: when the model agreed with the engine, its
sentence is kept because it has the document detail; when the engine overrode it, the engine's
own sentence is used, so the explanation can never contradict the decision.

The engine is a pure function of its inputs — no I/O, no clock, no network — so the same facts
always produce the same decision.

### Per claim

1. **Read** `claims.csv` and map each row to its PDF.
2. **Extract text** from every document with PdfPig, for *all* claims, before any filtering.
3. **Detect duplicates** by grouping claims on both the document file name and a SHA-256 of the
   normalized extracted text.
4. **Ask the model** (one request per claim) for the facts, with the policy as its system
   instruction and a `responseSchema` constraining the reply.
5. **Apply the policy** in the rule engine.
6. **Write the row** and flush immediately.
7. **Sort by id** once the run completes, since resuming appends in run order.

### Why duplicates are detected by content, not file name

No two claims reference the same file name. Two pairs of documents are nevertheless
**byte-identical under different names**, so filename comparison alone finds nothing:

```
document_391.pdf = document_479.pdf  ->  claims 8 and 23
document_299.pdf = document_382.pdf  ->  claims 21 and 25
```

Hashing the extracted text catches all four. This is the clearest case where the obvious
implementation is silently wrong.

### Precedence

Rules conflict, so they are applied in a fixed order and the first match decides.

| | Condition | Decision |
|---|---|---|
| 1 | The document is attached to another claim | `MANUAL_REVIEW` |
| 2 | Negative amount or credit note | `MANUAL_REVIEW` |
| 3 | Document unreadable, or the model failed | `MANUAL_REVIEW` |
| 4 | Not EUR, with no conversion stated on the document | `MANUAL_REVIEW` |
| 5 | Claim and document totals differ by more than 0.01 | `MANUAL_REVIEW` |
| 6 | Contains alcohol | `REJECTED` |
| 7 | Personal expense | `REJECTED` |
| 8 | No clear business purpose (includes a non-business taxi) | `REJECTED` |
| 9 | Meal over 30, or client meal over 80 | `REJECTED` |
| 10 | Accommodation over 120 per night | `REJECTED` |
| 11 | Equipment, software or services over 200 | `MANUAL_REVIEW` |
| 12 | Category `other` | `MANUAL_REVIEW` |
| 13 | Otherwise | `APPROVED` |

### Ambiguities, and how they were settled

The policy leaves several cases open. Each was decided once and applied consistently; all of
them are written down in `policy.md` alongside the rules, separated from the policy as given.

| Case | Decision |
|---|---|
| Alcohol on an otherwise valid receipt | Reject the whole claim. Rule 5 is unconditional, and reimbursing the remainder would mean inventing an amount matching neither the claim nor the document |
| Amount mismatch tolerance | 0.01 EUR, then `MANUAL_REVIEW` — a discrepancy is as likely a typo as an over-claim |
| Non-EUR document | `MANUAL_REVIEW` unless the document states its own EUR conversion. The pipeline never applies an exchange rate of its own |
| Meal or accommodation over the limit | `REJECTED`, because rules 1 and 3 say "at most". Note the deliberate contrast with rule 4, which sends over-limit equipment, software and services to review because it says so explicitly |
| Taxi with no business purpose | `REJECTED`. Rule 2 approves a taxi only when it is for business, and never states the negative case |
| Client meal with no client named | The 30 limit applies, not 80. Rule 1 makes naming the client a condition of the higher limit |
| Category `other` | `MANUAL_REVIEW`. Nothing in the policy approves an expense that fits no category it covers |
| A document mixing categories | The claim's category is the largest line-item total, but each limit applies to its own category's line items. A 140 EUR hotel invoice of a 110 EUR room, a 20 EUR dinner and 10 EUR parking is judged as a room night, a meal and transport separately — not as 140 EUR of accommodation. If the line items fail to add up to the claimed total they are not trusted, and the full amount is tested against the dominant category instead |
| The amount reported | Always the amount claimed. Where the document disagrees the claim goes to review and the reasoning states the document total; the pipeline never silently corrects a figure a person has been asked to check |

### Rate limits and failure

The free tier allows roughly 15 requests per minute and 500 per day, so requests are serialised
and spaced to 12 per minute — 40 claims in about four minutes.

- **Retries** on 429, 408 and 5xx, honouring `Retry-After`, exponential with jitter, capped at
  60 seconds so one long backoff cannot stall the run. Observed working: two 503s on claim 2
  were absorbed without the run noticing.
- **No circuit breaker**, deliberately. The standard resilience handler bundles one, and on a
  run of free-tier 429s it would open and fail-fast every remaining claim — turning a slow run
  into a mostly empty output file.
- **One re-ask** when the model answers with unusable JSON. A hard status such as 404 is not
  re-asked, since it will never succeed; that halves the request cost of a misconfiguration.
- **Nothing crashes the run.** An unreadable PDF, a blocked prompt, a truncated answer or an
  exhausted retry all become a `MANUAL_REVIEW` row stating what went wrong, and the pipeline
  continues. Every claim gets exactly one row.

### Reproducibility

The model id is pinned rather than a rolling alias, the temperature is zero, the response shape
is schema-constrained, and the SHA-256 of `policy.md` is logged on every run so any
`results.csv` can be traced back to the exact policy wording that produced it.

### If the model is unavailable

`--mock` swaps in an offline analyzer built on keyword matching and regular expressions, so the
run can still be completed and the rule engine still exercised. It is deliberately weaker — it
extracts no line items and cannot judge intent — and it reports `MANUAL_REVIEW` as its
suggestion so the engine always writes the reasoning itself.

### Layout

```
NqodeAssignment/
  Program.cs            host, CLI arguments, API key resolution
  Pipeline.cs           orchestration: duplicates, resume, per-row write
  PathResolver.cs       finds the inputs from any working directory
  Models/               Claim, ClaimResult, ExtractedFacts, enums
  Pdf/                  PdfPig text extraction and content hashing
  Ai/                   analyzer interface, Gemini client, prompt, schema, mock
  Policy/               PolicyEngine and the thresholds
  Io/                   claims reader, results writer
claims.csv  documents/  policy.md  results.csv
```

---

## Protecting the pipeline from regressions

Not implemented here, for time. This is what I would put in place, and why it splits into two
very different problems.

The AI/code split means a change can break the results in two unrelated ways, and each needs its
own kind of check. **The rule engine is deterministic** — a pure function with no I/O, no clock
and no network — so a regression in it is an exact, reproducible fact. **The model is not**, so
a regression there is a statistical claim about accuracy, and testing it the same way would
produce a suite that fails at random.

### The rule engine: exact tests, no API

`PolicyEngine.Decide` takes facts and returns a decision. That makes it trivially testable
without a network or a key: one test per step of the precedence ladder, plus the boundaries
where the interesting bugs live — 200.00 approved and 200.01 to review, a meal at exactly 30, a
client meal at 80 with and without a named client, the per-night division, a credit note, a
duplicate, line items that fail to reconcile with the claimed total. These run in milliseconds,
cost nothing, and would catch any change to the policy logic outright.

I would also assert that `policy.md` still states the numbers `PolicyOptions` enforces. The prose
is the narrative source of truth and the options are its machine-readable projection; a test that
greps the document for 30, 80, 120 and 200 stops the two drifting apart silently.

### The model: a golden set and a recorded-response cache

A labelled golden set of claims — the expected category, amount and decision for each, chosen to
cover the traps rather than the easy cases. The output of the current run makes a reasonable
starting baseline, with the two known misses corrected to what they should be.

The important piece is **caching the model's responses to disk**, keyed by the model id, a hash
of the system instruction and a hash of the document text. With a cache, the golden-set tests
replay offline: they are free, instant, deterministic, and runnable in CI without a key. The
cache is also what makes the diff meaningful — when the prompt changes, its key changes, so the
new responses are fetched once and the old ones remain available to compare against.

Then, on every prompt or model change:

1. Re-run the golden set, fetching only the claims whose cache key changed.
2. **Diff the full `results.csv` against the committed baseline**, row by row. Any decision that
   moved must be explained before it is accepted.
3. Report accuracy against the labels, and fail on a drop rather than on any change at all —
   some changes are improvements, and the diff is there so a person can tell which.

A run manifest alongside the output — model id, the SHA-256 of `policy.md` that the pipeline
already logs, and a hash of the system instruction — lets a diff be attributed to the right
cause: prompt, model, or policy wording. Without it, a changed row is just a mystery.

### What I would watch most closely

The mechanical rules barely move: duplicates, credit notes, amount matching and the limits
either work or they do not, and the engine tests pin them down. The fragile results are the
judgement calls — business purpose, personal expenses, alcohol, whether a taxi was for business.
Claims 10, 11, 29 and 33 are the ones a prompt change would most likely flip, so a golden set
that did not weight those heavily would be measuring the easy half of the problem.

---

## What I would improve with more time

I would add a full Electron app for starters and then later possibly even an in house AI model
to cater to our own specific needs.
