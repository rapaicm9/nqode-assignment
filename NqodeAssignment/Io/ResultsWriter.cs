using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using NqodeAssignment.Models;

namespace NqodeAssignment.Io;

/// <summary>
/// Writes results.csv one row at a time, flushing after each, so an interrupted run keeps
/// the claims it already processed and a rerun only costs the missing ones.
/// </summary>
public sealed class ResultsWriter : IDisposable
{
    private static readonly CsvConfiguration Configuration = new(CultureInfo.InvariantCulture);

    /// <summary>claims.csv has no byte-order mark; results.csv should not grow one either.</summary>
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly string path;
    private StreamWriter? writer;
    private CsvWriter? csv;

    public ResultsWriter(string path) => this.path = path;

    /// <summary>Ids already present in results.csv, used to skip finished claims on a rerun.</summary>
    public static IReadOnlySet<int> ReadCompletedIds(string path)
    {
        var ids = new HashSet<int>();
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
        {
            return ids;
        }

        using var reader = new StreamReader(path);
        using var csv = new CsvReader(reader, Configuration);

        try
        {
            foreach (var record in csv.GetRecords<ClaimResult>())
            {
                ids.Add(record.Id);
            }
        }
        catch (CsvHelperException)
        {
            // A run killed mid-write can leave a partial final row. Keep the ids we parsed
            // and let the remaining claims be processed again.
        }

        return ids;
    }

    /// <summary>Opens the file for appending, writing the header only when starting a new file.</summary>
    public void Open(bool fresh)
    {
        if (fresh && File.Exists(path))
        {
            File.Delete(path);
        }

        var needsHeader = !File.Exists(path) || new FileInfo(path).Length == 0;

        writer = new StreamWriter(path, append: true, Utf8NoBom);
        csv = new CsvWriter(writer, Configuration);

        if (needsHeader)
        {
            csv.WriteHeader<ClaimResult>();
            csv.NextRecord();
            Flush();
        }
    }

    public void Write(ClaimResult result)
    {
        if (csv is null)
        {
            throw new InvalidOperationException($"{nameof(Open)} must be called before writing.");
        }

        csv.WriteRecord(result);
        csv.NextRecord();
        Flush();
    }

    /// <summary>
    /// Rewrites the file ordered by id. Resuming appends the missing claims at the end, so
    /// without this the committed output would be in run order rather than claim order.
    /// </summary>
    public void SortById()
    {
        Close();

        if (!File.Exists(path))
        {
            return;
        }

        List<ClaimResult> rows;
        using (var reader = new StreamReader(path))
        using (var readCsv = new CsvReader(reader, Configuration))
        {
            rows = readCsv.GetRecords<ClaimResult>().OrderBy(row => row.Id).ToList();
        }

        using var outputWriter = new StreamWriter(path, append: false, Utf8NoBom);
        using var outputCsv = new CsvWriter(outputWriter, Configuration);
        outputCsv.WriteRecords(rows);
    }

    private void Flush()
    {
        csv?.Flush();
        writer?.Flush();
    }

    private void Close()
    {
        csv?.Dispose();
        writer?.Dispose();
        csv = null;
        writer = null;
    }

    public void Dispose() => Close();
}
