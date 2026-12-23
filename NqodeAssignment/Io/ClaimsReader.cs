using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;
using NqodeAssignment.Models;

namespace NqodeAssignment.Io;

/// <summary>Reads claims.csv. Invariant culture, so amounts use a dot regardless of the machine's locale.</summary>
public sealed class ClaimsReader
{
    public IReadOnlyList<Claim> Read(string path)
    {
        var configuration = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            TrimOptions = TrimOptions.Trim,
        };

        using var reader = new StreamReader(path);
        using var csv = new CsvReader(reader, configuration);

        return csv.GetRecords<Claim>().ToList();
    }
}
