using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Drawing;
using System.Management;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Linq;

namespace MagicTray;

internal enum FanFindingSeverity
{
    Ok = 0,
    Warning = 1,
    Critical = 2
}

/// <summary>
/// Универсальный «Анализатор шума вентиляторов» для любых ноутбуков на Windows:
/// выявляет скрытую фоновую нагрузку CPU, проснувшуюся dGPU, нагрев от быстрой зарядки,
/// агрессивную схему питания Windows / Turbo Boost при подключении AC, а также
/// отслеживает момент всплеска на протяжении 30 секунд.
/// </summary>
internal static class FanNoiseDiagnosticsService
{
    internal readonly record struct CpuConsumer(
        string ProcessName,
        int Pid,
        double CpuPercent,
        string KnownRole);

    internal readonly record struct FanNoiseFinding(
        FanFindingSeverity Severity,
        string Title,
        string Details,
        string? SuggestedActionId);

    internal sealed record DiagnosticFixOption(
        string Id,
        string Title,
        string Description,
        bool DefaultChecked,
        bool RequiresAdmin,
        string? TargetServiceName = null);

    internal sealed record FanDiagnosticSnapshot(
        bool OnAc,
        int BatteryPercent,
        double? BatteryWatts,
        double TotalCpuPercent,
        IReadOnlyList<CpuConsumer> TopCpuProcesses,
        Guid? ActivePowerSchemeGuid,
        string ActivePowerSchemeName,
        bool IsHighPerfPowerScheme,
        GpuController.CpuTurboMode TurboBoostMode,
        bool HasDiscreteNvidiaGpu,
        bool DgpuEnabled,
        bool DgpuSleeping,
        IReadOnlyList<string> ActiveDgpuProcesses,
        bool HasHonorWmi,
        string BiosModeLabel,
        bool IsHighPowerBiosMode,
        bool ChargeTurboActive,
        int? Fan1Rpm,
        int? Fan2Rpm,
        int? CpuTempC,
        int? BoardTempC,
        int? AcpiTempC,
        DateTime CapturedAt,
        bool DgpuWakePingPong = false,
        IReadOnlyList<string>? SuspectedDgpuPollers = null,
        IReadOnlyList<string>? RunningIdleServices = null,
        bool TransparencyEnabled = false,
        bool GameDvrCaptureEnabled = false,
        GpuController.IntegratedGpuPowerMode IgpuPowerMode = GpuController.IntegratedGpuPowerMode.Balanced,
        int CurrentRefreshRateHz = 0,
        int? MinProcessorStatePercent = null,
        int? PcieAspmMode = null,
        bool SensorsNeedAdmin = false);

    internal static IReadOnlyList<string> FindKnownDgpuPollingProcesses(IEnumerable<string> processNames)
    {
        if (processNames is null)
            return [];

        var detected = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in processNames)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            string n = raw.Trim();
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                n = n[..^4];

            string? label = n.ToLowerInvariant() switch
            {
                "presentmonservice" => L.T(
                    "PresentMonService (Intel PresentMon — опрос NVML/NVAPI)",
                    "PresentMonService (Intel PresentMon — NVML/NVAPI polling)",
                    "PresentMonService（Intel PresentMon 轮询 NVML/NVAPI）"),
                "intelgraphicssoftware.service" or "intelgraphicssoftware.service.graphics" => L.T(
                    "IntelGraphicsSoftware (служба графики Intel)",
                    "IntelGraphicsSoftware (Intel graphics service)",
                    "IntelGraphicsSoftware（Intel 显卡后台服务）"),
                "nvcontainer" => L.T(
                    "nvcontainer (NVIDIA App / фоновый контейнер)",
                    "nvcontainer (NVIDIA App / background container)",
                    "nvcontainer（NVIDIA App 后台容器）"),
                "nvidia overlay" or "nvsphelper64" => "NVIDIA Overlay",
                "msiafterburner" or "rtss" => "MSI Afterburner / RTSS",
                "hwinfo64" or "hwinfo32" => "HWiNFO",
                "gpu-z" => "GPU-Z",
                "openhardwaremonitor" or "librehardwaremonitor" => "Hardware Monitor",
                "livewallpaperwindowsservice" or "wallpaper32" or "wallpaper64" => "Live Wallpaper / Wallpaper Engine",
                _ => null
            };

