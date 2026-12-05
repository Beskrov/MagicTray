using System.Drawing;
using Xunit;

namespace MagicTray.Tests;

public class Wave4Tests
{
    [Fact]
    public void SmartBacklight_EvaluateAmbientLight_AppliesHysteresis()
    {
        // Темно (<20 лк) -> включаем.
        Assert.True(SmartBacklightService.EvaluateAmbientLight(10f, currentlyOn: false));
        // Светло (>45 лк) -> выключаем.
        Assert.False(SmartBacklightService.EvaluateAmbientLight(60f, currentlyOn: true));
        // Внутри коридора (20..45 лк) -> сохраняем прежнее состояние (без моргания).
        Assert.True(SmartBacklightService.EvaluateAmbientLight(30f, currentlyOn: true));
        Assert.False(SmartBacklightService.EvaluateAmbientLight(30f, currentlyOn: false));
    }

    [Fact]
    public void SmartBacklight_IsSignificantMouseMove_Respects25PxThreshold()
    {
        Assert.False(SmartBacklightService.IsSignificantMouseMove(new Point(100, 100), new Point(110, 110)));
        Assert.True(SmartBacklightService.IsSignificantMouseMove(new Point(100, 100), new Point(125, 100)));
        Assert.True(SmartBacklightService.IsSignificantMouseMove(new Point(100, 100), new Point(118, 118)));
    }

    [Theory]
    [InlineData(true, 10, true, false)]
    [InlineData(false, 15, true, true)]
    [InlineData(false, 25, true, false)]
    [InlineData(false, 10, false, false)]
    public void SmartBacklight_ShouldTurnOffForLowBattery_WorksCorrectly(bool onAc, int pct, bool enabled, bool expected)
    {
        Assert.Equal(expected, SmartBacklightService.ShouldTurnOffForLowBattery(onAc, pct, enabled));
    }

    [Fact]
    public void ClipboardHistoryStore_DeduplicatesCapsAndTrimsImageBudget()
    {
        var store = new ClipboardHistoryStore();
        store.AddText("first");
        store.AddText("second");
        store.AddText("first"); // Дубликат поднимается наверх.

        Assert.Equal(2, store.Items.Count);
        Assert.Equal("first", store.Items[0].Text);
        Assert.Equal("second", store.Items[1].Text);

        for (int i = 0; i < 40; i++)
            store.AddText($"item-{i}");
        Assert.Equal(ClipboardHistoryStore.MaxItems, store.Items.Count);

        store.Clear();
        byte[] img1 = new byte[7 * 1024 * 1024]; img1[0] = 1;
        byte[] img2 = new byte[7 * 1024 * 1024]; img2[0] = 2;
        store.AddImage(img1, 100, 100);
        store.AddImage(img2, 200, 200);
        // Лимит 12 МБ: старое 7 МБ изображение вытеснено.
        Assert.Single(store.Items);
        Assert.Equal(200, store.Items[0].Width);
    }
}
