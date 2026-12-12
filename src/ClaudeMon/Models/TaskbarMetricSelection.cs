namespace ClaudeMon.Models;

using System.Text.Json.Serialization;

/// <summary>
/// Which metrics the taskbar readout shows, as one value — the Settings display toggles
/// bundled so they travel together instead of as a growing list of adjacent <c>bool</c>
/// parameters. More than one can be on at a time (a composition, dot-separated in the Numbers
/// style); the click-to-cycle gesture mostly works in terms of single-metric selections, but
/// remembers a whole composition as the stop it wraps back to (see <c>UI.TaskbarMetricCycle</c>).
/// </summary>
/// <remarks>
/// The live selection is stored as the toggles on <see cref="TaskbarDisplaySettings"/>, not
/// as this type — but <see cref="TaskbarDisplaySettings.CycleHome"/> persists a whole selection,
/// so the properties carry their own JSON names rather than defaulting to PascalCase in a file
/// that is camelCase everywhere else. <see cref="ModelWeekly"/> is last and defaulted so a
/// <c>cycleHome</c> written before it existed loads as "off".
/// </remarks>
public readonly record struct TaskbarMetricSelection(
    [property: JsonPropertyName("session")] bool Session,
    [property: JsonPropertyName("weekly")] bool Weekly,
    [property: JsonPropertyName("timeToLimit")] bool TimeToLimit,
    [property: JsonPropertyName("timeToReset")] bool TimeToReset,
    [property: JsonPropertyName("modelWeekly")] bool ModelWeekly = false)
{
    /// <summary>The default readout: session usage only.</summary>
    public static TaskbarMetricSelection SessionOnly => For(TaskbarMetric.Session);

    /// <summary>The selection showing exactly <paramref name="metric"/> and nothing else.</summary>
    public static TaskbarMetricSelection For(TaskbarMetric metric) => new(
        Session: metric == TaskbarMetric.Session,
        Weekly: metric == TaskbarMetric.Weekly,
        TimeToLimit: metric == TaskbarMetric.TimeToLimit,
        TimeToReset: metric == TaskbarMetric.TimeToReset,
        ModelWeekly: metric == TaskbarMetric.ModelWeekly);

    /// <summary>Whether <paramref name="metric"/> is one of the metrics shown.</summary>
    public bool Shows(TaskbarMetric metric) => metric switch
    {
        TaskbarMetric.Session => Session,
        TaskbarMetric.Weekly => Weekly,
        TaskbarMetric.ModelWeekly => ModelWeekly,
        TaskbarMetric.TimeToLimit => TimeToLimit,
        TaskbarMetric.TimeToReset => TimeToReset,
        _ => false,
    };

    /// <summary>How many metrics are shown (0 when the user turned everything off).</summary>
    // Derived, so kept out of the persisted form: read-only dead weight in the config file.
    [JsonIgnore]
    public int Count =>
        (Session ? 1 : 0) + (Weekly ? 1 : 0) + (ModelWeekly ? 1 : 0)
        + (TimeToLimit ? 1 : 0) + (TimeToReset ? 1 : 0);

    /// <summary>Copy with <paramref name="metric"/> turned on or off; others untouched.</summary>
    public TaskbarMetricSelection With(TaskbarMetric metric, bool shown) => metric switch
    {
        TaskbarMetric.Session => this with { Session = shown },
        TaskbarMetric.Weekly => this with { Weekly = shown },
        TaskbarMetric.ModelWeekly => this with { ModelWeekly = shown },
        TaskbarMetric.TimeToLimit => this with { TimeToLimit = shown },
        TaskbarMetric.TimeToReset => this with { TimeToReset = shown },
        _ => this,
    };
}
