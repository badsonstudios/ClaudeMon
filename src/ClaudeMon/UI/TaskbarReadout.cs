namespace ClaudeMon.UI;

using System.Drawing;
using ClaudeMon.Models;

/// <summary>
/// Everything needed to measure and draw one frame of the taskbar readout in any layout —
/// resolved values and colours, no settings lookups. Built by the overlay from live usage and by
/// the Settings preview from sample usage, so both go through <see cref="TaskbarReadout"/> and
/// can never draw a layout differently.
/// </summary>
/// <param name="Style">The layout.</param>
/// <param name="Bars">The bars to draw (ignored by <see cref="TaskbarStyle.Numbers"/>).</param>
/// <param name="Segments">The number row (ignored by <see cref="TaskbarStyle.Bar"/>).</param>
/// <param name="LabelColor">The "Claude" label colour.</param>
/// <param name="BarWidth">The bar width setting.</param>
/// <param name="ColorMode">Pace vs level colouring for the bar fills.</param>
/// <param name="LightTaskbar">Light taskbar theme (bar tick contrast).</param>
/// <param name="BarLabelColor">
/// Bar layout only: when non-null each bar is labelled with its percentage in this colour.
/// </param>
/// <param name="PercentSign">Whether bar labels carry a % sign.</param>
internal readonly record struct TaskbarReadoutContent(
    TaskbarStyle Style,
    IReadOnlyList<IconRenderer.TaskbarBarSpec> Bars,
    IconRenderer.TaskbarSegment[] Segments,
    Color LabelColor,
    TaskbarBarWidth BarWidth,
    UsageColorMode ColorMode,
    bool LightTaskbar,
    Func<double, Color>? BarLabelColor,
    bool PercentSign);

/// <summary>
/// The usage values a readout frame is composed from. Percentages are null when the API didn't
/// return that limit (no 5-hour limit on Ultra; no per-model weekly cap on most plans). The two
/// time elements arrive pre-formatted — the overlay ticks its countdown against the clock.
/// </summary>
internal readonly record struct TaskbarReadoutValues(
    double? FiveHourPct,
    double? FiveHourFraction,
    double? SevenDayPct,
    double? SevenDayFraction,
    double? ModelWeeklyPct,
    string TimeToLimitText,
    string CountdownText);

/// <summary>The display settings a readout frame is composed with.</summary>
internal readonly record struct TaskbarReadoutLook(
    TaskbarStyle Style,
    TaskbarMetricSelection Metrics,
    TaskbarBarOptions Bars,
    bool PercentSign,
    TaskbarTextColor LabelColor,
    TaskbarTextColor NumberColor,
    TaskbarBarWidth BarWidth,
    UsageColorMode ColorMode);

/// <summary>Composes, measures, and draws the taskbar readout for each layout.</summary>
internal static class TaskbarReadout
{
    /// <summary>
    /// The frame for these values under this look. A live cycle <paramref name="hint"/> is drawn
    /// as a Numbers-layout row on its own in every layout — the bar has no text of its own to
    /// speak with — in the neutral label colour.
    /// </summary>
    public static TaskbarReadoutContent Compose(
        in TaskbarReadoutValues values, in TaskbarReadoutLook look, bool light, string? hint = null)
    {
        var style = hint is not null ? TaskbarStyle.Numbers : look.Style;
        var segments = hint is not null
            ? new[] { new IconRenderer.TaskbarSegment(hint, IconRenderer.GetTextColor(look.LabelColor, 0, light)) }
            : style.HasNumbers() ? NumberSegments(values, look, light) : Array.Empty<IconRenderer.TaskbarSegment>();
        IReadOnlyList<IconRenderer.TaskbarBarSpec> bars = style.HasBars()
            ? Bars(values, look.Bars)
            : Array.Empty<IconRenderer.TaskbarBarSpec>();
        // Neutral (0) under a hint, as for the placeholder markers.
        var labelColor = IconRenderer.GetTextColor(look.LabelColor, hint is null ? Primary(values) : 0, light);
        var numberColor = look.NumberColor;
        Func<double, Color>? barLabelColor = style == TaskbarStyle.Bar && look.Bars.Percentages
            ? pct => IconRenderer.GetTextColor(numberColor, pct, light)
            : null;
        return new TaskbarReadoutContent(style, bars, segments, labelColor, look.BarWidth, look.ColorMode, light,
            barLabelColor, look.PercentSign);
    }

    /// <summary>
    /// The headline value used for fallbacks and neutral-element colouring: the 5-hour figure,
    /// or the weekly one on plans with no 5-hour limit (Ultra), or 0 before any reading.
    /// </summary>
    private static double Primary(in TaskbarReadoutValues v) => v.FiveHourPct ?? v.SevenDayPct ?? 0;

