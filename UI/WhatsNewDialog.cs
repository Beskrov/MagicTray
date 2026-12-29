// Copyright (c) MagicTray Contributors. Licensed under GPL-3.0.

using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace MagicTray;

/// <summary>
/// Compact one-time "What's New in MagicTray v1.7.0" dialog shown only after a manual self-update
/// (never on first clean run, silent Windows startup, or portable USB runs).
/// </summary>
internal static class WhatsNewDialog
{
    internal const string CurrentFeatureVersion = "1.7";

    internal static bool ShouldShowAfterManualUpdate(bool justUpdatedArg, bool isPortable, string? lastSeenVersion)
        => justUpdatedArg
           && !isPortable
           && !string.Equals(lastSeenVersion?.Trim(), CurrentFeatureVersion, StringComparison.OrdinalIgnoreCase);

    internal static void ShowModal(
        IWin32Window? owner,
        Action openCheckup,
        Action openBenchmark,
        Action openLeaderboard,
        Action openChangelog)
    {
        using var form = BuildDialog(openCheckup, openBenchmark, openLeaderboard, openChangelog, isTestMode: false);
        if (owner is not null)
            form.ShowDialog(owner);
        else
            form.ShowDialog();
    }

    internal static Form BuildDialogForTest()
        => BuildDialog(() => { }, () => { }, () => { }, () => { }, isTestMode: true);

    private static Form BuildDialog(
        Action openCheckup,
        Action openBenchmark,
        Action openLeaderboard,
        Action openChangelog,
        bool isTestMode)
    {
        string displayVer = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.7.1";
        var form = new Form
        {
            Name = "WhatsNewDialog",
            Text = L.T($"Что нового в MagicTray v{displayVer}", $"What's New in MagicTray v{displayVer}", $"MagicTray v{displayVer} 更新亮点"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = true,
            StartPosition = FormStartPosition.CenterScreen,
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink
        };

        int contentW = ThemePalette.Scale(form, 520);
        int cardInnerW = contentW - ThemePalette.Scale(form, 24);

        var root = new FlowLayoutPanel
        {
            Name = "pnlWhatsNewRoot",
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = ThemePalette.ScalePadding(form, 18, 16, 18, 16)
        };

        var lblTitle = new Label
        {
            Name = "lblWhatsNewTitle",
            Text = L.T($"✨ MagicTray обновлён до v{displayVer}", $"✨ MagicTray updated to v{displayVer}", $"✨ MagicTray 已更新至 v{displayVer}"),
            Font = ThemePalette.TitleFont,
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 4)
        };

        var lblSub = new Label
        {
            Name = "lblWhatsNewSub",
            Text = L.T(
                "Три главных инструмента этого обновления — попробуйте в один клик:",
                "Three major tools in this release — try any of them in one click:",
                "本次更新的三大核心功能 —— 一键体验："),
            Font = ThemePalette.SmallFont,
            Tag = "muted",
            AutoSize = true,
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 12)
        };

