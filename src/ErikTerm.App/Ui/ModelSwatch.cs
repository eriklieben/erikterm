using ErikTerm.App.Rendering;
using ErikTerm.Ui;

namespace ErikTerm.App.Ui;

/// <summary>
/// Which of the palette's colours each model has (<see cref="Theme.ModelPalette"/>). Claude's families have their own
/// (Sonnet blue, Opus magenta, Fable yellow, Haiku green: <see cref="FamilySlots"/>). Any other model gets one of the
/// rest the first time it is asked about: where a stable hash of its id points, else the next one no other model has
/// (red last, as it reads as an error), so models don't share a colour until the rest are all taken. A model keeps its
/// colour from then on, so it is the same in every view. Thread-safe.
/// </summary>
internal sealed class ModelColorMap
{
    /// <summary>The palette's places Claude's families take; the other models share the places after them.</summary>
    public const int FamilySlots = 4;

    /// <summary>The palette's red (Theme.ModelPalette): another model gets it only when every other place is taken.</summary>
    public const int RedSlot = 5;

    // Claude's families and their place in the palette (blue, magenta, yellow, green).
    private static readonly (string Family, int Slot)[] Families = [("sonnet", 0), ("opus", 1), ("fable", 2), ("mythos", 2), ("haiku", 3)];

    private readonly Dictionary<string, int> _slots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _gate = new();

    /// <summary>The model's place in a palette of <paramref name="count"/> colours.</summary>
    public int Slot(string model, int count)
    {
        if (count <= 0) return 0;
        if (Family(model) is { } family) return family % count;
        if (count <= FamilySlots) return (int)(Hash(model) % (uint)count);
        lock (_gate)
        {
            if (_slots.TryGetValue(model, out int known) && known < count) return known;
            int others = count - FamilySlots, want = (int)(Hash(model) % (uint)others);
            int slot = Free(want, others, red: false) ?? Free(want, others, red: true) ?? FamilySlots + want;
            _slots[model] = slot;
            return slot;
        }
    }

    /// <summary>
    /// The first place from <paramref name="want"/> on that no other model has, of the <paramref name="others"/> after the
    /// families'; <see cref="RedSlot"/> only with <paramref name="red"/> (red reads as an error). Null when none is free.
    /// </summary>
    private int? Free(int want, int others, bool red)
    {
        for (int i = 0; i < others; i++)
        {
            int candidate = FamilySlots + (want + i) % others;
            if ((red || candidate != RedSlot) && !_slots.ContainsValue(candidate)) return candidate;
        }
        return null;
    }

    /// <summary>A Claude model's family place; null for any other model.</summary>
    private static int? Family(string model)
    {
        if (!model.Contains("claude", StringComparison.OrdinalIgnoreCase)) return null;
        foreach (var (family, slot) in Families)
            if (model.Contains(family, StringComparison.OrdinalIgnoreCase)) return slot;
        return null;
    }

    /// <summary>FNV-1a over the lower-case id: the same in every process, unlike string.GetHashCode.</summary>
    private static uint Hash(string model)
    {
        uint hash = 2166136261;
        foreach (char c in model) hash = (hash ^ char.ToLowerInvariant(c)) * 16777619;
        return hash;
    }
}

/// <summary>A model's colour and the marks drawn in it, the same in every view (the status box, Agent Usage, the session details).</summary>
internal static class ModelSwatch
{
    /// <summary>The swatch's side, in UI points.</summary>
    public const float Size = 8;

    /// <summary>This process's colours per model.</summary>
    public static ModelColorMap Map { get; } = new();

    /// <summary>The model's colour in this theme; the accent when the theme has no palette.</summary>
    public static uint Color(Theme th, string model, ModelColorMap? map = null) =>
        th.ModelPalette.Length == 0 ? th.Accent : th.ModelPalette[(map ?? Map).Slot(model, th.ModelPalette.Length)];

    /// <summary>The swatch's width and the gap after it, in pixels.</summary>
    public static float Width(Theme th) => MathF.Round(th.S(Size)) + th.S(6);

    /// <summary>A small rounded square in the model's colour, centred on <paramref name="cy"/>; returns the width taken with the gap.</summary>
    public static float Draw(DrawList dl, Theme th, string model, float x, float cy, float alpha)
    {
        float s = MathF.Round(th.S(Size));
        dl.RoundRect(new RectF(MathF.Round(x), MathF.Round(cy - s / 2), s, s), th.S(2), Color(th, model), alpha);
        return Width(th);
    }

    /// <summary>
    /// A share bar: the theme's track (as the usage bars have it) and <paramref name="share"/> of it (0 to 1) in the
    /// model's colour.
    /// </summary>
    public static void Bar(DrawList dl, Theme th, string model, RectF track, double share, float alpha)
    {
        float h = track.H;
        dl.RoundRect(track, h / 2, th.Muted, 0.25f * alpha);
        float fill = MathF.Round(track.W * (float)Math.Clamp(share, 0, 1));
        if (fill > 0) dl.RoundRect(track with { W = MathF.Max(fill, h) }, h / 2, Color(th, model), 0.95f * alpha);
    }
}
