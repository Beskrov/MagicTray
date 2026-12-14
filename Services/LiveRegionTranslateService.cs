using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Постоянный («живой») перевод выбранной области экрана:
/// - прозрачное прокликиваемое окно поверх всех программ (WS_EX_TRANSPARENT + TransparencyKey);
/// - исключено из захвата экрана (WDA_EXCLUDEFROMCAPTURE), чтобы не заслонять само себя;
/// - сравнивает отпечаток кадров и текст OCR перед отправкой, кэширует фразы и бережёт лимиты.
/// </summary>
internal sealed class LiveRegionTranslateService : IDisposable
{
    private const int PollIntervalMs = 850;
    private const int MaxCacheEntries = 600;
    private const uint WdaExcludeFromCapture = 0x00000011;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExLayered = 0x00080000;
    private const int WsExNoActivate = 0x08000000;
    private const int WmNcLButtonDown = 0x00A1;
    private const int HtCaption = 0x0002;
    private const int WmDpiChanged = 0x02E0;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint dwAffinity);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    private sealed class LiveCanvasForm : Form
    {
        private readonly Color _keyColor = Color.FromArgb(255, 1, 2, 3);
        private readonly List<TranslatedOverlayBox> _boxes = [];
        private readonly Rectangle _targetBounds;
        internal bool ExcludedFromCapture;

        public LiveCanvasForm(Rectangle bounds)
        {
            _targetBounds = bounds;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            ShowInTaskbar = false;
            TopMost = true;
            BackColor = _keyColor;
            TransparencyKey = _keyColor;
            DoubleBuffered = true;
            SetStyle(
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint,
                true);
        }

        private void EnforceExactBounds()
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            _ = SetWindowPos(
                Handle,
                IntPtr.Zero,
                _targetBounds.X,
                _targetBounds.Y,
                _targetBounds.Width,
                _targetBounds.Height,
                SwpNoZOrder | SwpNoActivate);
            if (Bounds != _targetBounds)
                Bounds = _targetBounds;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExTransparent | WsExLayered | WsExNoActivate | WsExToolWindow;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            EnforceExactBounds();
            ExcludedFromCapture = SetWindowDisplayAffinity(Handle, WdaExcludeFromCapture);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            EnforceExactBounds();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmDpiChanged)
            {
                EnforceExactBounds();
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
        }

        internal void SetBoxes(IReadOnlyList<TranslatedOverlayBox> boxes)
        {
            _boxes.Clear();
            _boxes.AddRange(boxes);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(_keyColor);
            var accent = ThemePalette.Current.Accent;
            using (var borderPen = new Pen(Color.FromArgb(255, accent), 1f) { DashStyle = DashStyle.Dot })
                e.Graphics.DrawRectangle(borderPen, 0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));

            ScreenTranslateService.DrawTranslatedBoxesOnly(e.Graphics, _boxes, ClientSize, opaqueForTransparencyKey: true);
        }
    }

    private sealed class LiveControlBarForm : Form
    {
        internal LiveControlBarForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Tag = "card";
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= WsExToolWindow;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _ = SetWindowDisplayAffinity(Handle, WdaExcludeFromCapture);
        }

        internal void AttachDragHandle(Control ctrl)
        {
            ctrl.MouseDown += (_, e) =>
            {
                if (e.Button != MouseButtons.Left)
                    return;
                ReleaseCapture();
                _ = SendMessage(Handle, WmNcLButtonDown, new IntPtr(HtCaption), IntPtr.Zero);
            };
        }
    }

    private readonly Dictionary<string, string> _translationCache = new(StringComparer.Ordinal);
    private LiveCanvasForm? _canvas;
    private LiveControlBarForm? _controlBar;
    private Label? _lblStatus;
    private Button? _btnLang;
    private Button? _btnPause;
    private System.Windows.Forms.Timer? _timer;
    private CancellationTokenSource? _cts;

    private Rectangle _region;
    private string _ocrLang = "auto";
    private bool _paused;
    private bool _busy;
    private ulong _lastFingerprint;
    private bool _hasFingerprint;
    private string _lastOcrSignature = "";
    private string _lastTargetLang = "";
    private DateTime _backoffUntilUtc = DateTime.MinValue;
    private bool _disposed;

    internal bool IsActive => _canvas is { IsDisposed: false };

    internal static string NormalizeCacheKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var sb = new StringBuilder(text.Length);
        bool prevSpace = false;
        foreach (char c in text.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }

    internal static string BuildOcrSignature(IReadOnlyList<OcrLineBox> lines)
    {
        if (lines is null || lines.Count == 0)
            return "";

        var sb = new StringBuilder();
        for (int i = 0; i < lines.Count; i++)
        {
            if (i > 0) sb.Append('\n');
            sb.Append(NormalizeCacheKey(lines[i].Text));
        }
        return sb.ToString();
    }

    internal static unsafe ulong ComputeFrameFingerprint(Bitmap bmp)
    {
        if (bmp is null || bmp.Width <= 0 || bmp.Height <= 0)
            return 0;

        const int cols = 24;
        const int rows = 16;
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            byte* ptr = (byte*)data.Scan0;
            int stride = data.Stride;
            ulong hash = 14695981039346656037UL;

            for (int r = 0; r < rows; r++)
            {
                int y = Math.Clamp((r * bmp.Height) / rows, 0, bmp.Height - 1);
                byte* rowPtr = ptr + (long)y * stride;
                for (int c = 0; c < cols; c++)
                {
                    int x = Math.Clamp((c * bmp.Width) / cols, 0, bmp.Width - 1);
                    int px = x * 4;
                    byte b = (byte)(rowPtr[px] >> 4);
                    byte g = (byte)(rowPtr[px + 1] >> 4);
                    byte red = (byte)(rowPtr[px + 2] >> 4);
                    uint packed = (uint)((red << 8) | (g << 4) | b);
                    hash ^= packed;
                    hash *= 1099511628211UL;
                }
            }
            return hash;
        }
        finally
        {
            bmp.UnlockBits(data);
        }
    }

    internal void Start(Rectangle screenRegion, string ocrLang, Action<string>? notify = null)
    {
        if (_disposed)
            return;

        Stop();

        if (screenRegion.Width < 20 || screenRegion.Height < 20)
            return;

        _region = screenRegion;
        _ocrLang = string.IsNullOrWhiteSpace(ocrLang) ? "auto" : ocrLang;
        _paused = false;
        _busy = false;
        _hasFingerprint = false;
        _lastOcrSignature = "";
        _lastTargetLang = "";
        _backoffUntilUtc = DateTime.MinValue;
        _cts = new CancellationTokenSource();

        var canvas = new LiveCanvasForm(screenRegion);
        _canvas = canvas;
        canvas.Show();

        var bar = CreateControlBar(screenRegion, notify);
        _controlBar = bar;
        bar.Show();

        var timer = new System.Windows.Forms.Timer { Interval = PollIntervalMs };
        timer.Tick += (_, _) => _ = TickAsync(force: false);
        _timer = timer;
        timer.Start();

        _ = TickAsync(force: true);
    }

    private LiveControlBarForm CreateControlBar(Rectangle screenRegion, Action<string>? notify)
    {
        float scale = CircleToSearchService.ComputeMonitorScaleFactor(
            CircleToSearchService.GetMonitorEffectiveDpi(screenRegion.Location));
        int S(int px) => Math.Max(1, (int)Math.Round(px * scale));
        Padding SPad(int l, int t, int r, int b) => new(
            (int)Math.Round(l * scale),
            (int)Math.Round(t * scale),
            (int)Math.Round(r * scale),
            (int)Math.Round(b * scale));

        var barFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
        var barBoldFont = new Font("Segoe UI", 12f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        var bar = new LiveControlBarForm
        {
            AutoScaleMode = AutoScaleMode.None,
            Font = barFont,
            Padding = SPad(8, 5, 8, 5)
        };
        bar.Disposed += (_, _) =>
        {
            barFont.Dispose();
            barBoldFont.Dispose();
        };

        var row = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Tag = "card",
            Margin = new Padding(0)
        };

        var lbl = new Label
        {
            Text = L.T("▶ Живой перевод", "▶ Live translate", "▶ 实时翻译"),
            Font = barBoldFont,
            AutoSize = true,
            Margin = SPad(2, 4, 8, 0),
            Cursor = Cursors.SizeAll
        };

        Button MakeMiniBtn(string text, string? tag = null) => new()
        {
            Text = text,
            Tag = tag,
            Font = barFont,
            AutoSize = true,
            Padding = SPad(7, 1, 7, 1),
            Margin = SPad(0, 0, 4, 0)
        };

        var btnLang = MakeMiniBtn(CircleToSearchService.GetTargetLangBadge(HardwareSettings.CircleSearchTranslateTarget));
        var btnPause = MakeMiniBtn("⏸");
        var btnRefresh = MakeMiniBtn("↻");
        var btnStop = MakeMiniBtn(L.T("✕ Стоп", "✕ Stop", "✕ 停止"));
        btnStop.Margin = new Padding(0);

        btnLang.Click += (_, _) =>
        {
            string next = CircleToSearchService.GetNextTargetLang(HardwareSettings.CircleSearchTranslateTarget);
            HardwareSettings.CircleSearchTranslateTarget = next;
            btnLang.Text = CircleToSearchService.GetTargetLangBadge(next);
            _lastOcrSignature = "";
            _ = TickAsync(force: true);
        };

        btnPause.Click += (_, _) =>
        {
            _paused = !_paused;
            btnPause.Text = _paused ? "▶" : "⏸";
            lbl.Text = _paused
                ? L.T("⏸ Пауза", "⏸ Paused", "⏸ 已暂停")
                : L.T("▶ Живой перевод", "▶ Live translate", "▶ 实时翻译");
            if (!_paused)
                _ = TickAsync(force: true);
        };

        btnRefresh.Click += (_, _) => _ = TickAsync(force: true);
        btnStop.Click += (_, _) =>
        {
            Stop();
            notify?.Invoke(L.T("Живой перевод области остановлен.", "Live region translation stopped.", "区域实时翻译已停止。"));
        };

        row.Controls.AddRange([lbl, btnLang, btnPause, btnRefresh, btnStop]);
        bar.Controls.Add(row);
        ThemePalette.Apply(bar);

        bar.AttachDragHandle(bar);
        bar.AttachDragHandle(row);
        bar.AttachDragHandle(lbl);

        bar.PerformLayout();
        var workArea = Screen.FromRectangle(screenRegion).WorkingArea;
        int x = Math.Clamp(screenRegion.Left, workArea.Left + 6, Math.Max(workArea.Left + 6, workArea.Right - bar.Width - 6));
        int gap = S(6);
        int yAbove = screenRegion.Top - bar.Height - gap;
        int yBelow = screenRegion.Bottom + gap;
        int y = yAbove >= workArea.Top + 4
            ? yAbove
            : (yBelow + bar.Height <= workArea.Bottom - 4 ? yBelow : workArea.Top + 8);
        bar.Location = new Point(x, y);

        _lblStatus = lbl;
        _btnLang = btnLang;
        _btnPause = btnPause;
        return bar;
    }

    private async Task TickAsync(bool force)
    {
        if (_disposed || _busy || _canvas is null || _canvas.IsDisposed || _cts is null)
            return;
        if (_paused && !force)
            return;
        if (!force && DateTime.UtcNow < _backoffUntilUtc)
            return;

        _busy = true;
        var cts = _cts;
        try
        {
            using var frame = CaptureRegion(_canvas, _region);
            ulong fp = ComputeFrameFingerprint(frame);
            if (!force && _hasFingerprint && fp == _lastFingerprint)
                return;

            _hasFingerprint = true;
            _lastFingerprint = fp;

            using var ocrFrame = (Bitmap)frame.Clone();
            var (ocrOk, rawLines, _) = await Task.Run(
                () => WindowsOcrBridge.RecognizeLinesWithBounds(ocrFrame, _ocrLang),
                cts.Token);

            if (ocrOk && rawLines.Count == 0 && _ocrLang.Equals("auto", StringComparison.OrdinalIgnoreCase))
            {
                (ocrOk, rawLines, _) = await Task.Run(
                    () => WindowsOcrBridge.RecognizeLinesWithBounds(ocrFrame, "en-US"),
                    cts.Token);
            }

            if (_disposed || cts.IsCancellationRequested || _canvas is not { IsDisposed: false })
                return;

            if (!ocrOk || rawLines.Count == 0)
            {
                _lastOcrSignature = "";
                _canvas.SetBoxes([]);
                if (_lblStatus is { IsDisposed: false })
                    _lblStatus.Text = L.T("▶ Живой перевод (ожидание текста)", "▶ Live translate (waiting text)", "▶ 实时翻译（等待文字）");
                return;
            }

            var candidates = new List<OcrLineBox>(rawLines.Count);
            foreach (var line in rawLines)
            {
                if (ScreenTranslateService.ShouldTranslateLine(line.Text))
                    candidates.Add(line);
            }

            if (candidates.Count == 0)
            {
                _lastOcrSignature = "";
                _canvas.SetBoxes([]);
                return;
            }

            string targetLang = HardwareSettings.CircleSearchTranslateTarget;
            string signature = BuildOcrSignature(candidates);
            if (!force && signature == _lastOcrSignature && string.Equals(targetLang, _lastTargetLang, StringComparison.Ordinal))
                return;

            var missIndices = new List<int>(candidates.Count);
            var missTexts = new List<string>(candidates.Count);
            var resolvedTexts = new string[candidates.Count];

            for (int i = 0; i < candidates.Count; i++)
            {
                string key = $"{targetLang}|{NormalizeCacheKey(candidates[i].Text)}";
                if (_translationCache.TryGetValue(key, out string? cached))
                    resolvedTexts[i] = cached;
                else
                {
                    missIndices.Add(i);
                    missTexts.Add(candidates[i].Text);
                }
            }

            if (missTexts.Count > 0)
            {
                if (_lblStatus is { IsDisposed: false })
                    _lblStatus.Text = L.T($"⟳ Перевод ({missTexts.Count})...", $"⟳ Translating ({missTexts.Count})...", $"⟳ 翻译中 ({missTexts.Count})...");

                var (trOk, translated, trErr) = await ScreenTranslateService.TranslateBatchStringsAsync(missTexts, targetLang, cts.Token);
                if (_disposed || cts.IsCancellationRequested || _canvas is not { IsDisposed: false })
                    return;

                if (!trOk)
                {
                    bool rateLimited = trErr?.Contains("429", StringComparison.OrdinalIgnoreCase) == true;
                    _backoffUntilUtc = DateTime.UtcNow.AddSeconds(rateLimited ? 5 : 2);
                    if (_lblStatus is { IsDisposed: false })
                        _lblStatus.Text = rateLimited
                            ? L.T("⏳ Пауза 5с (лимит)", "⏳ Cooldown 5s (limit)", "⏳ 冷却5秒")
                            : L.T("⚠ Ошибка сети", "⚠ Network error", "⚠ 网络错误");
                    return;
                }

                for (int i = 0; i < missIndices.Count; i++)
                {
                    int targetIdx = missIndices[i];
                    string tr = i < translated.Length && !string.IsNullOrWhiteSpace(translated[i])
                        ? translated[i]
                        : candidates[targetIdx].Text;
                    resolvedTexts[targetIdx] = tr;

                    if (_translationCache.Count >= MaxCacheEntries)
                        _translationCache.Clear();
                    string key = $"{targetLang}|{NormalizeCacheKey(candidates[targetIdx].Text)}";
                    _translationCache[key] = tr;
                }
            }

            var boxes = new List<TranslatedOverlayBox>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                var line = candidates[i];
                if (ScreenTranslateService.IsEffectivelySameText(line.Text, resolvedTexts[i]))
                    continue;
                var bg = ScreenTranslateService.SampleEdgeBackgroundColor(frame, line.Bounds);
                var fg = ScreenTranslateService.PickContrastingTextColor(bg);
                boxes.Add(new TranslatedOverlayBox(line.Text, resolvedTexts[i], line.Bounds, bg, fg));
            }

            _lastOcrSignature = signature;
            _lastTargetLang = targetLang;
            _canvas.SetBoxes(boxes);
            if (_lblStatus is { IsDisposed: false } && !_paused)
                _lblStatus.Text = L.T($"▶ Живой перевод ({boxes.Count})", $"▶ Live translate ({boxes.Count})", $"▶ 实时翻译 ({boxes.Count})");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLog.Error("LiveRegionTranslateService.TickAsync failed", ex);
        }
        finally
        {
            _busy = false;
        }
    }

    private static Bitmap CaptureRegion(LiveCanvasForm canvas, Rectangle region)
    {
        bool needTempHide = !canvas.ExcludedFromCapture && canvas.Visible;
        if (needTempHide)
            canvas.Visible = false;

        try
        {
            var bmp = new Bitmap(region.Width, region.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(region.Location, Point.Empty, region.Size, CopyPixelOperation.SourceCopy);
            return bmp;
        }
        finally
        {
            if (needTempHide && !canvas.IsDisposed)
                canvas.Visible = true;
        }
    }

    internal void Stop()
    {
        if (_timer is not null)
        {
            _timer.Stop();
            _timer.Dispose();
            _timer = null;
        }

        if (_cts is not null)
        {
            try { _cts.Cancel(); } catch { }
            _cts.Dispose();
            _cts = null;
        }

        if (_controlBar is { IsDisposed: false } bar)
        {
            try { bar.Close(); } catch { }
            try { bar.Dispose(); } catch { }
        }
        _controlBar = null;
        _lblStatus = null;
        _btnLang = null;
        _btnPause = null;

        if (_canvas is { IsDisposed: false } canvas)
        {
            try { canvas.Close(); } catch { }
            try { canvas.Dispose(); } catch { }
        }
        _canvas = null;
        _busy = false;
        ProcessEfficiency.TrimWorkingSet();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        _translationCache.Clear();
    }
}