    /// <summary>
    /// The number row, from the enabled elements in cycle order: session %, weekly %, model
    /// weekly % (each coloured for its own usage level under the Auto preset), then the
    /// time-to-limit projection and the reset countdown in the label colour, dot-separated. Falls
    /// back to the headline percentage rather than an empty row when nothing is enabled (or the
    /// only enabled element has no data).
    /// </summary>
    internal static IconRenderer.TaskbarSegment[] NumberSegments(
        in TaskbarReadoutValues v, TaskbarReadoutLook look, bool light)
    {
        var pct = Primary(v);
        var m = look.Metrics;
        var elements = new List<IconRenderer.TaskbarSegment>(5);

        IconRenderer.TaskbarSegment Percent(double value) => IconRenderer.TaskbarSegment.Percent(
            value, IconRenderer.GetTextColor(look.NumberColor, value, light), look.PercentSign);

        // No session element on plans without a 5-hour limit (Ultra) — there's nothing to show.
        if (m.Session && v.FiveHourPct is { } session)
            elements.Add(Percent(session));
        if (m.Weekly && v.SevenDayPct is { } weekly)
            elements.Add(Percent(weekly));
        if (m.ModelWeekly && v.ModelWeeklyPct is { } modelWeekly)
            elements.Add(Percent(modelWeekly));

        var neutral = IconRenderer.GetTextColor(look.LabelColor, pct, light);
        // The projection is a 5-hour burn-rate estimate: with no 5-hour limit (Ultra) there is
        // nothing to project, so the element is left out rather than drawn as a bare "—".
        if (m.TimeToLimit && v.FiveHourPct is not null)
            elements.Add(new IconRenderer.TaskbarSegment(v.TimeToLimitText, neutral));
        if (m.TimeToReset)
            elements.Add(new IconRenderer.TaskbarSegment(v.CountdownText, neutral));

        if (elements.Count == 0)
            elements.Add(Percent(pct));

        return IconRenderer.JoinSegments(elements);
    }

    /// <summary>
    /// The bars for the bar-bearing layouts: the bar switches pick them. Nothing enabled (or only
    /// a bar with no data) falls back to the session bar rather than an empty readout — or the
    /// weekly bar on plans with no 5-hour limit (Ultra).
    /// </summary>
    internal static List<IconRenderer.TaskbarBarSpec> Bars(in TaskbarReadoutValues v, TaskbarBarOptions options)
    {
        var bars = new List<IconRenderer.TaskbarBarSpec>(2);
        if (options.Session && v.FiveHourPct is { } session)
            bars.Add(IconRenderer.TaskbarBarSpec.FiveHour(session, v.FiveHourFraction));
        if (options.Weekly && v.SevenDayPct is { } weekly)
            bars.Add(IconRenderer.TaskbarBarSpec.SevenDay(weekly, v.SevenDayFraction));
        if (bars.Count == 0)
        {
            if (v.FiveHourPct is { } fallback)
                bars.Add(IconRenderer.TaskbarBarSpec.FiveHour(fallback, v.FiveHourFraction));
            else if (v.SevenDayPct is { } weeklyFallback)
                bars.Add(IconRenderer.TaskbarBarSpec.SevenDay(weeklyFallback, v.SevenDayFraction));
        }

        return bars;
    }

    /// <summary>The logical width the content needs at the given taskbar height.</summary>
    public static int Measure(in TaskbarReadoutContent content, int height) => content.Style switch
    {
        TaskbarStyle.Bar => IconRenderer.MeasureTaskbarBarWidth(
            height, content.BarWidth, content.BarLabelColor is not null, content.PercentSign),
        TaskbarStyle.BarsAndNumbers =>
            IconRenderer.MeasureTaskbarBarWidth(height, content.BarWidth)
            + IconRenderer.MeasureTaskbarSegmentsWidth(content.Segments, height),
        // The bar spans the number row's width, but never narrower than the bar width setting.
        TaskbarStyle.BarOverNumbers => Math.Max(
            IconRenderer.MeasureTaskbarSegmentsWidth(content.Segments, height),
            IconRenderer.MeasureTaskbarBarWidth(height, content.BarWidth)),
        _ => IconRenderer.MeasureTaskbarSegmentsWidth(content.Segments, height),
    };

    /// <summary>Draws the content into <paramref name="bounds"/> (sized by <see cref="Measure"/>).</summary>
    public static void Draw(Graphics graphics, Rectangle bounds, in TaskbarReadoutContent content)
    {
        var c = content;
        switch (c.Style)
        {
            case TaskbarStyle.Bar:
                IconRenderer.DrawTaskbarBar(graphics, bounds, c.Bars, c.ColorMode, c.LightTaskbar,
                    c.BarLabelColor, c.PercentSign);
                break;

            case TaskbarStyle.BarsAndNumbers:
            {
                var barWidth = Math.Min(bounds.Width, IconRenderer.MeasureTaskbarBarWidth(bounds.Height, c.BarWidth));
                IconRenderer.DrawTaskbarBar(graphics, bounds with { Width = barWidth }, c.Bars, c.ColorMode, c.LightTaskbar);
                IconRenderer.DrawTaskbarSegments(graphics,
                    bounds with { X = bounds.X + barWidth, Width = bounds.Width - barWidth },
                    c.LabelColor, c.Segments);
                break;
            }

            case TaskbarStyle.BarOverNumbers:
                IconRenderer.DrawTaskbarSegments(graphics, bounds, c.LabelColor, c.Segments,
                    (g, row) => IconRenderer.DrawTaskbarBar(g, row, c.Bars, c.ColorMode, c.LightTaskbar));
                break;

            default:
                IconRenderer.DrawTaskbarSegments(graphics, bounds, c.LabelColor, c.Segments);
                break;
        }
    }
}
