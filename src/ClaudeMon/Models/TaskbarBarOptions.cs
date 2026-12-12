namespace ClaudeMon.Models;

/// <summary>
/// Which usage bars the bar-bearing taskbar layouts draw, and whether the plain Bar layout labels
/// each bar with its percentage. Separate from <see cref="TaskbarMetricSelection"/> (the number
/// row) so a readout can show, say, a weekly bar beside a weekly % and a reset countdown.
/// </summary>
public readonly record struct TaskbarBarOptions(bool Session, bool Weekly, bool Percentages);
