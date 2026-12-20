using System.Drawing;
using System.Management;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Пассивная экспресс-диагностика узлов ноутбука (АКБ, SMART накопителей, ошибки PnP-устройств,
/// термодатчики CPU/Батареи/RAM DDRS и ШИМ вентиляторов) — без пробуждения спящей dGPU.
/// </summary>
internal static class HardwareHealthCheckService
{
    internal sealed record DiskStatus(string Model, string StatusText, bool Warning, string? Details = null);
    internal sealed record DeviceErrorItem(string Name, int ErrorCode);

    internal sealed record HealthCheckReport(
        int? BatteryHealthPercent,
        int? BatteryCycles,
        int? BatteryTempC,
        DateTime? LastCalibrationUtc,
        int? CpuTempC,
        int? RamTempC,
        int? Fan1Rpm,
        int? Fan2Rpm,
        int? FanPwmPercent,
        GpuController.DgpuPowerState DgpuState,
        IReadOnlyList<DiskStatus> Disks,
        IReadOnlyList<DeviceErrorItem> DeviceErrors);

    internal static HealthCheckReport CaptureReport()
    {
        var bat = ExtendedTools.BatteryHealthReader.Read();
        var hasSnap = HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var snap);

        var disks = new List<DiskStatus>();
        try
        {
            var predictFailByInstance = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var scope = new ManagementScope(@"\\.\root\wmi");
                scope.Connect();
                using var s = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName, PredictFailure FROM MSStorageDriver_FailurePredictStatus"));
                foreach (ManagementBaseObject o in s.Get())
                {
                    using (o)
                    {
                        string inst = o["InstanceName"]?.ToString() ?? "";
                        bool fail = Convert.ToBoolean(o["PredictFailure"] ?? false);
                        if (!string.IsNullOrWhiteSpace(inst))
                            predictFailByInstance[inst] = fail;
                    }
                }
            }
            catch { }

            var ssdHealth = SsdTelemetryService.ReadAllDrivesHealth();
            int driveIdx = 0;
            using var searcher = new ManagementObjectSearcher("SELECT Model, Status, PNPDeviceID, DeviceID FROM Win32_DiskDrive");
            foreach (ManagementBaseObject d in searcher.Get())
            {
                using (d)
                {
                    string model = d["Model"]?.ToString()?.Trim() ?? "Disk";
                    string wmiStatus = d["Status"]?.ToString()?.Trim() ?? "Unknown";
                    string pnp = d["PNPDeviceID"]?.ToString() ?? "";
                    string devId = d["DeviceID"]?.ToString() ?? "";
                    string key = devId.Contains("PhysicalDrive", StringComparison.OrdinalIgnoreCase)
                        ? devId[(devId.LastIndexOf('\\') + 1)..]
                        : $"PhysicalDrive{driveIdx}";
                    driveIdx++;

                    var health = ssdHealth.FirstOrDefault(x => string.Equals(x.DeviceKey, key, StringComparison.OrdinalIgnoreCase))
                                 ?? ssdHealth.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.DisplayName)
                                                                  && x.DisplayName.Equals(model, StringComparison.OrdinalIgnoreCase));

                    bool smartFail = predictFailByInstance.Any(kv => pnp.Length > 0 && kv.Key.Contains(pnp, StringComparison.OrdinalIgnoreCase) && kv.Value);
                    bool healthWarn = health is { TemperatureC: >= SsdTelemetryService.OverheatTempC }
                                      || health is { PercentageUsed: >= SsdTelemetryService.CriticalWearUsedPercent };
                    bool warn = smartFail || healthWarn || !string.Equals(wmiStatus, "OK", StringComparison.OrdinalIgnoreCase);

                    string baseText = smartFail
                        ? L.T($"ВНИМАНИЕ SMART: отказ вероятен ({wmiStatus})", $"SMART WARNING ({wmiStatus})", $"SMART 警告 ({wmiStatus})")
                        : wmiStatus;
                    string suffix = health is not null ? SsdTelemetryService.FormatHealthSuffix(health) : "";
                    string text = string.IsNullOrWhiteSpace(suffix) ? baseText : $"{baseText} ({suffix})";
                    disks.Add(new DiskStatus(model, text, warn, string.IsNullOrWhiteSpace(suffix) ? null : suffix));
                }
            }
        }
        catch { }

        var devErrors = new List<DeviceErrorItem>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name, ConfigManagerErrorCode FROM Win32_PnPEntity WHERE ConfigManagerErrorCode <> 0");
            foreach (ManagementBaseObject o in searcher.Get())
            {
                using (o)
                {
                    int code = Convert.ToInt32(o["ConfigManagerErrorCode"] ?? 0);
                    string name = o["Name"]?.ToString()?.Trim() ?? "Device";
                    if (code != 0)
                        devErrors.Add(new DeviceErrorItem(name, code));
                }
            }
        }
        catch { }

        if (HardwareCapabilities.Current.HasDiscreteNvidiaGpu
            && GpuController.TryGetDiscreteGpuProblemCode(out uint dgpuErr)
            && dgpuErr != 0
            && !devErrors.Any(d => d.ErrorCode == (int)dgpuErr && d.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)))
        {
            string gpuLabel = string.IsNullOrWhiteSpace(HardwareCapabilities.Current.DiscreteGpuName)
                ? "NVIDIA dGPU"
                : HardwareCapabilities.Current.DiscreteGpuName;
            devErrors.Add(new DeviceErrorItem(gpuLabel, (int)dgpuErr));
        }

        return new HealthCheckReport(
            BatteryHealthPercent: bat?.HealthPercent,
            BatteryCycles: bat?.Cycles,
            BatteryTempC: hasSnap ? snap.BatteryTemperature : null,
            LastCalibrationUtc: HardwareSettings.LastBatteryFullCalibrationUtc,
            CpuTempC: hasSnap ? snap.CpuTemperature : null,
            RamTempC: hasSnap ? snap.RamTemperature : null,
            Fan1Rpm: hasSnap ? snap.Fan1Rpm : null,
            Fan2Rpm: hasSnap ? snap.Fan2Rpm : null,
            FanPwmPercent: hasSnap ? snap.FanPwmDutyPercent : null,
            DgpuState: HardwareCapabilities.Current.HasDiscreteNvidiaGpu ? GpuController.GetDgpuPowerState() : GpuController.DgpuPowerState.NotPresent,
            Disks: disks,
            DeviceErrors: devErrors);
    }

    internal static string FormatDiskStatusLine(DiskStatus d)
    {
        if (d.Warning)
            return $"⚠ {d.StatusText}";
        string healthy = L.T("исправен (S.M.A.R.T. без ошибок)", "healthy (S.M.A.R.T. OK)", "正常 (S.M.A.R.T. 无异常)");
        return string.IsNullOrWhiteSpace(d.Details) ? healthy : $"{healthy} — {d.Details}";
    }

    internal static bool IsBenignDeviceWarning(DeviceErrorItem item)
        => (item.ErrorCode == 10 && item.Name.Contains("Firmware", StringComparison.OrdinalIgnoreCase))
           || (item.ErrorCode == 22 && !item.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));

    internal static string DescribePnpErrorCode(DeviceErrorItem item)
    {
        if (item.ErrorCode == 10 && item.Name.Contains("Firmware", StringComparison.OrdinalIgnoreCase))
        {
            return L.T(
                "код 10 — системный узел обновления BIOS/UEFI неактивен (обычно после обновлений Windows или подмены SMBIOS; на работу ноутбука не влияет)",
                "code 10 — UEFI firmware capsule node is inactive (common after Windows updates or SMBIOS spoof; harmless)",
                "代码 10 — UEFI 固件更新节点未启用（系统更新或 SMBIOS 伪装后常见，不影响使用）");
        }

        return item.ErrorCode switch
        {
            10 => L.T("код 10 — драйвер не смог запустить устройство (попробуйте переустановить драйвер)", "code 10 — driver failed to start the device (try reinstalling driver)", "代码 10 — 驱动未能启动设备（可尝试重装驱动）"),
            22 => L.T("код 22 — устройство отключено вручную в Диспетчере устройств", "code 22 — manually disabled in Device Manager", "代码 22 — 已在设备管理器中手动禁用"),
            28 => L.T("код 28 — не установлен драйвер устройства", "code 28 — device driver is not installed", "代码 28 — 未安装设备驱动程序"),
            31 => L.T("код 31 — Windows не удалось загрузить нужный драйвер", "code 31 — Windows could not load the required driver", "代码 31 — Windows 无法加载所需驱动程序"),
            43 => L.T("код 43 — сбой устройства или драйвера", "code 43 — device reported a hardware/driver error", "代码 43 — 设备或驱动程序报告故障"),
            45 => L.T("код 45 — устройство сейчас не подключено", "code 45 — device is currently disconnected", "代码 45 — 设备当前未连接"),
            _ => L.T($"код {item.ErrorCode} — проверьте устройство в Диспетчере устройств Windows", $"code {item.ErrorCode} — check Windows Device Manager", $"代码 {item.ErrorCode} — 请在设备管理器中查看")
        };
    }

    internal static string FormatReport(HealthCheckReport r)
    {
        var sb = new StringBuilder();
        string batStr;
        if (r.BatteryHealthPercent.HasValue)
        {
            int hp = r.BatteryHealthPercent.Value;
            int wear = Math.Max(0, 100 - hp);
            string verdict = hp >= 80
                ? L.T("хорошее состояние", "good condition", "健康度良好")
                : hp >= 65
                    ? L.T("умеренный износ", "moderate wear", "轻度损耗")
                    : L.T("заметный износ", "significant wear", "明显损耗");
            string cyclesPart = r.BatteryCycles.HasValue
                ? L.T($", {r.BatteryCycles} циклов", $", {r.BatteryCycles} cycles", $"，{r.BatteryCycles} 次循环")
                : "";
            batStr = L.T(
                $"{hp}% ёмкости (износ {wear}%{cyclesPart})",
                $"{hp}% capacity (wear {wear}%{cyclesPart})",
                $"{hp}% 容量（损耗 {wear}%{cyclesPart}）");
            if (r.BatteryTempC.HasValue)
                batStr += $" • {r.BatteryTempC.Value}°C";
            batStr += $" — {verdict}";
        }
        else
        {
            batStr = L.T("нет данных", "unavailable", "未知");
        }
        sb.AppendLine(L.T($"🔋 Батарея: {batStr}", $"🔋 Battery: {batStr}", $"🔋 电池：{batStr}"));

        var thermParts = new List<string>();
        if (r.CpuTempC.HasValue) thermParts.Add($"CPU {r.CpuTempC.Value}°C");
        if (r.RamTempC.HasValue) thermParts.Add($"RAM {r.RamTempC.Value}°C");
        if (r.Fan1Rpm.HasValue || r.Fan2Rpm.HasValue)
            thermParts.Add($"{r.Fan1Rpm?.ToString() ?? "?"}/{r.Fan2Rpm?.ToString() ?? "?"} RPM" + (r.FanPwmPercent.HasValue ? $" (PWM {r.FanPwmPercent.Value}%)" : ""));
        string thermSummary = thermParts.Count > 0
            ? string.Join(" • ", thermParts) + " — " + (r.CpuTempC is >= 80
                ? L.T("повышенный нагрев", "elevated temp", "温度偏高")
                : L.T("в норме", "normal", "正常"))
            : L.T("кэш пуст (откройте Пульт)", "cache empty", "暂无缓存");
        sb.AppendLine(L.T("🌡 Термодатчики и кулеры: ", "🌡 Thermals & Fans: ", "🌡 温度与风扇：") + thermSummary);

        if (r.Disks.Count == 0)
        {
            sb.AppendLine(L.T("💾 Накопители: нет данных", "💾 Storage: unavailable", "💾 硬盘：未知"));
        }
        else
        {
            foreach (var d in r.Disks)
            {
                string statusText = FormatDiskStatusLine(d);
                sb.AppendLine(L.T($"💾 Диск: {d.Model} — {statusText}", $"💾 Disk: {d.Model} — {statusText}", $"💾 硬盘：{d.Model} — {statusText}"));
            }
        }

        var criticalErrors = r.DeviceErrors.Where(e => !IsBenignDeviceWarning(e)).ToList();
        var benignErrors = r.DeviceErrors.Where(IsBenignDeviceWarning).ToList();

        if (r.DeviceErrors.Count == 0)
        {
            sb.AppendLine(L.T("✓ Диспетчер устройств: все драйверы работают без ошибок", "✓ Device Manager: all drivers report no errors", "✓ 设备管理器：所有驱动均无错误"));
        }
        else if (criticalErrors.Count == 0)
        {
            sb.AppendLine(L.T("ℹ Диспетчер устройств: критических сбоев нет", "ℹ Device Manager: no critical errors", "ℹ 设备管理器：无严重错误"));
            foreach (var e in benignErrors.Take(4))
                sb.AppendLine($"  • {e.Name} — {DescribePnpErrorCode(e)}");
        }
        else
        {
            sb.AppendLine(L.T($"⚠ Проблемы в Диспетчере устройств ({criticalErrors.Count}):", $"⚠ Device Manager issues ({criticalErrors.Count}):", $"⚠ 设备管理器问题 ({criticalErrors.Count})："));
            foreach (var e in criticalErrors.Take(4))
                sb.AppendLine($"  • {e.Name} — {DescribePnpErrorCode(e)}");
            foreach (var e in benignErrors.Take(2))
                sb.AppendLine($"  • {e.Name} — {DescribePnpErrorCode(e)}");
        }

        return sb.ToString().TrimEnd();
    }

    internal static Form BuildDialogForTest() => BuildFormCore(null);

    internal static void ShowDialog(IWin32Window? owner, Action<string> notify)
    {
        IWin32Window? safeOwner = ThemePalette.ResolveSafeOwner(owner);
        using var form = BuildFormCore(notify);
        if (safeOwner is Form ownerForm && !ownerForm.IsDisposed && !ownerForm.Disposing)
        {
            form.TopMost = ownerForm.TopMost;
            form.StartPosition = FormStartPosition.CenterParent;
        }
        form.Shown += (_, _) =>
        {
            form.Activate();
            form.BringToFront();
        };
        _ = ThemePalette.ShowDialogSafe(form, safeOwner);
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form BuildFormCore(Action<string>? notify)
    {
        var report = CaptureReport();
        string formatted = FormatReport(report);

        var form = new Form
        {
            Text = L.T("Экспресс-диагностика узлов ноутбука", "Hardware Quick Health Check", "笔记本硬件快速体检"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            AutoScaleMode = AutoScaleMode.Dpi
        };
        form.Padding = ThemePalette.ScalePadding(form, 14, 12, 14, 12);

        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        bool hasWarnings = report.Disks.Any(d => d.Warning)
            || report.DeviceErrors.Any(e => !IsBenignDeviceWarning(e))
            || report.BatteryHealthPercent is < 65;
        bool hasBenignNotes = !hasWarnings && report.DeviceErrors.Count > 0;

        var lblBadge = new Label
        {
            Text = hasWarnings
                ? L.T("⚠ Обнаружены предупреждения — проверьте пункты ниже", "⚠ Warnings detected — review details below", "⚠ 发现警告项 — 请查看下方详情")
                : hasBenignNotes
                    ? L.T("✓ Критических проблем нет (есть незначительная заметка ниже)", "✓ No critical issues (minor informational note below)", "✓ 无严重问题（下方有一条常规提示）")
                    : L.T("✓ Все ключевые узлы (батарея, диски, драйверы) в норме", "✓ Core hardware (battery, disks, PnP drivers) looks healthy", "✓ 核心硬件（电池、硬盘、PnP 驱动）状态正常"),
            Font = ThemePalette.BoldFont,
            Tag = hasWarnings ? "warning" : "accent",
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 560), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        root.Controls.Add(lblBadge, 0, 0);

        var card = new Panel
        {
            Tag = "card",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 12, 10, 12, 10),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };
        var lblBody = new Label
        {
            Text = formatted,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 560), 0)
        };
        card.Controls.Add(lblBody);
        root.Controls.Add(card, 0, 1);

        var footer = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, WrapContents = true, AutoSize = true, Dock = DockStyle.Fill };
        var btnClose = new Button { Text = L.T("Закрыть", "Close", "关闭"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), DialogResult = DialogResult.Cancel };
        var btnCopy = new Button { Text = L.T("Скопировать отчёт", "Copy report", "复制报告"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 6, 0, 0, 0) };
        btnCopy.Click += (_, _) =>
        {
            Clipboard.SetText(formatted);
            notify?.Invoke(L.T("Отчёт диагностики скопирован в буфер.", "Health check report copied.", "硬件体检报告已复制。"));
        };
        footer.Controls.AddRange([btnClose, btnCopy]);
        root.Controls.Add(footer, 0, 2);

        form.Controls.Add(root);
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) =>
        {
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        form.DpiChanged += (_, _) =>
        {
            ThemePalette.Apply(form);
            ThemePalette.EnsureFormFitsContent(form);
            ThemePalette.ClampFormToWorkingArea(form);
        };
        return form;
    }
}
