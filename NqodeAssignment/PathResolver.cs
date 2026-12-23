namespace NqodeAssignment;

/// <summary>
/// Resolves the configured, repo-root-relative input paths from wherever the binary happens
/// to run. The executable lives three levels down in bin/Debug/net10.0, so a bare
/// "claims.csv" has to be searched for rather than assumed relative to the process directory.
/// </summary>
public static class PathResolver
{
    /// <summary>How far up to walk from each starting directory.</summary>
    private const int MaxLevels = 6;

    /// <summary>Presence of this file identifies the repository root.</summary>
    private const string RootAnchor = "claims.csv";

    /// <summary>Finds an existing file or directory, or throws naming everywhere it looked.</summary>
    public static string ResolveExisting(string path, string description)
    {
        if (Path.IsPathRooted(path))
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                return path;
            }

            throw new FileNotFoundException($"The {description} path '{path}' does not exist.", path);
        }

        foreach (var root in CandidateRoots())
        {
            var candidate = Path.GetFullPath(Path.Combine(root, path));
            if (File.Exists(candidate) || Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        var searched = string.Join(Environment.NewLine + "  ", CandidateRoots());
        throw new FileNotFoundException(
            $"Could not find the {description} '{path}'. Searched in:{Environment.NewLine}  {searched}",
            path);
    }

    /// <summary>Resolves an output path, which need not exist yet, against the repository root.</summary>
    public static string ResolveOutput(string path) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(RepositoryRoot(), path));

    /// <summary>First directory up the tree that contains claims.csv; the current directory otherwise.</summary>
    public static string RepositoryRoot()
    {
        foreach (var root in CandidateRoots())
        {
            if (File.Exists(Path.Combine(root, RootAnchor)))
            {
                return root;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    /// <summary>
    /// The current directory and the binary's directory, plus their parents, nearest first
    /// and without repeats.
    /// </summary>
    private static IEnumerable<string> CandidateRoots()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            for (var level = 0; level < MaxLevels && directory is not null; level++, directory = directory.Parent)
            {
                if (seen.Add(directory.FullName))
                {
                    yield return directory.FullName;
                }
            }
        }
    }
}
