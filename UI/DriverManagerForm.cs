using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Окно обновлений BIOS, MagicTray и драйверов HONOR:
/// современный карточный интерфейс с сортировкой от наиболее важных к второстепенным,
/// кратким описанием назначения каждого драйвера, фильтром обновлений и бэкапом.
/// </summary>
internal sealed class DriverManagerForm : Form
{
    private sealed record DriverRow(
        DriverComponent Component,
        Control RowPanel,
        Label DateLabel,
        LinkLabel VersionLink,
        bool HasUpdate);

    private static readonly Lock UpdateCheckLock = new();
    private static Task<DriverCheckResult>? _firstDriverCheckTask;
    private static Task<ApplicationUpdateCheck?>? _firstAppCheckTask;

    private static readonly Font TitleFont = new("Segoe UI", 11F, FontStyle.Bold);
    private static readonly Font SectionFont = new("Segoe UI", 9.25F, FontStyle.Bold);
    private static readonly Font BaseFont = new("Segoe UI", 9F);
    private static readonly Font BoldFont = new("Segoe UI", 9F, FontStyle.Bold);
    private static readonly Font SmallFont = new("Segoe UI", 8.25F);
    private static readonly Font BadgeFont = new("Segoe UI", 7.75F, FontStyle.Bold);
    private static readonly Font LinkFont = new("Segoe UI", 9F, FontStyle.Bold);

    private readonly DriverUpdateService _service = new();
    private readonly ApplicationUpdateService _applicationUpdateService = new();
    private readonly ThemeColors _colors = ThemePalette.Current;

    private readonly Label _modelHeader = new();
    private readonly Label _statusLabel = new();
    private readonly CheckBox _onlyUpdatesCheck = new();
    private readonly Button _updateAllButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _exportButton = new();
    private readonly Button _importButton = new();

    private readonly Panel _scrollHost = new BufferedScrollPanel();
    private readonly VerticalStackPanel _cardsStack = new();
    private readonly ProgressBar _progress = new();
    private readonly TextBox _serialBox = new();
    private readonly Button _copySerialButton = new();
    private readonly ThemePalette.WrappedToolTip _toolTip = new();

    private readonly Color _okColor = Color.FromArgb(16, 185, 129);
    private readonly Color _updateColor = Color.FromArgb(239, 68, 68);
    private readonly Color _highPrioBg;
    private readonly Color _midPrioBg;
    private readonly Color _lowPrioBg;

    private CancellationTokenSource? _scanCancellation;
    private readonly CancellationTokenSource _transferCancellation = new();
    private Task<IReadOnlyList<DriverComponent>>? _initialComponentsTask;
    private IReadOnlyList<DriverComponent> _components = [];
    private IReadOnlyList<DriverUpdate> _lastUpdates = [];
    private ApplicationUpdateCheck? _lastAppCheck;
    private bool _initialListRendered;
    private bool _optionalExpanded;
    private bool _screenshotMode;
    private readonly Dictionary<int, DriverRow> _driverRows = [];
    private readonly Dictionary<(int ComponentId, string Version), string> _downloadedPaths = [];
    private LinkLabel? _applicationVersion;
    private ApplicationUpdate? _requestedApplicationUpdate;
    private bool _downloadInProgress;
    private bool _isFormClosed;

    internal DriverManagerForm(Task<IReadOnlyList<DriverComponent>>? initialComponentsTask = null)
    {
        _ = ProcessEfficiency.OptCurrentThreadOutOfEfficiencyMode();
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        SuspendLayout();
        try
        {
        _initialComponentsTask = initialComponentsTask;
        _highPrioBg = _colors.IsDark ? Color.FromArgb(78, 38, 42) : Color.FromArgb(254, 226, 226);
        _midPrioBg = _colors.IsDark ? Color.FromArgb(35, 58, 86) : Color.FromArgb(219, 234, 254);
        _lowPrioBg = _colors.IsDark ? Color.FromArgb(52, 56, 66) : Color.FromArgb(232, 236, 242);

        Text = ShouldScanVendorDriverCatalog(HardwareCapabilities.Current)
            ? L.T("MagicTray — Обновления и драйверы", "MagicTray — Updates & Drivers", "MagicTray — 更新与驱动")
            : L.T("MagicTray — Обновления программы", "MagicTray — App Updates", "MagicTray — 应用更新");
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowIcon = false;
        Font = BaseFont;
        BackColor = _colors.Background;
        ForeColor = _colors.Foreground;
        MinimumSize = ThemePalette.ScaleSize(this, 760, 520);
        ClientSize = ThemePalette.ScaleSize(this, 960, 640);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Dock = DockStyle.Fill,
            BackColor = _colors.Background,
            Padding = new Padding(12, 10, 12, 10)
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        layout.Controls.Add(BuildHeaderPanel(), 0, 0);
        layout.Controls.Add(BuildScrollListPanel(), 0, 1);

        _progress.Dock = DockStyle.Fill;
        _progress.Height = 4;
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.Visible = false;
        _progress.Margin = new Padding(0, 6, 0, 2);
        layout.Controls.Add(_progress, 0, 2);

        layout.Controls.Add(BuildFooterPanel(), 0, 3);
        Controls.Add(layout);
        }
        finally
        {
            ResumeLayout(true);
        }
        ThemePalette.ClampFormToWorkingArea(this);

        _updateAllButton.Click += async (_, _) => await RunUiActionAsync(UpdateAllAsync, "Batch driver update failed");
        _refreshButton.Click += async (_, _) => await RunUiActionAsync(() => ScanAsync(force: true), "Manual driver scan failed");
        _exportButton.Click += async (_, _) => await RunUiActionAsync(ExportDriversAsync, "Driver export failed");
        _importButton.Click += async (_, _) => await RunUiActionAsync(ImportDriversAsync, "Driver import failed");
        _onlyUpdatesCheck.CheckedChanged += (_, _) => RenderRows(_components, _lastUpdates, _lastAppCheck);

        _refreshButton.Enabled = false;
        Shown += (_, _) =>
        {
            ThemePalette.ApplyTitleBar(Handle, _colors.IsDark);
            BeginInvoke(async () => await RunUiActionAsync(InitializeAsync, "Driver manager initialization failed"));
        };
        FormClosed += (_, _) =>
        {
            _isFormClosed = true;
            var scanCts = _scanCancellation;
            _scanCancellation = null;
            if (scanCts is not null)
            {
                try { scanCts.Cancel(); } catch (ObjectDisposedException) { }
                try { scanCts.Dispose(); } catch (ObjectDisposedException) { }
            }
            try { _transferCancellation.Cancel(); } catch (ObjectDisposedException) { }
            try { _transferCancellation.Dispose(); } catch (ObjectDisposedException) { }
            _toolTip.Dispose();
            ProcessEfficiency.TrimWorkingSet();
        };
    }

    private async Task RunUiActionAsync(Func<Task> action, string logContext)
    {
        try
        {
            await action();
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            AppLog.Error(logContext, exception);
        }
    }

    private bool TryGetTransferToken(out CancellationToken token)
    {
        if (_isFormClosed || IsDisposed)
        {
            token = CancellationToken.None;
            return false;
        }
        try
        {
            token = _transferCancellation.Token;
            return true;
        }
        catch (ObjectDisposedException)
        {
            token = CancellationToken.None;
            return false;
        }
    }

