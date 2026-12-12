namespace ErikTerm.Config;

/// <summary>
/// A pattern on a branch name (without <c>refs/heads/</c>), as <c>inbox_bot_branches</c> holds them: <c>*</c> matches
/// within one path segment (no <c>/</c>), <c>**</c> as a whole segment matches any number of segments, everything else
/// matches itself. <c>renovate/*</c> matches <c>renovate/react-19.x</c>; <c>dependabot/**</c> matches
/// <c>dependabot/npm_and_yarn/lodash-4.17.21</c>. Kept this small on purpose: no <c>?</c>, no classes, no escapes.
/// </summary>
public static class BranchGlob
{
    private const string AnyDepth = "**";
    /// <summary>Characters git doesn't allow in a branch name, besides the <c>*</c> the pattern uses.</summary>
    private const string NotInBranches = "~^:?[\\";

    /// <summary>Why <paramref name="pattern"/> can't be a branch pattern; null when it can.</summary>
    public static string? Problem(string pattern)
    {
        if (pattern.Length == 0) return "is empty";
        if (pattern.StartsWith("refs/", StringComparison.Ordinal)) return "starts with refs/ (write the branch without refs/heads/)";
        if (pattern.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || NotInBranches.Contains(c))) return "has a character a branch can't have";
        if (pattern.StartsWith('/') || pattern.EndsWith('/') || pattern.Contains("//", StringComparison.Ordinal)) return "has an empty path segment";
        return pattern.Split('/').Any(s => s.Contains(AnyDepth, StringComparison.Ordinal) && s != AnyDepth)
            ? "uses ** inside a segment (** stands alone between slashes)"
            : null;
    }

    /// <summary>Whether <paramref name="branch"/> matches any of <paramref name="patterns"/>.</summary>
    public static bool MatchesAny(IEnumerable<string> patterns, string? branch) =>
        branch is { Length: > 0 } && patterns.Any(p => Matches(p, branch));

    /// <summary>Whether <paramref name="branch"/> matches <paramref name="pattern"/> (case matters, as in git).</summary>
    public static bool Matches(string pattern, string branch) => MatchSegments(pattern.Split('/'), 0, branch.Split('/'), 0);

    private static bool MatchSegments(string[] pattern, int p, string[] branch, int b)
    {
        if (p == pattern.Length) return b == branch.Length;
        if (pattern[p] == AnyDepth)
        {
            // Zero or more segments: try every place the rest of the pattern could start.
            for (int skip = b; skip <= branch.Length; skip++)
                if (MatchSegments(pattern, p + 1, branch, skip)) return true;
            return false;
        }
        return b < branch.Length && MatchSegment(pattern[p], branch[b]) && MatchSegments(pattern, p + 1, branch, b + 1);
    }

    /// <summary>One segment: <c>*</c> stands for any run of characters (none too).</summary>
    internal static bool MatchSegment(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, resume = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] == '*') { star = p++; resume = t; }
            else if (p < pattern.Length && pattern[p] == text[t]) { p++; t++; }
            else if (star >= 0) { p = star + 1; t = ++resume; }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }
}
