namespace ClaudeMon.Tests;

using System.Drawing;
using System.Text.Json;
using ClaudeMon.Configuration;
using ClaudeMon.Models;
using ClaudeMon.UI;

/// <summary>
/// The four taskbar layouts (Numbers / Bars / Bars + numbers / Bar over numbers): composition,
/// sizing, and the separate bar switches.
/// </summary>
public class TaskbarReadoutTests
{
    // Ultra-shaped: weekly + a per-model cap, no 5-hour limit.
    private static readonly TaskbarReadoutValues WeeklyOnly =
        new(null, null, 65, 0.55, 41, "~2h", "3d 3h");

    private static readonly TaskbarReadoutValues Everything =
        new(42, 0.5, 65, 0.55, 41, "~2h", "1h 23m");

    private static TaskbarReadoutLook Look(
        TaskbarStyle style, TaskbarMetricSelection? metrics = null, TaskbarBarOptions? bars = null) => new(
        style,
        metrics ?? new TaskbarMetricSelection(Session: false, Weekly: true, TimeToLimit: false, TimeToReset: true),
        bars ?? new TaskbarBarOptions(Session: false, Weekly: true, Percentages: false),
        PercentSign: true,
        TaskbarTextColor.White, TaskbarTextColor.Auto, TaskbarBarWidth.Standard, UsageColorMode.Pace);

    private static string Text(TaskbarReadoutContent c) => string.Join("|", c.Segments.Select(s => s.Text));

    [Fact]
    public void BarsAndNumbers_DrawsTheWeeklyBarBesideTheNumberRow()
    {
        // The reported setup: a weekly bar to the left of "65% · 3d 3h".
        var c = TaskbarReadout.Compose(WeeklyOnly, Look(TaskbarStyle.BarsAndNumbers), light: false);

        var bar = Assert.Single(c.Bars);
        Assert.Equal(65, bar.Pct);
        Assert.Equal("65%|·|3d 3h", Text(c));
    }

    [Fact]
    public void BarSwitches_AreIndependentOfTheNumberToggles()
    {
        // Both bars, but only the weekly number — the combination the old shared toggles couldn't express.
        var c = TaskbarReadout.Compose(Everything,
            Look(TaskbarStyle.BarsAndNumbers, bars: new TaskbarBarOptions(true, true, false)), light: false);

        Assert.Equal(new[] { 42.0, 65.0 }, c.Bars.Select(b => b.Pct));
        Assert.Equal("65%|·|1h 23m", Text(c));
    }

    [Fact]
    public void Bars_FallBackToWeekly_WhenTheSessionBarHasNoData()
    {
        var c = TaskbarReadout.Compose(WeeklyOnly,
            Look(TaskbarStyle.Bar, bars: new TaskbarBarOptions(true, false, false)), light: false);

        Assert.Equal(65, Assert.Single(c.Bars).Pct);
        Assert.Empty(c.Segments);
    }

    [Fact]
    public void NumbersLayout_DrawsNoBars_AndModelWeeklyJoinsTheRow()
    {
        var metrics = new TaskbarMetricSelection(false, true, false, true, ModelWeekly: true);
        var c = TaskbarReadout.Compose(WeeklyOnly, Look(TaskbarStyle.Numbers, metrics), light: false);

        Assert.Empty(c.Bars);
        Assert.Equal("65%|·|41%|·|3d 3h", Text(c));
    }

    [Fact]
    public void Hint_TakesOverEveryLayoutAsATextRow()
    {
        var c = TaskbarReadout.Compose(Everything, Look(TaskbarStyle.BarOverNumbers), light: false, hint: "weekly");

        Assert.Equal(TaskbarStyle.Numbers, c.Style);
        Assert.Empty(c.Bars);
        Assert.Equal("weekly", Text(c));
    }

    [Fact]
    public void Measure_SideBySideIsBarPlusNumbers_StackedIsNoWiderThanItNeeds()
    {
        const int h = 40;
        var numbers = TaskbarReadout.Compose(WeeklyOnly, Look(TaskbarStyle.Numbers), false);
        var side = TaskbarReadout.Compose(WeeklyOnly, Look(TaskbarStyle.BarsAndNumbers), false);
        var over = TaskbarReadout.Compose(WeeklyOnly, Look(TaskbarStyle.BarOverNumbers), false);

        var numbersWidth = TaskbarReadout.Measure(numbers, h);
        Assert.Equal(IconRenderer.MeasureTaskbarBarWidth(h, TaskbarBarWidth.Standard) + numbersWidth,
            TaskbarReadout.Measure(side, h));
        Assert.Equal(Math.Max(numbersWidth, IconRenderer.MeasureTaskbarBarWidth(h, TaskbarBarWidth.Standard)),
            TaskbarReadout.Measure(over, h));
    }

    [Theory]
    [InlineData(TaskbarStyle.Numbers)]
    [InlineData(TaskbarStyle.Bar)]
    [InlineData(TaskbarStyle.BarsAndNumbers)]
    [InlineData(TaskbarStyle.BarOverNumbers)]
    public void EveryLayout_PaintsSomethingWithinItsMeasuredWidth(TaskbarStyle style)
    {
        const int h = 40;
        var c = TaskbarReadout.Compose(Everything, Look(style), false);
        var w = TaskbarReadout.Measure(c, h);
        using var bitmap = new Bitmap(w, h);
        using (var g = Graphics.FromImage(bitmap))
            TaskbarReadout.Draw(g, new Rectangle(0, 0, w, h), c);

        var opaque = 0;
        for (var x = 0; x < w; x++)
            for (var y = 0; y < h; y++)
                if (bitmap.GetPixel(x, y).A > 128) opaque++;

        Assert.True(opaque > 50, $"{style} painted only {opaque} opaque pixels");
    }

    [Fact]
    public void BarSwitches_UnsetInAnOldConfig_FollowTheNumberToggles()
    {
        // Before the bars had their own switches, session/weekly picked them — so an existing bar
        // readout must look the same after the upgrade.
        var old = new TaskbarDisplaySettings { Style = TaskbarStyle.Bar, ShowSessionUsage = true, ShowWeeklyUsage = true };

        Assert.True(old.SessionBar);
        Assert.True(old.WeeklyBar);

        var split = old with { ShowWeeklyBar = false };
        Assert.False(split.WeeklyBar);
        Assert.True(split.ShowWeeklyUsage);
    }

    [Fact]
    public void NewLayouts_PersistByName_AndBarSwitchesRoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"claudemon-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "config.json");
            var manager = new ConfigManager(path);
            manager.Update(manager.Settings with
            {
                TaskbarDisplay = manager.Settings.TaskbarDisplay with
                {
                    Style = TaskbarStyle.BarOverNumbers,
                    ShowSessionBar = false,
                    ShowWeeklyBar = true,
                },
            });

            Assert.Contains("\"BarOverNumbers\"", File.ReadAllText(path));
            var reloader = new ConfigManager(path);
            reloader.Load();
            var reloaded = reloader.Settings.TaskbarDisplay;
            Assert.Equal(TaskbarStyle.BarOverNumbers, reloaded.Style);
            Assert.Equal(new TaskbarBarOptions(false, true, false), reloaded.Bars);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
