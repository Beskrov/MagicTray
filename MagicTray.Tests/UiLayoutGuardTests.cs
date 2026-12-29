using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Xunit;

namespace MagicTray.Tests;

public sealed partial class UiLayoutGuardTests
{
    [GeneratedRegex(@"[\u0400-\u04FF]")]
    private static partial Regex CyrillicRegex();

    [GeneratedRegex(@"\bnew Form\b")]
    private static partial Regex NewFormRegex();

    private static void ForAllLanguages(Action<AppLanguage> action)
    {
        foreach (AppLanguage lang in Enum.GetValues<AppLanguage>())
        {
            L.OverrideForTests = lang;
            try
            {
                action(lang);
            }
            finally
            {
                L.OverrideForTests = null;
            }
        }
    }

    private static void WithSimulatedDpiScale(float? scale, Action action)
    {
        float? prev = ThemePalette.DpiScaleOverrideForTest;
        ThemePalette.DpiScaleOverrideForTest = scale;
        try
        {
            action();
        }
        finally
        {
            ThemePalette.DpiScaleOverrideForTest = prev;
        }
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
            ExceptionDispatchInfo.Capture(captured).Throw();
    }

    [Fact]
    public void DriverManagerForm_NoClippedButtonsAcrossResolutionsAndScales()
    {
        RunOnSta(() =>
        {
            var bios = new DriverComponent(23, "BIOS", "BIOS", "1.13", "DRA-XX");
            var igpu = new DriverComponent(3, "Graphics", "Graphics", "32.0.101.5522", string.Empty, "Intel(R) Arc(TM) Graphics");
            var dgpu = new DriverComponent(301, "NvGraphics", "NVIDIA Graphics", "32.0.15.6109", string.Empty, "NVIDIA GeForce RTX 4060 Laptop GPU");
            var chip = new DriverComponent(1, "Chipset", "Chipset", "10.1.47.12", string.Empty, "Intel Chipset");
            var dptf = new DriverComponent(6, "DPTF", "Platform framework", "2.2.10000.20", string.Empty, "Intel Dynamic Tuning");
            var wifi = new DriverComponent(15, "WiFi", "Wi-Fi", "23.70.0.6", string.Empty, "Intel Wi-Fi 6E AX211");
            var audio = new DriverComponent(14, "Audio", "Audio", "6.0.9721.1", string.Empty, "Realtek Audio");
            var osd = new DriverComponent(38, "OSD", "HONOR OSD", "11.0.4.49", "APP", "HONOR OSD");
            var mep = new DriverComponent(78, "MEP", "Windows Studio Effects", "1.0.41.0", string.Empty, "Windows Camera Effects");

            DriverComponent[] components = [bios, igpu, dgpu, chip, dptf, wifi, audio, osd, mep];
            DriverUpdate[] updates =
            [
                new(bios, "1.15", "1", "https://example.invalid/bios.zip", 1024, null, "2025-11-25", true),
                new(igpu, "32.0.101.6078", "2", "https://example.invalid/igpu.zip", 1024, null, "2026-11-03", true),
                new(dgpu, "32.0.15.6590", "3", "https://example.invalid/dgpu.zip", 1024, null, "2025-11-26", true),
                new(chip, "10.1.47.12", "4", "https://example.invalid/chip.zip", 1024, null, "2024-07-09", false),
                new(osd, "11.0.4.69", "5", "https://example.invalid/osd.zip", 1024, null, "2026-04-23", true)
            ];

            var configs = new (Rectangle WorkArea, float FontSizePt)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f),   // 100%
                (new Rectangle(0, 0, 1600, 900), 11.25f), // 125%
                (new Rectangle(0, 0, 1920, 1040), 13.5f), // 150%
                (new Rectangle(0, 0, 2560, 1560), 15.0f), // 167% (Honor 16" native)
                (new Rectangle(0, 0, 2560, 1560), 15.75f),// 175%
                (new Rectangle(0, 0, 3840, 2100), 18.0f)  // 200%
            };

            ForAllLanguages(lang =>
            {
                var langConfigs = lang == AppLanguage.Russian
                    ? new[] { configs[0], configs[3], configs[5] }
                    : new[] { configs[0], configs[5] };
                for (int ci = 0; ci < langConfigs.Length; ci++)
                {
                    var (wa, fontSize) = langConfigs[ci];
                    bool[] expandedModes = ci == 0 ? [false, true] : [true];
                    foreach (bool expanded in expandedModes)
                    {
                        using var form = new DriverManagerForm();
                        form.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = form.Handle;
                        form.PopulateForLayoutTest(components, updates, optionalExpanded: expanded);
                        ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: wa);

                        var issues = ThemePalette.InspectLayoutOverflow(form);
                        Assert.True(
                            issues.Count == 0,
                            $"Clipped controls [{lang}, optional={expanded}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                        int maxW = (int)Math.Floor(wa.Width * 0.92) + 2;
                        int maxH = (int)Math.Floor(wa.Height * 0.90) + 2;
                        Assert.True(form.Width <= maxW, $"[{lang}] Form width {form.Width} exceeded {maxW}");
                        Assert.True(form.Height <= maxH, $"[{lang}] Form height {form.Height} exceeded {maxH}");
                    }
                }
            });
        });
    }

    [Fact]
    public void ThemePalette_EnsureFormFitsContent_ExpandsTightClippedDialogAndClampsToScreen()
    {
        RunOnSta(() =>
        {
            using var form = new Form
            {
                FormBorderStyle = FormBorderStyle.FixedDialog,
                ClientSize = new Size(260, 130)
            };

            var stack = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 2,
                Dock = DockStyle.Fill,
                Padding = new Padding(12)
            };
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var flow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink
            };
            flow.Controls.AddRange(
            [
                new Button { Text = "Обновить всё (12)", AutoSize = true, Padding = new Padding(10, 4, 10, 4) },
                new Button { Text = "Проверить заново", AutoSize = true, Padding = new Padding(10, 4, 10, 4) },
                new Button { Text = "Экспорт драйверов .zip", AutoSize = true, Padding = new Padding(10, 4, 10, 4) },
                new Button { Text = "Импорт .inf", AutoSize = true, Padding = new Padding(10, 4, 10, 4) }
            ]);

            stack.Controls.Add(new Label { Text = "Длинный заголовок диалогового окна настроек", AutoSize = true }, 0, 0);
            stack.Controls.Add(flow, 0, 1);
            form.Controls.Add(stack);
            _ = form.Handle;

            var initialIssues = ThemePalette.InspectLayoutOverflow(form);
            Assert.NotEmpty(initialIssues);

            var wa = new Rectangle(0, 0, 1920, 1040);
            ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: wa);

            var afterIssues = ThemePalette.InspectLayoutOverflow(form);
            Assert.True(
                afterIssues.Count == 0,
                "Expected zero clipping issues after EnsureFormFitsContent:\n"
                + string.Join("\n", afterIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
            Assert.True(form.ClientSize.Width > 260);
            Assert.True(form.Width <= (int)Math.Floor(wa.Width * 0.92));
        });
    }

    [Fact]
    public void ThemePalette_InspectLayoutOverflow_DetectsTruncatedButtonText()
    {
        RunOnSta(() =>
        {
            using var form = new Form { ClientSize = new Size(400, 200) };
            var btn = new Button
            {
                Text = "Обновить все драйверы и BIOS",
                AutoSize = false,
                Size = new Size(40, 28),
                Location = new Point(10, 10)
            };
            form.Controls.Add(btn);
            _ = form.Handle;

            var issues = ThemePalette.InspectLayoutOverflow(form);
            Assert.Contains(issues, i => i.Reason.Contains("needs", StringComparison.OrdinalIgnoreCase));

            ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: new Rectangle(0, 0, 1920, 1040));
            Assert.Empty(ThemePalette.InspectLayoutOverflow(form));
        });
    }

    [Fact]
    public void ThemePalette_EnsureFormFitsContent_DoesNotStretchLongWrappingLabelToFullScreen()
    {
        RunOnSta(() =>
        {
            using var form = new Form
            {
                FormBorderStyle = FormBorderStyle.Sizable,
                ClientSize = new Size(860, 620)
            };

            var root = new TableLayoutPanel
            {
                ColumnCount = 1,
                RowCount = 3,
                Dock = DockStyle.Fill,
                Padding = new Padding(12)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var longLabel = new Label
            {
                Text = "Метки: [Фон] — нужен запущенный MagicTray; [Админ] — один раз запросит UAC (создаст задачу), далее работает без прав; [Без фона] — в BIOS/Windows; [Не подд.] — нет в этом железе.",
                AutoSize = true
            };
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            var footer = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Dock = DockStyle.Fill
            };
            footer.Controls.Add(new Button { Text = "Сохранить", AutoSize = true });

            root.Controls.Add(longLabel, 0, 0);
            root.Controls.Add(scroll, 0, 1);
            root.Controls.Add(footer, 0, 2);
            form.Controls.Add(root);
            _ = form.Handle;

            var wa = new Rectangle(0, 0, 1920, 1040);
            ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: wa);

            Assert.True(form.Width <= 980, $"Expected dialog NOT to stretch across screen, got width={form.Width}");
        });
    }

    [Fact]
    public void Localization_EnAndZh_ContainNoCyrillicLeakageInCoreUiCatalogs()
    {
        foreach (AppLanguage lang in new[] { AppLanguage.English, AppLanguage.Chinese })
        {
            L.OverrideForTests = lang;
            try
            {
                foreach (var sec in TrayMenuVisibility.Sections)
                {
                    string label = L.T(sec.Ru, sec.En, sec.Zh);
                    Assert.False(string.IsNullOrWhiteSpace(label), $"Empty section label for {sec.Id} [{lang}]");
                    Assert.False(CyrillicRegex().IsMatch(label), $"Cyrillic leaked into [{lang}] TrayMenuVisibility.{sec.Id}: {label}");
                }

                var snap = new FanNoiseDiagnosticsService.FanDiagnosticSnapshot(
                    OnAc: true,
                    BatteryPercent: 75,
                    BatteryWatts: 38.0,
                    TotalCpuPercent: 25.0,
                    TopCpuProcesses: [new FanNoiseDiagnosticsService.CpuConsumer("PresentMonService", 1234, 15.0, FanNoiseDiagnosticsService.DescribeKnownProcess("PresentMonService"))],
                    ActivePowerSchemeGuid: new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"),
                    ActivePowerSchemeName: FanNoiseDiagnosticsService.ClassifyPowerScheme(new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c")).Name,
                    IsHighPerfPowerScheme: true,
                    TurboBoostMode: GpuController.CpuTurboMode.Enabled,
                    HasDiscreteNvidiaGpu: true,
                    DgpuEnabled: true,
                    DgpuSleeping: false,
                    ActiveDgpuProcesses: ["game.exe"],
                    HasHonorWmi: true,
                    BiosModeLabel: "HUNTER",
                    IsHighPowerBiosMode: true,
                    ChargeTurboActive: true,
                    Fan1Rpm: 3200,
                    Fan2Rpm: 3100,
                    CpuTempC: 72,
                    BoardTempC: 41,
                    AcpiTempC: null,
                    CapturedAt: DateTime.UtcNow,
                    DgpuWakePingPong: true,
                    SuspectedDgpuPollers: FanNoiseDiagnosticsService.FindKnownDgpuPollingProcesses(["PresentMonService", "nvcontainer"]),
                    RunningIdleServices: ["PresentMonSharedService"],
                    TransparencyEnabled: true,
                    GameDvrCaptureEnabled: true,
                    IgpuPowerMode: GpuController.IntegratedGpuPowerMode.MaxPerformance,
                    CurrentRefreshRateHz: 165,
                    MinProcessorStatePercent: 80,
                    PcieAspmMode: 0,
                    SensorsNeedAdmin: true);

                var findings = FanNoiseDiagnosticsService.EvaluateFindings(snap);
                Assert.NotEmpty(findings);
                foreach (var f in findings)
                {
                    Assert.False(CyrillicRegex().IsMatch(f.Title), $"Cyrillic leaked into [{lang}] finding title: {f.Title}");
                    Assert.False(CyrillicRegex().IsMatch(f.Details), $"Cyrillic leaked into [{lang}] finding details: {f.Details}");
                }

                var fixes = FanNoiseDiagnosticsService.BuildFixOptions(snap, findings);
                foreach (var fix in fixes)
                {
                    Assert.False(CyrillicRegex().IsMatch(fix.Title), $"Cyrillic leaked into [{lang}] fix title: {fix.Title}");
                    Assert.False(CyrillicRegex().IsMatch(fix.Description), $"Cyrillic leaked into [{lang}] fix desc: {fix.Description}");
                }
            }
            finally
            {
                L.OverrideForTests = null;
            }
        }
    }

    [Fact]
    public void AppChangelog_Entries_ExistAndHaveNoCyrillicInEnAndZh()
    {
        Assert.True(AppChangelog.Entries.Count >= 2);
        ForAllLanguages(lang =>
        {
            foreach (var entry in AppChangelog.Entries)
            {
                string text = entry.HighlightsProvider();
                Assert.False(string.IsNullOrWhiteSpace(text), $"Empty changelog entry {entry.Version} for {lang}");
                if (lang is AppLanguage.English or AppLanguage.Chinese)
                    Assert.False(CyrillicRegex().IsMatch(text), $"Cyrillic leaked into [{lang}] changelog {entry.Version}");
            }
        });
    }

    [Fact]
    public void TrayCommandPopup_GetBaseClientSize_Fits1920x1200At150And175Dpi()
    {
        var bottomSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Bottom);
        var topSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Top);
        var leftSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Left);

        Assert.Equal(bottomSize, topSize);

        // 1920x1200 @ 150% DPI -> 1280x752 logical working area (minus ~48px taskbar -> 752px height)
        Assert.True(bottomSize.Width <= 1280 - 16);
        Assert.True(leftSize.Width <= 1280 - 16);
        Assert.True(bottomSize.Height <= 752 - 16);

        // 1920x1200 @ 175% DPI -> 1097x637 logical working area
        Assert.True(bottomSize.Width <= 1097 - 16);
        Assert.True(leftSize.Width <= 1097 - 16);
        Assert.True(bottomSize.Height <= 637 - 16);
    }

    [Fact]
    public void TrayCommandPopup_HorizontalTabBarHeight_FitsTwoLineIconAndLabel()
    {
        string[] labels =
        [
            "⚡\nПульт",
            "📈\nМощность",
            "🔋\nПитание",
            "🖥\nЭкран",
            "⌨\nХоткеи",
            "⚙\nСервис"
        ];

        int maxPref = 0;
        foreach (string label in labels)
        {
            using var btn = new Button
            {
                FlatStyle = FlatStyle.Flat,
                Font = ThemePalette.SmallFont,
                Padding = new Padding(2),
                TextAlign = ContentAlignment.MiddleCenter,
                Text = label
            };
            maxPref = Math.Max(maxPref, btn.GetPreferredSize(Size.Empty).Height);
        }

        int barHeight = TrayCommandPopup.ComputeHorizontalTabBarHeight(48, maxPref);
        Assert.True(barHeight >= maxPref, $"Expected horizontal tab height {barHeight} >= preferred {maxPref}");
        Assert.True(barHeight >= 48);
    }

    [Fact]
    public void AppChangelogDialog_NoClippedControlsAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f),
                (new Rectangle(0, 0, 1600, 900), 11.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f)
            };

            ForAllLanguages(lang =>
            {
                foreach (var (wa, fontSize) in configs)
                {
                    using var form = AppChangelog.BuildDialog();
                    form.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                    _ = form.Handle;
                    ThemePalette.EnsureFormFitsContent(form, workingAreaOverride: wa);

                    var issues = ThemePalette.InspectLayoutOverflow(form);
                    Assert.True(
                        issues.Count == 0,
                        $"AppChangelog overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                        + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                    int maxW = (int)Math.Floor(wa.Width * 0.92) + 2;
                    int maxH = (int)Math.Floor(wa.Height * 0.90) + 2;
                    Assert.True(form.Width <= maxW, $"[{lang}] AppChangelog width {form.Width} exceeded {maxW}");
                    Assert.True(form.Height <= maxH, $"[{lang}] AppChangelog height {form.Height} exceeded {maxH}");
                }
            });
        });
    }

    [Fact]
    public void ToastPopup_NoClippedTextAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f),
                (new Rectangle(0, 0, 1600, 900), 11.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f)
            };

            ForAllLanguages(lang =>
            {
                string longTitle = L.T(
                    "Обновление BIOS и видеодрайвера NVIDIA",
                    "NVIDIA GPU Driver & BIOS Package Update",
                    "NVIDIA 显卡驱动与 BIOS 更新");
                string longBody = L.T(
                    "dGPU переведена в энергосберегающий сон D3cold; частота экрана снижена до 60 Гц.",
                    "Discrete GPU entered D3cold power state; built-in display refresh rate lowered to 60 Hz.",
                    "独立显卡已进入 D3cold 节能休眠状态；内置屏幕刷新率已切换至 60 Hz。");

                foreach (var (wa, fontSize) in configs)
                {
                    foreach (bool progress in new[] { false, true })
                    {
                        using var toast = ToastPopup.CreateForLayoutTest(longTitle, longBody, isProgressMode: progress, progressPercent: progress ? 65 : null);
                        toast.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = toast.Handle;
                        toast.PerformLayout();

                        var issues = ThemePalette.InspectLayoutOverflow(toast);
                        Assert.True(
                            issues.Count == 0,
                            $"ToastPopup overflow [{lang}, progress={progress}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                        Assert.True(toast.Width <= wa.Width, $"[{lang}] Toast width {toast.Width} exceeded {wa.Width}");
                        Assert.True(toast.Height <= wa.Height, $"[{lang}] Toast height {toast.Height} exceeded {wa.Height}");
                    }

                    using var iconToast = ToastPopup.CreateForLayoutTest(longTitle, longBody, isProgressMode: false, progressPercent: null, icon: ToastIconKind.TouchpadOff);
                    iconToast.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                    _ = iconToast.Handle;
                    iconToast.PerformLayout();
                    var iconIssues = ThemePalette.InspectLayoutOverflow(iconToast);
                    Assert.True(
                        iconIssues.Count == 0,
                        $"ToastPopup(icon) overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                        + string.Join("\n", iconIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    Assert.True(iconToast.Width <= wa.Width);
                    Assert.True(iconToast.Height <= wa.Height);
                }
            });
        });
    }

    [Fact]
    public void SourceAudit_CustomPaintFontsUsePixelAndDialogsUseClampGuard()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MagicTray.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string root = dir!.FullName;

        foreach (string relPath in new[] { Path.Combine("UI", "EasterEggForm.cs"), Path.Combine("Services", "ScreenTranslateService.cs"), Path.Combine("UI", "ToastPopup.cs"), Path.Combine("UI", "AnalogToggleButton.cs") })
        {
            string fullPath = Path.Combine(root, relPath);
            string[] lines = File.ReadAllLines(fullPath);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("new Font(", StringComparison.Ordinal))
                {
                    Assert.Contains("GraphicsUnit.Pixel", lines[i]);
                }
                if (Path.GetFileName(relPath) == "EasterEggForm.cs")
                {
                    Assert.DoesNotContain("Console.Beep", lines[i], StringComparison.Ordinal);
                }
            }
        }

        var customFormAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CircleToSearchService.cs",
            "CustomHotkeyManager.cs",
            "DriverManagerForm.cs",
            "EasterEggForm.cs",
            "LiveRegionTranslateService.cs",
            "MagicTrayContext.cs",
            "ToastPopup.cs",
            "TrayCommandPopup.cs"
        };

        var appSourceDirs = new[]
        {
            root,
            Path.Combine(root, "Core"),
            Path.Combine(root, "Interop"),
            Path.Combine(root, "Hardware"),
            Path.Combine(root, "Services"),
            Path.Combine(root, "UI")
        };

        foreach (string csFile in appSourceDirs
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.TopDirectoryOnly)))
        {
            string name = Path.GetFileName(csFile);
            if (customFormAllowlist.Contains(name))
                continue;

            string text = File.ReadAllText(csFile);
            if (NewFormRegex().IsMatch(text))
            {
                Assert.True(
                    text.Contains("ClampFormToWorkingArea(", StringComparison.Ordinal)
                    || text.Contains("EnsureFormFitsContent(", StringComparison.Ordinal),
                    $"{name} constructs a Form without calling ClampFormToWorkingArea or EnsureFormFitsContent");
            }
        }
    }

    [Fact]
    public void ClipboardFlyout_ExpandedAndCollapsedCards_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float DpiScale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 1.00f),
                (new Rectangle(0, 0, 1600, 900), 1.25f),
                (new Rectangle(0, 0, 1920, 1040), 1.50f),
                (new Rectangle(0, 0, 2560, 1560), 1.67f),
                (new Rectangle(0, 0, 2560, 1560), 1.75f),
                (new Rectangle(0, 0, 3072, 1840), 2.00f)
            };

            string longBody = string.Join("\n", Enumerable.Range(1, 14).Select(i =>
                $"Line {i:D2}: MagicTray multi-line diagnostic log and telemetry payload verification sample text."));
            Assert.True(longBody.Length > 800);

            var entries = new WindowsClipboardEntry[]
            {
                new() { Id = "short-1", Timestamp = DateTimeOffset.Now, IsImage = false, Text = "Short command snippet" },
                new() { Id = "long-collapsed", Timestamp = DateTimeOffset.Now, IsImage = false, Text = longBody },
                new() { Id = "long-expanded", Timestamp = DateTimeOffset.Now, IsImage = false, Text = longBody }
            };
            var expanded = new HashSet<string>(StringComparer.Ordinal) { "long-expanded" };

            static IEnumerable<Control> WalkAll(Control root)
            {
                foreach (Control c in root.Controls)
                {
                    yield return c;
                    foreach (Control child in WalkAll(c))
                        yield return child;
                }
            }

            ForAllLanguages(lang =>
            {
                foreach (var (wa, dpiScale) in configs)
                {
                    using var form = ClipboardHistoryService.CreateFlyoutForLayoutTest(entries, expanded, wa, dpiScale);
                    var issues = ThemePalette.InspectLayoutOverflow(form);
                    Assert.True(
                        issues.Count == 0,
                        $"ClipboardFlyout overflow [{lang}] at {wa.Width}x{wa.Height} ({dpiScale:F2}x):\n"
                        + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                    var allControls = WalkAll(form).ToList();
                    Assert.DoesNotContain(allControls, c =>
                        c.Text is "Вставить целиком" or "Paste all" or "全部粘贴");

                    string expandText = L.T("Раскрыть ▾", "Expand ▾", "展开 ▾");
                    string collapseText = L.T("Свернуть ▴", "Collapse ▴", "收起 ▴");
                    string copySelText = L.T("Копировать выделенное", "Copy selection", "复制选中");
                    Assert.Contains(allControls.OfType<LinkLabel>(), l => l.Text == expandText);
                    Assert.Contains(allControls.OfType<LinkLabel>(), l => l.Text == collapseText);
                    Assert.Contains(allControls.OfType<Button>(), b => b.Text == copySelText);

                    var expandedBoxes = allControls
                        .OfType<TextBox>()
                        .Where(tb => tb.ReadOnly && tb.Multiline && tb.Text.Contains("Line 14:"))
                        .ToList();
                    Assert.Single(expandedBoxes);
                    Assert.True(expandedBoxes[0].ShortcutsEnabled);
                    Assert.True(form.Width <= wa.Width && form.Height <= wa.Height);
                }
            });
        });
    }

    [Fact]
    public void ExperimentalFeatures_DeckConstructor_AndUnifiedBackup_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f),   // 100%
                (new Rectangle(0, 0, 1600, 900), 11.25f), // 125%
                (new Rectangle(0, 0, 1920, 1040), 13.5f), // 150%
                (new Rectangle(0, 0, 2560, 1560), 15.0f), // 167%
                (new Rectangle(0, 0, 2560, 1560), 15.75f),// 175%
                (new Rectangle(0, 0, 3840, 2100), 18.0f)  // 200%
            };

            ForAllLanguages(lang =>
            {
                var langConfigs = lang == AppLanguage.Russian
                    ? new[] { configs[0], configs[3], configs[5] }
                    : new[] { configs[0], configs[5] };
                for (int ci = 0; ci < langConfigs.Length; ci++)
                {
                    var (wa, fontSize) = langConfigs[ci];
                    using (var deckCfg = DeckLayoutSettings.BuildConstructorFormForTest())
                    {
                        deckCfg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = deckCfg.Handle;
                        ThemePalette.EnsureFormFitsContent(deckCfg, workingAreaOverride: wa);
                        var deckIssues = ThemePalette.InspectLayoutOverflow(deckCfg);
                        Assert.True(
                            deckIssues.Count == 0,
                            $"DeckConstructor overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", deckIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var backupDlg = SettingsBackupService.BuildUnifiedBackupFormForTest())
                    {
                        backupDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = backupDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(backupDlg, workingAreaOverride: wa);
                        var backupIssues = ThemePalette.InspectLayoutOverflow(backupDlg);
                        Assert.True(
                            backupIssues.Count == 0,
                            $"UnifiedBackup overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", backupIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    for (int pageIdx = 0; pageIdx < ExperimentalFeaturesForm.FeatureTabs.Length; pageIdx++)
                    {
                        bool[] hideModes = ci == 0 ? [false, true] : [false];
                        foreach (bool hideUnsupported in hideModes)
                        {
                            using var expForm = ExperimentalFeaturesForm.CreateForLayoutTest(pageIdx, hideUnsupportedOverride: hideUnsupported);
                            expForm.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                            _ = expForm.Handle;
                            ThemePalette.EnsureFormFitsContent(expForm, workingAreaOverride: wa);
                            var expIssues = ThemePalette.InspectLayoutOverflow(expForm);
                            Assert.True(
                                expIssues.Count == 0,
                                $"ExperimentalFeatures[{pageIdx}, hide={hideUnsupported}] overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                                + string.Join("\n", expIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }
                    }

                    ConflictingSoftwareItem[] mockConflicts =
                    [
                        new("pc_manager", "HONOR PC Manager", "17.0.0.1", "Intercepts Fn+F10–F12 and power/battery modes.", true, "Running", @"C:\Program Files\HONOR\PCManager\uninst.exe", null),
                        new("honor_osd", "HONOR OSD (OSD Service)", "11.0.4.49", "Handles Fn+F7/F8/F9 and corner OSD icons.", true, "Running", @"C:\Program Files\HONOR\OSD\uninst.exe", "OSDServer")
                    ];
                    using (var compatDlg = PcManagerCompatService.BuildConflictDialogForTest(mockConflicts))
                    {
                        compatDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = compatDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(compatDlg, workingAreaOverride: wa);
                        var compatIssues = ThemePalette.InspectLayoutOverflow(compatDlg);
                        Assert.True(
                            compatIssues.Count == 0,
                            $"PcManagerCompat overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", compatIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var aboutDlg = ExtendedTools.BuildInfoAndHelpFormForTest())
                    {
                        aboutDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = aboutDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(aboutDlg, workingAreaOverride: wa);
                        var aboutIssues = ThemePalette.InspectLayoutOverflow(aboutDlg);
                        Assert.True(
                            aboutIssues.Count == 0,
                            $"InfoAndHelp overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", aboutIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var kbHub = HubDialogs.BuildKeyboardHubFormForTest())
                    {
                        kbHub.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = kbHub.Handle;
                        ThemePalette.EnsureFormFitsContent(kbHub, workingAreaOverride: wa);
                        var kbIssues = ThemePalette.InspectLayoutOverflow(kbHub);
                        Assert.True(
                            kbIssues.Count == 0,
                            $"KeyboardHub overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", kbIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var trayCfg = TrayMenuVisibility.BuildDialogForTest())
                    {
                        trayCfg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = trayCfg.Handle;
                        ThemePalette.EnsureFormFitsContent(trayCfg, workingAreaOverride: wa);
                        var trayIssues = ThemePalette.InspectLayoutOverflow(trayCfg);
                        Assert.True(
                            trayIssues.Count == 0,
                            $"TrayMenuConstructor overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", trayIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var hoverCard = TrayHoverCardPopup.CreateForLayoutTest(withActiveTimers: true))
                    {
                        hoverCard.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = hoverCard.Handle;
                        ThemePalette.EnsureFormFitsContent(hoverCard, workingAreaOverride: wa);
                        var hoverIssues = ThemePalette.InspectLayoutOverflow(hoverCard);
                        Assert.True(
                            hoverIssues.Count == 0,
                            $"TrayHoverCardPopup overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", hoverIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var appearDlg = AppearanceSettingsDialog.BuildDialogForTest())
                    {
                        appearDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = appearDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(appearDlg, workingAreaOverride: wa);
                        var appearIssues = ThemePalette.InspectLayoutOverflow(appearDlg);
                        Assert.True(
                            appearIssues.Count == 0,
                            $"AppearanceSettingsDialog overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", appearIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    foreach (Form extraDlg in new[]
                    {
                        SystemHygieneService.BuildDialogForTest(),
                        HardwareHealthCheckService.BuildDialogForTest(),
                        LiveTelemetryMiniMonitorForm.CreateForLayoutTest(),
                        LiveTelemetryMiniMonitorForm.BuildSettingsDialogForTest(),
                        DdcBrightnessController.BuildDialogForTest(),
                        GpuOverclockController.BuildDialogForTest(),
                        StyledTrayMenuPopup.CreateForLayoutTest(),
                        TrayMenuVisibility.BuildQuickHeaderDialogForTest(),
                        HubDialogs.BuildDisplayHubForTest(),
                        MeetingModeDialog.BuildDialogForTest(),
                        MicMuteIndicatorOverlay.CreateForLayoutTest(),
                        PrivacyAccessHistoryDialog.BuildDialogForTest()
                    })
                    {
                        using (extraDlg)
                        {
                            extraDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                            _ = extraDlg.Handle;
                            ThemePalette.EnsureFormFitsContent(extraDlg, workingAreaOverride: wa);
                            var issues = ThemePalette.InspectLayoutOverflow(extraDlg);
                            Assert.True(
                                issues.Count == 0,
                                $"{extraDlg.Text} overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                                + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }
                    }

                    var amdX16PlusProfile = HardwareCapabilities.Classify(new HardwareProbeInput(
                        "HONOR MagicBook X 16 Plus 2024", "MRA-XX", "HONOR", "AMD Ryzen 7 8845HS w/ Radeon 780M Graphics",
                        HasDiscreteNvidiaGpu: false, HasHonorWmi: true, HasGoodixTouchpad: false, HasSpatialAudioApo: false,
                        MinRefreshHz: 60, MaxRefreshHz: 120));
                    using var profSvc = new SystemProfileService(_ => { }, () => { });
                    profSvc.SetAppProfileOpener(() => { });
                    var prevAdminBadgeOverride = AdminBadgePainter.ShouldShowOverrideForTest;
                    try
                    {
                        foreach (bool showAdminBadges in new[] { false, true })
                        {
                            AdminBadgePainter.ShouldShowOverrideForTest = () => showAdminBadges;
                            using var profDlg = profSvc.BuildManagerFormForTest(amdX16PlusProfile);
                            profDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                            _ = profDlg.Handle;
                            // Simulate pre-v1.5.0 failure case where ClientSize.Width (1462) > maxClientW (<=1443)
                            profDlg.ClientSize = new Size(1462, profDlg.ClientSize.Height);
                            ThemePalette.EnsureFormFitsContent(profDlg, workingAreaOverride: new Rectangle(0, 0, 1585, 1000));
                            ThemePalette.EnsureFormFitsContent(profDlg, workingAreaOverride: wa);
                            var profIssues = ThemePalette.InspectLayoutOverflow(profDlg);
                            Assert.True(
                                profIssues.Count == 0,
                                $"SystemProfileManager(AMD) overflow [{lang}] adminBadges={showAdminBadges} at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                                + string.Join("\n", profIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }
                    }
                    finally
                    {
                        AdminBadgePainter.ShouldShowOverrideForTest = prevAdminBadgeOverride;
                    }
                }
            });
        });
    }

    [Fact]
    public void DeckAndPowerBatteryCards_UnifiedRangesAndOnceButton_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt, float DpiScale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f, 1.00f),
                (new Rectangle(0, 0, 1600, 900), 11.25f, 1.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f, 1.50f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f, 1.67f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f, 1.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f, 2.00f),
                // Имитация зажатого виртуального экрана 1024x768 (как на headless-агенте CI) при крупном шрифте 18pt
                (new Rectangle(0, 0, 1044, 760), 18.0f, 2.00f)
            };

            static IEnumerable<Button> CollectButtons(Control root)
            {
                foreach (Control c in root.Controls)
                {
                    if (c is Button b)
                        yield return b;
                    foreach (Button child in CollectButtons(c))
                        yield return child;
                }
            }

            ForAllLanguages(lang =>
            {
                Assert.Equal(L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"), BatteryProtectionMenu.ModeName(BatteryProtectionMode.Travel));
                Assert.Equal(L.T("Выкл (100%)", "Off (100%)", "关闭 (100%)"), BatteryProtectionMenu.ModeName(BatteryProtectionMode.Disabled));

                string[] expectedButtons =
                [
                    L.T("Дом (40–70%)", "Home (40–70%)", "居家 (40–70%)"),
                    L.T("Офис (70–90%)", "Office (70–90%)", "办公 (70–90%)"),
                    L.T("Дорога (95–100%)", "Travel (95–100%)", "差旅 (95–100%)"),
                    L.T("Выкл (100%)", "Off (100%)", "关闭 (100%)"),
                    L.T("До 100% один раз", "100% once", "单次 100%")
                ];

                foreach (var (wa, fontSize, scale) in configs)
                {
                    var baseSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Bottom);
                    var hostSize = new Size(
                        Math.Min(wa.Width - (int)Math.Round(16 * scale), (int)Math.Round(baseSize.Width * scale)),
                        Math.Min(wa.Height - (int)Math.Round(16 * scale), (int)Math.Round(baseSize.Height * scale)));

                    using var font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                    using var form = TrayCommandPopup.CreateBatteryCardsForLayoutTest(font, hostSize);
                    _ = form.Handle;
                    form.PerformLayout();

                    var issues = ThemePalette.InspectLayoutOverflow(form);
                    Assert.True(
                        issues.Count == 0,
                        $"Deck/Power BatteryCards overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                        + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                    var buttons = CollectButtons(form).Select(b => b.Text).ToList();
                    foreach (string expected in expectedButtons)
                    {
                        Assert.Equal(2, buttons.Count(t => t == expected));
                    }
                    Assert.DoesNotContain(buttons, t => t.Contains("95%", StringComparison.Ordinal) && !t.Contains("95–100%", StringComparison.Ordinal));
                }
            });
        });
    }

    [Fact]
    public void AdminShortcutDialog_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f),
                (new Rectangle(0, 0, 1600, 900), 11.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f)
            };

            ForAllLanguages(lang =>
            {
                foreach (var (wa, fontSize) in configs)
                {
                    using var dlg = AdminShortcutService.BuildCreateShortcutFormForTest();
                    dlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                    _ = dlg.Handle;
                    ThemePalette.EnsureFormFitsContent(dlg, workingAreaOverride: wa);

                    var issues = ThemePalette.InspectLayoutOverflow(dlg);
                    Assert.True(
                        issues.Count == 0,
                        $"AdminShortcut overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                        + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                }
            });
        });
    }

    [Fact]
    public void ExtendedOcConfirm_AndFnTriggersEditor_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f),
                (new Rectangle(0, 0, 1600, 900), 11.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f)
            };

            static IEnumerable<Button> CollectButtons(Control root)
            {
                foreach (Control c in root.Controls)
                {
                    if (c is Button b)
                        yield return b;
                    foreach (Button child in CollectButtons(c))
                        yield return child;
                }
            }

            ForAllLanguages(lang =>
            {
                var langConfigs = lang == AppLanguage.Russian
                    ? new[] { configs[0], configs[3], configs[5] }
                    : new[] { configs[0], configs[5] };
                foreach (var (wa, fontSize) in langConfigs)
                {
                    WithSimulatedDpiScale(fontSize / 9.0f, () =>
                    {
                    using (var confirmDlg = ExperimentalFeaturesForm.BuildExtendedOcConfirmFormForTest())
                    {
                        confirmDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = confirmDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(confirmDlg, workingAreaOverride: wa);

                        Assert.Null(confirmDlg.AcceptButton);
                        var disabledWaitBtns = CollectButtons(confirmDlg).Where(b => b.DialogResult == DialogResult.OK).ToList();
                        Assert.Single(disabledWaitBtns);
                        Assert.False(disabledWaitBtns[0].Enabled);

                        var issues = ThemePalette.InspectLayoutOverflow(confirmDlg);
                        Assert.True(
                            issues.Count == 0,
                            $"ExtendedOcConfirm overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var fnDlg = ExperimentalFnTriggers.BuildEditorFormForTest())
                    {
                        fnDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = fnDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(fnDlg, workingAreaOverride: wa);

                        var fnIssues = ThemePalette.InspectLayoutOverflow(fnDlg);
                        Assert.True(
                            fnIssues.Count == 0,
                            $"FnTriggersEditor overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", fnIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var hkDlg = CustomHotkeyManager.BuildHotkeysDialogForTest())
                    {
                        hkDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = hkDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(hkDlg, workingAreaOverride: wa);

                        var hkIssues = ThemePalette.InspectLayoutOverflow(hkDlg);
                        Assert.True(
                            hkIssues.Count == 0,
                            $"HotkeysDialog overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", hkIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var fnKeyDlg = GpuController.BuildFnKeyActionDialogForTest("F11"))
                    {
                        fnKeyDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = fnKeyDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(fnKeyDlg, workingAreaOverride: wa);

                        var fnKeyIssues = ThemePalette.InspectLayoutOverflow(fnKeyDlg);
                        Assert.True(
                            fnKeyIssues.Count == 0,
                            $"FnKeyActionDialog overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", fnKeyIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var apEditor = AppProfileService.BuildProfileEditorFormForTest())
                    {
                        apEditor.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = apEditor.Handle;
                        ThemePalette.EnsureFormFitsContent(apEditor, workingAreaOverride: wa);

                        var apEditorIssues = ThemePalette.InspectLayoutOverflow(apEditor);
                        Assert.True(
                            apEditorIssues.Count == 0,
                            $"AppProfileEditor overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", apEditorIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var apSvc = new AppProfileService(_ => { }, () => { }))
                    using (var apMgr = apSvc.BuildManagerFormForTest())
                    {
                        apMgr.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = apMgr.Handle;
                        ThemePalette.EnsureFormFitsContent(apMgr, workingAreaOverride: wa);

                        var apMgrIssues = ThemePalette.InspectLayoutOverflow(apMgr);
                        Assert.True(
                            apMgrIssues.Count == 0,
                            $"AppProfileManager overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", apMgrIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var camDlg = CameraSoftMuteSelfTest.BuildTestDialogForTest())
                    {
                        camDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = camDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(camDlg, workingAreaOverride: wa);

                        var camIssues = ThemePalette.InspectLayoutOverflow(camDlg);
                        Assert.True(
                            camIssues.Count == 0,
                            $"CameraSoftMuteTestDialog overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", camIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    using (var appDlg = AppearanceSettingsDialog.BuildDialogForTest())
                    {
                        appDlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        _ = appDlg.Handle;
                        ThemePalette.EnsureFormFitsContent(appDlg, workingAreaOverride: wa);

                        var appIssues = ThemePalette.InspectLayoutOverflow(appDlg);
                        Assert.True(
                            appIssues.Count == 0,
                            $"AppearanceSettingsDialog overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", appIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }

                    foreach (bool alsoSave in new[] { false, true })
                    {
                        using var barDlg = CircleToSearchService.CreateActionBarForLayoutTest(alsoSave);
                        _ = barDlg.Handle;
                        var barIssues = ThemePalette.InspectLayoutOverflow(barDlg);
                        Assert.True(
                            barIssues.Count == 0,
                            $"CircleToSearch action bar (alsoSave={alsoSave}) overflow [{lang}] at {wa.Width}x{wa.Height} ({fontSize}pt):\n"
                            + string.Join("\n", barIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    }
                    });
                }
            });
        });
    }

    [Fact]
    public void Checkpoint3Dialogs_BatteryCardAndWakeAudit_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float Scale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 1.00f),
                (new Rectangle(0, 0, 1600, 900), 1.25f),
                (new Rectangle(0, 0, 1920, 1040), 1.50f),
                (new Rectangle(0, 0, 2560, 1560), 1.67f),
                (new Rectangle(0, 0, 2560, 1560), 1.75f),
                (new Rectangle(0, 0, 3072, 1840), 2.00f)
            };

            ForAllLanguages(lang =>
            {
                foreach (var (wa, scale) in configs)
                {
                    WithSimulatedDpiScale(scale, () =>
                    {
                        using var fBat = BatteryCardDialog.BuildDialogForTest();
                        using var fWake = WakeAuditDialog.BuildDialogForTest();
                        using var fPowerHubCollapsed = HubDialogs.BuildPowerHubForTest(autoProcessListOverride: "", expandAutoProcessesOverride: false);
                        using var fPowerHubExpanded = HubDialogs.BuildPowerHubForTest(autoProcessListOverride: "qbittorrent.exe, 7z.exe, ffmpeg.exe", expandAutoProcessesOverride: true);
                        foreach (var (name, dlg) in new (string, Form)[]
                        {
                            ("BatteryCard", fBat),
                            ("WakeAudit", fWake),
                            ("PowerHubCollapsed", fPowerHubCollapsed),
                            ("PowerHubExpanded", fPowerHubExpanded)
                        })
                        {
                            dlg.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                            _ = dlg.Handle;
                            ThemePalette.EnsureFormFitsContent(dlg, workingAreaOverride: wa);
                            var issues = ThemePalette.InspectLayoutOverflow(dlg);
                            Assert.True(
                                issues.Count == 0,
                                $"{name} overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }
                    });
                }
            });
        });
    }

    [Fact]
    public void Checkpoint3BDialogs_CheckupWizardAndAutoBattery_NoClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float Scale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 1.00f),
                (new Rectangle(0, 0, 1600, 900), 1.25f),
                (new Rectangle(0, 0, 1920, 1040), 1.50f),
                (new Rectangle(0, 0, 2560, 1560), 1.67f),
                (new Rectangle(0, 0, 2560, 1560), 1.75f),
                (new Rectangle(0, 0, 3072, 1840), 2.00f)
            };

            ForAllLanguages(lang =>
            {
                foreach (var (wa, scale) in configs)
                {
                    WithSimulatedDpiScale(scale, () =>
                    {
                        var sampleProf = new SystemProfileService.SystemProfile
                        {
                            SlotIndex = 0,
                            Name = "Battery",
                            DgpuAction = ProfileDgpuAction.Disable,
                            RefreshRateHz = -1,
                            CpuTurboMode = GpuController.CpuTurboMode.Disabled,
                            IgpuMode = GpuController.IntegratedGpuPowerMode.MaxBattery
                        };
                        using var fAutoBatCollapsed = HubDialogs.BuildAutoBatterySaverDialogForTest(selectedSlotOverride: 0, profileOverride: sampleProf, expandAdvancedOverride: false);
                        using var fAutoBatExpanded = HubDialogs.BuildAutoBatterySaverDialogForTest(selectedSlotOverride: 0, profileOverride: sampleProf, expandAdvancedOverride: true);
                        foreach (var (autoName, fAutoBat) in new (string, Form)[]
                        {
                            ("AutoBatterySaverCollapsed", fAutoBatCollapsed),
                            ("AutoBatterySaverExpanded", fAutoBatExpanded)
                        })
                        {
                            fAutoBat.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                            _ = fAutoBat.Handle;
                            ThemePalette.EnsureFormFitsContent(fAutoBat, workingAreaOverride: wa);
                            var autoIssues = ThemePalette.InspectLayoutOverflow(fAutoBat);
                            Assert.True(
                                autoIssues.Count == 0,
                                $"{autoName} overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", autoIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }

                        using var fFan = FanNoiseDiagnosticsService.BuildDialogForTest();
                        fFan.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                        _ = fFan.Handle;
                        ThemePalette.EnsureFormFitsContent(fFan, workingAreaOverride: wa);
                        var fanIssues = ThemePalette.InspectLayoutOverflow(fFan);
                        Assert.True(
                            fanIssues.Count == 0,
                            $"FanNoiseDiagnostics overflow [{lang}] at {scale}x:\n"
                            + string.Join("\n", fanIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                        using var fPortExp = PortableExportService.BuildPortableExportDialogForTest();
                        fPortExp.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                        _ = fPortExp.Handle;
                        ThemePalette.EnsureFormFitsContent(fPortExp, workingAreaOverride: wa);
                        var portIssues = ThemePalette.InspectLayoutOverflow(fPortExp);
                        Assert.True(
                            portIssues.Count == 0,
                            $"PortableExportDialog overflow [{lang}] at {scale}x:\n"
                            + string.Join("\n", portIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                        int[] steps = (scale == 1.00f || scale == 2.00f) ? [0, 1, 2, 3, 4, 5] : [0, 1, 2, 4, 5];
                        foreach (int step in steps)
                        {
                            using var fWiz = LaptopCheckupWizardForm.BuildDialogForTest(step, seedStep5Results: true);
                            fWiz.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                            _ = fWiz.Handle;
                            ThemePalette.EnsureFormFitsContent(fWiz, workingAreaOverride: wa);
                            var wizIssues = ThemePalette.InspectLayoutOverflow(fWiz);
                            Assert.True(
                                wizIssues.Count == 0,
                                $"LaptopCheckupWizard(step={step}) overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", wizIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }

                        if (scale == 1.00f || scale == 2.00f)
                        {
                            using var fWizStep5Cool = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: true, thermalTab: ThermalTestModeTab.CoolingStability);
                            fWizStep5Cool.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                            _ = fWizStep5Cool.Handle;
                            ThemePalette.EnsureFormFitsContent(fWizStep5Cool, workingAreaOverride: wa);
                            var coolIssues = ThemePalette.InspectLayoutOverflow(fWizStep5Cool);
                            Assert.True(
                                coolIssues.Count == 0,
                                $"LaptopCheckupWizard(step=4,cooling) overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", coolIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            using var fWizStep5Idle = LaptopCheckupWizardForm.BuildDialogForTest(4, seedStep5Results: false);
                            fWizStep5Idle.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                            _ = fWizStep5Idle.Handle;
                            ThemePalette.EnsureFormFitsContent(fWizStep5Idle, workingAreaOverride: wa);
                            var idleIssues = ThemePalette.InspectLayoutOverflow(fWizStep5Idle);
                            Assert.True(
                                idleIssues.Count == 0,
                                $"LaptopCheckupWizard(step=4,idle) overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", idleIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }

                        using var fLb = LaptopCheckupWizardForm.BuildLeaderboardPreviewDialogForTest(hmacKeyOverride: "");
                        fLb.Font = new Font("Segoe UI", 9f * scale, FontStyle.Regular);
                        _ = fLb.Handle;
                        ThemePalette.EnsureFormFitsContent(fLb, workingAreaOverride: wa);
                        Assert.False(fLb.AutoScroll, $"LeaderboardPreviewDialog should fit without scrollbars [{lang}] at {scale}x");
                        Assert.True(fLb.ClientSize.Height >= 450, $"LeaderboardPreviewDialog collapsed height too small ({fLb.ClientSize.Height}px) [{lang}] at {scale}x");
                        var lbIssues = ThemePalette.InspectLayoutOverflow(fLb);
                        Assert.True(
                            lbIssues.Count == 0,
                            $"LeaderboardPreviewDialog overflow [{lang}] at {scale}x:\n"
                            + string.Join("\n", lbIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                    });
                }
            });
        });
    }

    [Fact]
    public void CpuAndIgpuBlock_WithActiveProfile_NoTextClippingAcrossAll6DpiScalesAndLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt, float Scale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f, 1.0f),
                (new Rectangle(0, 0, 1600, 900), 11.25f, 1.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f, 1.5f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f, 1.667f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f, 1.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f, 2.0f)
            };

            string tempDir = Path.Combine(Path.GetTempPath(), $"mt_cpu_ui_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            var prevDataDir = SystemProfileService.DataDirOverrideForTest;
            var prevBootFn = SystemProfileService.CurrentBootMinuteUtcOverrideForTest;
            var prevBackend = GpuController.PowerPlanBackendOverrideForTest;
            const long bootMinute = 300_000;

            try
            {
                SystemProfileService.DataDirOverrideForTest = tempDir;
                SystemProfileService.CurrentBootMinuteUtcOverrideForTest = () => bootMinute;

                ForAllLanguages(lang =>
                {
                    string profName = L.T("Максимум (Работа)", "Maximum (Work)", "高性能办公");
                    var baseline = new SystemProfileService.SessionBaseline
                    {
                        BootMinuteUtc = bootMinute,
                        RefreshRateHz = 0,
                        TurboMode = GpuController.CpuTurboMode.Enabled,
                        IgpuMode = GpuController.IntegratedGpuPowerMode.MaxPerformance,
                        ActiveSlot = 3
                    };
                    File.WriteAllText(
                        Path.Combine(tempDir, "session_profile_baseline.json"),
                        System.Text.Json.JsonSerializer.Serialize(baseline));
                    string profilesPath = Path.Combine(tempDir, "system_profiles.json");
                    if (File.Exists(profilesPath)) File.Delete(profilesPath);

                    using var profiles = new SystemProfileService(_ => { }, () => { });
                    Assert.Equal(3, profiles.ActiveSlot);
                    GpuController.SetSessionOverrides(GpuController.CpuTurboMode.GamingCap, 3600, GpuController.IntegratedGpuPowerMode.MaxPerformance);

                    var fakeHw = new HardwareProfile(
                        ModelName: "Synthetic Laptop",
                        BoardName: "Synthetic Board",
                        CpuName: "Synthetic CPU",
                        CpuVendor: CpuVendor.Intel,
                        IgpuVendor: IntegratedGpuVendor.Intel,
                        HasDiscreteNvidiaGpu: false,
                        IsHonorDevice: false,
                        HasHonorWmi: false,
                        HasGoodixTouchpad: false,
                        HasSpatialAudioApo: false,
                        HasMagneticCamera: false,
                        MinRefreshHz: 60,
                        MaxRefreshHz: 60,
                        Archetype: HonorArchetype.GenericWindowsLaptop);

                    foreach (var (wa, fontSize, scale) in configs)
                    {
                        WithSimulatedDpiScale(scale, () =>
                        {
                            var baseSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Bottom);
                            var screenWa = Screen.PrimaryScreen?.WorkingArea ?? wa;
                            int maxHostW = Math.Min(wa.Width - (int)Math.Round(16 * scale), Math.Max(420, screenWa.Width - 24));
                            int maxHostH = Math.Min(wa.Height - (int)Math.Round(16 * scale), Math.Max(360, screenWa.Height - 24));
                            var hostSize = new Size(
                                Math.Min(maxHostW, (int)Math.Round(baseSize.Width * scale)),
                                Math.Min(maxHostH, (int)Math.Round(baseSize.Height * scale)));

                            using var font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                            using var deckCardForm = TrayCommandPopup.CreateCpuIgpuCardForLayoutTest(
                                font,
                                hostSize,
                                IntegratedGpuVendor.Intel,
                                profName,
                                cpuMaxFreqMhz: 3600);
                            _ = deckCardForm.Handle;
                            deckCardForm.PerformLayout();

                            var cardIssues = ThemePalette.InspectLayoutOverflow(deckCardForm);
                            Assert.True(
                                cardIssues.Count == 0,
                                $"Deck CPU/iGPU card overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", cardIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            var deckNote = FindLabelByName(deckCardForm, "lblProfileOverrideNote");
                            Assert.NotNull(deckNote);
                            Assert.True(ThemePalette.IsSelfVisible(deckNote!), $"Deck CPU/iGPU [{lang}] {scale}x: note label should be visible");
                            AssertNoteNotVerticallyClipped(deckNote!, $"Deck CPU/iGPU [{lang}] {scale}x");

                            using var perfHub = HubDialogs.BuildPerformanceHubForTest(profiles, fakeHw);
                            perfHub.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                            _ = perfHub.Handle;
                            ThemePalette.EnsureFormFitsContent(perfHub, workingAreaOverride: wa);

                            var hubIssues = ThemePalette.InspectLayoutOverflow(perfHub);
                            Assert.True(
                                hubIssues.Count == 0,
                                $"PerformanceHub overflow [{lang}] at {scale}x:\n"
                                + string.Join("\n", hubIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                            var hubNote = FindLabelByName(perfHub, "lblPerfHubProfileOverrideNote");
                            Assert.NotNull(hubNote);
                            Assert.True(ThemePalette.IsSelfVisible(hubNote!), $"PerformanceHub CPU/iGPU [{lang}] {scale}x: note label should be visible");
                            AssertNoteNotVerticallyClipped(hubNote!, $"PerformanceHub CPU/iGPU [{lang}] {scale}x");
                        });
                    }
                });
            }
            finally
            {
                GpuController.ClearSessionOverrides();
                GpuController.PowerPlanBackendOverrideForTest = prevBackend;
                SystemProfileService.DataDirOverrideForTest = prevDataDir;
                SystemProfileService.CurrentBootMinuteUtcOverrideForTest = prevBootFn;
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        });
    }

    private static Label? FindLabelByName(Control root, string name)
    {
        foreach (Control c in root.Controls)
        {
            if (c is Label lbl && lbl.Name == name)
                return lbl;
            if (c.HasChildren && FindLabelByName(c, name) is { } found)
                return found;
        }
        return null;
    }

    private static void AssertNoteNotVerticallyClipped(Label label, string context)
    {
        Assert.True(label.Width > 0, $"{context}: note label width must be > 0");
        var measured = TextRenderer.MeasureText(
            label.Text,
            label.Font ?? ThemePalette.SmallFont,
            new Size(label.Width, int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        Assert.True(
            label.Height >= measured.Height,
            $"{context}: note label clipped vertically (height {label.Height} < measured {measured.Height}, width {label.Width}, text='{label.Text}')");
    }

    [Fact]
    public void PeripheralLists_HoverCardAndControlDeck_NoOverflowOrOverlapWithEightDevicesAcross6DpiAnd3Languages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt, float Scale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f, 1.0f),
                (new Rectangle(0, 0, 1600, 900), 11.25f, 1.25f),
                (new Rectangle(0, 0, 1920, 1040), 13.5f, 1.5f),
                (new Rectangle(0, 0, 2560, 1560), 15.0f, 1.667f),
                (new Rectangle(0, 0, 2560, 1560), 15.75f, 1.75f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f, 2.0f)
            };

            var eightDevices = new BluetoothBatteryDevice[]
            {
                new("hidpp:046D:C548:s1", "MX Master 3S", 84, BluetoothDeviceKind.Mouse, Brand: PeripheralBrand.Logitech),
                new("hidbat:1532:0084", "Razer Viper V3", 14, BluetoothDeviceKind.Mouse, Brand: PeripheralBrand.Razer),
                new("BTHENUM\\DEV_1", "AirPods Pro 2", 62, BluetoothDeviceKind.Headphones, Brand: PeripheralBrand.Apple),
                new("BTHENUM\\DEV_2", "Sony WH-1000XM5", 19, BluetoothDeviceKind.Headphones, Brand: PeripheralBrand.Sony),
                new("BTHENUM\\DEV_3", "Galaxy Buds3 Pro", 91, BluetoothDeviceKind.Headphones, IsCharging: true, Brand: PeripheralBrand.Samsung),
                new("hidbat:0951:16D5", "HyperX Cloud III", 37, BluetoothDeviceKind.Headphones, Brand: PeripheralBrand.HyperX),
                new("xinput:0", "Xbox Controller", 9, BluetoothDeviceKind.Gamepad, Transport: WirelessDeviceTransport.XInput, Brand: PeripheralBrand.Microsoft),
                new("BTHLE\\DEV_8", "Keychron K3", 55, BluetoothDeviceKind.Keyboard, Brand: PeripheralBrand.Unknown)
            };

            ForAllLanguages(lang =>
            {
                foreach (var (wa, fontSize, scale) in configs)
                {
                    WithSimulatedDpiScale(scale, () =>
                    {
                        using var hoverCard = TrayHoverCardPopup.CreateForLayoutTest(
                            withActiveTimers: true,
                            bluetoothDevicesOverride: eightDevices);
                        _ = hoverCard.Handle;
                        ThemePalette.EnsureFormFitsContent(hoverCard, workingAreaOverride: wa);

                        var hoverIssues = ThemePalette.InspectLayoutOverflow(hoverCard);
                        Assert.True(
                            hoverIssues.Count == 0,
                            $"TrayHoverCardPopup(8 devs) overflow [{lang}] at {scale}x:\n"
                            + string.Join("\n", hoverIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        Assert.True(hoverCard.LastHiddenPeripheralCountForTest > 0, $"[{lang}] {scale}x: expected +N overflow for 8 devices");
                        Assert.True(hoverCard.LastRenderedPeripheralCountForTest is >= 1 and <= 6);
                        Assert.True(hoverCard.Width <= wa.Width, $"[{lang}] {scale}x: hoverCard width {hoverCard.Width} exceeded work area {wa.Width}");

                        var baseSize = TrayCommandPopup.GetBaseClientSize(PopupTabPosition.Bottom);
                        var screenWa = Screen.PrimaryScreen?.WorkingArea ?? wa;
                        int maxHostW = Math.Min(wa.Width - (int)Math.Round(16 * scale), Math.Max(420, screenWa.Width - 24));
                        int maxHostH = Math.Min(wa.Height - (int)Math.Round(16 * scale), Math.Max(360, screenWa.Height - 24));
                        var hostSize = new Size(
                            Math.Min(maxHostW, (int)Math.Round(baseSize.Width * scale)),
                            Math.Min(maxHostH, (int)Math.Round(baseSize.Height * scale)));

                        using var font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                        using var deckForm = TrayCommandPopup.CreatePeripheralListCardForLayoutTest(font, hostSize, eightDevices);
                        _ = deckForm.Handle;
                        deckForm.PerformLayout();

                        var deckIssues = ThemePalette.InspectLayoutOverflow(deckForm);
                        Assert.True(
                            deckIssues.Count == 0,
                            $"TrayCommandPopup peripheral card (8 devs) overflow [{lang}] at {scale}x:\n"
                            + string.Join("\n", deckIssues.Select(i => $"  {i.ControlPath}: {i.Reason}")));

                        var audioCard = FindControlByName(deckForm, "cardAudioPeripherals");
                        var siblingCard = FindControlByName(deckForm, "cardTouchpadSibling");
                        var listCtrl = FindControlByName(deckForm, "pnlPeripheralDevicesList");
                        Assert.NotNull(audioCard);
                        Assert.NotNull(siblingCard);
                        Assert.NotNull(listCtrl);
                        Assert.True(listCtrl!.Height >= (int)Math.Ceiling(22f * scale) * 2, $"[{lang}] {scale}x: expected multi-row height for 8 devices, got {listCtrl.Height}");
                        Assert.True(audioCard!.Bottom <= siblingCard!.Top + 1, $"[{lang}] {scale}x: peripheral card bottom {audioCard.Bottom} overlaps sibling top {siblingCard.Top}");
                    });
                }
            });
        });
    }

    private static Control? FindControlByName(Control root, string name)
    {
        foreach (Control c in root.Controls)
        {
            if (c.Name == name)
                return c;
            if (c.HasChildren && FindControlByName(c, name) is { } found)
                return found;
        }
        return null;
    }

    [Fact]
    public void HotkeyPickerDialogs_NoClippingAt96DpiAnd200DpiAcrossAllLanguages()
    {
        RunOnSta(() =>
        {
            var configs = new (Rectangle WorkArea, float FontSizePt, float Scale)[]
            {
                (new Rectangle(0, 0, 1366, 728), 9.0f, 1.0f),
                (new Rectangle(0, 0, 3840, 2100), 18.0f, 2.0f)
            };

            ForAllLanguages(lang =>
            {
                foreach (var (wa, fontSize, scale) in configs)
                {
                    WithSimulatedDpiScale(scale, () =>
                    {
                        using var clipSvc = new ClipboardHistoryService(IntPtr.Zero);
                        using var circleSvc = new CircleToSearchService(IntPtr.Zero);
                        using var layoutSvc = new TextLayoutSwitchService(IntPtr.Zero);

                        using var fClip = clipSvc.BuildHotkeyPickerFormForTest();
                        using var fCircle = circleSvc.BuildHotkeyPickerFormForTest();
                        using var fLayout = layoutSvc.BuildHotkeyPickerFormForTest(isCaseAction: false);
                        using var fCase = layoutSvc.BuildHotkeyPickerFormForTest(isCaseAction: true);

                        foreach (var (name, dlg) in new (string, Form)[]
                        {
                            ("ClipboardPicker", fClip),
                            ("CircleSearchPicker", fCircle),
                            ("TextLayoutPicker", fLayout),
                            ("TextCasePicker", fCase)
                        })
                        {
                            dlg.Font = new Font("Segoe UI", fontSize, FontStyle.Regular);
                            _ = dlg.Handle;
                            ThemePalette.EnsureFormFitsContent(dlg, workingAreaOverride: wa);
                            var issues = ThemePalette.InspectLayoutOverflow(dlg);
                            Assert.True(
                                issues.Count == 0,
                                $"{name} overflow [{lang}] at {scale}x ({fontSize}pt):\n"
                                + string.Join("\n", issues.Select(i => $"  {i.ControlPath}: {i.Reason}")));
                        }
                    });
                }
            });
        });
    }
}
