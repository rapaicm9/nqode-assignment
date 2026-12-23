using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace NqodeAssignment.Pdf;

/// <summary>
/// The text of one document, plus a hash used to spot the same document submitted twice.
/// <paramref name="Error"/> is non-null when the document could not be read at all.
/// </summary>
public sealed record DocumentText(string FileName, string Text, string TextHash, string? Error)
{
    public bool IsUsable => Error is null && Text.Length > 0;
}

/// <summary>Extracts text from the claim PDFs with PdfPig. No network, no AI.</summary>
public sealed class PdfTextExtractor(ILogger<PdfTextExtractor> logger)
{
    public DocumentText Extract(string documentsDirectory, string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return Failed(fileName, "the claim does not name a document");
        }

        var path = Path.Combine(documentsDirectory, fileName);
        if (!File.Exists(path))
        {
            return Failed(fileName, $"document '{fileName}' was not found");
        }

        try
        {
            using var document = PdfDocument.Open(path);

            var builder = new StringBuilder();
            foreach (var page in document.GetPages())
            {
                builder.AppendLine(ExtractPage(page));
            }

            var text = builder.ToString().Trim();
            if (text.Length == 0)
            {
                // A scanned image with no text layer would land here.
                return Failed(fileName, $"document '{fileName}' contains no extractable text");
            }

            logger.LogDebug("Extracted {Characters} characters from {FileName}", text.Length, fileName);
            return new DocumentText(fileName, text, Hash(text), Error: null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read {FileName}", fileName);
            return Failed(fileName, $"document '{fileName}' could not be read ({ex.GetType().Name})");
        }
    }

    /// <summary>
    /// These receipts emit one text-showing operator per table cell, so the raw
    /// <see cref="Page.Text"/> concatenation runs cells together. Content-order extraction
    /// keeps the reading order and the separators; it falls back if layout analysis fails.
    /// </summary>
    private static string ExtractPage(Page page)
    {
        try
        {
            return ContentOrderTextExtractor.GetText(page);
        }
        catch
        {
            return page.Text;
        }
    }

    /// <summary>
    /// Hash of the normalized text, so two claims attaching the same document under
    /// different file names are still recognised as the same document.
    /// </summary>
    private static string Hash(string text)
    {
        var normalized = string.Join(
            ' ',
            text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static DocumentText Failed(string fileName, string error) =>
        new(fileName, Text: "", TextHash: "", error);
}