        Panel CreateFeatureCard(string name, string title, string desc, string btnText, bool isPrimary, Action onAction)
        {
            var card = new FlowLayoutPanel
            {
                Name = name,
                Tag = "deck-card",
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(contentW, 0),
                MaximumSize = new Size(contentW, 0),
                Padding = ThemePalette.ScalePadding(form, 12, 10, 12, 10),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
            };

            var row = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(cardInnerW, 0),
                MaximumSize = new Size(cardInnerW, 0),
                Margin = Padding.Empty
            };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var textCol = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = ThemePalette.ScalePadding(form, 0, 0, 10, 0)
            };

            int textMaxW = Math.Max(ThemePalette.Scale(form, 200), cardInnerW - ThemePalette.Scale(form, 155));
            var lHead = new Label
            {
                Text = title,
                Font = ThemePalette.BoldFont,
                AutoSize = true,
                MaximumSize = new Size(textMaxW, 0),
                Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 3)
            };
            var lDesc = new Label
            {
                Text = desc,
                Font = ThemePalette.SmallFont,
                Tag = "muted",
                AutoSize = true,
                MaximumSize = new Size(textMaxW, 0),
                Margin = Padding.Empty
            };
            textCol.Controls.AddRange([lHead, lDesc]);

            var btn = new Button
            {
                Name = name + "_btn",
                Text = btnText,
                Tag = isPrimary ? "primary" : null,
                AutoSize = true,
                Anchor = AnchorStyles.Right,
                Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
                Margin = ThemePalette.ScalePadding(form, 0, 4, 0, 0)
            };
            btn.Click += (_, _) =>
            {
                form.DialogResult = DialogResult.OK;
                form.Close();
                if (!isTestMode)
                    onAction();
            };

            row.Controls.Add(textCol, 0, 0);
            row.Controls.Add(btn, 1, 0);
            card.Controls.Add(row);
            return card;
        }

        var cardCheckup = CreateFeatureCard(
            "cardWhatsNewCheckup",
            L.T("🔍 Проверка ноутбука (покупка / продажа)", "🔍 Laptop Checkup (buying / selling)", "🔍 笔记本验机（选购 / 二手交易）"),
            L.T("Быстрая диагностика АКБ, SSD, экрана, клавиатуры, звука и готовый паспорт-отчёт для объявления.",
                "Fast battery, SSD, display, keyboard, and audio check with a clean shareable passport report.",
                "快速检测电池、硬盘、屏幕、键盘与音频，并生成适合交易展示的脱敏报告。"),
            L.T("Открыть", "Open", "打开"),
            isPrimary: false,
            openCheckup);

        var cardBench = CreateFeatureCard(
            "cardWhatsNewBenchmark",
            L.T("🚀 Бенчмарк CPU / GPU и охлаждения", "🚀 CPU / GPU & Cooling Benchmark", "🚀 CPU / GPU 与散热基准测试"),
            L.T("Живые графики нагрева, частот и ватт, честная диагностика охлаждения, история и эталон.",
                "Live temperature, clock, and wattage charts, cooling diagnostics, run history, and personal baseline.",
                "实时温度、频率与功耗曲线，散热健康评估、历史记录与个人基准对比。"),
            L.T("Попробовать", "Try Now", "立即体验"),
            isPrimary: true,
            openBenchmark);

        var cardBoard = CreateFeatureCard(
            "cardWhatsNewLeaderboard",
            L.T("🌐 Онлайн-таблица ноутбуков", "🌐 Online Laptop Leaderboard", "🌐 在线笔记本榜单"),
            L.T("Сравнивайте реальную мощность и температуры моделей перед покупкой или отправьте свой замер (бесплатный аккаунт GitHub).",
                "Compare real-world performance and thermals across laptops or submit your run (free GitHub account).",
                "对比各型号笔记本实测性能与散热表现，或提交您的脱敏成绩（需免费 GitHub 账号）。"),
            L.T("Открыть сайт", "Open Site", "打开榜单"),
            isPrimary: false,
            openLeaderboard);

        var footer = new FlowLayoutPanel
        {
            Name = "pnlWhatsNewFooter",
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(contentW, 0),
            MaximumSize = new Size(contentW, 0),
            Margin = ThemePalette.ScalePadding(form, 0, 6, 0, 0)
        };

        var btnChangelog = new Button
        {
            Name = "btnWhatsNewChangelog",
            Text = L.T("История версий…", "Full changelog…", "完整更新日志…"),
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 10, 4, 10, 4),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 0)
        };
        btnChangelog.Click += (_, _) =>
        {
            form.DialogResult = DialogResult.OK;
            form.Close();
            if (!isTestMode)
                openChangelog();
        };

        var btnClose = new Button
        {
            Name = "btnWhatsNewClose",
            Text = L.T("Понятно", "Got it", "知道了"),
            DialogResult = DialogResult.OK,
            AutoSize = true,
            Padding = ThemePalette.ScalePadding(form, 14, 4, 14, 4),
            Margin = Padding.Empty
        };

        footer.Controls.AddRange([btnChangelog, btnClose]);
        root.Controls.AddRange([lblTitle, lblSub, cardCheckup, cardBench, cardBoard, footer]);
        form.Controls.Add(root);
        form.AcceptButton = btnClose;
        form.CancelButton = btnClose;

        ThemePalette.Apply(form);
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