            if (label is not null && seen.Add(label))
                detected.Add(label);
        }
        return detected;
    }

    internal static string DescribeKnownProcess(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return "";

        string n = processName.Trim();
        if (n.Equals("MsMpEng", StringComparison.OrdinalIgnoreCase)
            || n.Equals("MpDefenderCoreService", StringComparison.OrdinalIgnoreCase))
            return L.T("Антивирус Windows Defender (фоновая проверка)", "Windows Defender Antivirus (background scan)", "Windows Defender 杀毒后台扫描");

        if (n.Equals("TiWorker", StringComparison.OrdinalIgnoreCase)
            || n.Equals("TrustedInstaller", StringComparison.OrdinalIgnoreCase)
            || n.Equals("UsoClient", StringComparison.OrdinalIgnoreCase)
            || n.Equals("MoUsoCoreWorker", StringComparison.OrdinalIgnoreCase))
            return L.T("Установка обновлений Windows Update", "Windows Update installation", "Windows 更新后台安装");

        if (n.Equals("SearchIndexer", StringComparison.OrdinalIgnoreCase)
            || n.Equals("SearchProtocolHost", StringComparison.OrdinalIgnoreCase))
            return L.T("Индексация поиска Windows", "Windows Search indexing", "Windows 搜索索引");

        if (n.Equals("WmiPrvSE", StringComparison.OrdinalIgnoreCase))
            return L.T("Системный опрос WMI", "Windows WMI provider host", "Windows WMI 系统查询");

        if (n.Equals("CompatTelRunner", StringComparison.OrdinalIgnoreCase))
            return L.T("Телеметрия и совместимость Windows", "Windows Compatibility Telemetry", "Windows 遥测与兼容性检查");

        if (n.Equals("OneDrive", StringComparison.OrdinalIgnoreCase)
            || n.Equals("Dropbox", StringComparison.OrdinalIgnoreCase)
            || n.Equals("YandexDisk", StringComparison.OrdinalIgnoreCase))
            return L.T("Облачная синхронизация файлов", "Cloud storage sync", "云盘后台同步");

        if (n.Equals("chrome", StringComparison.OrdinalIgnoreCase)
            || n.Equals("msedge", StringComparison.OrdinalIgnoreCase)
            || n.Equals("firefox", StringComparison.OrdinalIgnoreCase)
            || n.Equals("opera", StringComparison.OrdinalIgnoreCase)
            || n.Equals("browser", StringComparison.OrdinalIgnoreCase))
            return L.T("Браузер (тяжёлая вкладка / видео / WebGL)", "Web browser (heavy tab / video / WebGL)", "浏览器（高负载标签页/视频/WebGL）");

        if (n.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase)
            || n.Equals("EpicGamesLauncher", StringComparison.OrdinalIgnoreCase)
            || n.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)
            || n.Equals("EADesktop", StringComparison.OrdinalIgnoreCase))
            return L.T("Игровой лаунчер (загрузка или обновление)", "Game launcher (download or update)", "游戏平台（后台下载/更新）");

        if (n.Equals("nvcontainer", StringComparison.OrdinalIgnoreCase)
            || n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
            || n.Equals("obs64", StringComparison.OrdinalIgnoreCase))
            return L.T("Служба NVIDIA / запись экрана", "NVIDIA service / screen capture", "NVIDIA 服务 / 录屏");

        if (n.Equals("dwm", StringComparison.OrdinalIgnoreCase))
            return L.T("Диспетчер окон рабочего стола (композитор)", "Desktop Window Manager (compositor)", "桌面窗口管理器");

        if (n.Equals("svchost", StringComparison.OrdinalIgnoreCase))
            return L.T("Системная служба Windows (svchost)", "Windows service host (svchost)", "Windows 系统服务宿主");

        if (n.Equals("logioptionsplus_agent", StringComparison.OrdinalIgnoreCase))
            return L.T("Фоновый агент Logitech Options+", "Logitech Options+ background agent", "Logitech Options+ 后台服务");

        if (n.Equals("PresentMonService", StringComparison.OrdinalIgnoreCase))
            return L.T("Телеметрия GPU (Intel PresentMon)", "GPU telemetry (Intel PresentMon)", "GPU 遥测 (Intel PresentMon)");

        if (n.Equals("IntelGraphicsSoftware.Service", StringComparison.OrdinalIgnoreCase)
            || n.Equals("IntelGraphicsSoftware.Service.Graphics", StringComparison.OrdinalIgnoreCase))
            return L.T("Фоновая служба Intel Graphics", "Intel Graphics background service", "Intel 显卡后台服务");

        if (n.Equals("esrv", StringComparison.OrdinalIgnoreCase))
            return L.T("Служба энергомониторинга Intel SUR", "Intel Energy Server (SUR)", "Intel 功耗遥测服务");

        if (n.Equals("SamsungSettingsHost", StringComparison.OrdinalIgnoreCase))
            return L.T("Фоновая служба Samsung Settings", "Samsung Settings background host", "Samsung Settings 后台服务");

        if (n.Equals("System", StringComparison.OrdinalIgnoreCase)
            || n.Equals("ntoskrnl", StringComparison.OrdinalIgnoreCase))
            return L.T("Ядро Windows / драйверы устройств", "Windows kernel / device drivers", "Windows 内核 / 硬件驱动");

        return "";
    }

    internal static (string Name, bool IsHighPerf) ClassifyPowerScheme(Guid? schemeGuid)
    {
        if (!schemeGuid.HasValue)
            return (L.T("Неизвестно", "Unknown", "未知"), false);

        string g = schemeGuid.Value.ToString("D").ToLowerInvariant();
        return g switch
        {
            "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => (L.T("Высокая производительность (Windows)", "High Performance (Windows)", "高性能电源计划 (Windows)"), true),
            "e9a42b02-d5df-448d-aa00-03f14749eb61" => (L.T("Максимальная производительность (Windows)", "Ultimate Performance (Windows)", "卓越性能计划 (Windows)"), true),
            "a1841308-3541-4fab-bc81-f71556f20b4a" => (L.T("Экономия энергии (Windows)", "Power Saver (Windows)", "节能模式 (Windows)"), false),
            "381b4222-f694-41f0-9685-ff5bb260df2e" => (L.T("Сбалансированная (Windows)", "Balanced (Windows)", "平衡模式 (Windows)"), false),
            _ => (L.T("Пользовательская / OEM схема", "Custom / OEM power plan", "自定义 / OEM 电源计划"), false)
        };
    }

    internal static string BuildSpikeMonitorFinalBanner(IReadOnlyList<string> caughtEvents)
    {
        if (caughtEvents is { Count: > 0 })
        {
            return L.T(
                $"✓ Мониторинг (30 с) завершён. Пойманы триггеры: {string.Join("; ", caughtEvents)}.",
                $"✓ 30s monitoring completed. Caught triggers: {string.Join("; ", caughtEvents)}.",
                $"✓ 30 秒监测已完成。捕获触发因素：{string.Join("；", caughtEvents)}。");
        }
        return L.T(
            "✓ Мониторинг (30 с) завершён — резких скачков за 30 с не зафиксировано.",
            "✓ 30s monitoring completed — no sharp spikes detected in 30s.",
            "✓ 30 秒监测已完成 — 未检测到明显突变。");
    }

    internal static IReadOnlyList<FanNoiseFinding> EvaluateFindings(FanDiagnosticSnapshot s)
    {
        var findings = new List<FanNoiseFinding>();

        // 1. Скрытая нагрузка процессора (CPU)
        var topProc = s.TopCpuProcesses.Count > 0 ? s.TopCpuProcesses[0] : default;
        if (s.TotalCpuPercent >= 10.0 || topProc.CpuPercent >= 4.0)
        {
            var sev = (s.TotalCpuPercent >= 18.0 || topProc.CpuPercent >= 10.0)
                ? FanFindingSeverity.Critical
                : FanFindingSeverity.Warning;
            string topList = string.Join(", ", s.TopCpuProcesses
                .Take(3)
                .Select(c => string.IsNullOrWhiteSpace(c.KnownRole)
                    ? $"{c.ProcessName} ({c.CpuPercent:0.0}%)"
                    : $"{c.ProcessName} ({c.CpuPercent:0.0}% — {c.KnownRole})"));

            findings.Add(new FanNoiseFinding(
                sev,
                L.T($"Скрытая нагрузка CPU: {s.TotalCpuPercent:0.0}%",
                    $"Hidden CPU load: {s.TotalCpuPercent:0.0}%",
                    $"存在后台 CPU 负载：{s.TotalCpuPercent:0.0}%"),
                L.T($"Главные потребители: {topList}. Даже в «простое» это держит высокие частоты и раскручивает вентиляторы.",
                    $"Top consumers: {topList}. Even at apparent idle, this keeps clocks high and spins fans.",
                    $"主要占用进程：{topList}。即使看起来处于空闲，也会拉高频率并引发风扇噪音。"),
                null));
        }

        // 2. Проснувшаяся дискретная видеокарта NVIDIA (dGPU)
        var schedProc = s.TopCpuProcesses.FirstOrDefault(c =>
            !string.IsNullOrEmpty(c.ProcessName)
            && c.ProcessName.Equals("svchost", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrEmpty(c.KnownRole)
            && c.KnownRole.Contains("Schedule", StringComparison.OrdinalIgnoreCase));
        bool hasSchedAnomaly = !string.IsNullOrEmpty(schedProc.ProcessName)
            && (schedProc.CpuPercent >= 1.0
                || (!string.IsNullOrEmpty(schedProc.KnownRole)
                    && schedProc.KnownRole.Contains("GovernedFeatureUsageProcessing", StringComparison.OrdinalIgnoreCase)));
        double unattributedCpu = s.TotalCpuPercent - s.TopCpuProcesses.Sum(c => c.CpuPercent);

        if (hasSchedAnomaly)
        {
            bool isGovernedTask = !string.IsNullOrEmpty(schedProc.KnownRole)
                && schedProc.KnownRole.Contains("GovernedFeatureUsageProcessing", StringComparison.OrdinalIgnoreCase);
            findings.Add(new FanNoiseFinding(
                isGovernedTask || schedProc.CpuPercent >= 2.0 ? FanFindingSeverity.Critical : FanFindingSeverity.Warning,
                isGovernedTask
                    ? L.T("Зациклена системная задача Windows (GovernedFeatureUsageProcessing)",
                          "Stuck Windows scheduled task loop (GovernedFeatureUsageProcessing)",
                          "Windows 计划任务异常循环 (GovernedFeatureUsageProcessing)")
                    : L.T($"Аномальная нагрузка в Планировщике заданий (svchost / Schedule: {schedProc.CpuPercent:0.0}%)",
                          $"Abnormal Task Scheduler load (svchost / Schedule: {schedProc.CpuPercent:0.0}%)",
                          $"计划任务服务异常高占用 (svchost / Schedule: {schedProc.CpuPercent:0.0}%)"),
                L.T("Служба Schedule непрерывно перезапускает фоновую задачу (часто — баг Windows 11 в \\Microsoft\\Windows\\Flighting\\FeatureConfig\\GovernedFeatureUsageProcessing с циклом taskhostw.exe), нагружая ядро и Defender. Отключите эту задачу в Планировщике заданий от имени администратора.",
                    "The Task Scheduler service (Schedule) is repeatedly spawning background tasks (commonly the Windows 11 \\Microsoft\\Windows\\Flighting\\FeatureConfig\\GovernedFeatureUsageProcessing taskhostw.exe loop bug), keeping CPU & Defender busy. Disable that task in Task Scheduler as Administrator.",
                    "Schedule 服务正在高频重复启动后台任务（常见为 Windows 11 \\Microsoft\\Windows\\Flighting\\FeatureConfig\\GovernedFeatureUsageProcessing 触发 taskhostw.exe 循环），导致 CPU 与 Defender 持续高占用。请以管理员身份在任务计划程序中禁用该任务。"),
                null));
        }
        else if (s.TotalCpuPercent >= 15.0 && unattributedCpu >= 12.0)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T($"Скрытая нагрузка от короткоживущих процессов (~{unattributedCpu:0.0}% CPU)",
                    $"Unattributed short-lived process CPU load (~{unattributedCpu:0.0}% CPU)",
                    $"存在短生命周期进程隐性负载（约 {unattributedCpu:0.0}% CPU）"),
                L.T("Общая загрузка CPU заметно выше суммы видимых процессов — обычно так проявляется частый перезапуск короткоживущих процессов (например, taskhostw.exe из Планировщика заданий) или активность драйверов ядра.",
                    "Total CPU usage is much higher than the sum of steady processes — typically caused by rapid short-lived process spawns (such as taskhostw.exe from Task Scheduler) or kernel driver interrupts.",
                    "总 CPU 占用明显高于常驻进程之和，通常由频繁启停的短生命周期进程（如计划任务触发的 taskhostw.exe）或内核驱动引起。"),
                null));
        }
        if (s.HasDiscreteNvidiaGpu && s.DgpuEnabled && (!s.DgpuSleeping || s.DgpuWakePingPong))
        {
            if (s.ActiveDgpuProcesses.Count > 0)
            {
                string apps = string.Join(", ", s.ActiveDgpuProcesses.Take(5));
                findings.Add(new FanNoiseFinding(
                    FanFindingSeverity.Critical,
                    L.T("Дискретная видеокарта NVIDIA разбужена процессом",
                        "Discrete NVIDIA GPU is awake due to running apps",
                        "NVIDIA 独立显卡被后台程序唤醒"),
                    L.T($"dGPU сейчас активна (удерживают: {apps}). Это даёт лишние 10–25 Вт тепла в общем контуре охлаждения CPU+GPU.",
                        $"dGPU is awake (held by: {apps}), adding 10–25 W of heat to the shared CPU+GPU cooling loop.",
                        $"独显正处于唤醒状态（占用程序：{apps}），会在共用散热模组中额外产生 10–25 瓦热量。"),
                    "quiet_profile"));
            }
            else if (s.DgpuWakePingPong || (s.SuspectedDgpuPollers is { Count: > 0 }))
            {
                string culprits = s.SuspectedDgpuPollers is { Count: > 0 } pollers
                    ? string.Join(", ", pollers.Take(4))
                    : L.T("фоновая телеметрия / оверлей", "background telemetry / overlay", "后台遥测/浮窗");
                findings.Add(new FanNoiseFinding(
                    s.DgpuWakePingPong ? FanFindingSeverity.Critical : FanFindingSeverity.Warning,
                    s.DgpuWakePingPong
                        ? L.T("dGPU постоянно просыпается в простое (цикл D0 ↔ D3)",
                              "dGPU keeps waking up at idle (D0 ↔ D3 loop)",
                              "独显空闲时反复被唤醒（D0 ↔ D3 循环）")
                        : L.T("dGPU не засыпает в простое (опрос фоновой службой)",
                              "dGPU stays awake at idle (background poller)",
                              "独显空闲无法休眠（后台轮询）"),
                    L.T($"Обнаружен фоновый опрос GPU ({culprits}): даже без игр карта подскакивает до P3 (~10–15 Вт в общие теплотрубки CPU+GPU). Отключите службу PresentMonSharedService / NVIDIA Overlay или выключайте dGPU в MagicTray вне игр.",
                        $"Background GPU poller detected ({culprits}): even with 0% load, RTX wakes to P3 (~10–15 W into shared CPU+GPU heatpipes). Disable PresentMonSharedService / NVIDIA Overlay or turn dGPU off in MagicTray when not gaming.",
                        $"检测到后台 GPU 轮询（{culprits}）：即使无游戏负载也会触发 RTX 唤醒至 P3（约 10–15 W 热量进入共用热管）。建议停用 PresentMonSharedService / NVIDIA Overlay，或在日常使用时通过 MagicTray 关闭独显。"),
                    "quiet_profile"));
            }
            else
            {
                findings.Add(new FanNoiseFinding(
                    FanFindingSeverity.Warning,
                    L.T("Дискретная видеокарта NVIDIA не спит (не в D3)",
                        "Discrete NVIDIA GPU is awake (not in D3 sleep)",
                        "NVIDIA 独立显卡未进入 D3 休眠"),
                    L.T("Внешний монитор, служба драйвера или мониторинг удерживают dGPU в активном состоянии и греют теплотрубки.",
                        "An external display, driver service, or hardware monitor keeps the dGPU awake and warming the heatpipes.",
                        "外接显示器、驱动服务或监控软件正在阻止独显休眠，导致热管持续升温。"),
                    "quiet_profile"));
            }
        }

        // 3. Тепловой всплеск от быстрой зарядки при подключении AC
        if (s.OnAc && ((s.BatteryWatts.HasValue && s.BatteryWatts.Value >= 28.0) || s.ChargeTurboActive))
        {
            double w = s.BatteryWatts ?? 0;
            bool extreme = w >= 45.0 || s.ChargeTurboActive;
            findings.Add(new FanNoiseFinding(
                extreme ? FanFindingSeverity.Critical : FanFindingSeverity.Warning,
                L.T(w > 0 ? $"Нагрев от быстрой зарядки (+{w:0.0} Вт)" : "Включена быстрая зарядка Charge Turbo",
                    w > 0 ? $"Fast charging heat (+{w:0.0} W)" : "Charge Turbo fast charging is active",
                    w > 0 ? $"快充发热 (+{w:0.0} 瓦)" : "Charge Turbo 极速充电已开启"),
                L.T("При подключении блока питания контроллер заряда и батарея выделяют много тепла — BIOS профилактически поднимает обороты кулеров, особенно до 70–80% заряда.",
                    "When plugged into AC, the charging controller and battery generate significant heat, causing BIOS to spin up fans until ~70–80% charge.",
                    "插电快充时电池与供电芯片发热明显，BIOS 会主动提高风扇转速，直到充至 70–80% 后回落。"),
                s.ChargeTurboActive ? "disable_charge_turbo" : null));
        }

        // 4. Агрессивная схема питания Windows / полный Turbo Boost на зарядке
        if (s.IsHighPerfPowerScheme)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Critical,
                L.T($"Агрессивная схема питания: {s.ActivePowerSchemeName}",
                    $"Aggressive Windows power plan: {s.ActivePowerSchemeName}",
                    $"激进的 Windows 电源计划：{s.ActivePowerSchemeName}"),
                L.T("Эта схема удерживает высокие частоты CPU даже при 2–5% нагрузки, из-за чего процессор постоянно скачет по температуре и шумит.",
                    "This plan keeps CPU clocks high even at 2–5% load, causing constant temperature spikes and fan noise.",
                    "该计划会在 2–5% 低负载下也维持高频，导致温度频繁蹿升并触发风扇高速转动。"),
                "limit_turbo"));
        }
        else if (s.OnAc && s.TurboBoostMode == GpuController.CpuTurboMode.Enabled)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T("На зарядке включён полный Turbo Boost CPU",
                    "Full CPU Turbo Boost is active on AC power",
                    "插电状态下已开启完整 CPU 睿频"),
                L.T("Классическая причина «втыкаешь зарядку — сразу гудят кулеры»: любой короткий фоновый скачок бустит CPU до 4.5+ ГГц, и температура мгновенно подскакивает.",
                    "Classic \"plug in charger → fans roar\" trigger: any tiny background task boosts CPU to 4.5+ GHz, spiking temperature immediately.",
                    "典型的“一插电风扇就狂转”诱因：任何轻微后台任务都会让 CPU 瞬时睿频至 4.5+ GHz，引起温度骤升。"),
                "limit_turbo"));
        }

        // 5. Мощный режим BIOS
        if (s.HasHonorWmi && s.IsHighPowerBiosMode)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T($"Активен мощный режим BIOS: {s.BiosModeLabel}",
                    $"High-power BIOS mode active: {s.BiosModeLabel}",
                    $"当前处于高性能 BIOS 模式：{s.BiosModeLabel}"),
                L.T("В производительном / HUNTER режиме прошивка снижает порог включения вентиляторов и раньше раскручивает их на зарядке.",
                    "In Performance / HUNTER mode, firmware lowers the fan activation threshold when plugged in.",
                    "高性能 / HUNTER 模式下，固件会降低风扇起转温度阈值。"),
                "quiet_profile"));
        }

        // 5а. Завышенный минимум состояния процессора (PROCTHROTTLEMIN) и отключённый PCIe ASPM
        if (!s.IsHighPerfPowerScheme && s.MinProcessorStatePercent is > 20)
        {
            findings.Add(new FanNoiseFinding(
                s.MinProcessorStatePercent >= 80 ? FanFindingSeverity.Critical : FanFindingSeverity.Warning,
                L.T($"Завышен минимум частоты процессора: {s.MinProcessorStatePercent}%",
                    $"Minimum processor state too high: {s.MinProcessorStatePercent}%",
                    $"处理器最小状态过高：{s.MinProcessorStatePercent}%"),
                L.T($"Даже на сбалансированной схеме минимальное состояние CPU задано на {s.MinProcessorStatePercent}%. Из-за этого ядра не сбрасывают частоту и напряжение в простое, повышая температуру и шум.",
                    $"Even on a Balanced plan, minimum CPU state is set to {s.MinProcessorStatePercent}%. This keeps clocks and voltage elevated at idle, raising heat and fan speed.",
                    $"即使在平衡电源计划下，CPU 最小状态仍为 {s.MinProcessorStatePercent}%，导致空闲时无法降频降压，从而增加发热与风扇噪音。"),
                "fix_min_cpu_state"));
        }

        if (s.PcieAspmMode == 0)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T("Отключено энергосбережение шины PCIe",
                    "PCIe link power saving is Off",
                    "PCIe 链路节能已关闭"),
                L.T("Отключённое энергосбережение PCIe не даёт шинам NVMe SSD, Wi-Fi и видеокарты уходить в сон, добавляя 2–5 Вт нагрева в простое.",
                    "Disabled PCIe power saving prevents NVMe SSD, Wi-Fi, and GPU links from entering low-power sleep states, adding 2–5 W of constant idle heat.",
                    "关闭 PCIe 节能会阻止固态硬盘、无线网卡和显卡链路进入省电休眠，导致空闲时额外增加 2–5 瓦持续发热。"),
                "fix_pcie_aspm"));
        }

        // 5б. Бесполезные фоновые нагрузки встроенной графики iGPU (критично для моделей без dGPU)
        var idleSvcs = s.RunningIdleServices ?? [];
        bool hasLiveWallpaper = idleSvcs.Contains("LiveWallpaperService", StringComparer.OrdinalIgnoreCase)
            || (s.SuspectedDgpuPollers?.Any(p => p.Contains("Wallpaper", StringComparison.OrdinalIgnoreCase)) == true);
        if (hasLiveWallpaper)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T("Анимированные обои постоянно нагружают видеоядро (iGPU)",
                    "Live Wallpaper continuously loads the GPU (iGPU) at idle",
                    "动态壁纸在空闲时持续占用显卡 (iGPU)"),
                L.T("Фоновая 3D-отрисовка обоев не даёт встроенной графике (iGPU) уйти в сон RC6 и добавляет 3–8 Вт нагрева даже при закрытых программах.",
                    "Continuous 3D wallpaper rendering prevents iGPU RC6 deep sleep and adds 3–8 W of idle heat even with all apps minimized.",
                    "动态壁纸的 3D 渲染会阻止核显进入 RC6 休眠，即使未运行游戏也会额外产生 3–8 W 热量。"),
                null));
        }

        string[] telemetrySvcNames = ["PresentMonSharedService", "IntelGraphicsSoftwareService", "ESRV_SVC_QUEENCREEK", "USER_ESRV_SVC_QUEENCREEK", "FvSvc"];
        var activeTelemetrySvcs = idleSvcs.Where(n => telemetrySvcNames.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        if ((!s.HasDiscreteNvidiaGpu || !s.DgpuEnabled) && activeTelemetrySvcs.Count > 0)
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T($"Фоновая телеметрия GPU/CPU ({activeTelemetrySvcs.Count} сл.)",
                    $"Background GPU/CPU telemetry services ({activeTelemetrySvcs.Count})",
                    $"后台 GPU/CPU 遥测服务（{activeTelemetrySvcs.Count} 项）"),
                L.T($"Активны службы: {string.Join(", ", activeTelemetrySvcs)}. Они периодически опрашивают счётчики энергопотребления и графики, создавая лишние пробуждения CPU/iGPU.",
                    $"Running services: {string.Join(", ", activeTelemetrySvcs)}. Periodic power and GPU counter polling wakes CPU/iGPU cores unnecessarily.",
                    $"运行中的遥测服务：{string.Join("、", activeTelemetrySvcs)}。周期性采样会频繁唤醒 CPU 与核显。"),
                "quiet_profile"));
        }

        var igpuFactors = new List<string>();
        if (s.IgpuPowerMode == GpuController.IntegratedGpuPowerMode.MaxPerformance)
            igpuFactors.Add(L.T("план iGPU = «Макс. производительность» (держит повышенные частоты)", "iGPU plan = Max performance", "核显电源策略为“最高性能”"));
        if (s.CurrentRefreshRateHz >= 120 && (!s.HasDiscreteNvidiaGpu || !s.DgpuEnabled || s.DgpuSleeping))
            igpuFactors.Add(L.T($"частота экрана {s.CurrentRefreshRateHz} Гц (повышенный расход iGPU и памяти)", $"{s.CurrentRefreshRateHz} Hz display refresh", $"{s.CurrentRefreshRateHz} Hz 高刷新率持续消耗核显与内存带宽"));
        if (s.TransparencyEnabled && (!s.HasDiscreteNvidiaGpu || s.TotalCpuPercent >= 5.0 || (s.CpuTempC ?? s.AcpiTempC ?? 0) >= 58))
            igpuFactors.Add(L.T("эффекты прозрачности Windows 11 (постоянный 3D-блюр на dwm.exe)", "Windows 11 transparency blur on dwm.exe", "Windows 11 透明磨砂效果占用 dwm.exe 核显"));
        if (s.GameDvrCaptureEnabled)
            igpuFactors.Add(L.T("фоновая запись Xbox GameDVR (держит медиадвижок iGPU)", "Xbox GameDVR background recording", "Xbox GameDVR 后台录制占用核显媒体引擎"));

        if (igpuFactors.Count >= 2 || (!s.HasDiscreteNvidiaGpu && igpuFactors.Count >= 1))
        {
            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Warning,
                L.T("Повышенное потребление встроенной графики (iGPU) в простое",
                    "Elevated integrated GPU (iGPU) idle power draw",
                    "核显 (iGPU) 空闲功耗偏高"),
                L.T($"Факторы нагрева iGPU: {string.Join("; ", igpuFactors)}. Их можно отключить точечно в списке ниже.",
                    $"Active iGPU idle factors: {string.Join("; ", igpuFactors)}. You can fix them selectively below.",
                    $"当前核显耗电因素：{string.Join("；", igpuFactors)}。可在下方勾选修复。"),
                null));
        }

        // 6. Высокие обороты / температура при чистом простое (пыль / термопаста / перекрыт забор воздуха)
        int? peakTemp = s.CpuTempC ?? s.AcpiTempC;
        int peakRpm = Math.Max(s.Fan1Rpm ?? 0, s.Fan2Rpm ?? 0);
        if (s.TotalCpuPercent < 10.0
            && (!s.HasDiscreteNvidiaGpu || !s.DgpuEnabled || s.DgpuSleeping)
            && ((peakTemp is >= 60) || (peakRpm >= 2000)))
        {
            var sev = (peakTemp is >= 70 || peakRpm >= 2600) ? FanFindingSeverity.Critical : FanFindingSeverity.Warning;
            findings.Add(new FanNoiseFinding(
                sev,
                L.T($"Повышенная температура/обороты без высокой нагрузки ({peakTemp?.ToString() ?? "?"}°C, {peakRpm} RPM)",
                    $"Elevated temperature/RPM at low load ({peakTemp?.ToString() ?? "?"}°C, {peakRpm} RPM)",
                    $"低负载下温度/转速偏高（{peakTemp?.ToString() ?? "?"}°C, {peakRpm} RPM）"),
                L.T("CPU и GPU почти не загружены, но ноутбук всё равно горячий или шумит. Проверьте, не перекрыты ли вентиляционные решётки, и запустите «Полный Комбо» — он точно покажет, есть ли перегрев, троттлинг или разница между CPU и GPU.",
                    "CPU and GPU are nearly idle, yet heat/RPM stays high. Make sure intake vents are unobstructed and run Full Combo to verify whether throttling or CPU/GPU cooling imbalance is present.",
                    "CPU 与 GPU 几乎空闲但温度/转速依然偏高。请确认进风口未被遮挡，并运行完整组合测试以判断是否存在降频或 CPU/GPU 散热异常。"),
                "open_cooling_check"));
        }

        if (findings.Count == 0)
        {
            string okDetails = L.T(
                "CPU не перегружен, дискретная видеокарта не греет контур зря, перекосов питания и фоновых триггеров не найдено.\n\n"
                + "Если ноутбук при этом всё равно сильно греется или шумит — проверьте свободный приток воздуха и запустите «Полный Комбо» (SC → MC → GPU → CPU + GPU), чтобы получить объективный диагноз системы охлаждения и её стабильный теплопакет.",
                "CPU load is normal, discrete GPU is not needlessly awake, and no power policy or background idle triggers were detected.\n\n"
                + "If the laptop still runs hot or loud, ensure air vents are clear and run Full Combo (SC → MC → GPU → CPU + GPU) for an objective cooling diagnosis and sustained thermal budget.",
                "CPU 负载正常，独显未异常唤醒，电源策略与后台检测均未发现异常。\n\n"
                + "若仍明显发热或风扇喧闹，请检查进风口通畅并运行完整组合测试（SC → MC → GPU → CPU + GPU）以获得客观散热诊断与持续散热功耗。");

            if (s.SensorsNeedAdmin)
            {
                okDetails += "\n\n" + L.T(
                    "Примечание: датчики температуры EC и оборотов вентиляторов (RPM) не считаны без прав администратора — для полной проверки нажмите кнопку «Датчики темп./RPM (Админ)» выше.",
                    "Note: EC temperature and fan RPM sensors could not be read without admin rights — click \"Read temp/RPM sensors (Admin)\" above for a full check.",
                    "注意：未获取管理员权限，尚未读取主板温度与风扇转速 (RPM) —— 请点击上方“读取温度/转速传感器 (管理员)”按钮进行完整检测。");
            }

            findings.Add(new FanNoiseFinding(
                FanFindingSeverity.Ok,
                L.T("Программных причин шума не обнаружено",
                    "No software fan noise triggers detected",
                    "未发现软件层面的风扇噪音诱因"),
                okDetails,
                "open_cooling_check"));
        }

        return findings
            .OrderByDescending(f => (int)f.Severity)
            .ToList();
    }

    internal static IReadOnlyList<DiagnosticFixOption> BuildFixOptions(
        FanDiagnosticSnapshot s,
        IReadOnlyList<FanNoiseFinding> findings,
        bool hasQuietProfileAction = true)
    {
        var options = new List<DiagnosticFixOption>();
        var idleSvcs = s.RunningIdleServices ?? [];

        foreach (var svc in idleSvcs)
        {
            if (!IdleTriggerService.IsServiceAllowed(svc))
                continue;

            bool isNvContainer = svc.Equals("NvContainerLocalSystem", StringComparison.OrdinalIgnoreCase);
            if (isNvContainer && (!s.HasDiscreteNvidiaGpu || !s.DgpuEnabled || (s.DgpuSleeping && !s.DgpuWakePingPong)))
                continue;

            options.Add(new DiagnosticFixOption(
                Id: $"svc_{svc}",
                Title: L.T($"Остановить службу {svc}", $"Stop service {svc}", $"停止服务 {svc}"),
                Description: IdleTriggerService.DescribeService(svc),
                DefaultChecked: !isNvContainer,
                RequiresAdmin: true,
                TargetServiceName: svc));
        }

        if (s.IgpuPowerMode != GpuController.IntegratedGpuPowerMode.MaxBattery)
        {
            options.Add(new DiagnosticFixOption(
                Id: "fix_igpu_battery",
                Title: L.T("Перевести iGPU в «Экономию батареи»", "Set iGPU power mode to Max battery", "将核显策略设为“最长续航”"),
                Description: L.T("Снижает фоновые частоты встроенной графики Intel Arc / AMD Radeon без потери плавности рабочего стола.",
                    "Lowers idle integrated GPU clocks without hurting desktop smoothness.",
                    "降低核显空闲频率，不影响日常桌面流畅度。"),
                DefaultChecked: !s.HasDiscreteNvidiaGpu || s.IgpuPowerMode == GpuController.IntegratedGpuPowerMode.MaxPerformance,
                RequiresAdmin: false));
        }

        if (s.GameDvrCaptureEnabled)
        {
            options.Add(new DiagnosticFixOption(
                Id: "fix_gamedvr",
                Title: L.T("Отключить фоновую запись Xbox GameDVR", "Disable Xbox GameDVR background capture", "关闭 Xbox GameDVR 后台录制"),
                Description: L.T("Освобождает аппаратный кодировщик видео встроенной графики (iGPU) в простое и играх.",
                    "Frees the iGPU hardware video encoder from background recording.",
                    "释放核显硬件编码器的后台持续占用。"),
                DefaultChecked: true,
                RequiresAdmin: false));
        }

        if (s.TransparencyEnabled)
        {
            options.Add(new DiagnosticFixOption(
                Id: "fix_transparency",
                Title: L.T("Отключить прозрачность окон Windows 11", "Disable Windows 11 transparency blur", "关闭 Windows 11 透明效果"),
                Description: L.T("Уменьшает постоянную 3D-нагрузку dwm.exe на встроенную графику при открытии окон.",
                    "Reduces continuous dwm.exe 3D blur compositing load on the integrated GPU.",
                    "减少 dwm.exe 透明模糊效果对核显的持续 3D 负载。"),
                DefaultChecked: false,
                RequiresAdmin: false));
        }

        if (s.CurrentRefreshRateHz >= 120)
        {
            options.Add(new DiagnosticFixOption(
                Id: "fix_refresh_60",
                Title: L.T($"Снизить экран с {s.CurrentRefreshRateHz} Гц до 60 Гц", $"Lower refresh rate ({s.CurrentRefreshRateHz} → 60 Hz)", $"降低屏幕刷新率（{s.CurrentRefreshRateHz} → 60 Hz）"),
                Description: L.T("Снижает энергопотребление контроллера матрицы и пропускной способности iGPU в простое.",
                    "Cuts display controller and iGPU memory bandwidth power draw at idle.",
                    "降低屏幕控制器与核显显存带宽在空闲时的功耗。"),
                DefaultChecked: false,
                RequiresAdmin: false));
        }

        if (findings.Any(f => string.Equals(f.SuggestedActionId, "limit_turbo", StringComparison.OrdinalIgnoreCase))
            && s.TurboBoostMode == GpuController.CpuTurboMode.Enabled)
        {
            options.Add(new DiagnosticFixOption(
                Id: "limit_turbo",
                Title: L.T("Смягчить CPU Turbo Boost → «Мягкий (Efficient)»", "Set CPU Turbo Boost → Efficient", "调整 CPU 睿频 → 高效节能"),
                Description: L.T("Убирает резкие скачки температуры процессора и воя кулеров при подключении зарядки.",
                    "Eliminates sudden CPU temperature spikes and fan surges on AC plug-in.",
                    "避免插电与轻负载下 CPU 温度骤升引发风扇狂转。"),
                DefaultChecked: true,
                RequiresAdmin: false));
        }

        if (s.ChargeTurboActive)
        {
            options.Add(new DiagnosticFixOption(
                Id: "disable_charge_turbo",
                Title: L.T("Отключить быструю зарядку Charge Turbo", "Disable Charge Turbo fast charging", "关闭极速充电 Charge Turbo"),
                Description: L.T("Убирает лишний нагрев контроллера зарядки и аккумулятора при работе от розетки.",
                    "Reduces charging controller and battery heat while plugged into AC.",
                    "降低插电充电时的电池与供电发热。"),
                DefaultChecked: true,
                RequiresAdmin: true));
        }

        if (s.MinProcessorStatePercent is > 20)
        {
            options.Add(new DiagnosticFixOption(
                Id: "fix_min_cpu_state",
                Title: L.T("Снизить минимальное состояние CPU до 5%", "Set minimum processor state to 5%", "将最小处理器状态设为 5%"),
                Description: L.T("Позволяет процессору сбрасывать частоты и напряжение в простое вместо удержания высокого минимума.",
                    "Lets CPU cores drop clocks and voltage at idle instead of holding a high minimum state.",
                    "允许处理器在空闲时降低频率和电压。"),
                DefaultChecked: true,
                RequiresAdmin: false));
        }

        if (s.PcieAspmMode == 0)
        {
            options.Add(new DiagnosticFixOption(
                Id: "fix_pcie_aspm",
                Title: L.T("Включить энергосбережение шины PCIe (макс.)", "Enable PCIe link power saving (Max)", "开启 PCIe 链路节能（最大）"),
                Description: L.T("Переводит шины NVMe SSD, Wi-Fi и dGPU в глубокий сон при отсутствии обмена данными.",
                    "Allows NVMe SSD, Wi-Fi, and dGPU PCIe links to enter deep sleep when idle.",
                    "允许固态硬盘、无线网卡和独显的 PCIe 链路在空闲时深度休眠。"),
                DefaultChecked: true,
                RequiresAdmin: false));
        }

        if (findings.Any(f => string.Equals(f.SuggestedActionId, "dust_clean", StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new DiagnosticFixOption(
                Id: "dust_clean",
                Title: L.T("Запустить продувку вентиляторов от пыли (BIOS)", "Run BIOS fan dust cleaning", "启动 BIOS 风扇除尘模式"),
                Description: L.T("Кратковременно раскручивает кулеры на максимум для выдувания пыли из решёток радиатора.",
                    "Briefly spins fans to max RPM using HONOR BIOS command to blow dust out of heatsink fins.",
                    "通过 HONOR BIOS 指令短时全速吹除散热鳍片积灰。"),
                DefaultChecked: false,
                RequiresAdmin: true));
        }

        if (hasQuietProfileAction && findings.Any(f => string.Equals(f.SuggestedActionId, "quiet_profile", StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(new DiagnosticFixOption(
                Id: "quiet_profile",
                Title: L.T("Применить профиль «Тихий» целиком", "Apply full Quiet profile", "应用完整“静音”配置"),
                Description: L.T("Временный комплекс: мягкий CPU (≤2.6 ГГц), iGPU на батарею, BIOS Smart и пауза фоновых триггеров.",
                    "Full session preset: capped CPU (≤2.6 GHz), battery iGPU, Smart BIOS, and paused idle triggers.",
                    "完整会话方案：限制 CPU 频率、核显节能、Smart BIOS 并暂停后台轮询。"),
                DefaultChecked: false,
                RequiresAdmin: false));
        }

        return options;
    }

    internal static string FormatForumReport(FanDiagnosticSnapshot s, IReadOnlyList<FanNoiseFinding> findings)
    {
        var hw = HardwareCapabilities.Current;
        var lines = new List<string>
        {
            "=== MagicTray — Fan Noise Diagnostic Report ===",
            $"Model: {(string.IsNullOrWhiteSpace(hw.ModelName) ? "Windows Laptop" : hw.ModelName)} ({HardwareCapabilities.DescribeProfile(hw)})",
            $"Power: {(s.OnAc ? "AC Charger" : "Battery")} ({s.BatteryPercent}%)"
                + (s.BatteryWatts.HasValue ? $", Rate: {(s.BatteryWatts.Value > 0 ? "+" : "")}{s.BatteryWatts.Value:0.0} W" : "")
                + (s.ChargeTurboActive ? ", ChargeTurbo=ON" : ""),
            $"CPU Load: {s.TotalCpuPercent:0.0}% | Plan: {s.ActivePowerSchemeName} | Turbo Boost: {s.TurboBoostMode}"
                + (s.MinProcessorStatePercent.HasValue ? $" | MinCPU: {s.MinProcessorStatePercent}%" : "")
                + (s.PcieAspmMode.HasValue ? $" | PCIe ASPM: {s.PcieAspmMode}" : ""),
            s.HasDiscreteNvidiaGpu
                ? $"dGPU: {(s.DgpuEnabled ? (s.DgpuSleeping ? "Enabled (D3 Sleep)" : "Awake/Active") : "Disabled")}"
                  + (s.ActiveDgpuProcesses.Count > 0 ? $" [{string.Join(", ", s.ActiveDgpuProcesses)}]" : "")
                : "dGPU: None (iGPU only)",
        };

        if (s.HasHonorWmi)
            lines.Add($"HONOR BIOS Mode: {s.BiosModeLabel}");

        string tempPart = (s.CpuTempC ?? s.AcpiTempC) is { } tc ? $"{tc}°C" : "n/a";
        string fanPart = (s.Fan1Rpm.HasValue || s.Fan2Rpm.HasValue)
            ? $"Fan1={s.Fan1Rpm?.ToString() ?? "?"} RPM, Fan2={s.Fan2Rpm?.ToString() ?? "?"} RPM"
            : "RPM n/a";
        lines.Add($"Thermal: Temp={tempPart}, {fanPart}" + (s.SensorsNeedAdmin ? " (EC sensors require admin rights)" : ""));

        if (s.TopCpuProcesses.Count > 0)
        {
            lines.Add("Top CPU processes:");
            foreach (var p in s.TopCpuProcesses.Take(5))
                lines.Add($"  - {p.ProcessName} (PID {p.Pid}): {p.CpuPercent:0.0}%{(string.IsNullOrEmpty(p.KnownRole) ? "" : $" [{p.KnownRole}]")}");
        }

        lines.Add("Findings:");
        foreach (var f in findings)
            lines.Add($"  [{f.Severity}] {f.Title} — {f.Details}");

        return string.Join(Environment.NewLine, lines);
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength,
        out int returnLength);

    internal static unsafe Dictionary<int, (string Name, long TotalTime100ns)> SampleKernelProcessTimes()
    {
        const int SystemProcessInformation = 5;
        const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
        var dict = new Dictionary<int, (string Name, long TotalTime100ns)>(256);

        int bufSize = 512 * 1024;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(bufSize);
            try
            {
                int status = NtQuerySystemInformation(SystemProcessInformation, buf, bufSize, out int needed);
                if (status == StatusInfoLengthMismatch)
                {
                    bufSize = Math.Clamp(Math.Max(needed + 64 * 1024, bufSize * 2), bufSize, 16 * 1024 * 1024);
                    continue;
                }
                if (status != 0)
                    return dict;

                byte* ptr = (byte*)buf;
                while (true)
                {
                    uint nextOffset = *(uint*)(ptr + 0x00);
                    int pid = unchecked((int)(long)*(IntPtr*)(ptr + 0x50));
                    if (pid > 0)
                    {
                        long userTime = *(long*)(ptr + 0x28);
                        long kernelTime = *(long*)(ptr + 0x30);
                        ushort nameLenBytes = *(ushort*)(ptr + 0x38);
                        IntPtr nameBuf = *(IntPtr*)(ptr + 0x40);

                        string name = (nameLenBytes > 0 && nameBuf != IntPtr.Zero)
                            ? (Marshal.PtrToStringUni(nameBuf, nameLenBytes / 2) ?? "")
                            : (pid == 4 ? "System" : $"PID {pid}");
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            name = name[..^4];

                        dict[pid] = (name, userTime + kernelTime);
                    }

                    if (nextOffset == 0)
                        break;
                    ptr += nextOffset;
                }
                return dict;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        return dict;
    }

    internal static async Task<FanDiagnosticSnapshot> CaptureSnapshotAsync(
        CancellationToken token = default,
        bool allowElevationForSensors = false)
    {
        var hw = HardwareCapabilities.Current;
        bool hasSysTimes0 = GetSystemTimes(out long sysIdle0, out long sysKernel0, out long sysUser0);
        var t0 = SampleKernelProcessTimes();
        long startTicks = Environment.TickCount64;

        bool sawActive = false;
        bool sawSleeping = false;
        void SamplePassiveDgpuState()
        {
            if (!hw.HasDiscreteNvidiaGpu)
                return;
            var st = GpuController.GetDgpuPowerState(bypassCache: true);
            if (st == GpuController.DgpuPowerState.Active) sawActive = true;
            else if (st == GpuController.DgpuPowerState.Sleeping) sawSleeping = true;
        }

        // Пассивно фиксируем цикл D0 ↔ D3 без вызова NVAPI/nvidia-smi за время замера CPU.
        SamplePassiveDgpuState();
        for (int slice = 0; slice < 3; slice++)
        {
            await Task.Delay(600, token);
            SamplePassiveDgpuState();
        }

        long elapsedMs = Math.Max(200, Environment.TickCount64 - startTicks);
        bool hasSysTimes1 = GetSystemTimes(out long sysIdle1, out long sysKernel1, out long sysUser1);
        var t1 = SampleKernelProcessTimes();

        int cores = Math.Max(1, Environment.ProcessorCount);
        long sysTotal100ns = (hasSysTimes0 && hasSysTimes1)
            ? (sysKernel1 - sysKernel0) + (sysUser1 - sysUser0)
            : (long)(elapsedMs * 10_000.0 * cores);
        if (sysTotal100ns <= 0)
            sysTotal100ns = (long)(elapsedMs * 10_000.0 * cores);

        var consumers = new List<CpuConsumer>();
        double procSumCpu = 0;

        foreach (var (pid, endInfo) in t1)
        {
            if (pid == 0 || !t0.TryGetValue(pid, out var startInfo))
                continue;
            long delta100ns = endInfo.TotalTime100ns - startInfo.TotalTime100ns;
            if (delta100ns <= 0)
                continue;
            double pct = Math.Clamp((double)delta100ns / sysTotal100ns * 100.0, 0.0, 100.0);
            if (pct < 0.2)
                continue;
            procSumCpu += pct;
            consumers.Add(new CpuConsumer(endInfo.Name, pid, pct, DescribeKnownProcess(endInfo.Name)));
        }

        double totalCpu;
        if (hasSysTimes0 && hasSysTimes1)
        {
            long idleDelta = Math.Max(0, sysIdle1 - sysIdle0);
            long busyDelta = Math.Max(0, sysTotal100ns - idleDelta);
            totalCpu = Math.Clamp((double)busyDelta / sysTotal100ns * 100.0, 0.0, 100.0);
        }
        else
        {
            totalCpu = Math.Clamp(procSumCpu, 0.0, 100.0);
        }

        var top6 = consumers
            .OrderByDescending(c => c.CpuPercent)
            .Take(6)
            .ToList();

        return await Task.Run(async () =>
        {
            EnrichSvchostRoles(top6);

            var ps = SystemInformation.PowerStatus;
            bool onAc = ps.PowerLineStatus == PowerLineStatus.Online;
            int batPct = Math.Clamp((int)Math.Round(ps.BatteryLifePercent * 100f), 0, 100);
            double? batWatts = ExtendedTools.BatteryHealthReader.ReadLiveStatus()?.Watts;

            var schemeGuid = GpuController.GetActivePowerSchemeGuid();
            var (schemeName, isHighPerfScheme) = ClassifyPowerScheme(schemeGuid);
            var turboMode = GpuController.TurboBoostMode;

            bool dgpuOn = hw.HasDiscreteNvidiaGpu && (sawActive || sawSleeping || GpuController.IsDgpuEnabled(bypassCache: true));
            bool dgpuWakePingPong = hw.HasDiscreteNvidiaGpu && dgpuOn && sawActive && sawSleeping;
            bool dgpuSleeping = !hw.HasDiscreteNvidiaGpu || !dgpuOn || (!sawActive && sawSleeping);
            IReadOnlyList<string> activeDgpuApps = (hw.HasDiscreteNvidiaGpu && dgpuOn && !dgpuSleeping)
                ? GpuController.GetActiveGpuProcesses()
                : [];
            IReadOnlyList<string> suspectedPollers = hw.HasDiscreteNvidiaGpu && dgpuOn
                ? FindKnownDgpuPollingProcesses(t1.Values.Select(v => v.Name))
                : [];

            string biosLabel = "-";
            bool isHighPowerBios = false;
            if (hw.HasHonorWmi)
            {
                if (hw.SupportsHonorWinModes)
                {
                    var cur = BiosPowerModeController.GetCurrentMode(true);
                    biosLabel = BiosPowerModeController.GetDisplayName(cur);
                    isHighPowerBios = cur is not (HonorBiosPowerMode.Smart or HonorBiosPowerMode.SilentPerformance);
                }
                else if (HardwareSettings.HunterModeActive)
                {
                    biosLabel = "HUNTER";
                    isHighPowerBios = true;
                }
                else if (HardwareSettings.PerformanceModeActive)
                {
                    biosLabel = L.T("Производительный", "Performance", "高性能");
                    isHighPowerBios = true;
                }
                else
                {
                    biosLabel = L.T("Умный (Smart)", "Smart", "智能");
                }
            }

            bool chargeTurbo = hw.HasHonorWmi && HardwareSettings.ChargeTurboEnabled == true;
            int? fan1 = null, fan2 = null, cpuTemp = null, boardTemp = null;
            if (HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var snap) && snap.IsFresh)
            {
                fan1 = snap.Fan1Rpm;
                fan2 = snap.Fan2Rpm;
                cpuTemp = snap.CpuTemperature;
                boardTemp = snap.BatteryTemperature;
            }
            else if (hw.HasHonorWmi && (PrivilegedHardware.AreTasksAvailable() || allowElevationForSensors))
            {
                // Фоновая задача EC-датчиков читает только HONOR WMI (не будит dGPU); отказ UAC не срывает скан.
                bool readOk = false;
                try
                {
                    readOk = PrivilegedHardware.AreTasksAvailable()
                        ? await PrivilegedHardware.TryReadSensorsSilentlyAsync()
                        : await PrivilegedHardware.TryReadSensorsTaskAsync();
                }
                catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
                {
                    readOk = false;
                }
                catch (Exception ex)
                {
                    AppLog.Info($"FanNoise sensor read skipped: {ex.Message}");
                }
                if (readOk
                    && HardwareSensorSnapshot.TryParse(HardwareSettings.SensorSnapshot, out var refreshed)
                    && refreshed.IsFresh)
                {
                    fan1 = refreshed.Fan1Rpm;
                    fan2 = refreshed.Fan2Rpm;
                    cpuTemp = refreshed.CpuTemperature;
                    boardTemp = refreshed.BatteryTemperature;
                }
            }
            bool sensorsNeedAdmin = hw.HasHonorWmi && cpuTemp is null && fan1 is null && fan2 is null;
            int? acpiTemp = cpuTemp is null ? TryReadAcpiThermalZoneCelsius() : null;
            IReadOnlyList<string> runningIdleServices = IdleTriggerService.GetRunningAllowedServices();
            bool transparencyOn = IdleTriggerService.IsWindowsTransparencyEnabled();
            bool gameDvrOn = IdleTriggerService.IsGameDvrBackgroundCaptureEnabled();
            var igpuMode = GpuController.CurrentEffectiveIgpuPowerMode;
            int curHz = GpuController.GetCurrentRefreshRate();
            int? minCpuPct = GpuController.GetActiveMinProcessorStatePercent(onAc);
            int? pcieAspm = GpuController.GetActivePcieAspmMode(onAc);

            return new FanDiagnosticSnapshot(
                onAc, batPct, batWatts,
                totalCpu, top6,
                schemeGuid, schemeName, isHighPerfScheme,
                turboMode,
                hw.HasDiscreteNvidiaGpu, dgpuOn, dgpuSleeping, activeDgpuApps,
                hw.HasHonorWmi, biosLabel, isHighPowerBios, chargeTurbo,
                fan1, fan2, cpuTemp, boardTemp, acpiTemp,
                DateTime.Now,
                DgpuWakePingPong: dgpuWakePingPong,
                SuspectedDgpuPollers: suspectedPollers,
                RunningIdleServices: runningIdleServices,
                TransparencyEnabled: transparencyOn,
                GameDvrCaptureEnabled: gameDvrOn,
                IgpuPowerMode: igpuMode,
                CurrentRefreshRateHz: curHz,
                MinProcessorStatePercent: minCpuPct,
                PcieAspmMode: pcieAspm,
                SensorsNeedAdmin: sensorsNeedAdmin);
        }, token);
    }

    private static void EnrichSvchostRoles(List<CpuConsumer> top)
    {
        bool checkedGoverned = false;
        bool governedRunning = false;
        for (int i = 0; i < top.Count; i++)
        {
            var c = top[i];
            if (!c.ProcessName.Equals("svchost", StringComparison.OrdinalIgnoreCase) || c.Pid <= 0)
                continue;

            var services = TryGetHostedServices(c.Pid);
            if (services.Count == 0)
                continue;

            string svcList = string.Join(", ", services.Take(4));
            bool hasSchedule = services.Any(name => name.Equals("Schedule", StringComparison.OrdinalIgnoreCase));
            if (hasSchedule && !checkedGoverned)
            {
                checkedGoverned = true;
                governedRunning = IsGovernedFeatureUsageTaskRunning();
            }

            string role = (hasSchedule && governedRunning)
                ? L.T($"Службы: {svcList} — зациклена GovernedFeatureUsageProcessing",
                      $"Services: {svcList} — stuck GovernedFeatureUsageProcessing",
                      $"服务：{svcList} — GovernedFeatureUsageProcessing 异常循环")
                : L.T($"Службы Windows: {svcList}",
                      $"Windows services: {svcList}",
                      $"Windows 服务：{svcList}");

            top[i] = new CpuConsumer(c.ProcessName, c.Pid, c.CpuPercent, role);
        }
    }

    private static List<string> TryGetHostedServices(int pid)
    {
        var list = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                $"SELECT Name FROM Win32_Service WHERE ProcessId = {pid}");
            foreach (var obj in searcher.Get())
            {
                using (obj)
                {
                    if (obj["Name"] is string name && !string.IsNullOrWhiteSpace(name))
                        list.Add(name.Trim());
                }
            }
        }
        catch { }
        return list;
    }

    private static bool IsGovernedFeatureUsageTaskRunning()
    {
        dynamic? service = null;
        dynamic? folder = null;
        dynamic? task = null;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null)
                return false;
            service = Activator.CreateInstance(serviceType)!;
            service.Connect();
            folder = service.GetFolder(@"\Microsoft\Windows\Flighting\FeatureConfig");
            task = folder.GetTask("GovernedFeatureUsageProcessing");
            return Convert.ToInt32(task.State) == 4; // TASK_STATE_RUNNING
        }
        catch
        {
            return false;
        }
        finally
        {
            if (task is not null && Marshal.IsComObject(task)) Marshal.FinalReleaseComObject(task);
            if (folder is not null && Marshal.IsComObject(folder)) Marshal.FinalReleaseComObject(folder);
            if (service is not null && Marshal.IsComObject(service)) Marshal.FinalReleaseComObject(service);
        }
    }
    private static int? TryReadAcpiThermalZoneCelsius()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"\\.\root\WMI", "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using var results = searcher.Get();
            double maxC = double.MinValue;
            foreach (ManagementBaseObject obj in results)
            {
                using (obj)
                {
                    if (obj["CurrentTemperature"] is uint rawK10)
                    {
                        double c = rawK10 / 10.0 - 273.15;
                        if (c is >= -20.0 and <= 125.0 && c > maxC)
                            maxC = c;
                    }
                }
            }
            return maxC > double.MinValue ? (int)Math.Round(maxC) : null;
        }
        catch
        {
            return null;
        }
    }

    // ---------- Пассивный анализ долгой загрузки Windows (Diagnostics-Performance 100–109) ----------

    internal enum BootLogReadStatus
    {
        Available = 0,
        EmptyOrDisabled = 1,
        AccessDenied = 2,
        Error = 3
    }

    internal enum BootBlockerKind
    {
        App = 0,
        Driver = 1,
        Service = 2,
        System = 3
    }

    internal sealed record BootBlockerItem(
        int EventId,
        BootBlockerKind Kind,
        string Name,
        int DelayMs,
        int TotalMs,
        DateTime? TimeCreatedUtc);

    internal sealed record WindowsBootPerformanceReport(
        BootLogReadStatus Status,
        int? TotalBootMs,
        int? MainPathBootMs,
        int? PostBootMs,
        bool IsDegraded,
        DateTime? LastBootTimeLocal,
        IReadOnlyList<BootBlockerItem> TopBlockers);

    private const string BootPerfLogName = "Microsoft-Windows-Diagnostics-Performance/Operational";
    private const string BootPerfQuery = "*[System[(EventID>=100 and EventID<=109)]]";

    internal static WindowsBootPerformanceReport ReadWindowsBootPerformance()
    {
        var raw = new List<(int EventId, DateTime? TimeCreatedUtc, string Xml)>(32);
        try
        {
            var query = new EventLogQuery(BootPerfLogName, PathType.LogName, BootPerfQuery)
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(query);
            int read = 0;
            while (read < 60)
            {
                using var ev = reader.ReadEvent();
                if (ev is null)
                    break;
                read++;
                try
                {
                    raw.Add((ev.Id, ev.TimeCreated?.ToUniversalTime(), ev.ToXml()));
                }
                catch { }
            }
            return ParseBootPerformanceEvents(raw);
        }
        catch (UnauthorizedAccessException)
        {
            return new WindowsBootPerformanceReport(BootLogReadStatus.AccessDenied, null, null, null, false, null, []);
        }
        catch (EventLogNotFoundException)
        {
            return new WindowsBootPerformanceReport(BootLogReadStatus.EmptyOrDisabled, null, null, null, false, null, []);
        }
        catch (Exception ex)
        {
            var msg = ex.Message ?? string.Empty;
            var status = msg.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("access", StringComparison.OrdinalIgnoreCase)
                || msg.Contains("denied", StringComparison.OrdinalIgnoreCase)
                ? BootLogReadStatus.AccessDenied
                : BootLogReadStatus.EmptyOrDisabled;
            return new WindowsBootPerformanceReport(status, null, null, null, false, null, []);
        }
    }

    internal static WindowsBootPerformanceReport ParseBootPerformanceEvents(
        IEnumerable<(int EventId, DateTime? TimeCreatedUtc, string Xml)> rawEvents)
    {
        int? totalBootMs = null;
        int? mainPathMs = null;
        int? postBootMs = null;
        bool isDegraded = false;
        DateTime? lastBootUtc = null;
        var blockers = new List<BootBlockerItem>();

        foreach (var (eventId, timeUtc, xml) in rawEvents)
        {
            if (string.IsNullOrWhiteSpace(xml))
                continue;

            Dictionary<string, string> data;
            try
            {
                var doc = XDocument.Parse(xml);
                data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var el in doc.Descendants().Where(e => e.Name.LocalName == "Data"))
                {
                    string? key = el.Attribute("Name")?.Value;
                    if (!string.IsNullOrWhiteSpace(key))
                        data[key] = el.Value?.Trim() ?? string.Empty;
                }
            }
            catch
            {
                continue;
            }

            if (eventId == 100)
            {
                if (!lastBootUtc.HasValue || (timeUtc.HasValue && timeUtc.Value > lastBootUtc.Value))
                {
                    lastBootUtc = timeUtc ?? lastBootUtc;
                    totalBootMs = TryParseMs(data, "BootTime");
                    mainPathMs = TryParseMs(data, "MainPathBootTime");
                    postBootMs = TryParseMs(data, "BootPostBootTime");
                    isDegraded = data.TryGetValue("BootIsDegraded", out var deg)
                        && (string.Equals(deg, "true", StringComparison.OrdinalIgnoreCase) || deg == "1");
                }
                continue;
            }

            if (eventId is >= 101 and <= 109)
            {
                string rawName = GetFirstNonEmpty(data, "FriendlyName", "Name", "FileName");
                string cleanName = SanitizeBootItemName(rawName);
                int delayMs = TryParseMs(data, "DegradationTime") ?? TryParseMs(data, "TotalTime") ?? 0;
                int totalMs = TryParseMs(data, "TotalTime") ?? delayMs;
                if (string.IsNullOrWhiteSpace(cleanName) || delayMs <= 0)
                    continue;

                var kind = eventId switch
                {
                    101 => IsLikelyBackgroundServiceBootItem(cleanName) ? BootBlockerKind.Service : BootBlockerKind.App,
                    102 or 107 or 109 => BootBlockerKind.Driver,
                    103 => BootBlockerKind.Service,
                    _ => BootBlockerKind.System
                };
                blockers.Add(new BootBlockerItem(eventId, kind, cleanName, delayMs, totalMs, timeUtc));
            }
        }

        // Tie 101–109 delay entries to the latest Event 100 boot window (±15 min) so spikes from
        // older weeks are never attributed to the latest boot date.
        IEnumerable<BootBlockerItem> scopedBlockers = blockers;
        if (lastBootUtc.HasValue)
        {
            scopedBlockers = blockers.Where(b =>
                !b.TimeCreatedUtc.HasValue
                || Math.Abs((b.TimeCreatedUtc.Value - lastBootUtc.Value).TotalMinutes) <= 15.0);
        }

        var topBlockers = scopedBlockers
            .GroupBy(b => (b.Kind, Name: b.Name.ToLowerInvariant()))
            .Select(g => g.OrderByDescending(x => x.DelayMs).First())
            .OrderByDescending(x => x.DelayMs)
            .Take(5)
            .ToArray();

        if (!totalBootMs.HasValue && !mainPathMs.HasValue && topBlockers.Length == 0)
            return new WindowsBootPerformanceReport(BootLogReadStatus.EmptyOrDisabled, null, null, null, false, null, []);

        return new WindowsBootPerformanceReport(
            BootLogReadStatus.Available,
            totalBootMs,
            mainPathMs,
            postBootMs,
            isDegraded,
            lastBootUtc?.ToLocalTime(),
            topBlockers);
    }

    private static int? TryParseMs(Dictionary<string, string> data, string key)
        => data.TryGetValue(key, out var raw) && int.TryParse(raw, out int val) && val >= 0 ? val : null;

    private static string GetFirstNonEmpty(Dictionary<string, string> data, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (data.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val))
                return val.Trim();
        }
        return string.Empty;
    }

    private static string SanitizeBootItemName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string s = raw.Trim().Trim('"');
        if (s.Contains('\\') || s.Contains('/'))
        {
            int idx = s.LastIndexOfAny(['\\', '/']);
            if (idx >= 0 && idx < s.Length - 1)
                s = s[(idx + 1)..];
        }
        return LaptopCheckupService.SanitizeReportText(s);
    }

    internal static string FormatBootDuration(int ms)
        => ms >= 1000
            ? L.T($"{ms / 1000.0:0.0} с", $"{ms / 1000.0:0.0}s", $"{ms / 1000.0:0.0} 秒")
            : L.T($"{ms} мс", $"{ms} ms", $"{ms} 毫秒");

    private static bool IsLikelyBackgroundServiceBootItem(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return name.Contains("Service", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Container", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Antimalware", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Defender", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Runtime Optimization", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Cross Device", StringComparison.OrdinalIgnoreCase)
            || name.Contains("MsMpEng", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mscorsvw", StringComparison.OrdinalIgnoreCase)
            || name.Contains("svchost", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Broker", StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatBootBlockerKind(BootBlockerKind kind) => kind switch
    {
        BootBlockerKind.App => L.T("приложение", "app", "应用"),
        BootBlockerKind.Driver => L.T("драйвер", "driver", "驱动"),
        BootBlockerKind.Service => L.T("служба / фон", "service / bg", "服务 / 后台"),
        _ => L.T("система", "system", "系统")
    };

    internal static string FormatBootPerformanceSummary(WindowsBootPerformanceReport report)
    {
        if (report.Status == BootLogReadStatus.AccessDenied)
        {
            return L.T(
                "Журнал производительности загрузки Windows недоступен без прав администратора или политики журнала (ошибок нет).",
                "Windows boot performance log is restricted without admin/log permissions (no error).",
                "Windows 启动性能日志当前无权读取（需管理员或日志权限，不影响其他功能）。");
        }
        if (report.Status != BootLogReadStatus.Available)
        {
            return L.T(
                "Журнал загрузки Windows пуст или отключён в системе — замеры появятся после включения системного журнала.",
                "Windows boot performance log is empty or disabled on this PC.",
                "Windows 启动性能日志为空或已在系统中禁用。");
        }

        var lines = new List<string>(7);
        var parts = new List<string>(3);
        if (report.TotalBootMs.HasValue)
            parts.Add(L.T($"Всего: {FormatBootDuration(report.TotalBootMs.Value)}", $"Total: {FormatBootDuration(report.TotalBootMs.Value)}", $"总耗时：{FormatBootDuration(report.TotalBootMs.Value)}"));
        if (report.MainPathBootMs.HasValue)
            parts.Add(L.T($"система: {FormatBootDuration(report.MainPathBootMs.Value)}", $"main path: {FormatBootDuration(report.MainPathBootMs.Value)}", $"主路径：{FormatBootDuration(report.MainPathBootMs.Value)}"));
        if (report.PostBootMs.HasValue)
            parts.Add(L.T($"раб. стол: {FormatBootDuration(report.PostBootMs.Value)}", $"post-boot: {FormatBootDuration(report.PostBootMs.Value)}", $"桌面加载：{FormatBootDuration(report.PostBootMs.Value)}"));

        string dateSuffix = report.LastBootTimeLocal.HasValue ? $" ({report.LastBootTimeLocal.Value:yyyy-MM-dd HH:mm})" : "";
        if (parts.Count > 0)
            lines.Add(string.Join(" • ", parts) + dateSuffix + (report.IsDegraded ? L.T(" — замедление загрузки", " — degraded boot", " — 启动变慢") : ""));

        if (report.TopBlockers.Count > 0)
        {
            lines.Add(L.T("Задержки последней загрузки (журнал Windows — включает службы и программы, открытые в первые 2 мин после старта):",
                "Latest boot delays (Windows log — includes services & apps opened within 2 min of login, not only autostart):",
                "最近一次启动耗时项（Windows 日志——含后台服务及登录后 2 分钟内手动打开的程序，不仅限于自启项）："));
            foreach (var b in report.TopBlockers)
                lines.Add($"  • {b.Name} ({FormatBootBlockerKind(b.Kind)}): +{FormatBootDuration(b.DelayMs)}");
        }
        else if (parts.Count > 0)
        {
            lines.Add(L.T("Крупных задержек при последней загрузке не зафиксировано.",
                "No notable startup delays were logged during the latest boot.",
                "最近一次启动未记录到明显的拖慢项。"));
        }

        return string.Join("\n", lines);
    }

    internal static Form BuildDialogForTest()
    {
        var snap = new FanDiagnosticSnapshot(
            OnAc: true,
            BatteryPercent: 85,
            BatteryWatts: 0.0,
            TotalCpuPercent: 8.5,
            TopCpuProcesses: [new CpuConsumer("SampleApp", 1234, 4.2, "")],
            ActivePowerSchemeGuid: new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"),
            ActivePowerSchemeName: "Balanced",
            IsHighPerfPowerScheme: false,
            TurboBoostMode: GpuController.CpuTurboMode.Enabled,
            HasDiscreteNvidiaGpu: true,
            DgpuEnabled: true,
            DgpuSleeping: true,
            ActiveDgpuProcesses: [],
            HasHonorWmi: true,
            BiosModeLabel: "Smart",
            IsHighPowerBiosMode: false,
            ChargeTurboActive: false,
            Fan1Rpm: 0,
            Fan2Rpm: 0,
            CpuTempC: 48,
            BoardTempC: 38,
            AcpiTempC: 48,
            CapturedAt: DateTime.Now,
            DgpuWakePingPong: false,
            SuspectedDgpuPollers: [],
            RunningIdleServices: [],
            MinProcessorStatePercent: 5,
            PcieAspmMode: 2,
            SensorsNeedAdmin: false);
        var boot = new WindowsBootPerformanceReport(
            BootLogReadStatus.Available,
            TotalBootMs: 31200,
            MainPathBootMs: 14800,
            PostBootMs: 16400,
            IsDegraded: true,
            LastBootTimeLocal: new DateTime(2026, 12, 20, 9, 15, 0),
            TopBlockers: [
                new BootBlockerItem(101, BootBlockerKind.App, "ExampleUpdater.exe", 4200, 6800, DateTime.UtcNow),
                new BootBlockerItem(103, BootBlockerKind.Service, "TelemetrySvc", 2100, 3500, DateTime.UtcNow)
            ]);
        return BuildDialogCore(_ => { }, applyQuietProfile: null, isTestMode: true, testSnapshot: snap, testBootReport: boot);
    }

    internal static void ShowDialog(Action<string> notify, Action? applyQuietProfile = null)
    {
        bool openCoolingCheckOnClose = false;
        using var form = BuildDialogCore(notify, applyQuietProfile, isTestMode: false, testSnapshot: null, testBootReport: null, () => openCoolingCheckOnClose = true);
        form.ShowDialog();
        ProcessEfficiency.TrimWorkingSet();
        if (openCoolingCheckOnClose)
            LaptopCheckupWizardForm.ShowOrActivate(owner: null, notify, initialStep: 4, initialMode: BenchmarkRunMode.ComboSequential);
    }

    private static Form BuildDialogCore(
        Action<string> notify,
        Action? applyQuietProfile,
        bool isTestMode,
        FanDiagnosticSnapshot? testSnapshot,
        WindowsBootPerformanceReport? testBootReport,
        Action? onRequestOpenCoolingCheck = null)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Контроль потребления и шума",
                "MagicTray — Power & Noise Control",
                "MagicTray — 功耗与噪音控制"),
            FormBorderStyle = FormBorderStyle.Sizable,
            StartPosition = FormStartPosition.CenterScreen,
            MaximizeBox = true,
            MinimizeBox = false
        };
        form.ClientSize = ThemePalette.ScaleSize(form, 840, 620);
        form.MinimumSize = ThemePalette.ScaleSize(form, 680, 480);
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var outer = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, Dock = DockStyle.Fill };
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        outer.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        outer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. Заголовок и кнопки тестирования
        var topPanel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8) };
        var lblIntro = new Label
        {
            Text = L.T(
                "Универсальная диагностика для любых ноутбуков: выявляет скрытые процессы, проснувшуюся dGPU, нагрев при подключении зарядки и агрессивные лимиты Turbo Boost.",
                "Universal trigger analyzer for all laptops: detects hidden CPU tasks, awake dGPU, AC fast-charge heat spikes, and aggressive Turbo Boost settings.",
                "适用于所有笔记本的通用排查工具：检测后台 CPU 负载、独显唤醒、插电快充发热与激进睿频策略。"),
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 800), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        var toolbar = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        var btnScanNow = new Button
        {
            Text = L.T("Проверить сейчас (2 сек)", "Scan now (2s)", "立即检测 (2 秒)"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };
        var btnWatch30 = new Button
        {
            Text = L.T("Поймать всплеск (30 сек — тест зарядки)", "Catch spike (30s AC/noise test)", "捕捉 30 秒插电/噪音波动"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };
        var btnCopyReport = new Button
        {
            Text = L.T("Скопировать отчёт", "Copy report", "复制诊断报告"),
            AutoSize = true,
            Enabled = false,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };
        var btnHygiene = new Button
        {
            Text = L.T("🧹 Чистка и телеметрия...", "🧹 Hygiene & Telemetry...", "🧹 遥测清理..."),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };
        btnHygiene.Click += (_, _) => SystemHygieneService.ShowDialog(form, notify);

        var btnHealthCheck = new Button
        {
            Text = L.T("🔍 Проверка ноутбука...", "🔍 Laptop checkup...", "🔍 笔记本验机..."),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 4)
        };
        btnHealthCheck.Click += (_, _) => LaptopCheckupWizardForm.ShowDialog(form, notify);

        var btnReadSensorsAdmin = new Button
        {
            Text = L.T("Датчики темп./RPM (Админ)", "Read temp/RPM sensors (Admin)", "读取温度/转速传感器 (管理员)"),
            AutoSize = true,
            Visible = false,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };
        toolbar.Controls.AddRange([btnScanNow, btnWatch30, btnHygiene, btnHealthCheck, btnCopyReport, btnReadSensorsAdmin]);
        topPanel.Controls.AddRange([lblIntro, toolbar]);
        outer.Controls.Add(topPanel, 0, 0);

        // 2. Карточка текущей телеметрии
        var telemetryCard = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Tag = "card", Padding = ThemePalette.ScalePadding(form, 12, 8, 12, 8), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8) };
        var lblStatus = new Label
        {
            Text = L.T("Замер нагрузки (2 секунды)...", "Measuring baseline load (2 seconds)...", "正在采集 2 秒基线负载..."),
            Font = ThemePalette.BoldFont,
            AutoSize = true,
            MaximumSize = new Size(ThemePalette.Scale(form, 780), 0)
        };
        telemetryCard.Controls.Add(lblStatus);
        outer.Controls.Add(telemetryCard, 0, 1);

        // 3. Основная лента результатов и процессов
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BorderStyle = BorderStyle.None };
        var stack = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top };
        scroll.Controls.Add(stack);
        outer.Controls.Add(scroll, 0, 2);

        // 4. Нижняя панель быстрых исправлений + Закрыть
        var footer = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, AutoSize = true, Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0) };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var fixFlow = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, Margin = new Padding(0) };
        var btnApplySelected = new Button
        {
            Text = L.T("Применить выбранные", "Apply selected fixes", "应用所选修复"),
            Tag = "primary",
            AutoSize = true,
            Enabled = false,
            Padding = ThemePalette.ScalePadding(form, 12, 4, 12, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 2)
        };
        fixFlow.Controls.Add(btnApplySelected);

        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3),
            DialogResult = DialogResult.Cancel
        };
        footer.Controls.Add(fixFlow, 0, 0);
        footer.Controls.Add(btnClose, 1, 0);
        outer.Controls.Add(footer, 0, 3);

        form.Controls.Add(outer);
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);

        CancellationTokenSource? activeCts = null;
        FanDiagnosticSnapshot? lastSnapshot = null;
        IReadOnlyList<FanNoiseFinding>? lastFindings = null;
        WindowsBootPerformanceReport? lastBootReport = testBootReport;
        bool detailsExpanded = false;
        var fixCheckboxes = new List<(DiagnosticFixOption Option, CheckBox Box)>();

        void SyncApplySelectedButton()
        {
            int count = fixCheckboxes.Count(x => x.Box.Checked);
            btnApplySelected.Enabled = count > 0;
            btnApplySelected.Text = count > 0
                ? L.T($"Исправить выбранные ({count})", $"Apply selected fixes ({count})", $"应用所选修复 ({count})")
                : L.T("Ничего не выбрано", "Nothing selected", "未选择修复项");
        }

        string? lastMonitorBanner = null;
        var checkedFixOverrides = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        void RenderResults(FanDiagnosticSnapshot s, IReadOnlyList<FanNoiseFinding> findings, string? monitorBanner = null)
        {
            if (form.IsDisposed)
                return;

            lastSnapshot = s;
            lastFindings = findings;
            lastMonitorBanner = monitorBanner;
            btnCopyReport.Enabled = true;
            btnReadSensorsAdmin.Visible = s.SensorsNeedAdmin;

            string batWattStr = s.BatteryWatts.HasValue
                ? $" ({(s.BatteryWatts.Value > 0 ? "+" : "")}{s.BatteryWatts.Value:0.0} {L.T("Вт", "W", "W")})"
                : "";
            string gpuStr = !s.HasDiscreteNvidiaGpu
                ? L.T("нет dGPU (iGPU)", "iGPU only", "仅核显")
                : !s.DgpuEnabled
                    ? L.T("выкл.", "disabled", "已关闭")
                    : s.DgpuWakePingPong
                        ? L.T("просыпается (D0 ↔ D3)", "waking loop (D0 ↔ D3)", "唤醒循环 (D0 ↔ D3)")
                        : s.DgpuSleeping
                            ? L.T("спит (D3)", "sleeping (D3)", "休眠 (D3)")
                            : L.T("АКТИВНА", "AWAKE", "唤醒中");
            int? temp = s.CpuTempC ?? s.AcpiTempC;
            string thermalStr = (temp.HasValue || s.Fan1Rpm.HasValue || s.Fan2Rpm.HasValue)
                ? $"  •  {(temp.HasValue ? $"{temp}°C" : "")} {(s.Fan1Rpm.HasValue || s.Fan2Rpm.HasValue ? $"({s.Fan1Rpm?.ToString() ?? "?"}/{s.Fan2Rpm?.ToString() ?? "?"} RPM)" : "")}"
                : "";

            lblStatus.Text = BuildConciseVerdict(s, findings);

            int cardWidth = Math.Max(ThemePalette.Scale(form, 520), scroll.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - ThemePalette.Scale(form, 10));

            stack.SuspendLayout();
            var oldCards = stack.Controls.Cast<Control>().ToArray();
            stack.Controls.Clear();
            foreach (var c in oldCards)
                c.Dispose();
            fixCheckboxes.Clear();

            if (!string.IsNullOrWhiteSpace(monitorBanner))
            {
                var banner = new Panel
                {
                    Tag = "card",
                    Width = cardWidth,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 12, 8, 12, 8),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
                };
                banner.Controls.Add(new Label
                {
                    Text = monitorBanner,
                    Tag = "accent",
                    Font = ThemePalette.BoldFont,
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0)
                });
                stack.Controls.Add(banner);
            }

            // Карточка выборочного исправления найденных триггеров нагрева/шума — всегда видна сразу
            var fixOptions = BuildFixOptions(s, findings, applyQuietProfile is not null);
            if (fixOptions.Count > 0)
            {
                var fixCard = new Panel
                {
                    Tag = "card",
                    Width = cardWidth,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 12, 9, 12, 9),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
                };
                var fixBox = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = true,
                    Tag = "card",
                    Dock = DockStyle.Fill
                };
                fixBox.Controls.Add(new Label
                {
                    Text = L.T(
                        "Что можно исправить сейчас (остановка служб действует до перезагрузки; постоянное отключение — в «Чистка и телеметрия…»):",
                        "Quick fixes (stopping services applies to current session; permanent disable with rollback is in Telemetry & Hygiene…):",
                        "可立即修复（停止服务仅本次会话生效；永久禁用与还原请使用上方的“遥测清理...”）："),
                    Font = ThemePalette.BoldFont,
                    Tag = "accent",
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
                });

                foreach (var opt in fixOptions)
                {
                    string badge = opt.RequiresAdmin
                        ? L.T("[Админ]", "[Admin]", "[管理员]")
                        : L.T("[Без админа]", "[No admin]", "[无需管理员]");
                    var cb = new CheckBox
                    {
                        Text = $"{opt.Title}  {badge}",
                        Checked = checkedFixOverrides.TryGetValue(opt.Id, out bool savedCheck) ? savedCheck : opt.DefaultChecked,
                        AutoSize = true,
                        MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 28), 0),
                        Margin = ThemePalette.ScalePadding(form, 0, 2, 0, 1)
                    };
                    var capturedOptId = opt.Id;
                    cb.CheckedChanged += (_, _) =>
                    {
                        checkedFixOverrides[capturedOptId] = cb.Checked;
                        SyncApplySelectedButton();
                    };
                    fixCheckboxes.Add((opt, cb));
                    fixBox.Controls.Add(cb);

                    fixBox.Controls.Add(new Label
                    {
                        Text = opt.Description,
                        Font = ThemePalette.SmallFont,
                        Tag = "muted",
                        AutoSize = true,
                        MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 48), 0),
                        Margin = ThemePalette.ScalePadding(form, 20, 0, 0, 5)
                    });
                }

                fixCard.Controls.Add(fixBox);
                stack.Controls.Add(fixCard);
            }

            // Компактная карточка анализа долгой загрузки Windows
            if (lastBootReport is { } bootRep)
            {
                var bootCard = new Panel
                {
                    Tag = "card",
                    Width = cardWidth,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 12, 8, 12, 8),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
                };
                var bootFlow = new FlowLayoutPanel
                {
                    FlowDirection = FlowDirection.TopDown,
                    WrapContents = false,
                    AutoSize = true,
                    Tag = "card",
                    Dock = DockStyle.Fill
                };
                bootFlow.Controls.Add(new Label
                {
                    Text = L.T("⏱ Время загрузки Windows", "⏱ Windows Boot Time", "⏱ Windows 启动耗时"),
                    Font = ThemePalette.BoldFont,
                    Tag = bootRep.Status == BootLogReadStatus.Available && bootRep.IsDegraded ? "warning" : "accent",
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
                });
                bootFlow.Controls.Add(new Label
                {
                    Text = FormatBootPerformanceSummary(bootRep),
                    Font = ThemePalette.SmallFont,
                    Tag = bootRep.Status == BootLogReadStatus.Available ? null : "muted",
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
                });
                var btnBootHygiene = new Button
                {
                    Text = L.T("🧹 Открыть чистку автозапуска и служб…", "🧹 Open startup & services cleanup…", "🧹 打开启动项与服务清理…"),
                    Font = ThemePalette.SmallFont,
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(form, 9, 3, 9, 3),
                    Margin = new Padding(0)
                };
                btnBootHygiene.Click += (_, _) => SystemHygieneService.ShowDialog(form, notify);
                bootFlow.Controls.Add(btnBootHygiene);
                bootCard.Controls.Add(bootFlow);
                stack.Controls.Add(bootCard);
            }

            // Спойлер для подробной диагностики (режимы, выводы и список процессов)
            int detailItemsCount = findings.Count + 1 + (s.TopCpuProcesses.Count > 0 ? 1 : 0);
            var btnToggleDetails = new Button
            {
                Text = GetToggleDetailsButtonText(detailsExpanded, detailItemsCount),
                Font = ThemePalette.SmallFont,
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            var detailsPanel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Visible = detailsExpanded,
                Margin = new Padding(0)
            };
            btnToggleDetails.Click += (_, _) =>
            {
                detailsExpanded = !detailsExpanded;
                detailsPanel.Visible = detailsExpanded;
                btnToggleDetails.Text = GetToggleDetailsButtonText(detailsExpanded, detailItemsCount);
                stack.PerformLayout();
            };
            stack.Controls.Add(btnToggleDetails);

            // Подробная карточка параметров питания и термодатчиков внутри спойлера
            var verboseCard = new Panel
            {
                Tag = "card",
                Width = cardWidth,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(form, 12, 8, 12, 8),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };
            verboseCard.Controls.Add(new Label
            {
                Text =
                    $"{(s.OnAc ? L.T("От сети (AC)", "On AC", "插电") : L.T("От батареи", "On Battery", "电池"))} {s.BatteryPercent}%{batWattStr}"
                    + $"  •  CPU: {s.TotalCpuPercent:0.0}%  •  dGPU: {gpuStr}"
                    + $"\n{L.T("Схема", "Plan", "电源计划")}: {s.ActivePowerSchemeName}  •  Turbo: {s.TurboBoostMode}"
                    + (s.MinProcessorStatePercent.HasValue ? $"  •  MinCPU: {s.MinProcessorStatePercent}%" : "")
                    + (s.PcieAspmMode.HasValue ? $"  •  ASPM: {s.PcieAspmMode switch { 0 => "Off", 1 => "Mid", _ => "Max" }}" : "")
                    + (s.HasHonorWmi ? $"  •  BIOS: {s.BiosModeLabel}" : "")
                    + thermalStr,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0)
            });
            detailsPanel.Controls.Add(verboseCard);

            foreach (var f in findings)
            {
                var card = new Panel
                {
                    Tag = "card",
                    Width = cardWidth,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = ThemePalette.ScalePadding(form, 12, 9, 12, 9),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
                };
                var box = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Dock = DockStyle.Fill };
                string badge = f.Severity switch
                {
                    FanFindingSeverity.Critical => "🔴 ",
                    FanFindingSeverity.Warning => "🟠 ",
                    _ => "🟢 "
                };
                var titleLbl = new Label
                {
                    Text = badge + f.Title,
                    Font = ThemePalette.BoldFont,
                    Tag = f.Severity == FanFindingSeverity.Critical ? "danger" : f.Severity == FanFindingSeverity.Warning ? "warning" : "accent",
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                    Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
                };
                var bodyLbl = new Label
                {
                    Text = f.Details,
                    AutoSize = true,
                    MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0),
                    Margin = new Padding(0)
                };
                box.Controls.AddRange([titleLbl, bodyLbl]);
                if (string.Equals(f.SuggestedActionId, "open_cooling_check", StringComparison.Ordinal))
                {
                    var btnCoolingCheck = new Button
                    {
                        Name = "btnOpenCoolingCheckFromNoise",
                        Text = L.T("🌡 Проверить охлаждение (Полный Комбо)…", "🌡 Check cooling (Full Combo)…", "🌡 检测散热（完整组合）…"),
                        Tag = "primary",
                        Font = ThemePalette.SmallFont,
                        AutoSize = true,
                        Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3),
                        Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 0)
                    };
                    btnCoolingCheck.Click += (_, _) =>
                    {
                        if (isTestMode) return;
                        onRequestOpenCoolingCheck?.Invoke();
                        form.Close();
                    };
                    box.Controls.Add(btnCoolingCheck);
                }
                card.Controls.Add(box);
                detailsPanel.Controls.Add(card);
            }

            // Топ процессов CPU + dGPU
            var procCard = new Panel
            {
                Tag = "card",
                Width = cardWidth,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = ThemePalette.ScalePadding(form, 12, 9, 12, 9),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
            };
            var procLines = new List<string>();
            if (s.TopCpuProcesses.Count == 0)
                procLines.Add(L.T("Заметной нагрузки CPU по процессам нет.", "No notable per-process CPU load.", "暂无显著进程 CPU 占用。"));
            else
                foreach (var p in s.TopCpuProcesses)
                    procLines.Add($"• {p.ProcessName} (PID {p.Pid}) — {p.CpuPercent:0.0}%{(string.IsNullOrEmpty(p.KnownRole) ? "" : $"  [{p.KnownRole}]")}");
            if (s.ActiveDgpuProcesses.Count > 0)
                procLines.Add(L.T($"dGPU процессы: {string.Join(", ", s.ActiveDgpuProcesses)}", $"dGPU processes: {string.Join(", ", s.ActiveDgpuProcesses)}", $"独显进程：{string.Join(", ", s.ActiveDgpuProcesses)}"));

            var procBox = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Tag = "card", Dock = DockStyle.Fill };
            procBox.Controls.Add(new Label
            {
                Text = L.T("Топ процессов в момент замера:", "Top processes during sample:", "采样期间主要进程："),
                Font = ThemePalette.BoldFont,
                Tag = "accent",
                AutoSize = true,
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
            });
            procBox.Controls.Add(new Label
            {
                Text = string.Join(Environment.NewLine, procLines),
                AutoSize = true,
                MaximumSize = new Size(cardWidth - ThemePalette.Scale(form, 24), 0)
            });
            procCard.Controls.Add(procBox);
            detailsPanel.Controls.Add(procCard);

            stack.Controls.Add(detailsPanel);

            SyncApplySelectedButton();
            ThemePalette.Apply(stack);
            stack.ResumeLayout(true);
        }

        async Task RunSingleScanAsync(bool allowElevationForSensors = false)
        {
            activeCts?.Cancel();
            activeCts?.Dispose();
            activeCts = new CancellationTokenSource();
            var tok = activeCts.Token;

            btnScanNow.Enabled = false;
            btnWatch30.Enabled = false;
            btnReadSensorsAdmin.Enabled = false;
            lblStatus.Text = L.T("Идёт замер процессов и датчиков (~2 секунды)...", "Sampling processes and sensors (~2 seconds)...", "正在采样进程与传感器（约 2 秒）...");
            try
            {
                var snapTask = CaptureSnapshotAsync(tok, allowElevationForSensors);
                var bootTask = Task.Run(ReadWindowsBootPerformance, tok);
                await Task.WhenAll(snapTask, bootTask);
                if (tok.IsCancellationRequested || form.IsDisposed) return;
                lastBootReport = bootTask.Result;
                RenderResults(snapTask.Result, EvaluateFindings(snapTask.Result));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!form.IsDisposed)
                    lblStatus.Text = ex.Message;
            }
            finally
            {
                if (!form.IsDisposed)
                {
                    btnScanNow.Enabled = true;
                    btnWatch30.Enabled = true;
                    btnReadSensorsAdmin.Enabled = true;
                }
            }
        }

        async Task RunSpikeMonitor30Async()
        {
            activeCts?.Cancel();
            activeCts?.Dispose();
            activeCts = new CancellationTokenSource();
            var tok = activeCts.Token;

            btnScanNow.Enabled = false;
            btnWatch30.Enabled = false;
            btnReadSensorsAdmin.Enabled = false;
            btnApplySelected.Enabled = false;

            try
            {
                lblStatus.Text = L.T(
                    "Мониторинг 30 сек: снимите базовый замер, затем подключите зарядку (AC) или дождитесь шума...",
                    "30s Spike Monitor: taking baseline, now plug in AC charger or wait for fan noise...",
                    "30 秒监测已启动：先记录基线，随后可插入电源或等待风扇起转...");

                var baseline = await CaptureSnapshotAsync(tok);
                if (tok.IsCancellationRequested || form.IsDisposed) return;
                RenderResults(baseline, EvaluateFindings(baseline), L.T(
                    "База снята. Мониторинг активен (можно подключать/отключать зарядку)...",
                    "Baseline captured. Monitoring live changes (plug/unplug AC now)...",
                    "基线已记录。正在实时监测变化（现在可插拔充电器）..."));

                var latest = baseline;
                var tracker = new SpikeMonitorTracker(baseline);
                long deadline = Environment.TickCount64 + 30_000;
                while (Environment.TickCount64 < deadline && !tok.IsCancellationRequested && !form.IsDisposed)
                {
                    var cur = await CaptureSnapshotAsync(tok);
                    if (tok.IsCancellationRequested || form.IsDisposed) return;

                    latest = cur;
                    var deltas = tracker.RecordSample(cur);

                    int secLeft = Math.Max(0, (int)Math.Ceiling((deadline - Environment.TickCount64) / 1000.0));
                    if (secLeft == 0)
                        break;

                    var shownEvents = deltas.Count > 0 ? deltas : tracker.GetSummaryEvents();
                    string banner = shownEvents.Count > 0
                        ? L.T($"⚡ Пойман триггер (осталось {secLeft} с): {string.Join("; ", shownEvents)}.",
                            $"⚡ Trigger caught ({secLeft}s left): {string.Join("; ", shownEvents)}.",
                            $"⚡ 捕获到触发因素（剩余 {secLeft} 秒）：{string.Join("；", shownEvents)}。")
                        : L.T($"Мониторинг... осталось {secLeft} с (резких скачков пока нет).",
                            $"Monitoring... {secLeft}s left (no sharp spike yet).",
                            $"监测中... 剩余 {secLeft} 秒（暂未发现明显突变）。");

                    RenderResults(cur, EvaluateFindings(cur), banner);
                }

                if (!tok.IsCancellationRequested && !form.IsDisposed)
                    RenderResults(latest, EvaluateFindings(latest), BuildSpikeMonitorFinalBanner(tracker.GetSummaryEvents()));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!form.IsDisposed)
                    lblStatus.Text = ex.Message;
            }
            finally
            {
                if (!form.IsDisposed)
                {
                    btnScanNow.Enabled = true;
                    btnWatch30.Enabled = true;
                    btnReadSensorsAdmin.Enabled = true;
                    SyncApplySelectedButton();
                }
            }
        }

        btnScanNow.Click += async (_, _) => await RunSingleScanAsync(allowElevationForSensors: true);
        btnWatch30.Click += async (_, _) => await RunSpikeMonitor30Async();
        btnReadSensorsAdmin.Click += async (_, _) =>
        {
            btnReadSensorsAdmin.Enabled = false;
            try
            {
                await PrivilegedHardware.TryReadSensorsInteractiveAsync();
                if (!form.IsDisposed)
                    await RunSingleScanAsync(allowElevationForSensors: false);
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                notify(L.T("Запрос прав администратора отменён.", "Administrator prompt cancelled.", "已取消管理员授权。"));
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to read sensors as admin", ex);
                notify(ex.Message);
            }
            finally
            {
                if (!form.IsDisposed)
                    btnReadSensorsAdmin.Enabled = true;
            }
        };
        btnCopyReport.Click += (_, _) =>
        {
            if (lastSnapshot is null || lastFindings is null) return;
            if (ThemePalette.TrySetClipboardText(FormatForumReport(lastSnapshot, lastFindings)))
                notify(L.T("Отчёт диагностики скопирован в буфер обмена.", "Diagnostic report copied to clipboard.", "诊断报告已复制到剪贴板。"));
            else
                notify(L.T("Не удалось скопировать отчёт: буфер обмена занят.", "Clipboard is busy — could not copy report.", "剪贴板被占用，无法复制报告。"));
        };

        btnApplySelected.Click += async (_, _) =>
        {
            var selected = fixCheckboxes.Where(x => x.Box.Checked).Select(x => x.Option).ToList();
            if (selected.Count == 0)
                return;

            btnApplySelected.Enabled = false;
            btnScanNow.Enabled = false;
            btnWatch30.Enabled = false;
            int doneCount = 0;

            try
            {
                var serviceTargets = selected
                    .Select(o => o.TargetServiceName)
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .Cast<string>()
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                if (serviceTargets.Length > 0)
                {
                    if (await IdleTriggerService.TryControlServicesAsync(serviceTargets, start: false, Elevation.Interactive))
                        doneCount += serviceTargets.Length;
                }

                foreach (var opt in selected.Where(o => o.TargetServiceName is null))
                {
                    switch (opt.Id)
                    {
                        case "fix_igpu_battery":
                            GpuController.ApplyIntegratedGpuPowerMode(GpuController.IntegratedGpuPowerMode.MaxBattery, persist: true);
                            doneCount++;
                            break;
                        case "fix_gamedvr":
                            if (IdleTriggerService.DisableGameDvrBackgroundCapture())
                                doneCount++;
                            break;
                        case "fix_transparency":
                            if (IdleTriggerService.SetWindowsTransparency(false))
                                doneCount++;
                            break;
                        case "fix_refresh_60":
                            if (GpuController.SetDisplayRefreshRate(false) > 0)
                                doneCount++;
                            break;
                        case "limit_turbo":
                            GpuController.TurboBoostMode = GpuController.CpuTurboMode.Efficient;
                            GpuController.ApplyTurboBoostPolicy();
                            doneCount++;
                            break;
                        case "fix_min_cpu_state":
                            if (GpuController.SetActiveMinProcessorStatePercent(5))
                                doneCount++;
                            break;
                        case "fix_pcie_aspm":
                            if (GpuController.SetActivePcieAspmMode(2))
                                doneCount++;
                            break;
                        case "dust_clean":
                            bool dustOk = false;
                            await HardwareCommand.ApplyAsync(
                                () => PrivilegedHardware.TryRunDustCleanTaskAsync(true),
                                "--set-dust-clean",
                                "True",
                                L.T("Не удалось запустить продувку вентиляторов.", "Failed to start fan dust cleaning.", "无法启动风扇除尘模式。"),
                                () => { HardwareSettings.DustCleanActive = true; dustOk = true; });
                            if (dustOk) doneCount++;
                            break;
                        case "disable_charge_turbo":
                            bool turboOffOk = false;
                            await HardwareCommand.ApplyAsync(
                                () => PrivilegedHardware.TryRunChargeTurboTaskAsync(false),
                                "--set-charge-turbo",
                                "False",
                                L.T("Не удалось отключить Charge Turbo.", "Failed to disable Charge Turbo.", "无法关闭极速充电。"),
                                () => { HardwareSettings.ChargeTurboEnabled = false; turboOffOk = true; });
                            if (turboOffOk) doneCount++;
                            break;
                        case "quiet_profile":
                            applyQuietProfile?.Invoke();
                            doneCount++;
                            break;
                    }
                }

                notify(L.T(
                    $"Применено выбранных исправлений: {doneCount} из {selected.Count}.",
                    $"Applied {doneCount} of {selected.Count} selected fixes.",
                    $"已应用 {doneCount}/{selected.Count} 项所选修复。"));
                await Task.Delay(500);
                if (form.IsDisposed)
                    return;
                await RunSingleScanAsync();
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to apply selective fan noise fixes", ex);
                notify(ex.Message);
                if (!form.IsDisposed)
                {
                    btnScanNow.Enabled = true;
                    btnWatch30.Enabled = true;
                    SyncApplySelectedButton();
                }
            }
        };

        void SyncWrapWidths()
        {
            int w = Math.Max(ThemePalette.Scale(form, 360), outer.ClientSize.Width - ThemePalette.Scale(form, 16));
            lblIntro.MaximumSize = new Size(w, 0);
            lblStatus.MaximumSize = new Size(w - ThemePalette.Scale(form, 24), 0);
            if (lastSnapshot is not null && lastFindings is not null)
                RenderResults(lastSnapshot, lastFindings, lastMonitorBanner);
        }

        if (isTestMode && testSnapshot is not null)
        {
            RenderResults(testSnapshot, EvaluateFindings(testSnapshot));
        }

        form.Shown += async (_, _) =>
        {
            form.Activate();
            SyncWrapWidths();
            if (!isTestMode)
                await RunSingleScanAsync(allowElevationForSensors: true);
        };
        form.Resize += (_, _) => SyncWrapWidths();
        form.FormClosed += (_, _) =>
        {
            var cts = activeCts;
            activeCts = null;
            cts?.Cancel();
            cts?.Dispose();
        };

        return form;
    }

    internal static string BuildConciseVerdict(FanDiagnosticSnapshot s, IReadOnlyList<FanNoiseFinding> findings)
    {
        var issues = findings.Where(f => f.Severity != FanFindingSeverity.Ok).ToList();
        string headline = issues.Count == 0
            ? L.T("✓ Всё тихо и в норме — активных источников нагрева нет", "✓ Cool & quiet — no active heat triggers found", "✓ 运行安静正常，未发现明显发热源")
            : L.T($"⚠ Найдено причин ({issues.Count}): {issues[0].Title}", $"⚠ {issues.Count} issue(s) found: {issues[0].Title}", $"⚠ 发现 {issues.Count} 项原因：{issues[0].Title}");

        string gpuShort = !s.HasDiscreteNvidiaGpu
            ? "iGPU"
            : !s.DgpuEnabled
                ? L.T("dGPU выкл", "dGPU off", "独显关")
                : s.DgpuWakePingPong
                    ? L.T("dGPU D0↔D3", "dGPU D0↔D3", "独显唤醒循环")
                    : s.DgpuSleeping
                        ? L.T("dGPU спит", "dGPU D3", "独显休眠")
                        : L.T("dGPU активна", "dGPU ON", "独显唤醒");
        int? temp = s.CpuTempC ?? s.AcpiTempC;
        string tempPart = temp.HasValue ? $" • {temp}°C" : "";
        string fanPart = (s.Fan1Rpm.HasValue || s.Fan2Rpm.HasValue)
            ? $" • {s.Fan1Rpm?.ToString() ?? "?"}/{s.Fan2Rpm?.ToString() ?? "?"} RPM"
            : "";
        string acPart = s.BatteryWatts.HasValue
            ? $" • {(s.OnAc ? "AC" : L.T("Бат.", "Bat", "电池"))} {(s.BatteryWatts.Value > 0 ? "+" : "")}{s.BatteryWatts.Value:0.0} {L.T("Вт", "W", "W")}"
            : "";

        return $"{headline}\nCPU {s.TotalCpuPercent:0.0}%{tempPart}{fanPart} • {gpuShort}{acPart}";
    }

    internal static string GetToggleDetailsButtonText(bool expanded, int detailCount) => expanded
        ? L.T("Свернуть подробности ▴", "Hide details ▴", "收起详情 ▴")
        : L.T($"Подробности ({detailCount}) ▾", $"Details ({detailCount}) ▾", $"查看详情 ({detailCount}) ▾");

    /// <summary>
    /// Агрегирует всплески 30-секундного монитора по категориям, сохраняя пиковое
    /// значение по каждой категории вместо дублирования строк с разными десятыми.
    /// </summary>
    internal sealed class SpikeMonitorTracker
    {
        private readonly FanDiagnosticSnapshot _baseline;
        private readonly Dictionary<string, string> _summaryByCategory = new(StringComparer.Ordinal);
        private double _peakWatts = double.MinValue;
        private double _peakCpu = double.MinValue;

        internal SpikeMonitorTracker(FanDiagnosticSnapshot baseline) => _baseline = baseline;

        internal List<string> RecordSample(FanDiagnosticSnapshot cur)
        {
            var deltas = new List<string>();

            if (cur.OnAc != _baseline.OnAc)
            {
                string acText = cur.OnAc
                    ? L.T("подключена зарядка AC", "AC charger plugged in", "已接通电源")
                    : L.T("переход на батарею", "switched to battery", "已切换至电池");
                deltas.Add(acText);
                _summaryByCategory["ac"] = acText;
            }

            if (cur.BatteryWatts.HasValue && _baseline.BatteryWatts.HasValue
                && cur.BatteryWatts.Value - _baseline.BatteryWatts.Value >= 15.0)
            {
                double baseW = _baseline.BatteryWatts.Value;
                double curW = cur.BatteryWatts.Value;
                deltas.Add(FormatChargeJump(baseW, curW));
                if (curW > _peakWatts)
                {
                    _peakWatts = curW;
                    _summaryByCategory["watts"] = FormatChargeJump(baseW, _peakWatts);
                }
            }

            if (cur.TotalCpuPercent - _baseline.TotalCpuPercent >= 12.0)
            {
                double baseCpu = _baseline.TotalCpuPercent;
                double curCpu = cur.TotalCpuPercent;
                deltas.Add(FormatCpuJump(baseCpu, curCpu));
                if (curCpu > _peakCpu)
                {
                    _peakCpu = curCpu;
                    _summaryByCategory["cpu"] = FormatCpuJump(baseCpu, _peakCpu);
                }
            }

            if (_baseline.DgpuSleeping && !cur.DgpuSleeping)
            {
                string gpuText = L.T("проснулась дискретная dGPU", "discrete dGPU woke up", "独立显卡已唤醒");
                deltas.Add(gpuText);
                _summaryByCategory["dgpu"] = gpuText;
            }

            return deltas;
        }

        internal List<string> GetSummaryEvents() => [.. _summaryByCategory.Values];

        private static string FormatChargeJump(double baselineWatts, double currentWatts) => L.T(
            $"ток заряда вырос с {baselineWatts:0.0} до +{currentWatts:0.0} Вт",
            $"charge power jumped from {baselineWatts:0.0} to +{currentWatts:0.0} W",
            $"充电功率从 {baselineWatts:0.0} 升至 +{currentWatts:0.0} 瓦");

        private static string FormatCpuJump(double baselineCpu, double currentCpu) => L.T(
            $"нагрузка CPU выросла с {baselineCpu:0.0}% до {currentCpu:0.0}%",
            $"CPU load jumped from {baselineCpu:0.0}% to {currentCpu:0.0}%",
            $"CPU 负载从 {baselineCpu:0.0}% 升至 {currentCpu:0.0}%");
    }
}