    private Control BuildHeaderPanel()
    {
        var card = new Panel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = _colors.Surface,
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0, 0, 0, 10)
        };
        card.Paint += (_, e) =>
        {
            using var pen = new Pen(_colors.Border, 1f);
            e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
        };

        var grid = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 3,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = _colors.Surface
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        bool hasVendorCatalog = ShouldScanVendorDriverCatalog(HardwareCapabilities.Current);
        _modelHeader.Text = hasVendorCatalog
            ? $"{ReadModel()}  •  {L.T("Обновления MagicTray, драйверов и BIOS", "MagicTray, Drivers & BIOS Updates", "MagicTray、驱动与 BIOS 更新")}"
            : $"{ReadModel()}  •  {L.T("Обновления MagicTray", "MagicTray Updates", "MagicTray 更新")}";
        _modelHeader.Font = TitleFont;
        _modelHeader.ForeColor = _colors.Foreground;
        _modelHeader.AutoSize = true;
        _modelHeader.Margin = new Padding(0, 0, 0, S(2));

        _statusLabel.Text = L.T("Проверка обновлений MagicTray…", "Checking MagicTray updates…", "正在检查 MagicTray 更新…");
        _statusLabel.Font = BoldFont;
        _statusLabel.ForeColor = _colors.MutedForeground;
        _statusLabel.AutoSize = true;
        _statusLabel.Margin = new Padding(0, S(2), 0, S(8));

        var actions = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0)
        };

        _updateAllButton.Enabled = false;
        StyleHeaderButton(_updateAllButton, L.T("Обновить всё", "Update all", "全部更新"),
            L.T("Скачать и проверить все доступные обновления драйверов (и по желанию установить по очереди).", "Download and verify all available updates (and optionally run installers sequentially).", "下载并验证所有可用更新（可选按顺序安装）。"), primary: false);
        StyleHeaderButton(_refreshButton, L.T("Проверить", "Check", "检查更新"),
            L.T("Заново сверить версии с сервером HONOR и GitHub.", "Re-check versions against HONOR servers and GitHub.", "重新从 HONOR 服务器和 GitHub 检查版本。"), primary: true);
        StyleHeaderButton(_exportButton, L.T("Экспорт .zip", "Export .zip", "导出 .zip"),
            L.T("Сохранить все сторонние драйверы системы в один ZIP-архив.", "Export all installed third-party drivers to a single ZIP archive.", "将所有第三方驱动导出为一个 ZIP 存档。"));
        StyleHeaderButton(_importButton, L.T("Импорт", "Import", "导入"),
            L.T("Установить драйверы из ZIP-архива или INF-файла.", "Install drivers from a ZIP archive or INF file.", "从 ZIP 存档或 INF 文件安装驱动。"));

        _onlyUpdatesCheck.Text = L.T("Только обновления", "Updates only", "仅显示更新");
        _onlyUpdatesCheck.AutoSize = true;
        _onlyUpdatesCheck.ForeColor = _colors.Foreground;
        _onlyUpdatesCheck.Margin = new Padding(S(8), S(6), 0, 0);

        _updateAllButton.Visible = hasVendorCatalog;
        _onlyUpdatesCheck.Visible = hasVendorCatalog;
        actions.Controls.AddRange([_updateAllButton, _refreshButton, _exportButton, _importButton, _onlyUpdatesCheck]);

        grid.Controls.Add(_modelHeader, 0, 0);
        grid.Controls.Add(_statusLabel, 0, 1);
        grid.Controls.Add(actions, 0, 2);

        card.Controls.Add(grid);
        return card;
    }

    private void StyleHeaderButton(Button btn, string text, string tip, bool primary = false)
    {
        btn.Text = text;
        btn.AutoSize = true;
        btn.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        btn.FlatStyle = FlatStyle.Flat;
        btn.FlatAppearance.BorderSize = 1;
        btn.FlatAppearance.BorderColor = primary ? _colors.Accent : _colors.Border;
        btn.BackColor = primary ? _colors.Accent : _colors.ButtonBack;
        btn.ForeColor = primary ? Color.White : _colors.Foreground;
        btn.FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Light(_colors.Accent, 0.1f) : _colors.ButtonHover;
        btn.Padding = new Padding(10, 4, 10, 4);
        btn.Margin = new Padding(0, 2, 6, 0);
        btn.Cursor = Cursors.Hand;
        _toolTip.SetToolTip(btn, tip);
    }

    private Control BuildScrollListPanel()
    {
        var frame = new BufferedPanel
        {
            Dock = DockStyle.Fill,
            BackColor = _colors.Border,
            Padding = new Padding(1),
            Margin = new Padding(0)
        };

        _scrollHost.Dock = DockStyle.Fill;
        _scrollHost.AutoScroll = true;
        _scrollHost.BackColor = _colors.Surface;
        _scrollHost.Padding = Padding.Empty;
        _scrollHost.VerticalScroll.SmallChange = S(20);
        _scrollHost.VerticalScroll.LargeChange = S(140);

        _cardsStack.Dock = DockStyle.Top;
        _cardsStack.BackColor = _colors.Surface;
        _cardsStack.Padding = new Padding(S(8), S(6), S(8), S(8));

        _scrollHost.ClientSizeChanged += (_, _) => SyncCardsStackWidth();
        _scrollHost.Controls.Add(_cardsStack);
        frame.Controls.Add(_scrollHost);
        return frame;
    }

    private void SyncCardsStackWidth()
    {
        int targetW = Math.Max(1, _scrollHost.ClientSize.Width);
        if (_cardsStack.Width != targetW)
            _cardsStack.Width = targetW;
    }

    private Control BuildFooterPanel()
    {
        var footer = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = _colors.Background,
            Margin = new Padding(0, 8, 0, 0)
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var legendFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 12, 0)
        };
        legendFlow.Controls.Add(BuildLegendItem(_okColor, L.T("Актуально", "Up to date", "已是最新")));
        legendFlow.Controls.Add(BuildLegendItem(_updateColor, L.T("Есть обновление (клик — скачать)", "Update available (click to download)", "有可用更新（点击下载）")));
        legendFlow.Controls.Add(BuildLegendItem(_colors.MutedForeground, L.T("Версия не определена", "Local version unknown", "本地版本未知")));

        var serialFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0)
        };
        serialFlow.Controls.Add(new Label
        {
            Text = L.T("S/N:", "S/N:", "序列号："),
            Font = BoldFont,
            ForeColor = _colors.MutedForeground,
            AutoSize = true,
            Margin = new Padding(0, 5, 6, 0)
        });

        _serialBox.Text = "...";
        _serialBox.ReadOnly = true;
        _serialBox.Width = S(160);
        _serialBox.BorderStyle = BorderStyle.FixedSingle;
        _serialBox.BackColor = _colors.InputBackground;
        _serialBox.ForeColor = _colors.Foreground;
        _serialBox.Margin = new Padding(0, 2, 6, 0);

        _copySerialButton.Text = L.T("Копировать", "Copy", "复制");
        _copySerialButton.AutoSize = true;
        _copySerialButton.FlatStyle = FlatStyle.Flat;
        _copySerialButton.FlatAppearance.BorderColor = _colors.Border;
        _copySerialButton.BackColor = _colors.ButtonBack;
        _copySerialButton.ForeColor = _colors.Foreground;
        _copySerialButton.Padding = new Padding(8, 2, 8, 2);
        _copySerialButton.Cursor = Cursors.Hand;
        _copySerialButton.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_serialBox.Text) && _serialBox.Text is not "..." and not "—")
            {
                if (ThemePalette.TrySetClipboardText(_serialBox.Text))
                    ExtendedTools.Notify(L.T("Серийный номер скопирован.", "Serial number copied.", "序列号已复制。"));
                else
                    ExtendedTools.Notify(L.T("Не удалось скопировать: буфер обмена занят.", "Clipboard is busy — could not copy.", "剪贴板被占用，无法复制。"));
            }
        };

        serialFlow.Controls.Add(_serialBox);
        serialFlow.Controls.Add(_copySerialButton);

        footer.Controls.Add(legendFlow, 0, 0);
        footer.Controls.Add(serialFlow, 1, 0);
        return footer;
    }

    private Control BuildLegendItem(Color dotColor, string text)
    {
        var p = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0, 0, 14, 0)
        };
        var dot = new Label
        {
            Text = "●",
            ForeColor = dotColor,
            Font = BoldFont,
            AutoSize = true,
            Margin = new Padding(0, 0, 3, 0)
        };
        var lbl = new Label
        {
            Text = text,
            ForeColor = _colors.MutedForeground,
            Font = SmallFont,
            AutoSize = true,
            Margin = new Padding(0, 1, 0, 0)
        };
        p.Controls.Add(dot);
        p.Controls.Add(lbl);
        return p;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var initialTask = _initialComponentsTask;
        if (initialTask is not { IsCompletedSuccessfully: true }) return;
        _initialComponentsTask = null;
        _components = initialTask.Result;
        RenderRows(_components, [], null);
        SetCheckingLabel();
    }

    internal static bool ShouldScanVendorDriverCatalog(HardwareProfile profile)
        => profile.HasHonorWmi || profile.IsHonorOrHuaweiDevice;

    private async Task InitializeAsync()
    {
        if (_screenshotMode)
            return;
        _ = LoadSerialNumberAsync();
        await ScanAsync(force: false);
    }

    private async Task EnsureInitialDriverListLoadedAsync(CancellationToken cancellation)
    {
        if (_components.Count > 0)
            return;
        var initialTask = Interlocked.Exchange(ref _initialComponentsTask, null);
        try
        {
            _components = initialTask is null
                ? await _service.BuildDeviceListAsync(cancellation)
                : await initialTask.WaitAsync(cancellation);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            AppLog.Error("Initial driver device inventory failed; retrying", exception);
            _components = await _service.BuildDeviceListAsync(cancellation);
        }
    }

    private void SetCheckingLabel()
    {
        _statusLabel.Text = ShouldScanVendorDriverCatalog(HardwareCapabilities.Current)
            ? L.T("Этап 2/2: проверка драйверов и BIOS…", "Step 2/2: checking drivers & BIOS…", "第 2/2 步：正在检查驱动与 BIOS…")
            : L.T("Проверка обновлений MagicTray…", "Checking MagicTray updates…", "正在检查 MagicTray 更新…");
        _statusLabel.ForeColor = _colors.Accent;
    }

    private async Task LoadSerialNumberAsync()
    {
        try
        {
            var serialNumber = await Task.Run(ReadSerialNumber);
            if (!IsDisposed) _serialBox.Text = serialNumber;
        }
        catch (Exception exception)
        {
            AppLog.Error("BIOS serial number lookup failed", exception);
            if (!IsDisposed) _serialBox.Text = "—";
        }
    }

    private Task<ApplicationUpdateCheck?> GetAppUpdateCheckTask(bool force)
    {
        lock (UpdateCheckLock)
        {
            if (!force && _firstAppCheckTask is { } cached)
            {
                bool unusable = cached.IsFaulted
                    || cached.IsCanceled
                    || (cached.IsCompletedSuccessfully && cached.Result is null);
                if (!unusable)
                    return cached;
                _firstAppCheckTask = null;
            }
            _firstAppCheckTask = Task.Run(() => _applicationUpdateService.CheckAsync());
            return _firstAppCheckTask;
        }
    }

    private Task<DriverCheckResult> GetDriverUpdateCheckTask(bool force, IReadOnlyList<DriverComponent> components)
    {
        lock (UpdateCheckLock)
        {
            if (!force && _firstDriverCheckTask is { } cached)
            {
                bool unusable = cached.IsFaulted
                    || cached.IsCanceled
                    || (cached.IsCompletedSuccessfully && !cached.Result.IsComplete);
                if (!unusable)
                    return cached;
                _firstDriverCheckTask = null;
            }
            _firstDriverCheckTask = Task.Run(() => _service.CheckAsync(components));
            return _firstDriverCheckTask;
        }
    }

    private async Task ScanAsync(bool force)
    {
        if (_isFormClosed || IsDisposed)
            return;

        var previousScan = _scanCancellation;
        _scanCancellation = null;
        if (previousScan is not null)
        {
            try { previousScan.Cancel(); } catch (ObjectDisposedException) { }
            try { previousScan.Dispose(); } catch (ObjectDisposedException) { }
        }

        if (_isFormClosed || IsDisposed)
            return;

        _scanCancellation = new CancellationTokenSource();
        var cancellation = _scanCancellation.Token;
        bool hasVendorCatalog = ShouldScanVendorDriverCatalog(HardwareCapabilities.Current);
        SetBusy(true);
        _statusLabel.Text = hasVendorCatalog
            ? L.T("Этап 1/2: проверка обновлений MagicTray…", "Step 1/2: checking MagicTray updates…", "第 1/2 步：正在检查 MagicTray 更新…")
            : L.T("Проверка обновлений MagicTray…", "Checking MagicTray updates…", "正在检查 MagicTray 更新…");
        _statusLabel.ForeColor = _colors.Accent;
        if (!_initialListRendered)
            RenderRows(_components, _lastUpdates, _lastAppCheck);
        try
        {
            // Этап 1: сначала проверяем саму MagicTray и сразу показываем кнопку обновления,
            // не заставляя пользователя ждать долгий опрос списка драйверов и серверов вендора.
            ApplicationUpdateCheck? applicationCheck = null;
            try
            {
                applicationCheck = await GetAppUpdateCheckTask(force).WaitAsync(cancellation);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception appEx)
            {
                AppLog.Error("Application update check failed", appEx);
            }
            cancellation.ThrowIfCancellationRequested();
            if (_isFormClosed || IsDisposed)
                return;

            if (applicationCheck is not null)
            {
                _lastAppCheck = applicationCheck;
                ApplicationUpdateWatcher.Publish(applicationCheck.Update);
            }

            RenderRows(_components, _lastUpdates, _lastAppCheck);

            if (!hasVendorCatalog)
            {
                if (_lastAppCheck?.Update is { } appUpd)
                {
                    _statusLabel.Text = L.T(
                        $"Доступно обновление MagicTray {appUpd.Version.ToString(3)}",
                        $"MagicTray {appUpd.Version.ToString(3)} update available",
                        $"发现 MagicTray {appUpd.Version.ToString(3)} 更新");
                    _statusLabel.ForeColor = _updateColor;
                }
                else if (_lastAppCheck is not null)
                {
                    _statusLabel.Text = L.T("У вас установлена последняя версия MagicTray", "MagicTray is up to date", "MagicTray 已是最新版本");
                    _statusLabel.ForeColor = _okColor;
                }
                else
                {
                    _statusLabel.Text = L.T("Не удалось проверить обновления MagicTray на GitHub", "Could not check MagicTray updates on GitHub", "无法从 GitHub 检查 MagicTray 更新");
                    _statusLabel.ForeColor = _updateColor;
                }
                return;
            }

            // Этап 2: карточка MagicTray уже готова и кликабельна — подтягиваем драйверы и BIOS.
            _statusLabel.Text = _lastAppCheck?.Update is { } pendingApp
                ? L.T(
                    $"Доступно обновление MagicTray {pendingApp.Version.ToString(3)} (можно обновить прямо сейчас) · Проверка драйверов и BIOS…",
                    $"MagicTray {pendingApp.Version.ToString(3)} available (update now) · Checking drivers & BIOS…",
                    $"MagicTray {pendingApp.Version.ToString(3)} 可更新（可立即升级）· 正在检查驱动与 BIOS…")
                : L.T(
                    "MagicTray проверен · Этап 2/2: проверка драйверов и BIOS…",
                    "MagicTray checked · Step 2/2: checking drivers & BIOS…",
                    "MagicTray 检查完成 · 第 2/2 步：正在检查驱动与 BIOS…");
            _statusLabel.ForeColor = _lastAppCheck?.Update is not null ? _updateColor : _colors.Accent;

            await EnsureInitialDriverListLoadedAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_isFormClosed || IsDisposed)
                return;
            RenderRows(_components, _lastUpdates, _lastAppCheck);

            var result = await GetDriverUpdateCheckTask(force, _components).WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_isFormClosed || IsDisposed)
                return;
            if (!result.IsComplete)
            {
                RenderRows(_components, _lastUpdates, _lastAppCheck);
                string detailSuffix = string.IsNullOrWhiteSpace(result.FailureDetails)
                    ? string.Empty
                    : $" ({result.FailureDetails})";
                _statusLabel.Text = _lastAppCheck?.Update is not null
                    ? L.T(
                        $"Доступно обновление MagicTray · Сервер драйверов не ответил{detailSuffix}",
                        $"MagicTray update available · Driver server did not respond{detailSuffix}",
                        $"MagicTray 有可用更新 · 驱动服务器无响应{detailSuffix}")
                    : L.T(
                        $"Сервер драйверов не ответил{detailSuffix} — попробуйте позже или проверьте «Копировать диагностику»",
                        $"Driver server did not respond{detailSuffix} — try again later or check \"Copy diagnostics\"",
                        $"驱动服务器无响应{detailSuffix} — 请稍后再试或查看诊断日志");
                _statusLabel.ForeColor = _updateColor;
                return;
            }
            _components = result.Components;
            _lastUpdates = result.Updates;
            applicationCheck = _lastAppCheck;
            RenderRows(_components, _lastUpdates, _lastAppCheck);

            var (count, optionalCount) = CountAvailableUpdates(_components, result.Updates, applicationCheck?.Update);
            if (!result.CatalogMatched)
            {
                _statusLabel.Text = applicationCheck?.Update is not null
                    ? L.T($"Модель не найдена в каталоге HONOR (доступно обновление MagicTray)",
                          $"Model not matched in HONOR catalog (MagicTray update available)",
                          $"未在 HONOR 目录中匹配到型号（MagicTray 有可用更新）")
                    : L.T("Модель не найдена в каталоге HONOR — показаны локальные версии драйверов",
                          "Model not matched in HONOR catalog — showing local driver versions only",
                          "未在 HONOR 支持目录中匹配到当前型号 — 仅显示本地驱动版本");
                _statusLabel.ForeColor = applicationCheck?.Update is not null ? _updateColor : _colors.MutedForeground;
            }
            else
            {
                _statusLabel.Text = FormatScanStatusText(count, optionalCount);
                _statusLabel.ForeColor = count == 0 ? _okColor : _updateColor;
                if (!string.IsNullOrWhiteSpace(result.MatchedCatalogDescription))
                {
                    _toolTip.SetToolTip(_statusLabel, L.T(
                        $"Сопоставленный каталог HONOR: {result.MatchedCatalogDescription}",
                        $"Matched HONOR catalog: {result.MatchedCatalogDescription}",
                        $"已匹配的 HONOR 目录：{result.MatchedCatalogDescription}"));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            AppLog.Error("Driver update check failed", exception);
            if (!_isFormClosed && !IsDisposed)
            {
                _statusLabel.Text = L.T("Ошибка проверки обновлений", "Update check failed", "检查更新失败");
                _statusLabel.ForeColor = _updateColor;
            }
        }
        finally
        {
            if (!_isFormClosed && !IsDisposed)
            {
                SetBusy(false);
                SetDownloadControlsBusy(false);
                SyncUpdateAllButton();
            }
            else
            {
                _downloadInProgress = false;
            }
        }
    }

    internal void LoadScreenshotSample(
        string headerTitle,
        string statusText,
        IReadOnlyList<DriverComponent> components,
        IReadOnlyList<DriverUpdate> updates)
    {
        _screenshotMode = true;
        _modelHeader.Text = headerTitle;
        _statusLabel.Text = statusText;
        _statusLabel.ForeColor = updates.Count > 0 ? _updateColor : _okColor;
        _serialBox.Text = "XXXX-XXXX-XXXX-XXXX";
        _components = components;
        _lastUpdates = updates;
        _lastAppCheck = null;
        _optionalExpanded = false;
        RenderRows(components, updates, null);
        SyncUpdateAllButton();
    }

    internal void PopulateForLayoutTest(
        IReadOnlyList<DriverComponent> components,
        IReadOnlyList<DriverUpdate> updates,
        bool optionalExpanded = false)
    {
        _components = components;
        _lastUpdates = updates;
        _optionalExpanded = optionalExpanded;
        RenderRows(components, updates, null);
    }

    private static bool IsDisplayedComponent(DriverComponent c)
        => c.Id > 0 && c.Id is not 87 and not 88;

    /// <summary>
    /// Необязательные драйверы и ПО (например, HONOR OSD, который полностью заменяет MagicTray),
    /// которые сворачиваются в отдельный блок и не попадают в «Обновить всё» и главный счётчик.
    /// </summary>
    internal static bool IsOptionalComponent(int componentId)
        => componentId is 38 or 78 or 56;

    private static bool IsRequiredDisplayedComponent(DriverComponent c)
        => IsDisplayedComponent(c) && !IsOptionalComponent(c.Id);

    internal static (int RequiredCount, int OptionalCount) CountAvailableUpdates(
        IEnumerable<DriverComponent> components,
        IEnumerable<DriverUpdate> updates,
        ApplicationUpdate? applicationUpdate = null)
    {
        var displayed = components.Where(IsDisplayedComponent).ToList();
        var requiredIds = displayed.Where(c => !IsOptionalComponent(c.Id)).Select(c => c.Id).ToHashSet();
        var optionalIds = displayed.Where(c => IsOptionalComponent(c.Id)).Select(c => c.Id).ToHashSet();
        var distinctUpdates = updates
            .Where(u => u.IsUpdate)
            .GroupBy(u => u.Component.Id)
            .Select(g => g.First())
            .ToList();

        int requiredCount = distinctUpdates.Count(u => requiredIds.Contains(u.Component.Id))
            + (applicationUpdate is null ? 0 : 1);
        int optionalCount = distinctUpdates.Count(u => optionalIds.Contains(u.Component.Id));
        return (requiredCount, optionalCount);
    }

    internal static string FormatScanStatusText(int requiredCount, int optionalCount)
    {
        if (requiredCount == 0)
        {
            return optionalCount > 0
                ? L.T($"Обязательные драйверы и прошивка актуальны (необязательных обновлений: {optionalCount})",
                      $"Required drivers and firmware are up to date (optional updates: {optionalCount})",
                      $"必要驱动与固件均为最新（另有可选更新：{optionalCount}）")
                : L.T("Все драйверы и прошивка актуальны",
                      "All drivers and firmware are up to date",
                      "所有驱动与固件均为最新");
        }

        return L.T($"Доступно обновлений: {requiredCount} (отсортировано по важности)",
                   $"Updates available: {requiredCount} (sorted by importance)",
                   $"有 {requiredCount} 个可用更新（按重要性排序）");
    }

    private void RenderRows(
        IReadOnlyList<DriverComponent> components,
        IReadOnlyList<DriverUpdate> updates,
        ApplicationUpdateCheck? applicationCheck)
    {
        SetRedraw(_scrollHost, false);
        _scrollHost.SuspendLayout();
        _cardsStack.SuspendLayout();
        try
        {
            while (_cardsStack.Controls.Count > 0)
                _cardsStack.Controls[0].Dispose();
            _driverRows.Clear();
            _applicationVersion = null;
            SyncCardsStackWidth();

            bool onlyUpdates = _onlyUpdatesCheck.Checked;
            var updatesById = updates
                .GroupBy(u => u.Component.Id)
                .ToDictionary(g => g.Key, g => g.First());

            var bios = components.FirstOrDefault(c => c.Id == 23);
            if (bios is not null)
            {
                _modelHeader.Text = $"{ReadModel()}  •  BIOS {bios.CurrentVersion}";
                Text = $"{L.T("MagicTray — Обновления и драйверы", "MagicTray — Updates & Drivers", "MagicTray — 更新与驱动")}: {ReadModel()}";
            }

            // 1. Ключевой раздел: сначала сама утилита MagicTray, затем прошивка BIOS.
            bool showBios = bios is not null && (!onlyUpdates || updatesById.GetValueOrDefault(23)?.IsUpdate == true);
            bool showApp = !onlyUpdates || applicationCheck?.Update is not null;
            if (showBios || showApp)
            {
                AddGroupHeader(showBios
                    ? L.T("1. Приложение MagicTray и прошивка BIOS", "1. MagicTray App & System BIOS", "1. MagicTray 应用与系统 BIOS")
                    : L.T("1. Приложение MagicTray", "1. MagicTray App", "1. MagicTray 应用"));
                if (showApp)
                    AddApplicationCard(applicationCheck, isEven: false);
                if (showBios && bios is not null)
                    AddDriverCard(_cardsStack, bios, updatesById.GetValueOrDefault(23), isEven: showApp);
            }

            // 2. Основные драйверы, отсортированные от наиболее важных к дополнительным.
            var sortedRequired = components
                .Where(c => IsRequiredDisplayedComponent(c) && c.Id != 23)
                .OrderBy(c => GetPriorityRank(c.Id))
                .ThenBy(c => ComponentTitle(c), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var filteredRequired = onlyUpdates
                ? sortedRequired.Where(c => updatesById.GetValueOrDefault(c.Id)?.IsUpdate == true).ToList()
                : sortedRequired;

            if (filteredRequired.Count > 0)
            {
                AddGroupHeader(L.T("2. Драйверы устройств (от наиболее важных к дополнительным)", "2. Device Drivers (most important to optional)", "2. 设备驱动程序（按重要程度排序）"));
                for (int i = 0; i < filteredRequired.Count; i++)
                {
                    var comp = filteredRequired[i];
                    AddDriverCard(_cardsStack, comp, updatesById.GetValueOrDefault(comp.Id), isEven: i % 2 == 1);
                }
            }

            // 3. Необязательные драйверы и ПО (например, HONOR OSD) в сворачиваемой группе.
            var sortedOptional = components
                .Where(c => IsDisplayedComponent(c) && IsOptionalComponent(c.Id))
                .OrderBy(c => GetPriorityRank(c.Id))
                .ThenBy(c => ComponentTitle(c), StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var filteredOptional = onlyUpdates
                ? sortedOptional.Where(c => updatesById.GetValueOrDefault(c.Id)?.IsUpdate == true).ToList()
                : sortedOptional;

            if (filteredOptional.Count > 0)
            {
                int optionalUpdateCount = filteredOptional.Count(c => updatesById.GetValueOrDefault(c.Id)?.IsUpdate == true);
                AddOptionalSection(filteredOptional, updatesById, optionalUpdateCount);
            }

            if (onlyUpdates && !showBios && !showApp && filteredRequired.Count == 0 && filteredOptional.Count == 0)
            {
                var emptyLbl = new Label
                {
                    Text = L.T("Новых обновлений не найдено — снимите галочку «Только обновления», чтобы увидеть весь список.", "No updates available — uncheck \"Updates only\" to view all drivers.", "暂无可用更新 — 取消勾选“仅显示更新”可查看全部驱动。"),
                    ForeColor = _colors.MutedForeground,
                    AutoSize = true,
                    Padding = new Padding(S(10), S(24), S(10), S(24))
                };
                _cardsStack.Controls.Add(emptyLbl);
            }

            _initialListRendered = true;
        }
        finally
        {
            _cardsStack.ResumeLayout(false);
            _cardsStack.LayoutVerticalChildren();
            _scrollHost.ResumeLayout(true);
            SetRedraw(_scrollHost, true);
            _scrollHost.Invalidate(true);
        }

        SyncUpdateAllButton();

        if (_requestedApplicationUpdate is not null && IsHandleCreated)
            BeginInvoke(StartRequestedApplicationUpdate);
    }

    private void AddOptionalSection(
        IReadOnlyList<DriverComponent> optionalDrivers,
        IReadOnlyDictionary<int, DriverUpdate> updatesById,
        int optionalUpdateCount)
    {
        var optionalContainer = new VerticalStackPanel
        {
            BackColor = _colors.Surface,
            Padding = Padding.Empty,
            Margin = Padding.Empty,
            IsCollapsed = !_optionalExpanded,
            Visible = _optionalExpanded
        };

        var headerBar = new BufferedTableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = _colors.IsDark ? Color.FromArgb(40, 44, 54) : Color.FromArgb(241, 244, 249),
            Padding = new Padding(S(8), S(6), S(10), S(6)),
            Margin = new Padding(0, _cardsStack.Controls.Count == 0 ? S(4) : S(12), 0, S(4)),
            Cursor = Cursors.Hand
        };
        headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        headerBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        headerBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var lblHeader = new Label
        {
            Font = SectionFont,
            ForeColor = _colors.MutedForeground,
            AutoSize = true,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, S(8), 0),
            Cursor = Cursors.Hand
        };

        var lblHint = new Label
        {
            Font = SmallFont,
            ForeColor = _colors.MutedForeground,
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, S(1), 0, 0),
            Cursor = Cursors.Hand
        };

        void SyncHeaderTexts()
        {
            string arrow = _optionalExpanded ? "▼" : "▶";
            string updPart = optionalUpdateCount > 0
                ? L.T($"  •  обновлений: {optionalUpdateCount}", $"  •  updates: {optionalUpdateCount}", $"  •  可用更新：{optionalUpdateCount}")
                : string.Empty;
            lblHeader.Text = $"{arrow}  {L.T("3. Необязательные драйверы", "3. Optional Drivers", "3. 可选驱动程序")} ({optionalDrivers.Count}){updPart}";
            lblHint.Text = _optionalExpanded
                ? L.T("не входят в «Обновить всё» • Скрыть", "excluded from \"Update all\" • Hide", "不计入“全部更新” • 收起")
                : L.T("не входят в «Обновить всё» • Показать", "excluded from \"Update all\" • Show", "不计入“全部更新” • 展开");
        }

        SyncHeaderTexts();

        string tip = L.T(
            "Дополнительные компоненты (например, HONOR OSD, который полностью заменяет MagicTray). Они не учитываются в главном счётчике сверху и не устанавливаются кнопкой «Обновить всё» — при желании любой пункт можно скачать вручную.",
            "Optional components (such as HONOR OSD, which MagicTray replaces completely). They are excluded from the top update counter and \"Update all\" — you can still download any item manually.",
            "可选组件（例如可被 MagicTray 完全替代的 HONOR OSD）。它们不会计入顶部更新总数，也不会被“全部更新”下载 — 需要时可单独点击下载。");
        _toolTip.SetToolTip(headerBar, tip);
        _toolTip.SetToolTip(lblHeader, tip);
        _toolTip.SetToolTip(lblHint, tip);

        void ToggleOptional(object? sender, EventArgs e)
        {
            _optionalExpanded = !_optionalExpanded;
            SyncHeaderTexts();
            SetRedraw(_scrollHost, false);
            _scrollHost.SuspendLayout();
            _cardsStack.SuspendLayout();
            try
            {
                optionalContainer.IsCollapsed = !_optionalExpanded;
                optionalContainer.Visible = _optionalExpanded;
            }
            finally
            {
                _cardsStack.ResumeLayout(false);
                _cardsStack.LayoutVerticalChildren();
                _scrollHost.ResumeLayout(true);
                SetRedraw(_scrollHost, true);
                _scrollHost.Invalidate(true);
            }
        }

        headerBar.Click += ToggleOptional;
        lblHeader.Click += ToggleOptional;
        lblHint.Click += ToggleOptional;

        headerBar.Controls.Add(lblHeader, 0, 0);
        headerBar.Controls.Add(lblHint, 1, 0);

        for (int i = 0; i < optionalDrivers.Count; i++)
        {
            var comp = optionalDrivers[i];
            AddDriverCard(optionalContainer, comp, updatesById.GetValueOrDefault(comp.Id), isEven: i % 2 == 1);
        }

        _cardsStack.Controls.Add(headerBar);
        _cardsStack.Controls.Add(optionalContainer);
    }

    private int S(int px) => LogicalToDeviceUnits(px);

    private void AddGroupHeader(string text)
    {
        bool first = _cardsStack.Controls.Count == 0;
        var lbl = new Label
        {
            Text = text,
            Font = SectionFont,
            ForeColor = _colors.Accent,
            UseMnemonic = false,
            AutoSize = true,
            Margin = new Padding(S(4), first ? S(4) : S(12), S(4), S(4))
        };
        _cardsStack.Controls.Add(lbl);
    }

    private void AddDriverCard(Control targetContainer, DriverComponent component, DriverUpdate? update, bool isEven)
    {
        Color rowBg = isEven
            ? (_colors.IsDark ? Color.FromArgb(40, 44, 54) : Color.FromArgb(247, 249, 252))
            : _colors.Surface;

        var row = new BufferedTableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 2,
            Dock = DockStyle.None,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = rowBg,
            Padding = new Padding(S(8), S(7), S(10), S(7)),
            Margin = new Padding(0, 0, 0, S(3))
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(104))); // Важность / бейдж
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));   // Название + описание
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));  // Дата релиза
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(195))); // Версия / ссылка
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var (tierText, tierBg, tierFg) = GetPriorityBadge(component.Id);
        var badge = new Label
        {
            Text = tierText,
            Font = BadgeFont,
            BackColor = tierBg,
            ForeColor = tierFg,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoSize = false,
            Size = new Size(S(92), S(24)),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, S(8), 0)
        };

        string titleText = $"{Category(component)}  •  {RowTitle(component)}";
        var lblTitle = new Label
        {
            Text = titleText,
            Font = BoldFont,
            ForeColor = _colors.Foreground,
            AutoSize = true,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, S(8), S(2))
        };

        var lblPurpose = new Label
        {
            Text = GetComponentPurpose(component.Id),
            Font = SmallFont,
            ForeColor = _colors.MutedForeground,
            AutoSize = true,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, S(8), 0)
        };

        var lblDate = new Label
        {
            Text = FormatDate(update?.ReleaseDate),
            Font = SmallFont,
            ForeColor = _colors.MutedForeground,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleRight,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, S(8), 0)
        };

        bool hasUpdate = update?.IsUpdate == true;
        Color linkCol = component.CurrentVersion == "0"
            ? _colors.MutedForeground
            : hasUpdate ? _updateColor : _okColor;

        var versionLink = new LinkLabel
        {
            Text = FormatVersionText(update, component),
            Font = LinkFont,
            AutoSize = false,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleRight,
            LinkColor = linkCol,
            ActiveLinkColor = linkCol,
            VisitedLinkColor = linkCol,
            Cursor = update is null ? Cursors.Default : Cursors.Hand,
            LinkBehavior = update is null ? LinkBehavior.NeverUnderline : LinkBehavior.HoverUnderline,
            Tag = update,
            Margin = Padding.Empty
        };

        string installedVersion = component.CurrentVersion == "0" ? "—" : component.CurrentVersion;
        if (update is not null)
        {
            if (TryGetExistingDownloadedPath(_downloadedPaths, component.Id, update.Version, out var existingPath))
            {
                MarkRowAsDownloaded(versionLink, update, existingPath);
            }
            else
            {
                string pkgLine = string.IsNullOrWhiteSpace(update.PackageTitle)
                    ? string.Empty
                    : L.T($"Пакет: {update.PackageTitle}\n", $"Package: {update.PackageTitle}\n", $"更新包：{update.PackageTitle}\n");
                _toolTip.SetToolTip(versionLink, L.T(
                    $"{pkgLine}Нажмите, чтобы скачать версию {update.Version}\nУстановлено: {installedVersion}",
                    $"{pkgLine}Click to download version {update.Version}\nInstalled: {installedVersion}",
                    $"{pkgLine}点击下载版本 {update.Version}\n已安装：{installedVersion}"));
            }
        }
        else
        {
            _toolTip.SetToolTip(versionLink, L.T($"Установлено: {installedVersion}", $"Installed: {installedVersion}", $"已安装：{installedVersion}"));
        }

        versionLink.LinkClicked += async (_, _) =>
        {
            if (versionLink.Tag is DriverUpdate driverUpdate)
            {
                if (TryGetExistingDownloadedPath(_downloadedPaths, driverUpdate.Component.Id, driverUpdate.Version, out var existingPath))
                    await RunUiActionAsync(() => HandleDownloadedFileActionAsync(driverUpdate, existingPath), "Downloaded driver action failed");
                else
                    await RunUiActionAsync(() => DownloadDriverAsync(driverUpdate, versionLink), "Driver link download failed");
            }
        };

        row.Controls.Add(badge, 0, 0);
        row.SetRowSpan(badge, 2);
        row.Controls.Add(lblTitle, 1, 0);
        row.Controls.Add(lblPurpose, 1, 1);
        row.Controls.Add(lblDate, 2, 0);
        row.SetRowSpan(lblDate, 2);
        row.Controls.Add(versionLink, 3, 0);
        row.SetRowSpan(versionLink, 2);

        targetContainer.Controls.Add(row);

        _driverRows[component.Id] = new DriverRow(component, row, lblDate, versionLink, hasUpdate);
    }

    private void AddApplicationCard(ApplicationUpdateCheck? check, bool isEven)
    {
        Color rowBg = isEven
            ? (_colors.IsDark ? Color.FromArgb(40, 44, 54) : Color.FromArgb(247, 249, 252))
            : _colors.Surface;

        var currentFlavor = ApplicationUpdateService.CurrentBuildFlavor;
        bool isLite = currentFlavor == AppBuildFlavor.Lite;

        var row = new BufferedTableLayoutPanel
        {
            ColumnCount = 4,
            RowCount = 3,
            Dock = DockStyle.None,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = rowBg,
            Padding = new Padding(S(8), S(7), S(10), S(7)),
            Margin = new Padding(0, 0, 0, S(3))
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(104)));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(96)));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(195)));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var badge = new Label
        {
            Text = L.T("УТИЛИТА", "APP", "工具"),
            Font = BadgeFont,
            BackColor = _midPrioBg,
            ForeColor = _colors.Accent,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoSize = false,
            Size = new Size(S(92), S(24)),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, S(8), 0)
        };

        var lblTitle = new Label
        {
            Text = isLite
                ? L.T($"MagicTray  •  Лёгкая версия ({FormatBuildSizeLabel(AppBuildFlavor.Lite)})", $"MagicTray  •  Lite build ({FormatBuildSizeLabel(AppBuildFlavor.Lite)})", $"MagicTray  •  轻量版（{FormatBuildSizeLabel(AppBuildFlavor.Lite)}）")
                : L.T($"MagicTray  •  Автономная версия ({FormatBuildSizeLabel(AppBuildFlavor.Standalone)})", $"MagicTray  •  Standalone build ({FormatBuildSizeLabel(AppBuildFlavor.Standalone)})", $"MagicTray  •  独立完整版（{FormatBuildSizeLabel(AppBuildFlavor.Standalone)}）"),
            Font = BoldFont,
            ForeColor = _colors.Foreground,
            AutoSize = true,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, S(8), S(2))
        };
        _toolTip.SetToolTip(lblTitle, EasterEggForm.GetScatteredClue(2));

        var lblPurpose = new Label
        {
            Text = L.T("Текущая утилита в трее — проверка свежих релизов на GitHub", "This tray utility — checks for new releases on GitHub", "当前托盘工具 — 从 GitHub 检查新版本"),
            Font = SmallFont,
            ForeColor = _colors.MutedForeground,
            AutoSize = true,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, S(8), 0)
        };

        var targetFlavor = isLite ? AppBuildFlavor.Standalone : AppBuildFlavor.Lite;
        var switchLink = new LinkLabel
        {
            Text = isLite
                ? L.T(
                    $"Переключиться на автономную версию ({FormatBuildSizeLabel(AppBuildFlavor.Standalone)}, для флешки / ПК без .NET 10) — настройки сохранятся",
                    $"Switch to Standalone ({FormatBuildSizeLabel(AppBuildFlavor.Standalone)}, for USB / PCs without .NET 10) — keeps all settings",
                    $"切换至独立完整版（{FormatBuildSizeLabel(AppBuildFlavor.Standalone)}，适合 U 盘或未装 .NET 10 的电脑）— 保留全部设置")
                : L.T(
                    $"Переключиться на лёгкую версию ({FormatBuildSizeLabel(AppBuildFlavor.Lite)}) — функции не отличаются, настройки сохранятся",
                    $"Switch to Lite build ({FormatBuildSizeLabel(AppBuildFlavor.Lite)}) — identical features, keeps all settings",
                    $"切换至轻量版（{FormatBuildSizeLabel(AppBuildFlavor.Lite)}）— 功能完全一致，保留全部设置"),
            Font = SmallFont,
            AutoSize = true,
            AutoEllipsis = true,
            Dock = DockStyle.Fill,
            LinkColor = _colors.Accent,
            ActiveLinkColor = _colors.Accent,
            VisitedLinkColor = _colors.Accent,
            Cursor = Cursors.Hand,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Margin = new Padding(0, S(3), S(8), 0)
        };
        _toolTip.SetToolTip(switchLink, isLite
            ? L.T(
                $"Заменит MagicTray.exe на автономную сборку ({FormatBuildSizeLabel(AppBuildFlavor.Standalone)}, со встроенным .NET 10) для запуска с флешки или ПК без .NET 10.\nВсе настройки и автозапуск сохранятся.",
                $"Switches to the standalone build ({FormatBuildSizeLabel(AppBuildFlavor.Standalone)}, bundled .NET 10) for USB drives or PCs without .NET 10.\nAll settings and autostart are kept.",
                $"替换为内置 .NET 10 的独立完整版（{FormatBuildSizeLabel(AppBuildFlavor.Standalone)}），便于 U 盘或无 .NET 10 电脑运行。\n设置与开机自启均会保留。")
            : L.T(
                $"Заменит MagicTray.exe на лёгкую сборку ({FormatBuildSizeLabel(AppBuildFlavor.Lite)}, использует системный .NET 10).\nФункции идентичны, все настройки сохранятся.",
                $"Switches to the lite build ({FormatBuildSizeLabel(AppBuildFlavor.Lite)}, uses system .NET 10 Runtime).\nIdentical features, all settings are preserved.",
                $"替换为轻量版（{FormatBuildSizeLabel(AppBuildFlavor.Lite)}，使用系统 .NET 10）。\n功能完全一致，所有设置均会保留。"));
        switchLink.LinkClicked += async (_, _) =>
            await RunUiActionAsync(() => SwitchBuildFlavorAsync(targetFlavor, switchLink), "Build flavor switch failed");

        var update = check?.Update;
        var displayedVersion = update?.Version ?? check?.LatestVersion ?? _applicationUpdateService.CurrentVersion;
        Color col = update is null ? _okColor : _updateColor;
        var link = new LinkLabel
        {
            Text = update is not null
                ? L.T($"Обновить → {displayedVersion.ToString(3)}", $"Update → {displayedVersion.ToString(3)}", $"更新 → {displayedVersion.ToString(3)}")
                : displayedVersion.ToString(3),
            Font = LinkFont,
            AutoSize = false,
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleRight,
            LinkColor = col,
            ActiveLinkColor = col,
            VisitedLinkColor = col,
            Cursor = update is null ? Cursors.Default : Cursors.Hand,
            LinkBehavior = update is null ? LinkBehavior.NeverUnderline : LinkBehavior.HoverUnderline,
            Tag = update,
            Margin = Padding.Empty
        };
        if (update is not null)
        {
            string flavorText = update.Flavor == AppBuildFlavor.Lite
                ? L.T($"лёгкая, {FormatBuildSizeLabel(AppBuildFlavor.Lite)}", $"Lite, {FormatBuildSizeLabel(AppBuildFlavor.Lite)}", $"轻量版，{FormatBuildSizeLabel(AppBuildFlavor.Lite)}")
                : L.T($"автономная, {FormatBuildSizeLabel(AppBuildFlavor.Standalone)}", $"Standalone, {FormatBuildSizeLabel(AppBuildFlavor.Standalone)}", $"独立版，{FormatBuildSizeLabel(AppBuildFlavor.Standalone)}");
            _toolTip.SetToolTip(link, L.T(
                $"Нажмите, чтобы скачать и установить MagicTray {update.Version.ToString(3)} ({flavorText}). Все настройки сохранятся.",
                $"Click to download and install MagicTray {update.Version.ToString(3)} ({flavorText}). All settings are preserved.",
                $"点击下载并安装 MagicTray {update.Version.ToString(3)}（{flavorText}）。所有设置将完整保留。"));
        }
        link.LinkClicked += async (_, _) =>
        {
            if (link.Tag is ApplicationUpdate appUpdate)
                await RunUiActionAsync(() => DownloadApplicationUpdateAsync(appUpdate, link), "Application update link failed");
        };

        row.Controls.Add(badge, 0, 0);
        row.SetRowSpan(badge, 3);
        row.Controls.Add(lblTitle, 1, 0);
        row.Controls.Add(lblPurpose, 1, 1);
        row.Controls.Add(switchLink, 1, 2);
        row.Controls.Add(new Label { Text = string.Empty, Dock = DockStyle.Fill }, 2, 0);
        row.Controls.Add(link, 3, 0);
        row.SetRowSpan(link, 3);

        _cardsStack.Controls.Add(row);
        _applicationVersion = link;
    }

    /// <summary>
    /// Приоритет сортировки (чем меньше число — тем важнее драйвер и выше он в списке).
    /// </summary>
    internal static int GetPriorityRank(int componentId) => componentId switch
    {
        23 => 0,    // BIOS
        3 => 10,    // Graphics (iGPU)
        301 => 15,  // NVIDIA Discrete Graphics
        1 => 20,    // Chipset
        310 => 22,  // AMD PSP
        311 => 24,  // AMD PMF
        312 => 26,  // AMD PPM
        313 => 28,  // AMD I2C
        6 => 30,    // DPTF / Platform thermal framework
        314 => 32,  // AMD MicroPEP
        315 => 34,  // AMD GPIO
        2 => 40,    // Intel Management Engine
        15 => 50,   // Wi-Fi
        16 => 60,   // Bluetooth
        14 => 70,   // Audio
        317 => 75,  // AMD Audio CoProcessor
        65 => 80,   // Intel Smart Sound
        38 => 165,  // HONOR OSD (optional on-screen icons & Fn+R — MagicTray handles F7-F12 natively)
        4 => 90,    // Serial IO (touchpad/sensors)
        316 => 95,  // AMD Sensor Fusion Hub
        41 => 100,  // Monitor EDID
        76 => 110,  // Camera
        18 => 120,  // Fingerprint
        74 => 130,  // NPU / AMD IPU
        78 => 140,  // Windows Studio Effects
        79 => 145,  // Intel ISH
        55 => 150,  // Intel PPM
        80 => 155,  // Intel GNA
        318 => 158, // AMD USB4 / Retimer
        73 => 160,  // Intel PMT
        12 => 170,  // Watchdog
        56 => 180,  // Intel TXT
        52 => 190,  // NFC
        _ => 500
    };

    private (string Label, Color Bg, Color Fg) GetPriorityBadge(int componentId)
    {
        if (IsOptionalComponent(componentId))
            return (L.T("НЕОБЯЗ.", "OPTIONAL", "可选"), _lowPrioBg, _colors.MutedForeground);
        int rank = GetPriorityRank(componentId);
        if (componentId == 23)
            return ("BIOS", _highPrioBg, _updateColor);
        if (rank <= 40)
            return (L.T("ВАЖНЫЙ", "CRITICAL", "核心"), _highPrioBg, _colors.IsDark ? Color.FromArgb(252, 165, 165) : Color.FromArgb(185, 28, 28));
        if (rank <= 120)
            return (L.T("ОСНОВНОЙ", "CORE", "常用"), _midPrioBg, _colors.IsDark ? Color.FromArgb(147, 197, 253) : Color.FromArgb(29, 78, 216));
        return (L.T("ДОП.", "EXTRA", "附加"), _lowPrioBg, _colors.MutedForeground);
    }

    /// <summary>Краткое и понятное описание назначения каждого драйвера для пользователя.</summary>
    internal static string GetComponentPurpose(int componentId) => componentId switch
    {
        23 => L.T("Прошивка материнской платы: управление питанием, вентиляторами, батареей и стабильностью",
                  "Motherboard firmware: power limits, cooling fans, battery thresholds, and stability",
                  "主板固件：电源管理、风扇调速、电池保护与系统稳定性"),
        3 => L.T("Встроенная видеокарта: вывод изображения, HDR, аппаратное видео и экономия батареи",
                 "Integrated GPU: display output, HDR, hardware video decoding, and battery efficiency",
                 "集成显卡：画面输出、HDR、硬件视频解码与续航优化"),
        301 => L.T("Дискретная видеокарта NVIDIA: 3D-графика, игры, CUDA и аппаратный рендеринг",
                   "Discrete NVIDIA GPU: 3D gaming, CUDA acceleration, and hardware rendering",
                   "NVIDIA 独立显卡：3D 游戏、CUDA 加速与硬件渲染"),
        1 => L.T("Ядро материнской платы: корректная работа шин PCIe, USB-портов, SSD и режимов сна",
                 "Motherboard core: proper PCIe, USB ports, NVMe SSD, and sleep state operation",
                 "主板核心：确保 PCIe、USB 接口、SSD 及睡眠状态正常工作"),
        6 => L.T("Термоконтроль и лимиты мощности (PL1/PL2): баланс температур, шума и производительности",
                 "Thermal & power management (PL1/PL2): balances temperatures, fan noise, and performance",
                 "温控与功耗调度 (PL1/PL2)：平衡温度、风扇噪音与性能释放"),
        2 => L.T("Микроконтроллер платформы Intel: быстрое пробуждение, защита и связь подсистем",
                 "Intel platform controller: fast wake, security services, and subsystem coordination",
                 "Intel 平台管理引擎：快速唤醒、安全服务与子系统协同"),
        15 => L.T("Беспроводная сеть Wi-Fi: стабильность связи, скорость и низкий расход батареи",
                  "Wireless Wi-Fi adapter: connection stability, speed, and low power draw",
                  "无线 Wi-Fi 网卡：网络连接稳定性、速度与低功耗"),
        16 => L.T("Беспроводное подключение наушников, мышек, геймпадов и телефонов",
                  "Wireless connectivity for headphones, mice, controllers, and phones",
                  "用于连接无线耳机、鼠标、手柄与手机等外设"),
        14 => L.T("Аудиокодек: встроенные динамики, разъём наушников и микрофон ноутбука",
                  "Audio codec: built-in speakers, headphone jack, and laptop microphone",
                  "音频编解码器：内置扬声器、耳机接口与麦克风"),
        65 => L.T("Аппаратная обработка звука Intel: шумоподавление микрофона и низкая задержка",
                  "Intel hardware audio DSP: microphone noise suppression and low-latency playback",
                  "Intel 硬件音频处理：麦克风降噪与低延迟播放"),
        4 => L.T("Шина I2C/SPI: работа тачпада, датчиков освещённости и функциональных клавиш",
                 "I2C/SPI controller: touchpad, ambient light sensor, and function key support",
                 "I2C/SPI 总线驱动：保障触控板、光线传感器与功能键正常"),
        41 => L.T("Паспорт матрицы дисплея (EDID): корректные разрешения, частота и цветовые профили",
                  "Display panel descriptor (EDID): accurate resolutions, refresh rates, and color profiles",
                  "屏幕面板信息 (EDID)：提供准确的分辨率、刷新率与色彩配置"),
        76 => L.T("Веб-камера ноутбука и аппаратная шторка приватности (F8)",
                  "Built-in webcam and hardware privacy shutter (F8)",
                  "内置摄像头及隐私开关 (F8)"),
        18 => L.T("Сканер отпечатка пальца в кнопке питания для быстрого входа Windows Hello",
                  "Fingerprint sensor in the power button for Windows Hello sign-in",
                  "电源键指纹识别模块，用于 Windows Hello 快速登录"),
        74 => HardwareCapabilities.Current.CpuVendor == CpuVendor.Amd
            ? L.T("Нейропроцессор AMD Ryzen AI (NPU): ускорение локальных ИИ-задач без нагрузки на CPU",
                  "AMD Ryzen AI NPU: accelerates local AI workloads with minimal CPU load",
                  "AMD Ryzen AI 神经处理器：低功耗加速本地 AI 计算")
            : L.T("Нейропроцессор Intel AI Boost: ускорение локальных ИИ-задач без нагрузки на CPU",
                  "Intel AI Boost NPU: accelerates local AI workloads with minimal CPU load",
                  "Intel AI Boost 神经处理器：低功耗加速本地 AI 计算"),
        78 => L.T("Эффекты камеры Windows Studio: размытие фона, зрительный контакт и автокадрирование",
                  "Windows Studio Effects: background blur, eye contact, and automatic framing",
                  "Windows 工作室效果：背景虚化、眼神交流与自动取景"),
        55 => L.T("Тонкая настройка профилей энергосбережения и частот процессора в Windows",
                  "Fine-tunes Windows processor power management and frequency states",
                  "优化 Windows 处理器电源管理与频率调度配置"),
        73 => L.T("Датчики телеметрии Intel: чтение энергопотребления и тепловых метрик платформы",
                  "Intel telemetry sensors: platform power and thermal reporting",
                  "Intel 平台遥测传感器：读取功耗与热管理指标"),
        12 => L.T("Аппаратный сторожевой таймер: отслеживает критические зависания системы",
                  "Hardware watchdog timer: monitors critical system lockups",
                  "硬件看门狗定时器：监控系统严重死机"),
        38 => L.T("Фирменные экранные значки HONOR OSD и Fn+R (необязательно: без него MagicTray сам обрабатывает F7–F12 и показывает прозрачные уведомления в углу)",
                  "Official HONOR on-screen icons & Fn+R (optional: MagicTray handles F7–F12 and translucent corner notifications natively)",
                  "荣耀官方屏幕图标与 Fn+R（可选：未安装时 MagicTray 本身即可处理 F7–F12 与半透明角落提示）"),
        79 => L.T("Концентратор датчиков Intel (ISH): датчик света, крышки и ориентации",
                  "Intel Integrated Sensor Hub (ISH): ambient light, lid, and orientation sensors",
                  "Intel 集成传感器中枢 (ISH)：环境光、开合盖与方向传感器"),
        80 => L.T("Ускоритель Intel GNA: энергоэффективное шумоподавление микрофона и обработка речи",
                  "Intel GNA accelerator: low-power microphone noise suppression and speech processing",
                  "Intel GNA 加速器：低功耗麦克风降噪与语音处理"),
        56 => L.T("Аппаратная проверка доверенной загрузки (корпоративная защита платформы)",
                  "Hardware trusted boot verification (enterprise platform security)",
                  "硬件可信启动验证（企业级平台安全）"),
        52 => L.T("Бесконтактный модуль NFC у тачпада для быстрого сопряжения Honor Share",
                  "Near-field NFC module near touchpad for Honor Share tap-to-connect",
                  "触控板区域 NFC 模块，支持荣耀分享一碰传"),
        310 => L.T("Сопроцессор безопасности AMD (PSP): защита TPM/BitLocker и безопасная загрузка",
                   "AMD Platform Security Processor (PSP): TPM, BitLocker, and secure boot support",
                   "AMD 平台安全处理器 (PSP)：提供 TPM、BitLocker 与安全启动支持"),
        311 => L.T("Платформенный менеджер питания AMD (PMF): автопереключение энергопрофилей и охлаждения",
                   "AMD Platform Management Framework (PMF): dynamic power and thermal tuning",
                   "AMD 平台管理框架 (PMF)：动态调度功耗与散热策略"),
        312 => L.T("Профиль энергопитания процессора AMD Ryzen (PPM): баланс частот и автономности",
                   "AMD Processor Power Management (PPM): balances CPU boost clocks and battery life",
                   "AMD 处理器电源管理 (PPM)：平衡处理器频率与电池续航"),
        313 => L.T("Шина AMD I2C: корректная работа тачпада, датчиков и встроенной периферии",
                   "AMD I2C controller: proper touchpad, sensor, and internal peripheral operation",
                   "AMD I2C 总线驱动：保障触控板、传感器及内置外设正常运行"),
        314 => L.T("Модуль глубокого сна AMD (MicroPEP): снижает расход батареи в режиме ожидания",
                   "AMD MicroPEP driver: manages low-power idle states and modern standby battery draw",
                   "AMD MicroPEP 驱动：管理深度低功耗与现代待机续航"),
        315 => L.T("Контроллер ввода-вывода AMD GPIO: питание линий тачпада, кнопок и датчиков",
                   "AMD GPIO controller: powers touchpad, buttons, and sensor hardware lines",
                   "AMD GPIO 控制器：管理触控板、按键与传感器的信号线"),
        316 => L.T("Концентратор датчиков AMD (SFH): датчик освещённости, положения крышки и ориентации",
                   "AMD Sensor Fusion Hub (SFH): ambient light, lid state, and orientation sensors",
                   "AMD 传感器融合中枢 (SFH)：环境光、合盖及姿态传感器"),
        317 => L.T("Аудио-сопроцессор AMD (ACP): микрофонный массив, встроенная обработка звука и наушники",
                   "AMD Audio CoProcessor (ACP): microphone array, hardware audio processing, and speakers",
                   "AMD 音频协处理器 (ACP)：麦克风阵列与硬件音频处理"),
        318 => L.T("Контроллер портов AMD USB4 / Retimer: высокоскоростные порты Type-C, зарядка и мониторы",
                   "AMD USB4 / Retimer driver: high-speed Type-C ports, charging, and external displays",
                   "AMD USB4 / Retimer 驱动：保障高速 Type-C 接口、充电与外接显示器"),
        _ => L.T("Системный компонент оборудования HONOR", "HONOR system hardware component", "HONOR 系统硬件组件")
    };

    internal void RequestApplicationUpdate(ApplicationUpdate update)
    {
        _requestedApplicationUpdate = update;
        if (_applicationVersion is not null)
            StartRequestedApplicationUpdate();
    }

    private void StartRequestedApplicationUpdate()
    {
        var update = _requestedApplicationUpdate;
        _requestedApplicationUpdate = null;
        if (update is null || IsDisposed || _applicationVersion is not { Enabled: true } link)
            return;
        _ = DownloadApplicationUpdateAsync(update, link);
    }

    private async Task ExportDriversAsync()
    {
        using var dialog = new SaveFileDialog
        {
            Title = L.T("Экспорт драйверов", "Export drivers", "导出驱动程序"),
            FileName = $"{ReadModel()}-drivers-{DateTime.Now:yyyy-MM-dd}.zip",
            Filter = $"{L.T("Архив драйверов", "Driver archive", "驱动程序存档")} (*.zip)|*.zip",
            AddExtension = true,
            DefaultExt = "zip",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var archivePath = dialog.FileName;
        await RunTransferAsync(
            L.T("Экспорт драйверов и ICC…", "Exporting drivers & ICC…", "正在导出驱动程序与校色…"),
            token => DriverTransferService.ExportWithProgressAsync(archivePath, showToastProgress: true, token),
            result => L.T(
                $"Сохранено пакетов драйверов: {result.PackageCount}, цветовых профилей (ICC): {result.ColorProfileCount}.\n{archivePath}",
                $"Driver packages saved: {result.PackageCount}, color profiles (ICC): {result.ColorProfileCount}.\n{archivePath}",
                $"已保存驱动程序包：{result.PackageCount}，色彩配置 (ICC)：{result.ColorProfileCount}。\n{archivePath}"),
            refreshAfterwards: false);
    }

    private async Task ImportDriversAsync()
    {
        using var dialog = new OpenFileDialog
        {
            Title = L.T("Импорт драйверов", "Import drivers", "导入驱动程序"),
            Filter = $"{L.T("Драйверы", "Drivers", "驱动程序")} (*.zip;*.inf)|*.zip;*.inf|"
                + $"{L.T("Все файлы", "All files", "所有文件")} (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var sourcePath = dialog.FileName;
        await RunTransferAsync(
            L.T("Импорт драйверов…", "Importing drivers…", "正在导入驱动程序…"),
            token => DriverTransferService.ImportAsync(sourcePath, token),
            result => L.T(
                $"Установлено пакетов драйверов: {result.PackageCount}.",
                $"Driver packages installed: {result.PackageCount}.",
                $"已安装驱动程序包：{result.PackageCount}。")
                + (result.RebootRequired
                    ? L.T("\nДля завершения установки нужна перезагрузка.", "\nA restart is required to finish the installation.", "\n需要重新启动以完成安装。")
                    : string.Empty),
            refreshAfterwards: true);
    }

    private async Task RunTransferAsync(
        string busyText,
        Func<CancellationToken, Task<DriverTransferResult>> operation,
        Func<DriverTransferResult, string> describe,
        bool refreshAfterwards)
    {
        if (!TryGetTransferToken(out var token))
            return;
        var previousText = _statusLabel.Text;
        var previousColor = _statusLabel.ForeColor;
        SetBusy(true);
        _exportButton.Enabled = false;
        _importButton.Enabled = false;
        _statusLabel.Text = busyText;
        _statusLabel.ForeColor = _colors.Accent;
        var succeeded = false;
        try
        {
            var result = await operation(token);
            if (_isFormClosed || IsDisposed) return;
            if (result.Cancelled) return;
            succeeded = result.Succeeded;
            MessageBox.Show(this,
                result.Succeeded
                    ? describe(result)
                    : result.Error ?? L.T("Не удалось перенести драйверы.", "The drivers could not be transferred.", "无法传输驱动程序。"),
                Text, MessageBoxButtons.OK,
                result.Succeeded ? MessageBoxIcon.Information : MessageBoxIcon.Error);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            AppLog.Error("Driver transfer failed", exception);
            if (!_isFormClosed && !IsDisposed)
                MessageBox.Show(this, exception.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (!_isFormClosed && !IsDisposed)
            {
                SetBusy(false);
                _statusLabel.Text = previousText;
                _statusLabel.ForeColor = previousColor;
                _exportButton.Enabled = true;
                _importButton.Enabled = true;
            }
        }

        if (succeeded && refreshAfterwards && !_isFormClosed && !IsDisposed && TryGetTransferToken(out var refreshToken))
        {
            _components = await _service.BuildDeviceListAsync(refreshToken);
            if (_isFormClosed || IsDisposed) return;
            RenderRows(_components, [], null);
            await ScanAsync(force: true);
        }
    }

    private async Task DownloadApplicationUpdateAsync(ApplicationUpdate update, LinkLabel link)
    {
        if (!TryGetTransferToken(out var token))
            return;
        // Stop any background driver scan immediately so it cannot re-render rows while MagicTray updates.
        var activeScan = _scanCancellation;
        _scanCancellation = null;
        if (activeScan is not null)
        {
            try { activeScan.Cancel(); } catch (ObjectDisposedException) { }
            try { activeScan.Dispose(); } catch (ObjectDisposedException) { }
        }
        var versionText = link.Text;
        link.Enabled = false;
        link.Text = L.T("Загрузка… 0%", "Downloading… 0%", "正在下载… 0%");
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Value = 0;
        _progress.Visible = true;
        try
        {
            await _applicationUpdateService.DownloadAndRestartAsync(update, new Progress<int>(percent =>
            {
                if (_isFormClosed || IsDisposed || link.IsDisposed)
                    return;
                percent = Math.Clamp(percent, _progress.Minimum, _progress.Maximum);
                _progress.Value = percent;
                link.Text = percent < 100
                    ? L.T($"Загрузка… {percent}%", $"Downloading… {percent}%", $"正在下载… {percent}%")
                    : L.T("Установка…", "Installing…", "正在安装…");
            }), token);
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            AppLog.Error("Application update download failed", exception);
            if (!_isFormClosed && !IsDisposed)
                MessageBox.Show(this, exception.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (!_isFormClosed && !IsDisposed && !link.IsDisposed)
            {
                _progress.Visible = false;
                _progress.Style = ProgressBarStyle.Marquee;
                link.Text = versionText;
                link.Enabled = true;
            }
        }
    }

    private async Task SwitchBuildFlavorAsync(AppBuildFlavor targetFlavor, LinkLabel switchLink)
    {
        if (!TryGetTransferToken(out var token))
            return;

        string? detectedRuntime = null;
        if (targetFlavor == AppBuildFlavor.Lite
            && !ApplicationUpdateService.IsDotNet10DesktopRuntimeInstalled(out detectedRuntime))
        {
            bool installedNow = await PromptInstallDotNet10DesktopRuntimeAsync(token);
            if (!installedNow || _isFormClosed || IsDisposed)
                return;
            if (!ApplicationUpdateService.IsDotNet10DesktopRuntimeInstalled(out detectedRuntime))
                return;
        }

        string liteSize = FormatBuildSizeLabel(AppBuildFlavor.Lite);
        string standaloneSize = FormatBuildSizeLabel(AppBuildFlavor.Standalone);
        string confirmPrompt = targetFlavor == AppBuildFlavor.Lite
            ? L.T(
                $"Обнаружен .NET 10 Desktop Runtime ({detectedRuntime ?? "10.0"}).\n\n"
                + $"Переключить MagicTray на лёгкую версию ({liteSize} вместо {standaloneSize})?\n\n"
                + "• Функционал полностью идентичен — ничего не отключается.\n"
                + "• Все ваши настройки, профили, хоткеи и автозапуск сохранятся.\n"
                + "• Файл MagicTray.exe обновится на месте и программа перезапустится.",
                $".NET 10 Desktop Runtime ({detectedRuntime ?? "10.0"}) is installed.\n\n"
                + $"Switch MagicTray to the Lite build ({liteSize} instead of {standaloneSize})?\n\n"
                + "• Features are 100% identical — nothing is removed.\n"
                + "• All settings, profiles, hotkeys, and autostart are preserved.\n"
                + "• MagicTray.exe will be replaced in place and restarted automatically.",
                $"已检测到 .NET 10 Desktop Runtime（{detectedRuntime ?? "10.0"}）。\n\n"
                + $"是否将 MagicTray 切换至轻量版（{liteSize}，原 {standaloneSize}）？\n\n"
                + "• 功能 100% 一致，没有任何删减。\n"
                + "• 所有设置、配置方案、快捷键和开机自启都会保留。\n"
                + "• 将原地替换 MagicTray.exe 并自动重启。")
            : L.T(
                $"Переключить MagicTray на автономную версию ({standaloneSize} со встроенным .NET 10)?\n\n"
                + "• Автономная версия не зависит от системного .NET 10.\n"
                + "• Функционал полностью идентичен, все настройки и автозапуск сохранятся.\n"
                + "• Файл MagicTray.exe обновится на месте и программа перезапустится.",
                $"Switch MagicTray to the Standalone build ({standaloneSize} with bundled .NET 10)?\n\n"
                + "• Runs without requiring system .NET 10.\n"
                + "• Features are 100% identical and all settings & autostart are preserved.\n"
                + "• MagicTray.exe will be replaced in place and restarted automatically.",
                $"是否将 MagicTray 切换至独立完整版（{standaloneSize}，内置 .NET 10）？\n\n"
                + "• 无需系统安装 .NET 10 即可独立运行。\n"
                + "• 功能 100% 一致，所有设置和开机自启都会保留。\n"
                + "• 将原地替换 MagicTray.exe 并自动重启。");

        if (MessageBox.Show(this, confirmPrompt, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        if (_isFormClosed || IsDisposed)
            return;

        var targetRelease = targetFlavor == AppBuildFlavor.Lite
            ? _lastAppCheck?.LiteRelease
            : _lastAppCheck?.StandaloneRelease;

        if (targetRelease is null)
        {
            var prevText = switchLink.Text;
            switchLink.Enabled = false;
            switchLink.Text = L.T("Поиск релиза на GitHub…", "Checking GitHub release…", "正在查询 GitHub 版本…");
            try
            {
                targetRelease = await _applicationUpdateService.FetchLatestReleaseForFlavorAsync(targetFlavor, token);
            }
            finally
            {
                if (!_isFormClosed && !IsDisposed && !switchLink.IsDisposed)
                {
                    switchLink.Text = prevText;
                    switchLink.Enabled = true;
                }
            }
        }

        if (_isFormClosed || IsDisposed)
            return;

        if (targetRelease is null)
        {
            MessageBox.Show(this,
                L.T(
                    "Не удалось получить ссылку на выбранную сборку с GitHub. Проверьте подключение к интернету и попробуйте снова.",
                    "Could not fetch the selected build from GitHub. Check your internet connection and try again.",
                    "无法从 GitHub 获取所选版本文件。请检查网络连接后重试。"),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (ApplicationUpdateService.CompareThreePartVersion(targetRelease.Version, _applicationUpdateService.CurrentVersion) < 0)
        {
            MessageBox.Show(this,
                L.T(
                    $"На GitHub сейчас доступна версия {targetRelease.Version.ToString(3)}, а у вас уже установлена более новая {_applicationUpdateService.CurrentVersion.ToString(3)}. Переключение отложено, чтобы не понижать версию.",
                    $"GitHub currently offers version {targetRelease.Version.ToString(3)}, while you are already running a newer build ({_applicationUpdateService.CurrentVersion.ToString(3)}). Switching was skipped to avoid downgrading.",
                    $"GitHub 当前最新版本为 {targetRelease.Version.ToString(3)}，而您正在运行更新的 {_applicationUpdateService.CurrentVersion.ToString(3)}。为避免降级已取消切换。"),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        HardwareSettings.PreferredBuildFlavor = targetFlavor == AppBuildFlavor.Lite ? "Lite" : "Standalone";
        await DownloadApplicationUpdateAsync(targetRelease, switchLink);
    }

    private async Task<bool> PromptInstallDotNet10DesktopRuntimeAsync(CancellationToken token)
    {
        string? wingetPath = ApplicationUpdateService.FindWingetPath();
        int chosenAction = 0; // 0 = cancel, 1 = winget, 2 = open website

        using (var dlg = new Form
        {
            Text = L.T("Требуется .NET 10 Desktop Runtime", ".NET 10 Desktop Runtime Required", "需要 .NET 10 Desktop Runtime"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        })
        {
            dlg.Padding = ThemePalette.ScalePadding(dlg, 16);
            int contentWidth = ThemePalette.Scale(dlg, 460);

            var stack = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill
            };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));

            var lblHeadline = new Label
            {
                Text = L.T(
                    "На этом компьютере не найден .NET 10 Desktop Runtime (x64).",
                    ".NET 10 Desktop Runtime (x64) was not found on this PC.",
                    "此电脑未检测到 .NET 10 Desktop Runtime (x64)。"),
                Font = ThemePalette.BoldFont,
                AutoSize = true,
                MaximumSize = new Size(contentWidth, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 8)
            };

            string liteSizeHint = FormatBuildSizeLabel(AppBuildFlavor.Lite);
            string standaloneSizeHint = FormatBuildSizeLabel(AppBuildFlavor.Standalone);
            var lblWhy = new Label
            {
                Text = L.T(
                    "Зачем он нужен:\n"
                    + "• Это официальная бесплатная системная библиотека Microsoft (~55 МБ, ставится в Windows один раз).\n"
                    + $"• С ней лёгкая версия MagicTray весит всего {liteSizeHint} вместо {standaloneSizeHint} и обновляется в 14 раз быстрее.\n"
                    + "• Функционал полностью одинаковый, все ваши настройки, профили и автозапуск сохранятся.\n\n"
                    + $"Если не хотите ничего дополнительно устанавливать, можно остаться на автономной версии ({standaloneSizeHint}) — она уже работает полностью автономно.",
                    "Why is it needed:\n"
                    + "• It is Microsoft's official free Windows system runtime (~55 MB, installed once).\n"
                    + $"• With it installed, the Lite build of MagicTray is only {liteSizeHint} instead of {standaloneSizeHint} and updates ~14× faster.\n"
                    + "• Features are 100% identical, and all your settings, profiles, and autostart are preserved.\n\n"
                    + $"If you prefer not to install anything extra, you can simply stay on the Standalone build ({standaloneSizeHint}).",
                    "为什么需要安装它：\n"
                    + "• 这是微软官方免费的 Windows 运行库（约 55 MB，只需安装一次）。\n"
                    + $"• 安装后，MagicTray 轻量版体积仅 {liteSizeHint}（独立版 {standaloneSizeHint}），更新下载快 14 倍。\n"
                    + "• 功能完全一致，您的所有设置、配置方案与开机自启都会完整保留。\n\n"
                    + $"如不想额外安装组件，继续使用当前独立完整版（{standaloneSizeHint}）即可。"),
                Font = ThemePalette.BaseFont,
                AutoSize = true,
                MaximumSize = new Size(contentWidth, 0),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 0, 14)
            };

            var btnFlow = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = true,
                AutoSize = true,
                Dock = DockStyle.Fill,
                Margin = Padding.Empty
            };

            var btnCancel = new Button
            {
                Text = L.T("Отмена", "Cancel", "取消"),
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
                DialogResult = DialogResult.Cancel
            };
            btnFlow.Controls.Add(btnCancel);

            var btnSite = new Button
            {
                Text = L.T("Скачать с сайта Microsoft…", "Download from Microsoft…", "前往微软官网下载…"),
                AutoSize = true,
                Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
                Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 0),
                Tag = wingetPath is null ? "primary" : null
            };
            btnSite.Click += (_, _) => { chosenAction = 2; dlg.DialogResult = DialogResult.OK; dlg.Close(); };
            btnFlow.Controls.Add(btnSite);

            if (wingetPath is not null)
            {
                var btnWinget = new Button
                {
                    Text = L.T("Установить автоматически (winget)", "Install automatically (winget)", "自动安装 (winget)"),
                    AutoSize = true,
                    Padding = ThemePalette.ScalePadding(dlg, 12, 4, 12, 4),
                    Margin = ThemePalette.ScalePadding(dlg, 0, 0, 6, 0),
                    Tag = "primary"
                };
                btnWinget.Click += (_, _) => { chosenAction = 1; dlg.DialogResult = DialogResult.OK; dlg.Close(); };
                btnFlow.Controls.Add(btnWinget);
                dlg.AcceptButton = btnWinget;
            }
            else
            {
                dlg.AcceptButton = btnSite;
            }

            dlg.CancelButton = btnCancel;
            stack.Controls.Add(lblHeadline, 0, 0);
            stack.Controls.Add(lblWhy, 0, 1);
            stack.Controls.Add(btnFlow, 0, 2);
            dlg.Controls.Add(stack);

            ThemePalette.Apply(dlg);
            ThemePalette.EnsureFormFitsContent(dlg);
            if (dlg.ShowDialog(this) != DialogResult.OK)
                return false;
        }

        if (_isFormClosed || IsDisposed)
            return false;

        if (chosenAction == 2)
        {
            try
            {
                using var _ = Process.Start(new ProcessStartInfo(ApplicationUpdateService.DotNet10DesktopRuntimeDownloadUrl)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to open .NET 10 download URL", ex);
            }

            MessageBox.Show(this,
                L.T(
                    "Открыта официальная страница Microsoft.\n\nСкачайте и установите «.NET Desktop Runtime 10.0 — Windows x64», затем снова нажмите «Переключиться на лёгкую версию».",
                    "Opened the official Microsoft download page.\n\nDownload and install \".NET Desktop Runtime 10.0 — Windows x64\", then click \"Switch to Lite build\" again.",
                    "已打开微软官方下载页面。\n\n请下载并安装 “.NET Desktop Runtime 10.0 — Windows x64”，安装完成后再次点击“切换至轻量版”。"),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return false;
        }

        if (chosenAction == 1 && wingetPath is not null)
        {
            var prevStatus = _statusLabel.Text;
            var prevColor = _statusLabel.ForeColor;
            SetBusy(true);
            _exportButton.Enabled = false;
            _importButton.Enabled = false;
            _statusLabel.Text = L.T(
                "Установка .NET 10 Desktop Runtime через winget…",
                "Installing .NET 10 Desktop Runtime via winget…",
                "正在通过 winget 安装 .NET 10 Desktop Runtime…");
            _statusLabel.ForeColor = _colors.Accent;
            try
            {
                var psi = new ProcessStartInfo(wingetPath)
                {
                    UseShellExecute = true
                };
                psi.ArgumentList.Add("install");
                psi.ArgumentList.Add("--id");
                psi.ArgumentList.Add(ApplicationUpdateService.DotNet10WingetPackageId);
                psi.ArgumentList.Add("--exact");
                psi.ArgumentList.Add("--source");
                psi.ArgumentList.Add("winget");
                psi.ArgumentList.Add("--accept-package-agreements");
                psi.ArgumentList.Add("--accept-source-agreements");

                using var proc = Process.Start(psi);
                if (proc is not null)
                    await proc.WaitForExitAsync(token);
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                AppLog.Error("winget .NET 10 install failed", ex);
                if (!_isFormClosed && !IsDisposed)
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                if (!_isFormClosed && !IsDisposed)
                {
                    SetBusy(false);
                    _statusLabel.Text = prevStatus;
                    _statusLabel.ForeColor = prevColor;
                    _exportButton.Enabled = true;
                    _importButton.Enabled = true;
                }
            }

            if (_isFormClosed || IsDisposed)
                return false;

            if (ApplicationUpdateService.IsDotNet10DesktopRuntimeInstalled(out _))
                return true;

            MessageBox.Show(this,
                L.T(
                    ".NET 10 Desktop Runtime после завершения winget не обнаружен (возможно, установка была отменена). Вы можете скачать его с сайта Microsoft или повторить попытку.",
                    ".NET 10 Desktop Runtime was not detected after winget exited (installation may have been cancelled). You can download it from Microsoft or try again.",
                    "winget 结束后未检测到 .NET 10 Desktop Runtime（可能已取消安装）。您可以前往微软官网手动下载或重试。"),
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        return false;
    }

    internal static bool TryGetExistingDownloadedPath(
        IDictionary<(int ComponentId, string Version), string> map,
        int componentId,
        string version,
        out string path)
    {
        var key = (componentId, version);
        if (map.TryGetValue(key, out var candidate) && !string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate))
        {
            path = candidate;
            return true;
        }
        map.Remove(key);
        path = string.Empty;
        return false;
    }

    private void MarkRowAsDownloaded(LinkLabel? link, DriverUpdate update, string savedPath)
    {
        _downloadedPaths[(update.Component.Id, update.Version)] = savedPath;
        if (link is null || link.IsDisposed || _isFormClosed || IsDisposed)
            return;
        link.Text = L.T("✓ Скачано", "✓ Downloaded", "✓ 已下载");
        link.LinkColor = link.ActiveLinkColor = link.VisitedLinkColor = _okColor;
        _toolTip.SetToolTip(link, L.T(
            $"Файл скачан: {savedPath}\nНажмите, чтобы запустить установку или открыть папку.",
            $"Downloaded file: {savedPath}\nClick to launch installer or open folder.",
            $"已下载文件：{savedPath}\n点击启动安装程序或打开文件夹。"));
    }

    private async Task HandleDownloadedFileActionAsync(DriverUpdate update, string savedPath)
    {
        if (_isFormClosed || IsDisposed || !TryGetTransferToken(out var token))
            return;

        string compName = ComponentTitle(update.Component);
        bool isBios = update.Component.Id == 23;
        string prompt = isBios
            ? L.T($"Обновление BIOS {update.Version} скачано и проверено:\n{savedPath}\n\nПеред прошивкой подключите зарядное устройство (AC) и сохраните открытые документы.\n\n«Да» — запустить прошивку BIOS сейчас\n«Нет» — показать файл в папке\n«Отмена» — закрыть",
                  $"BIOS update {update.Version} downloaded and verified:\n{savedPath}\n\nConnect your AC charger and save all open work before flashing.\n\n\"Yes\" — launch BIOS installer now\n\"No\" — show file in folder\n\"Cancel\" — close",
                  $"BIOS 更新 {update.Version} 已下载并验证：\n{savedPath}\n\n刷写前请接通电源适配器并保存所有未保存工作。\n\n“是” — 立即启动 BIOS 安装程序\n“否” — 在文件夹中显示文件\n“取消” — 关闭")
            : L.T($"Пакет {compName} ({update.Version}) скачан и проверен:\n{savedPath}\n\n«Да» — запустить установщик сейчас\n«Нет» — показать файл в папке\n«Отмена» — закрыть",
                  $"Package {compName} ({update.Version}) downloaded and verified:\n{savedPath}\n\n\"Yes\" — launch installer now\n\"No\" — show file in folder\n\"Cancel\" — close",
                  $"安装包 {compName} ({update.Version}) 已下载并验证：\n{savedPath}\n\n“是” — 立即启动安装程序\n“否” — 在文件夹中显示文件\n“取消” — 关闭");

        var action = MessageBox.Show(this, prompt, Text, MessageBoxButtons.YesNoCancel,
            isBios ? MessageBoxIcon.Warning : MessageBoxIcon.Question);
        if (_isFormClosed || IsDisposed)
            return;

        if (action == DialogResult.Yes)
        {
            bool shouldRefresh = false;
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(savedPath) { UseShellExecute = true });
                if (proc is not null)
                    await proc.WaitForExitAsync(token);
                shouldRefresh = !_isFormClosed && !IsDisposed;
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex)
            {
                AppLog.Error($"Failed to launch installer {savedPath}", ex);
                if (!_isFormClosed && !IsDisposed)
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }

            if (shouldRefresh && !_isFormClosed && !IsDisposed && TryGetTransferToken(out var refreshToken))
            {
                _components = await _service.BuildDeviceListAsync(refreshToken);
                if (_isFormClosed || IsDisposed)
                    return;
                RenderRows(_components, [], null);
                await ScanAsync(force: true);
            }
        }
        else if (action == DialogResult.No)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{savedPath}\"") { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Error($"Failed to open explorer for {savedPath}", ex); }
        }
    }

    private void SetDownloadControlsBusy(bool busy, LinkLabel? activeLink = null)
    {
        _downloadInProgress = busy;
        _refreshButton.Enabled = !busy;
        _onlyUpdatesCheck.Enabled = !busy;
        _exportButton.Enabled = !busy;
        _importButton.Enabled = !busy;
        _updateAllButton.Enabled = !busy && GetPendingDriverUpdates().Count > 0;
        foreach (var row in _driverRows.Values)
        {
            if (!row.VersionLink.IsDisposed && !ReferenceEquals(row.VersionLink, activeLink))
                row.VersionLink.Enabled = !busy;
        }
    }

    private async Task DownloadDriverAsync(DriverUpdate update, LinkLabel link)
    {
        if (_downloadInProgress || !TryGetTransferToken(out var token))
            return;

        string? chosenPath = DriverUpdateService.PromptSavePath(update, this);
        if (string.IsNullOrWhiteSpace(chosenPath) || _isFormClosed || IsDisposed)
            return;

        var versionText = link.Text;
        var prevStatus = _statusLabel.Text;
        var prevStatusColor = _statusLabel.ForeColor;
        string compName = ComponentTitle(update.Component);
        bool succeeded = false;
        string? downloadedFilePath = null;

        SetDownloadControlsBusy(true, link);
        link.Enabled = false;
        link.Text = L.T("Подключение…", "Connecting…", "连接中…");
        _statusLabel.Text = L.T(
            $"Подключение к серверу для {compName} ({update.Version})…",
            $"Connecting for {compName} ({update.Version})…",
            $"正在连接以获取 {compName} ({update.Version})…");
        _statusLabel.ForeColor = _colors.Accent;
        _progress.Style = ProgressBarStyle.Marquee;
        _progress.Value = 0;
        _progress.Visible = true;
        try
        {
            string savedPath = await _service.DownloadToPathAsync(update, chosenPath, new Progress<int>(percent =>
            {
                if (_isFormClosed || IsDisposed || link.IsDisposed)
                    return;
                if (percent < 0)
                {
                    _progress.Style = ProgressBarStyle.Marquee;
                    link.Text = L.T("Загрузка…", "Downloading…", "正在下载…");
                    _statusLabel.Text = L.T(
                        $"Загрузка {compName} ({update.Version})…",
                        $"Downloading {compName} ({update.Version})…",
                        $"正在下载 {compName} ({update.Version})…");
                    return;
                }
                _progress.Style = ProgressBarStyle.Continuous;
                percent = Math.Clamp(percent, _progress.Minimum, _progress.Maximum);
                _progress.Value = percent;
                _statusLabel.Text = L.T(
                    $"Загрузка {compName} ({update.Version})… {percent}%",
                    $"Downloading {compName} ({update.Version})… {percent}%",
                    $"正在下载 {compName} ({update.Version})… {percent}%");
                link.Text = percent < 100
                    ? L.T($"Загрузка… {percent}%", $"Downloading… {percent}%", $"正在下载… {percent}%")
                    : L.T("Проверка файла…", "Verifying file…", "正在验证文件…");
            }), token);

            if (_isFormClosed || IsDisposed)
                return;

            succeeded = true;
            downloadedFilePath = savedPath;
            _progress.Visible = false;
            _progress.Style = ProgressBarStyle.Marquee;
            MarkRowAsDownloaded(link, update, savedPath);
            _statusLabel.Text = L.T(
                $"Скачано и проверено: {Path.GetFileName(savedPath)}",
                $"Downloaded and verified: {Path.GetFileName(savedPath)}",
                $"已下载并验证：{Path.GetFileName(savedPath)}");
            _statusLabel.ForeColor = _okColor;
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception exception)
        {
            AppLog.Error("Driver download failed", exception);
            if (!_isFormClosed && !IsDisposed)
                MessageBox.Show(this, exception.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            if (!_isFormClosed && !IsDisposed)
            {
                _progress.Visible = false;
                _progress.Style = ProgressBarStyle.Marquee;
                if (!succeeded)
                {
                    _statusLabel.Text = prevStatus;
                    _statusLabel.ForeColor = prevStatusColor;
                    if (!link.IsDisposed)
                        link.Text = versionText;
                }
                if (!link.IsDisposed)
                    link.Enabled = true;
                SetDownloadControlsBusy(false);
            }
            else
            {
                _downloadInProgress = false;
            }
        }

        if (succeeded && downloadedFilePath is not null && !_isFormClosed && !IsDisposed)
            await HandleDownloadedFileActionAsync(update, downloadedFilePath);
    }

    internal static IReadOnlyList<DriverUpdate> FilterRequiredPendingUpdates(
        IEnumerable<DriverComponent> components,
        IEnumerable<DriverUpdate> updates)
    {
        var requiredIds = components.Where(IsRequiredDisplayedComponent).Select(c => c.Id).ToHashSet();
        return updates
            .Where(u => u.IsUpdate && requiredIds.Contains(u.Component.Id))
            .OrderBy(u => u.Component.Id == 23 ? 1 : 0) // BIOS всегда последним шагом
            .ThenBy(u => GetPriorityRank(u.Component.Id))
            .ToList();
    }

    private IReadOnlyList<DriverUpdate> GetPendingDriverUpdates()
        => FilterRequiredPendingUpdates(_components, _lastUpdates);

    private void SyncUpdateAllButton()
    {
        var pending = GetPendingDriverUpdates();
        _updateAllButton.Enabled = pending.Count > 0 && _refreshButton.Enabled;
        _updateAllButton.Text = pending.Count > 0
            ? L.T($"Обновить всё ({pending.Count})", $"Update all ({pending.Count})", $"全部更新 ({pending.Count})")
            : L.T("Обновить всё", "Update all", "全部更新");
        ApplyButtonAccent(_updateAllButton, primary: pending.Count > 0);
        ApplyButtonAccent(_refreshButton, primary: pending.Count == 0);
        ThemePalette.EnsureFormFitsContent(this);
    }

    private void ApplyButtonAccent(Button btn, bool primary)
    {
        btn.FlatAppearance.BorderColor = primary ? _colors.Accent : _colors.Border;
        btn.BackColor = primary ? _colors.Accent : _colors.ButtonBack;
        btn.ForeColor = primary ? Color.White : _colors.Foreground;
        btn.FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Light(_colors.Accent, 0.1f) : _colors.ButtonHover;
    }

    private async Task UpdateAllAsync()
    {
        var pending = GetPendingDriverUpdates();
        if (pending.Count == 0 || _downloadInProgress || !TryGetTransferToken(out var token))
            return;

        string defaultDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads",
            $"HONOR-Drivers-{DateTime.Now:yyyy-MM-dd}");
        using var dialog = new FolderBrowserDialog
        {
            Description = L.T(
                "Выберите папку для сохранения всех проверенных установщиков драйверов",
                "Select a folder to save all verified driver installers",
                "选择保存所有已验证驱动程序安装包的文件夹"),
            InitialDirectory = Directory.Exists(defaultDir) ? defaultDir : Path.GetDirectoryName(defaultDir)!,
            ShowNewFolderButton = true
        };
        if (dialog.ShowDialog(this) != DialogResult.OK || string.IsNullOrWhiteSpace(dialog.SelectedPath))
            return;
        if (_isFormClosed || IsDisposed)
            return;

        string targetFolder = dialog.SelectedPath;
        var prevStatus = _statusLabel.Text;
        var prevColor = _statusLabel.ForeColor;
        SetDownloadControlsBusy(true);
        SetBusy(true);
        _updateAllButton.Enabled = false;
        _exportButton.Enabled = false;
        _importButton.Enabled = false;
        _progress.Style = ProgressBarStyle.Continuous;
        _progress.Value = 0;
        _progress.Visible = true;

        var downloaded = new List<(DriverUpdate Update, string FilePath)>();
        var failed = new List<string>();
        try
        {
            for (int i = 0; i < pending.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var u = pending[i];
                string compName = ComponentTitle(u.Component);
                _statusLabel.Text = L.T(
                    $"Загрузка {i + 1} из {pending.Count}: {compName} ({u.Version})…",
                    $"Downloading {i + 1} of {pending.Count}: {compName} ({u.Version})…",
                    $"正在下载 {i + 1}/{pending.Count}: {compName} ({u.Version})…");
                _statusLabel.ForeColor = _colors.Accent;
                _progress.Value = 0;

                _driverRows.TryGetValue(u.Component.Id, out var row);
                try
                {
                    var path = await _service.DownloadToFolderAsync(u, targetFolder, new Progress<int>(percent =>
                    {
                        if (_isFormClosed || IsDisposed) return;
                        percent = Math.Clamp(percent, _progress.Minimum, _progress.Maximum);
                        _progress.Value = percent;
                        if (row is not null && !row.VersionLink.IsDisposed)
                        {
                            row.VersionLink.Text = percent < 100
                                ? L.T($"Загрузка… {percent}%", $"Downloading… {percent}%", $"正在下载… {percent}%")
                                : L.T("Проверка…", "Verifying…", "验证中…");
                        }
                    }), token);

                    downloaded.Add((u, path));
                    MarkRowAsDownloaded(row?.VersionLink, u, path);
                }
                catch (OperationCanceledException) { throw; }
                catch (ObjectDisposedException) { throw; }
                catch (Exception ex)
                {
                    AppLog.Error($"Batch download failed for {u.Component.Name} {u.Version}", ex);
                    failed.Add($"{compName} ({ex.Message})");
                    if (row is not null && !row.VersionLink.IsDisposed)
                        row.VersionLink.Text = L.T("Ошибка", "Error", "失败");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            if (!_isFormClosed && !IsDisposed)
            {
                _progress.Visible = false;
                _progress.Style = ProgressBarStyle.Marquee;
                _statusLabel.Text = prevStatus;
                _statusLabel.ForeColor = prevColor;
                _exportButton.Enabled = true;
                _importButton.Enabled = true;
                SetBusy(false);
                SetDownloadControlsBusy(false);
                SyncUpdateAllButton();
            }
            else
            {
                _downloadInProgress = false;
            }
        }

        if (_isFormClosed || IsDisposed) return;
        if (downloaded.Count == 0)
        {
            if (failed.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, failed), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        string summary = L.T(
            $"Скачано и проверено пакетов: {downloaded.Count} из {pending.Count}.\nПапка: {targetFolder}"
            + (failed.Count > 0 ? $"\n\nОшибки ({failed.Count}):\n" + string.Join("\n", failed) : "")
            + "\n\nЗапустить установщики по очереди сейчас?\n(«Нет» — просто открыть папку с загруженными файлами)",
            $"Downloaded and verified {downloaded.Count} of {pending.Count} packages.\nFolder: {targetFolder}"
            + (failed.Count > 0 ? $"\n\nErrors ({failed.Count}):\n" + string.Join("\n", failed) : "")
            + "\n\nRun installers sequentially now?\n(\"No\" simply opens the download folder)",
            $"已下载并验证 {downloaded.Count}/{pending.Count} 个更新包。\n目录：{targetFolder}"
            + (failed.Count > 0 ? $"\n\n失败 ({failed.Count})：\n" + string.Join("\n", failed) : "")
            + "\n\n是否按顺序立即启动安装程序？（选择“否”将打开下载文件夹）");

        var choice = MessageBox.Show(this, summary, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (_isFormClosed || IsDisposed) return;
        if (choice == DialogResult.No)
        {
            try { Process.Start(new ProcessStartInfo(targetFolder) { UseShellExecute = true }); }
            catch (Exception ex) { AppLog.Error("Failed to open driver download folder", ex); }
            return;
        }

        bool ranAnyInstaller = false;
        var driverInstallers = downloaded.Where(x => x.Update.Component.Id != 23).ToList();
        var biosInstaller = downloaded.FirstOrDefault(x => x.Update.Component.Id == 23);
        foreach (var (_, filePath) in driverInstallers)
        {
            if (_isFormClosed || IsDisposed || !TryGetTransferToken(out var waitToken))
                break;
            try
            {
                using var proc = Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                ranAnyInstaller = true;
                if (proc is not null)
                    await proc.WaitForExitAsync(waitToken);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex) { AppLog.Error($"Failed to launch installer {filePath}", ex); }
        }

        if (biosInstaller.FilePath is not null && !_isFormClosed && !IsDisposed)
        {
            var runBios = MessageBox.Show(this,
                L.T($"Готово к установке обновления BIOS {biosInstaller.Update.Version}.\n\nПеред запуском обязательно подключите зарядное устройство (AC) и сохраните открытые документы.\nЗапустить прошивку BIOS?",
                    $"Ready to run BIOS update {biosInstaller.Update.Version}.\n\nConnect your AC charger and save all open work before proceeding.\nLaunch BIOS installer?",
                    $"准备安装 BIOS 更新 {biosInstaller.Update.Version}。\n\n继续前请务必接通电源适配器并保存所有未保存工作。\n是否立即启动 BIOS 安装程序？"),
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (runBios == DialogResult.Yes && !_isFormClosed && !IsDisposed && TryGetTransferToken(out var biosToken))
            {
                try
                {
                    using var proc = Process.Start(new ProcessStartInfo(biosInstaller.FilePath) { UseShellExecute = true });
                    ranAnyInstaller = true;
                    if (proc is not null)
                        await proc.WaitForExitAsync(biosToken);
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch (Exception ex) { AppLog.Error($"Failed to launch BIOS installer {biosInstaller.FilePath}", ex); }
            }
        }

        if (ranAnyInstaller && !_isFormClosed && !IsDisposed && TryGetTransferToken(out var finalToken))
        {
            try
            {
                _components = await _service.BuildDeviceListAsync(finalToken);
                if (_isFormClosed || IsDisposed) return;
                RenderRows(_components, [], null);
                await ScanAsync(force: true);
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private void SetBusy(bool busy)
    {
        _refreshButton.Enabled = !busy;
        _updateAllButton.Enabled = !busy && GetPendingDriverUpdates().Count > 0;
        _progress.Visible = busy;
    }

    private static string Category(DriverComponent component) => component.Id switch
    {
        1 or 2 or 4 or 6 or 12 or 55 or 56 or 65 or 73 or 74 or 310 or 311 or 312 or 313 or 314 or 315 or 316 or 318 => L.T("Чипсет", "Chipset", "芯片组"),
        3 or 87 or 301 => L.T("Графика", "Graphics", "显卡"),
        14 or 317 => L.T("Аудио", "Audio", "音频"),
        15 => L.T("Сеть", "Networking", "网络"),
        16 => "Bluetooth",
        18 => L.T("Отпечаток", "Fingerprint", "指纹识别"),
        41 => L.T("Монитор", "Monitor", "显示器"),
        52 => "NFC",
        76 or 78 => L.T("Камера", "Camera", "摄像头"),
        88 => L.T("Программы", "Software", "软件"),
        23 => "BIOS",
        _ => component.DisplayName
    };

    private static string RowTitle(DriverComponent component)
        => string.IsNullOrWhiteSpace(component.DeviceName)
            ? ComponentTitle(component)
            : component.DeviceName;

    private static string ComponentTitle(DriverComponent component) => component.Id switch
    {
        1 => L.T("Чипсет", "Chipset", "芯片组"),
        2 => "Intel Management Engine",
        3 => L.T("Графика", "Graphics", "显卡"),
        301 => "NVIDIA Graphics",
        310 => "AMD PSP",
        311 => "AMD PMF",
        312 => "AMD PPM",
        313 => "AMD I2C",
        314 => "AMD MicroPEP",
        315 => "AMD GPIO",
        316 => "AMD Sensor Fusion Hub",
        317 => "AMD Audio CoProcessor",
        318 => "AMD USB4 / Retimer",
        4 => "Serial IO",
        6 => L.T("Платформенная служба (DPTF)", "Platform framework (DPTF)", "平台框架 (DPTF)"),
        12 => L.T("Сторожевой таймер", "Watchdog", "看门狗"),
        14 => L.T("Аудио", "Audio", "音频"),
        15 => "Wi-Fi",
        16 => "Bluetooth",
        18 => L.T("Сканер отпечатка", "Fingerprint", "指纹识别"),
        23 => "BIOS",
        38 => L.T("Горячие клавиши и индикаторы (OSD)", "Hotkeys & On-Screen Display (OSD)", "快捷键与屏幕提示 (OSD)"),
        41 => L.T("Монитор", "Monitor", "显示器"),
        52 => "NFC",
        55 => "Intel PPM",
        56 => "Intel TXT",
        65 => "Intel Smart Sound",
        73 => "Intel PMT",
        79 => "Intel ISH",
        80 => "Intel GNA",
        74 => HardwareCapabilities.Current.CpuVendor == CpuVendor.Amd
            ? L.T("Нейропроцессор (AMD IPU / NPU)", "AMD IPU / NPU", "神经处理器 (AMD IPU / NPU)")
            : "Intel NPU",
        76 => L.T("Камера", "Camera", "摄像头"),
        78 => "Windows Studio Effects",
        87 => L.T("Виртуальный дисплей", "Virtual Display", "虚拟显示器"),
        88 => L.T("Виртуальное HID-устройство", "Virtual HID", "虚拟 HID 设备"),
        _ => component.DisplayName
    };

    private static string FormatDate(string? value)
        => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var date)
            ? date.ToString("d", CultureInfo.CurrentCulture)
            : string.Empty;

    private static string FormatVersionText(DriverUpdate? update, DriverComponent component)
    {
        if (update is { IsUpdate: true })
            return $"↓ {update.Version}";
        if (update is not null && component.CurrentVersion == "0")
            return update.Version;
        return component.CurrentVersion == "0" ? "—" : component.CurrentVersion;
    }

    private static string? _cachedModel;

    private static string ReadModel()
    {
        if (!string.IsNullOrWhiteSpace(_cachedModel))
            return _cachedModel;

        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Model FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            string? wmiModel = null;
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (wmiModel is not null)
                        continue;
                    var v = Convert.ToString(item["Model"])?.Trim();
                    if (!string.IsNullOrWhiteSpace(v)
                        && !v.Equals("To be filled by O.E.M.", StringComparison.OrdinalIgnoreCase)
                        && !v.Equals("Default string", StringComparison.OrdinalIgnoreCase))
                    {
                        wmiModel = v;
                    }
                }
            }
            if (!string.IsNullOrWhiteSpace(wmiModel))
            {
                _cachedModel = wmiModel;
                return wmiModel;
            }
        }
        catch { }

        _cachedModel = Convert.ToString(Registry.GetValue(
            @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "HONOR")) ?? "HONOR";
        return _cachedModel;
    }

    private static string ReadSerialNumber()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS");
            using var results = searcher.Get();
            string? serial = null;
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    if (serial is not null)
                        continue;
                    var v = Convert.ToString(item["SerialNumber"]);
                    if (!string.IsNullOrWhiteSpace(v))
                        serial = v;
                }
            }
            return serial ?? "—";
        }
        catch { return "—"; }
    }

    internal static string FormatBuildSizeLabel(AppBuildFlavor flavor)
    {
        double? measuredMb = null;
        try
        {
            if (flavor == ApplicationUpdateService.CurrentBuildFlavor
                && Environment.ProcessPath is { Length: > 0 } exePath
                && File.Exists(exePath))
            {
                double mb = new FileInfo(exePath).Length / (1024.0 * 1024.0);
                if (mb is >= 1.0 and <= 200.0)
                    measuredMb = mb;
            }
        }
        catch { }

        if (flavor == AppBuildFlavor.Lite)
        {
            double val = measuredMb ?? 3.5;
            string ru = val.ToString("0.0", new System.Globalization.CultureInfo("ru-RU"));
            string en = val.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
            return L.T($"~{ru} МБ", $"~{en} MB", $"约 {en} MB");
        }

        int standaloneVal = measuredMb is { } m ? Math.Max(10, (int)Math.Round(m)) : 48;
        return L.T($"~{standaloneVal} МБ", $"~{standaloneVal} MB", $"约 {standaloneVal} MB");
    }

    private const int WmSetRedraw = 0x000B;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private static void SetRedraw(Control control, bool enabled)
    {
        if (control.IsHandleCreated && !control.IsDisposed)
            SendMessage(control.Handle, WmSetRedraw, enabled ? (IntPtr)1 : IntPtr.Zero, IntPtr.Zero);
    }

    private class BufferedPanel : Panel
    {
        internal BufferedPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    private sealed class BufferedScrollPanel : BufferedPanel
    {
        protected override Point ScrollToControl(Control activeControl)
            => DisplayRectangle.Location;
    }

    private sealed class BufferedTableLayoutPanel : TableLayoutPanel
    {
        internal BufferedTableLayoutPanel()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        }
    }

    private sealed class VerticalStackPanel : BufferedPanel
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal bool IsCollapsed { get; set; }

        public override Size GetPreferredSize(Size proposedSize)
        {
            int targetW = proposedSize.Width > 0 && proposedSize.Width < int.MaxValue ? proposedSize.Width : Math.Max(1, Width);
            return new Size(targetW, IsCollapsed ? 0 : MeasureVerticalHeight(targetW));
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            if (!IsCollapsed)
                LayoutVerticalChildren();
        }

        private static bool ShouldIncludeChild(Control c)
            => c is not VerticalStackPanel { IsCollapsed: true };

        private int MeasureVerticalHeight(int containerWidth)
        {
            int availW = Math.Max(1, containerWidth - Padding.Horizontal);
            int y = Padding.Top;
            foreach (Control c in Controls)
            {
                if (!ShouldIncludeChild(c))
                    continue;

                y += c.Margin.Top;
                int childW = Math.Max(1, availW - c.Margin.Horizontal);
                var pref = c.GetPreferredSize(new Size(childW, 0));
                int childH = Math.Max(c.MinimumSize.Height, pref.Height);
                y += childH + c.Margin.Bottom;
            }
            return Math.Max(1, y + Padding.Bottom);
        }

        internal void LayoutVerticalChildren()
        {
            if (IsCollapsed)
            {
                if (Height != 0)
                    Height = 0;
                return;
            }

            int availW = Math.Max(1, Width - Padding.Horizontal);
            int y = Padding.Top;
            foreach (Control c in Controls)
            {
                if (!ShouldIncludeChild(c))
                    continue;

                y += c.Margin.Top;
                int targetX = Padding.Left + c.Margin.Left;
                int childW = Math.Max(1, availW - c.Margin.Horizontal);
                var pref = c.GetPreferredSize(new Size(childW, 0));
                int childH = Math.Max(c.MinimumSize.Height, pref.Height);
                if (c.Left != targetX || c.Top != y || c.Width != childW || c.Height != childH)
                    c.SetBounds(targetX, y, childW, childH, BoundsSpecified.All);
                if (c is VerticalStackPanel nested)
                    nested.LayoutVerticalChildren();
                y += childH + c.Margin.Bottom;
            }

            int targetH = Math.Max(1, y + Padding.Bottom);
            if (Height != targetH)
                Height = targetH;
        }
    }
}
