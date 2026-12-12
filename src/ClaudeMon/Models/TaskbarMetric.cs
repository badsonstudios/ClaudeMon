namespace ClaudeMon.Models;

/// <summary>
/// A metric the taskbar readout can lead with. The declaration order is also the
/// click-to-cycle ring order (issue #71): session → weekly → model weekly → time-to-limit →
/// reset countdown → back to session. A readout showing several of them at once is a stop on
/// that ring too, but isn't a metric — see <c>UI.TaskbarMetricCycle.HomeFor</c> (issue #156).
/// Not persisted by value (selections store named bools), so inserting a member is safe.
/// </summary>
public enum TaskbarMetric
{
    /// <summary>Session (5-hour) utilization percentage.</summary>
    Session,

    /// <summary>Weekly (7-day) utilization percentage.</summary>
    Weekly,

    /// <summary>The tightest per-model weekly cap's percentage (e.g. Fable).</summary>
    ModelWeekly,

    /// <summary>Projected time until the 5-hour window reaches 100% at the current burn rate.</summary>
    TimeToLimit,

    /// <summary>Countdown to the 5-hour window's reset.</summary>
    TimeToReset,
}
