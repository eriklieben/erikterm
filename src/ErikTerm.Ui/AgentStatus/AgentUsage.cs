using System.Globalization;

namespace ErikTerm.Ui.AgentStatus;

/// <summary>
/// Session usage an agent reported through its status line (Claude Code's or GitHub Copilot CLI's statusLine JSON,
/// forwarded by <c>erikterm cli statusline</c>): model, cost and context-window use. Ephemeral, never saved.
/// </summary>
/// <param name="PremiumRequests">Copilot's premium requests so far (legacy billing); never turned into dollars.</param>
/// <param name="AiCredits">Copilot's AI credits so far (usage-based billing).</param>
/// <param name="CostEstimated">The cost is an estimate from <paramref name="AiCredits"/>, not the agent's own figure.</param>
public sealed record AgentUsage(string? Model, double? CostUsd, double? ContextPercent, long? ContextTokens, long? ContextSize, string? SessionId,
    double? PremiumRequests = null, double? AiCredits = null, bool CostEstimated = false)
{
    /// <summary>"$0.42" (two decimals; "$12" from ten dollars up, "$1,732" from a thousand), or null.</summary>
    public static string? Cost(double? usd)
    {
        if (usd is not { } v || double.IsNaN(v) || v < 0) return null;
        return v >= 10 ? "$" + Math.Round(v).ToString("#,0", CultureInfo.InvariantCulture) : "$" + v.ToString("0.00", CultureInfo.InvariantCulture);
    }

    /// <summary>"38% ctx", or null.</summary>
    public static string? Context(double? percent) => percent is not { } p || double.IsNaN(p) ? null
        : Math.Clamp(Math.Round(p), 0, 100).ToString("0", CultureInfo.InvariantCulture) + "% ctx";

    /// <summary>"12 req" ("0.33 req" for a model that counts a fraction of one), or null.</summary>
    public static string? Requests(double? count) => count is { } n && double.IsFinite(n) && n >= 0
        ? Count(n) + " req" : null;

    /// <summary>"42 credits", "1 credit", "0.5 credits", or null.</summary>
    public static string? Credits(double? credits)
    {
        if (credits is not { } n || !double.IsFinite(n) || n < 0) return null;
        string text = Count(n);
        return text == "1" ? "1 credit" : text + " credits"; // by what is shown: 1.004 reads "1 credit"
    }

    /// <summary>A count with at most two decimals and no trailing zeros: "12", "0.33".</summary>
    public static string Count(double n) => Math.Round(n, 2).ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>
    /// What the session cost: "$0.42", "~$0.42" when estimated from AI credits, else "12 req" (Copilot's premium
    /// requests); null when none is known.
    /// </summary>
    public static string? Amount(double? usd, bool estimated, double? premiumRequests)
    {
        if (Cost(usd) is not { } c) return Requests(premiumRequests);
        return estimated ? "~" + c : c;
    }

    /// <inheritdoc cref="Amount(double?, bool, double?)"/>
    public string? Amount() => Amount(CostUsd, CostEstimated, PremiumRequests);

    /// <summary>Used share of the context window, 0–1, or null.</summary>
    public float? ContextFraction
    {
        get
        {
            if (ContextPercent is { } p) return (float)Math.Clamp(p / 100, 0, 1);
            return ContextTokens is { } t && ContextSize is { } s and > 0 ? (float)Math.Clamp((double)t / s, 0, 1) : null;
        }
    }

    /// <summary>
    /// The compact line: "Opus · $0.42 · 38% ctx", for Copilot "gpt-5.4 · ~$0.42 · 38% ctx" or "gpt-5.4 · 12 req · 38% ctx"
    /// (parts that are unknown are left out).
    /// </summary>
    public string Line()
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(Model)) parts.Add(Model);
        if (Amount() is { } c) parts.Add(c);
        if (Context(ContextPercent ?? (ContextFraction is { } f ? f * 100 : null)) is { } x) parts.Add(x);
        return string.Join(" · ", parts);
    }
}
