using System.Text;
using System.Text.RegularExpressions;

namespace AquilaLocal.Companion.Coding;

/// <summary>
/// Safe, path-jailed file editing and command-argument validation for Aquila's workspace coding mode.
/// All paths must stay inside the selected workspace root, never touch .git or symlinks/junctions,
/// and only edit known text/source file extensions.
/// </summary>
public static class CodingToolsCore
{
    public const int MaxFileBytes = 512 * 1024;
    public const int MaxPreviewChars = 1600;

    public static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".cs", ".gd", ".tscn", ".tres", ".godot", ".json", ".jsonl", ".yaml",
        ".yml", ".toml", ".ini", ".cfg", ".xml", ".csv", ".tsv", ".py", ".js", ".ts",
        ".tsx", ".jsx", ".css", ".html", ".h", ".hpp", ".cpp", ".c", ".cu", ".cuh", ".cmake", ".ps1", ".sql",
        ".shader", ".glsl", ".sh", ".bat", ".csproj", ".xaml", ".sln", ".gitignore", ".props", ".targets"
    };

    private static readonly Regex SafeBranchName = new(@"^[A-Za-z0-9][A-Za-z0-9/_.-]{0,79}$", RegexOptions.CultureInvariant);
    private static readonly Regex SafeCmakeTarget = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$", RegexOptions.CultureInvariant);

    /// <summary>Resolves a relative workspace path safely, rejecting traversal, symlinks, .git internals, and non-text files.</summary>
    public static string ResolveEditablePath(string workspaceRoot, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot))
        {
            throw new ArgumentException("No workspace folder is selected.");
        }
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new ArgumentException("File path is required.");
        }
        string cleanRel = relativePath.Trim();
        if (Path.IsPathRooted(cleanRel) || cleanRel.Contains(':'))
        {
            throw new UnauthorizedAccessException("Use a relative path inside the workspace.");
        }
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspaceRoot));
        string prefix = root + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(root, cleanRel));
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Path is outside the selected workspace.");
        }
        string rel = Path.GetRelativePath(root, full);
        string[] segments = rel.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s.Equals(".git", StringComparison.OrdinalIgnoreCase)))
        {
            throw new UnauthorizedAccessException("Editing files inside .git is not allowed.");
        }
        EnsureNoReparsePoints(root, full);

        string ext = Path.GetExtension(full);
        string name = Path.GetFileName(full);
        if (!AllowedExtensions.Contains(ext) && !name.Equals(".gitignore", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException($"Editing \"{name}\" is not allowed (unsupported file extension).");
        }
        return full;
    }

    private static void EnsureNoReparsePoints(string root, string target)
    {
        string? cur = target;
        while (!string.IsNullOrEmpty(cur))
        {
            if ((File.Exists(cur) || Directory.Exists(cur)) && (File.GetAttributes(cur) & FileAttributes.ReparsePoint) != 0)
            {
                throw new UnauthorizedAccessException("Symbolic links and junctions are excluded from workspace editing.");
            }
            if (cur.Equals(root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            cur = Path.GetDirectoryName(cur);
        }
    }

    /// <summary>
    /// Prepares an exact-match search-and-replace edit without writing to disk yet.
    /// Fails if target is empty, not found, or ambiguous (matches more than once).
    /// </summary>
    public static PreparedEdit PrepareEdit(string workspaceRoot, string relativePath, string target, string replacement)
    {
        string full = ResolveEditablePath(workspaceRoot, relativePath);
        if (!File.Exists(full))
        {
            throw new FileNotFoundException($"File not found: {relativePath}");
        }
        if (string.IsNullOrEmpty(target))
        {
            throw new ArgumentException("Target text to replace must not be empty.");
        }
        long length = new FileInfo(full).Length;
        if (length > MaxFileBytes)
        {
            throw new InvalidOperationException($"File is too large to edit ({length:N0} bytes; limit {MaxFileBytes:N0}).");
        }
        string original = File.ReadAllText(full, Encoding.UTF8);

        // Normalize line endings if the model passed LF for a CRLF file, or double-escaped \t for tab-indented files.
        string effectiveTarget = target;
        string effectiveReplacement = replacement ?? "";
        string fileEol = original.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

        int FindMatch(string candidateTarget, out string matchedTarget)
        {
            matchedTarget = candidateTarget;
            int idx = original.IndexOf(candidateTarget, StringComparison.Ordinal);
            if (idx >= 0) return idx;
            if (fileEol == "\r\n" && !candidateTarget.Contains("\r\n", StringComparison.Ordinal))
            {
                string crlf = candidateTarget.Replace("\n", "\r\n");
                idx = original.IndexOf(crlf, StringComparison.Ordinal);
                if (idx >= 0)
                {
                    matchedTarget = crlf;
                    return idx;
                }
            }
            return -1;
        }

        int first = FindMatch(effectiveTarget, out string matched);
        if (first < 0 && effectiveTarget.Contains("\\t", StringComparison.Ordinal) && original.Contains('\t'))
        {
            string unescapedTarget = effectiveTarget.Replace("\\t", "\t").Replace("\\n", "\n");
            first = FindMatch(unescapedTarget, out matched);
            if (first >= 0)
            {
                effectiveReplacement = effectiveReplacement.Replace("\\t", "\t").Replace("\\n", "\n");
            }
        }
        if (first < 0 && original.Contains('\t') && !effectiveTarget.Contains('\t'))
        {
            // Model used 4-space indentation for a tab-indented file.
            string tabbedTarget = Regex.Replace(effectiveTarget, @"(?m)^(    )+", m => new string('\t', m.Length / 4));
            first = FindMatch(tabbedTarget, out matched);
            if (first >= 0)
            {
                effectiveReplacement = Regex.Replace(effectiveReplacement, @"(?m)^(    )+", m => new string('\t', m.Length / 4));
            }
        }
        if (first < 0)
        {
            throw new InvalidOperationException("Target text was not found in the file. Read the file first and match the exact text including whitespace.");
        }
        effectiveTarget = matched;
        if (fileEol == "\r\n")
        {
            effectiveReplacement = effectiveReplacement.Replace("\r\n", "\n").Replace("\n", "\r\n");
        }
        int second = original.IndexOf(effectiveTarget, first + effectiveTarget.Length, StringComparison.Ordinal);
        if (second >= 0)
        {
            throw new InvalidOperationException("Target text matched more than once in the file. Include more surrounding lines so it matches uniquely.");
        }
        string updated = original.Substring(0, first) + effectiveReplacement + original.Substring(first + effectiveTarget.Length);
        string rel = Path.GetRelativePath(Path.GetFullPath(workspaceRoot), full);
        string preview = BuildPreview(rel, effectiveTarget, effectiveReplacement);
        return new PreparedEdit(full, rel, updated, preview);
    }

    /// <summary>Prepares a file write without writing to disk yet.</summary>
    public static PreparedEdit PrepareWrite(string workspaceRoot, string relativePath, string content, bool overwrite)
    {
        string full = ResolveEditablePath(workspaceRoot, relativePath);
        bool exists = File.Exists(full);
        if (exists && !overwrite)
        {
            throw new InvalidOperationException($"File \"{relativePath}\" already exists. Use edit_file for targeted changes, or set overwrite=true.");
        }
        string body = content ?? "";
        if (Encoding.UTF8.GetByteCount(body) > MaxFileBytes)
        {
            throw new InvalidOperationException($"Content exceeds the {MaxFileBytes:N0}-byte write limit.");
        }
        string rel = Path.GetRelativePath(Path.GetFullPath(workspaceRoot), full);
        string header = exists ? $"OVERWRITE {rel} ({body.Length:N0} chars)" : $"CREATE {rel} ({body.Length:N0} chars)";
        string sample = body.Length > MaxPreviewChars ? body[..MaxPreviewChars] + "\n… (truncated)" : body;
        return new PreparedEdit(full, rel, body, header + "\n\n" + sample);
    }

    /// <summary>Writes a prepared edit to disk (UTF-8 without BOM), creating parent directories if needed.</summary>
    public static void Apply(PreparedEdit edit)
    {
        string? dir = Path.GetDirectoryName(edit.FullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(edit.FullPath, edit.UpdatedContent, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public static string ValidateBranchName(string branch)
    {
        string b = (branch ?? "").Trim();
        if (!SafeBranchName.IsMatch(b) || b.Contains("..", StringComparison.Ordinal) || b.EndsWith('/') || b.EndsWith('.'))
        {
            throw new ArgumentException($"Invalid git branch name \"{branch}\".");
        }
        if (b.Equals("main", StringComparison.OrdinalIgnoreCase) || b.Equals("master", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Choose a new feature branch name instead of main/master.");
        }
        return b;
    }

    public static string ValidateDotnetTarget(string workspaceRoot, string? target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return "";
        }
        string full = ResolveEditablePath(workspaceRoot, target);
        string ext = Path.GetExtension(full);
        if (!ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".sln", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("dotnet target must be a .csproj or .sln file inside the workspace.");
        }
        return Path.GetRelativePath(Path.GetFullPath(workspaceRoot), full);
    }

    public static string ValidateCmakeTarget(string? target)
    {
        string t = (target ?? "").Trim();
        if (t.Length == 0)
        {
            return "";
        }
        if (!SafeCmakeTarget.IsMatch(t))
        {
            throw new ArgumentException($"Invalid CMake target name \"{target}\".");
        }
        return t;
    }

    private static string BuildPreview(string relPath, string target, string replacement)
    {
        string t = target.Length > MaxPreviewChars / 2 ? target[..(MaxPreviewChars / 2)] + "\n…" : target;
        string r = replacement.Length > MaxPreviewChars / 2 ? replacement[..(MaxPreviewChars / 2)] + "\n…" : replacement;
        return $"EDIT {relPath}\n\n--- REMOVE ---\n{t}\n\n+++ INSERT +++\n{r}";
    }
}

public sealed record PreparedEdit(string FullPath, string RelativePath, string UpdatedContent, string Preview);
