using System.Globalization;
using System.Text;
using NqodeAssignment.Models;
using NqodeAssignment.Policy;

namespace NqodeAssignment.Ai;

/// <summary>
/// Builds what is sent to Gemini: the system instruction (the policy plus extraction rules,
/// identical for every claim) and the per-claim content.
/// </summary>
/// <remarks>
/// The policy goes in the system instruction rather than the per-claim message so all forty
/// requests share an identical prefix, which is both cleaner and friendlier to implicit caching.
/// </remarks>
public static class GeminiPrompt
{
    /// <summary>
    /// Response schema in the OpenAPI subset Gemini accepts. Enumerated fields cannot come back
    /// as anything the rule engine does not understand, and the nullable fields are the only
    /// ones left out of <c>required</c>.
    /// </summary>
    public const string ResponseSchemaJson =
        """
        {
          "type": "OBJECT",
          "properties": {
            "category": {
              "type": "STRING",
              "enum": ["meal", "transport", "accommodation", "equipment", "software", "services", "other"]
            },
            "document_total": { "type": "NUMBER" },
            "currency": { "type": "STRING" },
            "stated_eur_total": { "type": "NUMBER", "nullable": true },
            "is_credit_note": { "type": "BOOLEAN" },
            "line_items": {
              "type": "ARRAY",
              "items": {
                "type": "OBJECT",
                "properties": {
                  "description": { "type": "STRING" },
                  "amount": { "type": "NUMBER" },
                  "category": {
                    "type": "STRING",
                    "enum": ["meal", "transport", "accommodation", "equipment", "software", "services", "other"]
                  }
                },
                "required": ["description", "amount", "category"]
              }
            },
            "contains_alcohol": { "type": "BOOLEAN" },
            "alcohol_amount": { "type": "NUMBER" },
            "is_client_meal": { "type": "BOOLEAN" },
            "client_name": { "type": "STRING", "nullable": true },
            "transport_type": { "type": "STRING", "enum": ["public", "taxi", "other", "none"] },
            "nights": { "type": "INTEGER" },
            "is_personal": { "type": "BOOLEAN" },
            "has_business_purpose": { "type": "BOOLEAN" },
            "business_purpose": { "type": "STRING", "nullable": true },
            "suggested_decision": { "type": "STRING", "enum": ["APPROVED", "REJECTED", "MANUAL_REVIEW"] },
            "reasoning": { "type": "STRING" }
          },
          "required": [
            "category", "document_total", "currency", "is_credit_note", "line_items",
            "contains_alcohol", "alcohol_amount", "is_client_meal", "transport_type",
            "nights", "is_personal", "has_business_purpose", "suggested_decision", "reasoning"
          ],
          "propertyOrdering": [
            "category", "document_total", "currency", "stated_eur_total", "is_credit_note",
            "line_items", "contains_alcohol", "alcohol_amount", "is_client_meal", "client_name",
            "transport_type", "nights", "is_personal", "has_business_purpose", "business_purpose",
            "suggested_decision", "reasoning"
          ]
        }
        """;

    public static string SystemInstruction(PolicyDocument policy) =>
        $"""
         You read one employee expense document and report what is in it. A separate rule engine
         applies the policy and makes the final decision, so your job is accurate extraction and
         the judgements that require actually reading the document.

         Report only what the document and the claim support. Never guess a figure that is not
         printed, and never infer a client, a purpose or a night count that is not there.

         FIELD RULES

         - document_total: the total printed on the document, in the document's own currency.
         - currency: the ISO code printed on the document, for example EUR. Use EUR only if the
           document says so.
         - stated_eur_total: a EUR amount the document itself states as a conversion. Null when
           the document gives no conversion. Never convert a currency yourself.
         - line_items: every billed line, with its own amount and its own category. The amounts
           must add up to document_total. Include taxes or fees only if they are billed as
           separate lines. If the document shows no itemisation, return a single line covering
           the whole total.
         - category (top level): the category of the document as a whole. When line items span
           several categories, it is the category with the largest total amount.
         - nights: the total number of nights billed for accommodation. A two-night stay is
           usually two separate one-night lines, so add them up. Zero when the document is not
           for accommodation.
         - contains_alcohol / alcohol_amount: true if any line is an alcoholic drink, with the
           total of those lines. Judge the item, not the vendor: a bar that sells food can
           produce a food-only receipt, and a vendor whose name merely contains a word like
           "ale" sells nothing alcoholic by that fact alone.
         - is_client_meal / client_name: client_name must be a client named on the document or
           in the claim description. If the meal is described as being with a client but no
           client is actually named, set is_client_meal true and leave client_name null.
         - transport_type: public for bus, train, tram, metro and transit passes; taxi for taxis
           and ride-hailing; other for other travel; none when the document is not transport.
         - is_personal: true when the document is plainly a private purchase rather than a work
           expense. Recreational goods are personal whatever the claim calls them: video games,
           game controllers, consoles, toys, and the like.
         - has_business_purpose: true only when a clear work reason is evident from the document
           or the claim description. A vague description such as "expenses" or "misc", with a
           document that itemises nothing, is not a business purpose. Put the reason in
           business_purpose, or null when there is none.

         CROSS-CHECK THE CLAIM AGAINST THE DOCUMENT

         The claim description is the employee's own account of the expense, and it is not
         evidence. Before reporting a business purpose, check that the document actually bills
         what the description says it does.

         - If the items billed do not correspond to the description, the claim is not supported:
           set has_business_purpose false, and set is_personal true when the goods are plainly
           private. A claim described as a headset, on a receipt billing a game controller and
           a video game, is a personal purchase and not a headset.
         - Weigh the date and time printed on the document. A taxi ride in the middle of the
           night, or at the weekend, is not a business trip unless the document or the
           description gives a work reason that fits that time.
         - Say what you found in the reasoning: name the items the document actually bills, so a
           reviewer can see why the claim and the document disagree.
         - is_credit_note: true for a credit note, refund or cancellation.
         - suggested_decision and reasoning: your own reading of the policy below, as one or two
           plain sentences a person can read. It is advisory. The rule engine may override it,
           and will then replace your wording, so make the reasoning describe what the document
           shows rather than asserting an outcome.

         THE EXPENSE POLICY

         {policy.Text}
         """;

    public static string ClaimContent(Claim claim, string documentText, int maxDocumentCharacters)
    {
        var text = documentText.Length > maxDocumentCharacters
            ? documentText[..maxDocumentCharacters] + "\n[document text truncated]"
            : documentText;

        var builder = new StringBuilder();
        builder.AppendLine("CLAIM");
        builder.AppendLine(CultureInfo.InvariantCulture, $"id: {claim.Id}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"employee: {claim.Employee}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"submitted_date: {claim.SubmittedDate}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"claimed_amount_eur: {claim.AmountEur.ToString("0.00", CultureInfo.InvariantCulture)}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"description: {claim.Description}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"document_file: {claim.Document}");
        builder.AppendLine();
        builder.AppendLine("DOCUMENT TEXT");
        builder.Append(text);

        return builder.ToString();
    }
}
