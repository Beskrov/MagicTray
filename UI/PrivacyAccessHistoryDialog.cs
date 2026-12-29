// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Displays Windows ConsentStore camera and microphone access history (no admin rights required)
/// and lets users toggle event-driven real-time access alerts.
/// </summary>
internal static class PrivacyAccessHistoryDialog
{
    internal static Form BuildDialogForTest()
        => CreateDialogCore(watcher: null, forLayoutTest: true);

    internal static void ShowModal(IWin32Window? owner, PrivacyAccessHistoryService watcher)
    {
        using var form = CreateDialogCore(watcher, forLayoutTest: false);
        _ = ThemePalette.ShowDialogSafe(form, owner);
        ProcessEfficiency.TrimWorkingSet();
    }

    private static Form CreateDialogCore(PrivacyAccessHistoryService? watcher, bool forLayoutTest)
    {
        var form = new Form
        {
            Text = L.T("MagicTray — Кто пользовался камерой и микрофоном", "MagicTray — Camera & Microphone History", "MagicTray — 摄像头与麦克风访问记录"),
            FormBorderStyle = FormBorderStyle.Sizable,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent
        };
        form.MinimumSize = new Size(ThemePalette.Scale(form, 520), ThemePalette.Scale(form, 360));
        form.ClientSize = new Size(ThemePalette.Scale(form, 620), ThemePalette.Scale(form, 420));
        form.Padding = ThemePalette.ScalePadding(form, 12);

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 4,
            Dock = DockStyle.Fill
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var cbAlerts = new CheckBox
        {
            Text = L.T(
                "Уведомлять при доступе к камере или микрофону (событийно, 0% в фоне)",
                "Alert when an app accesses camera or microphone (event-driven, 0% idle)",
                "当应用访问摄像头或麦克风时实时提醒（事件驱动，待机 0% 占用）"),
            Checked = HardwareSettings.PrivacyAccessAlertsEnabled,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        cbAlerts.CheckedChanged += (_, _) =>
        {
            HardwareSettings.PrivacyAccessAlertsEnabled = cbAlerts.Checked;
            if (watcher is not null)
            {
                if (cbAlerts.Checked) watcher.Start();
                else watcher.Stop();
            }
        };
        root.Controls.Add(cbAlerts, 0, 0);

        var filterBar = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        };
        PrivacyResourceKind? activeFilter = null;

        var listView = new ListView
        {
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            Dock = DockStyle.Fill
        };
        listView.Columns.Add(L.T("Устройство", "Device", "设备"), ThemePalette.Scale(form, 115));
        listView.Columns.Add(L.T("Приложение", "Application", "应用"), ThemePalette.Scale(form, 220));
        listView.Columns.Add(L.T("Статус / Последний доступ", "Status / Last used", "状态 / 最近使用"), ThemePalette.Scale(form, 240));
        ThemePalette.ApplyDarkListViewHeader(listView);
        void SyncListCols()
        {
            if (listView.IsDisposed || listView.Columns.Count < 3) return;
            int avail = listView.ClientSize.Width - 4;
            if (avail <= 0) return;
            int c0 = ThemePalette.Scale(form, 115);
            int c2 = ThemePalette.Scale(form, 230);
            int c1 = Math.Max(ThemePalette.Scale(form, 160), avail - c0 - c2);
            listView.Columns[0].Width = c0;
            listView.Columns[1].Width = c1;
            listView.Columns[2].Width = c2;
        }
        listView.Resize += (_, _) => SyncListCols();

        IReadOnlyList<PrivacyAccessEntry> LoadRows()
        {
            if (forLayoutTest)
            {
                return
                [
                    new(PrivacyResourceKind.Camera, "Microsoft.WindowsCamera_test", "WindowsCamera", null, DateTime.Now, null, true),
                    new(PrivacyResourceKind.Microphone, @"C:#Program Files#App#app.exe", "app", @"C:\Program Files\App\app.exe", DateTime.Now.AddMinutes(-18), DateTime.Now.AddMinutes(-5), false)
                ];
            }
            return PrivacyAccessHistoryService.ReadHistory();
        }

        void Populate()
        {
            listView.BeginUpdate();
            try
            {
                listView.Items.Clear();
                foreach (var entry in LoadRows())
                {
                    if (activeFilter.HasValue && entry.Kind != activeFilter.Value)
                        continue;

                    string kindText = entry.Kind == PrivacyResourceKind.Camera
                        ? L.T("📷 Камера", "📷 Camera", "📷 摄像头")
                        : L.T("🎤 Микрофон", "🎤 Microphone", "🎤 麦克风");

                    string statusText = entry.IsCurrentlyActive
                        ? L.T("● Активно сейчас", "● Active now", "● 正在使用")
                        : entry.LastUsedStartLocal?.ToString("dd.MM.yyyy HH:mm:ss") ?? "—";

                    var item = new ListViewItem([kindText, entry.DisplayName, statusText]);
                    if (entry.IsCurrentlyActive)
                        item.ForeColor = ThemePalette.Current.Accent;
                    listView.Items.Add(item);
                }
            }
            finally
            {
                listView.EndUpdate();
            }
        }

        var btnAll = new Button { Text = L.T("Все", "All", "全部"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0) };
        var btnCam = new Button { Text = L.T("Камера", "Camera", "摄像头"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 6, 0) };
        var btnMic = new Button { Text = L.T("Микрофон", "Microphone", "麦克风"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 12, 0) };
        var btnRefresh = new Button { Text = L.T("Обновить", "Refresh", "刷新"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3) };

        List<Button> filterBtns = [btnAll, btnCam, btnMic];
        void SetFilter(PrivacyResourceKind? filter, Button activeBtn)
        {
            activeFilter = filter;
            foreach (var b in filterBtns)
            {
                b.Tag = ReferenceEquals(b, activeBtn) ? "primary" : null;
                ThemePalette.Apply(b);
            }
            Populate();
        }
        btnAll.Click += (_, _) => SetFilter(null, btnAll);
        btnCam.Click += (_, _) => SetFilter(PrivacyResourceKind.Camera, btnCam);
        btnMic.Click += (_, _) => SetFilter(PrivacyResourceKind.Microphone, btnMic);
        btnRefresh.Click += (_, _) => Populate();

        filterBar.Controls.AddRange([btnAll, btnCam, btnMic, btnRefresh]);
        root.Controls.Add(filterBar, 0, 1);
        root.Controls.Add(listView, 0, 2);

        var footer = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = ThemePalette.ScalePadding(form, 0, 8, 0, 0)
        };
        var btnClose = new Button
        {
            Text = L.T("Закрыть", "Close", "关闭"),
            Tag = "primary",
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 3, 14, 3),
            DialogResult = DialogResult.OK
        };
        footer.Controls.Add(btnClose);
        root.Controls.Add(footer, 0, 3);

        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;
        ThemePalette.Apply(form);
        Populate();
        ThemePalette.EnsureFormFitsContent(form);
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
