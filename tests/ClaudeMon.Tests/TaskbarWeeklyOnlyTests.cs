namespace ClaudeMon.Tests;

using System.Drawing;
using ClaudeMon.Models;
using ClaudeMon.UI;

/// <summary>
/// Readout behaviour added for weekly-only plans (Ultra) and the bar-style percentage labels.
/// </summary>
public class TaskbarWeeklyOnlyTests
{
    [Theory]
    [InlineData(24 * 60, "1d 0h")]
    [InlineData(2 * 24 * 60 + 3 * 60 + 10, "2d 3h")]
    [InlineData(23 * 60 + 59, "23h 59m")] // under a day keeps the old hours + minutes form
    public void Countdown_ADayOrMoreOut_ShowsDaysAndHours(int minutes, string expected)
    {
        // On a weekly-only plan the countdown runs to the weekly reset, days away.
        Assert.Equal(expected, IconRenderer.FormatTaskbarCountdown(TimeSpan.FromMinutes(minutes)));
    }

    [Fact]
    public void BarWidth_WithPercentages_ReservesALabelColumn()
    {
        var plain = IconRenderer.MeasureTaskbarBarWidth(40, TaskbarBarWidth.Standard);
        var labelled = IconRenderer.MeasureTaskbarBarWidth(40, TaskbarBarWidth.Standard, percentages: true);
        var withSign = IconRenderer.MeasureTaskbarBarWidth(40, TaskbarBarWidth.Standard, percentages: true, percentSign: true);

        Assert.True(labelled > plain);
        Assert.True(withSign > labelled);
    }

    [Fact]
    public void DrawTaskbarBar_WithLabels_PaintsTextRightOfTheBars()
    {
        const int height = 40;
        var width = IconRenderer.MeasureTaskbarBarWidth(height, TaskbarBarWidth.Standard, percentages: true);
        var plainWidth = IconRenderer.MeasureTaskbarBarWidth(height, TaskbarBarWidth.Standard);

        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            IconRenderer.DrawTaskbarBar(graphics, new Rectangle(0, 0, width, height),
                new[] { IconRenderer.TaskbarBarSpec.FiveHour(42, 0.5), IconRenderer.TaskbarBarSpec.SevenDay(65, 0.5) },
                UsageColorMode.Level, labelColor: _ => Color.White);
        }

        // Something opaque lands in the label column (past where the unlabelled bar would end).
        var found = false;
        for (var x = plainWidth - 3; x < width && !found; x++)
            for (var y = 0; y < height && !found; y++)
                found = bitmap.GetPixel(x, y).A > 128;

        Assert.True(found);
    }
}
