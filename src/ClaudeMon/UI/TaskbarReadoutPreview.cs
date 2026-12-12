namespace ClaudeMon.UI;

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ClaudeMon.Models;
using ClaudeMon.Monitoring;

/// <summary>
/// The Settings dialog's in-place preview of the taskbar readout: a taskbar-coloured strip with
/// the readout drawn through <see cref="TaskbarReadout"/> — the exact compose/measure/draw path
/// the real overlay uses — so every layout and toggle can be judged before pressing OK.
/// </summary>
internal sealed class TaskbarReadoutPreview : Control
{
    // The readout is laid out at a typical Win11 taskbar height (logical px), scaled for DPI.
    private const int ReadoutHeight = 44;

    private TaskbarReadoutValues _values;
    private TaskbarReadoutLook _look;
    private readonly Color _border;

    public TaskbarReadoutPreview(Color border)
    {
        _border = border;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        AccessibleName = "Taskbar readout preview";
        AccessibleRole = AccessibleRole.Graphic;
    }

    /// <summary>
    /// The values to preview: the live reading when there is one (so a plan without a 5-hour
    /// limit previews exactly what its taskbar will show), otherwise representative samples.
    /// </summary>
    public static TaskbarReadoutValues ValuesFor(UsageResponse? usage, DateTimeOffset now)
    {
        if (usage is null || (usage.FiveHour is null && usage.SevenDay is null))
            return new TaskbarReadoutValues(42, 0.5, 65, 0.55, 41, "~2h 10m", "1h 23m");

        var headline = usage.FiveHour ?? usage.SevenDay;
        return new TaskbarReadoutValues(
            usage.FiveHour?.UtilizationPct,
            usage.FiveHour?.ElapsedFraction(UsageWindows.FiveHour),
            usage.SevenDay?.UtilizationPct,
            usage.SevenDay?.ElapsedFraction(UsageWindows.SevenDay),
            LimitDisplay.MostConstrainedScopedWeekly(usage)?.Percent,
            // The burn-rate projection needs poll history the dialog doesn't have; a
            // representative estimate shows where the element sits.
            "~2h 10m",
            IconRenderer.FormatTaskbarCountdown(headline?.ResetAt is { } resetAt ? resetAt - now : null));
    }

    public void SetValues(TaskbarReadoutValues values)
    {
        _values = values;
        Invalidate();
    }

    public void SetLook(TaskbarReadoutLook look)
    {
        _look = look;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var light = SystemTheme.IsLightWindowsMode();

        // A taskbar-like strip in the current taskbar theme, so colour presets read true.
        using (var back = new SolidBrush(light ? Color.FromArgb(238, 238, 238) : Color.FromArgb(28, 28, 28)))
            g.FillRectangle(back, ClientRectangle);
        using (var pen = new Pen(_border))
            g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);

        var scale = DeviceDpi / 96f;
        var content = TaskbarReadout.Compose(_values, _look, light);
        var width = TaskbarReadout.Measure(content, ReadoutHeight);

        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var x = (Width / scale - width) / 2f;
        var y = (Height / scale - ReadoutHeight) / 2f;
        g.ScaleTransform(scale, scale);
        g.TranslateTransform(x, y);
        TaskbarReadout.Draw(g, new Rectangle(0, 0, width, ReadoutHeight), content);
        g.Restore(state);
    }
}
