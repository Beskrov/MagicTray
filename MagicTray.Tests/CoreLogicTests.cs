using System.Globalization;
using System.Text.Json;
using Xunit;

namespace MagicTray.Tests;

public class CoreLogicTests
{
    [Theory]
    [InlineData("NVIDIA GeForce RTX 4060 Laptop GPU", 150)]
    [InlineData("NVIDIA GeForce RTX 4090 Laptop GPU", 150)]
    [InlineData("NVIDIA GeForce RTX 5070 Laptop GPU", 210)]
    [InlineData("NVIDIA GeForce rtx 5080", 210)]
    [InlineData("", 150)]
    public void GetSafeMaxCoreMhz_MatchesGpuGeneration(string gpuName, int expectedMaxMhz)
    {
        Assert.Equal(expectedMaxMhz, GpuOverclockController.GetSafeMaxCoreMhz(gpuName));
    }

    [Fact]
    public void Localizer_Detect_MapsCultureCorrectly()
    {
        Assert.Equal(AppLanguage.Russian, L.Detect(new CultureInfo("ru-RU")));
        Assert.Equal(AppLanguage.Chinese, L.Detect(new CultureInfo("zh-CN")));
        Assert.Equal(AppLanguage.English, L.Detect(new CultureInfo("en-US")));
        Assert.Equal(AppLanguage.English, L.Detect(new CultureInfo("de-DE")));
    }

    [Fact]
    public void Localizer_Translate_ReturnsExpectedLanguageAndFallback()
    {
        Assert.Equal("Спит", L.Translate(AppLanguage.Russian, "Спит", "Sleeping", "休眠"));
        Assert.Equal("Sleeping", L.Translate(AppLanguage.English, "Спит", "Sleeping", "休眠"));
        Assert.Equal("休眠", L.Translate(AppLanguage.Chinese, "Спит", "Sleeping", "休眠"));
        Assert.Equal("Sleeping", L.Translate(AppLanguage.Chinese, "Спит", "Sleeping", null));
    }

    [Fact]
    public void HonorWmiSession_SelectInstanceIndex_PrefersHwmi0()
    {
        Assert.Equal(1, HonorWmiSession.SelectInstanceIndex(["ACPI\\PNP0C14\\HWMI_1", "ACPI\\PNP0C14\\HWMI_0"]));
        Assert.Equal(0, HonorWmiSession.SelectInstanceIndex(["ACPI\\PNP0C14\\hwmi_0", "ACPI\\PNP0C14\\HWMI_1"]));
        Assert.Equal(0, HonorWmiSession.SelectInstanceIndex(["ACPI\\PNP0C14\\OTHER_1", "ACPI\\PNP0C14\\OTHER_2"]));
        Assert.Equal(-1, HonorWmiSession.SelectInstanceIndex([]));
    }

    [Fact]
    public void HardwareSensorSnapshot_SerializesAndParses12And9FieldFormats()
    {
        var now = DateTime.UtcNow;
        var original = new HardwareSensorSnapshot(now, 2100, 2200, 54, 33, 0x03, 40, 70, 2400, 2400, 3);
        var serialized = original.Serialize("req42");

        Assert.True(HardwareSensorSnapshot.TryParse(serialized, out var parsed));
        Assert.Equal(original, parsed);

        var legacy9 = $"req9|{now.Ticks}|1800|1900|48|31|2|70|90";
        Assert.True(HardwareSensorSnapshot.TryParse(legacy9, out var parsedLegacy));
        Assert.Equal(1800, parsedLegacy.Fan1Rpm);
        Assert.Equal(48, parsedLegacy.CpuTemperature);
        Assert.Null(parsedLegacy.Fan1TargetRpm);
        Assert.Null(parsedLegacy.PerformanceMode);

        Assert.False(HardwareSensorSnapshot.TryParse("invalid|data", out _));
    }

    [Fact]
    public void CustomHotkeyEntry_JsonRoundTrip_PreservesFields()
    {
        var entries = new List<CustomHotkeyManager.HotkeyEntry>
        {
            new() { Modifiers = 0x0002, Key = 0x7A, ActionId = "open_url", ExePath = "https://example.com" },
            new() { Modifiers = 0x0003, Key = 0x54, ActionId = "turbo_toggle", ExePath = null }
        };

        string json = JsonSerializer.Serialize(entries);
        var restored = JsonSerializer.Deserialize<List<CustomHotkeyManager.HotkeyEntry>>(json);

        Assert.NotNull(restored);
        Assert.Equal(2, restored.Count);
        Assert.Equal("open_url", restored[0].ActionId);
        Assert.Equal("https://example.com", restored[0].ExePath);
        Assert.Equal("turbo_toggle", restored[1].ActionId);
    }
}
