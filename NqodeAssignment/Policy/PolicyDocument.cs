using System.Security.Cryptography;
using System.Text;

namespace NqodeAssignment.Policy;

/// <summary>
/// The policy text loaded from policy.md, which the pipeline treats as an input alongside
/// claims.csv and the documents. The hash is logged on every run so a results.csv can be
/// traced back to the exact policy wording that produced it.
/// </summary>
public sealed class PolicyDocument
{
    private PolicyDocument(string text, string shortHash)
    {
        Text = text;
        ShortHash = shortHash;
    }

    /// <summary>The full markdown, passed verbatim to the model as its system instruction.</summary>
    public string Text { get; }

    /// <summary>First 8 hex characters of the SHA-256 of the text.</summary>
    public string ShortHash { get; }

    public static PolicyDocument Load(string path)
    {
        var text = File.ReadAllText(path).Trim();
        if (text.Length == 0)
        {
            throw new InvalidOperationException($"The policy file '{path}' is empty; the pipeline has no rules to apply.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return new PolicyDocument(text, hash[..8].ToLowerInvariant());
    }
}
