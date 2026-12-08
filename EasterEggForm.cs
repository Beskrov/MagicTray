using System.Drawing;
using System.Drawing.Drawing2D;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
using Microsoft.Win32;

namespace MagicTray;

internal enum EasterEggGame
{
    FrameCatcher,
    BrickBreaker,
    JadeSnake,
    TetraBlock,
    SpaceShield
}

/// <summary>
/// Декоративный ретро-тумблер (рычаг с металлической прорезью и LED-индикатором)
/// для секретной панели внизу окна «Справка и батарея».
/// </summary>
internal sealed class RetroLeverControl : Control
{
    private bool _isUp;
    private bool _hovered;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool IsUp
    {
        get => _isUp;
        set
        {
            if (_isUp == value) return;
            _isUp = value;
            Invalidate();
        }
    }

    internal event EventHandler? Toggled;

    internal RetroLeverControl()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(21, 34);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; Invalidate(); }
    protected override void OnClick(EventArgs e)
    {
        base.OnClick(e);
        _isUp = !_isUp;
        Invalidate();
        Toggled?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool dark = ThemePalette.IsDarkActive;

        // Плашка корпуса тумблера.
        var plate = new Rectangle(1, 1, Width - 3, Height - 3);
        using var plateBrush = new LinearGradientBrush(
            plate,
            dark ? Color.FromArgb(56, 62, 74) : Color.FromArgb(228, 232, 238),
            dark ? Color.FromArgb(36, 40, 48) : Color.FromArgb(196, 202, 212),
            90f);
        using var platePen = new Pen(_hovered
            ? (dark ? Color.FromArgb(115, 175, 245) : Color.FromArgb(65, 130, 210))
            : (dark ? Color.FromArgb(84, 92, 108) : Color.FromArgb(158, 166, 178)), 1f);
        g.FillRoundedRectangleSafe(plateBrush, plate.X, plate.Y, plate.Width, plate.Height, 4f);
        g.DrawRoundedRectangleSafe(platePen, plate.X, plate.Y, plate.Width, plate.Height, 4f);

        // Крошечный LED-индикатор сверху.
        var ledRect = new RectangleF(Width / 2f - 2.5f, 4f, 5f, 5f);
        if (_isUp)
        {
            using var glow = new SolidBrush(Color.FromArgb(90, 52, 211, 153));
            g.FillEllipse(glow, ledRect.X - 2f, ledRect.Y - 2f, ledRect.Width + 4f, ledRect.Height + 4f);
            using var ledOn = new SolidBrush(Color.FromArgb(52, 211, 153));
            g.FillEllipse(ledOn, ledRect);
        }
        else
        {
            using var ledOff = new SolidBrush(dark ? Color.FromArgb(72, 40, 44) : Color.FromArgb(150, 120, 124));
            g.FillEllipse(ledOff, ledRect);
        }

        // Прорезь хода рычажка.
        var slot = new Rectangle(Width / 2 - 3, 12, 6, 17);
        using var slotBrush = new SolidBrush(dark ? Color.FromArgb(18, 20, 24) : Color.FromArgb(115, 122, 132));
        g.FillRoundedRectangleSafe(slotBrush, slot.X, slot.Y, slot.Width, slot.Height, 2.5f);

        // Металлическая рукоятка тумблера (вверх или вниз).
        int knobY = _isUp ? 12 : 21;
        var knob = new Rectangle(Width / 2 - 5, knobY, 10, 8);
        using var knobBrush = new LinearGradientBrush(
            knob,
            Color.FromArgb(242, 246, 250),
            Color.FromArgb(148, 158, 172),
            90f);
        using var knobPen = new Pen(Color.FromArgb(88, 96, 110), 1f);
        g.FillRoundedRectangleSafe(knobBrush, knob.X, knob.Y, knob.Width, knob.Height, 3f);
        g.DrawRoundedRectangleSafe(knobPen, knob.X, knob.Y, knob.Width, knob.Height, 3f);
    }
}

/// <summary>
/// Кнопка ввода регистра (●) для трёхэтапного пульта AUX-8 с тремя светодиодами этапов:
/// 0 = ожидание (○ ○ ○), 1 = этап I пройден (● ○ ○), 2 = этап II пройден (● ● ○),
/// 3 = запуск (● ● ● зелёные), -1 = сброс (● ● ● красные).
/// </summary>
internal sealed class RetroLatchButton : Control
{
    private int _stage; // -1=error flash, 0=idle, 1=stage1, 2=stage2, 3=unlocked flash
    private bool _hovered;
    private bool _pressed;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal int Stage
    {
        get => _stage;
        set { _stage = value; Invalidate(); }
    }

    internal RetroLatchButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        Size = new Size(36, 34);
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hovered = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hovered = false; _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool dark = ThemePalette.IsDarkActive;

        var plate = new Rectangle(1, 1, Width - 3, Height - 3);
        using var plateBrush = new LinearGradientBrush(
            plate,
            dark ? Color.FromArgb(56, 62, 74) : Color.FromArgb(228, 232, 238),
            dark ? Color.FromArgb(36, 40, 48) : Color.FromArgb(196, 202, 212),
            90f);
        using var platePen = new Pen(_hovered
            ? (dark ? Color.FromArgb(245, 158, 11) : Color.FromArgb(215, 110, 20))
            : (dark ? Color.FromArgb(84, 92, 108) : Color.FromArgb(158, 166, 178)), 1f);
        g.FillRoundedRectangleSafe(plateBrush, plate.X, plate.Y, plate.Width, plate.Height, 4f);
        g.DrawRoundedRectangleSafe(platePen, plate.X, plate.Y, plate.Width, plate.Height, 4f);

        // Три миниатюрных светодиода прогресса этапов (I, II, III) сверху.
        float[] ledXs = [7f, 15.75f, 24.5f];
        for (int i = 0; i < 3; i++)
        {
            var led = new RectangleF(ledXs[i], 4.5f, 4.5f, 4.5f);
            if (_stage == -1)
            {
                using var errGlow = new SolidBrush(Color.FromArgb(85, 239, 68, 68));
                g.FillEllipse(errGlow, led.X - 1.5f, led.Y - 1.5f, led.Width + 3f, led.Height + 3f);
                using var err = new SolidBrush(Color.FromArgb(239, 68, 68));
                g.FillEllipse(err, led);
            }
            else if (_stage >= 3)
            {
                using var okGlow = new SolidBrush(Color.FromArgb(100, 52, 211, 153));
                g.FillEllipse(okGlow, led.X - 1.5f, led.Y - 1.5f, led.Width + 3f, led.Height + 3f);
                using var ok = new SolidBrush(Color.FromArgb(52, 211, 153));
                g.FillEllipse(ok, led);
            }
            else if (i < _stage)
            {
                using var ambGlow = new SolidBrush(Color.FromArgb(95, 245, 158, 11));
                g.FillEllipse(ambGlow, led.X - 1.5f, led.Y - 1.5f, led.Width + 3f, led.Height + 3f);
                using var amber = new SolidBrush(Color.FromArgb(245, 180, 30));
                g.FillEllipse(amber, led);
            }
            else
            {
                using var off = new SolidBrush(dark ? Color.FromArgb(62, 68, 80) : Color.FromArgb(150, 156, 166));
                g.FillEllipse(off, led);
            }
        }

        // Круглая красная ретро-кнопка ввода регистра.
        float btnSize = _pressed ? 12.5f : 14.5f;
        var cap = new RectangleF((Width - btnSize) / 2f, 13.5f + (_pressed ? 1f : 0f), btnSize, btnSize);
        using var capBrush = new LinearGradientBrush(
            cap,
            Color.FromArgb(235, 76, 66),
            Color.FromArgb(165, 28, 28),
            90f);
        using var capPen = new Pen(Color.FromArgb(95, 22, 22), 1f);
        g.FillEllipse(capBrush, cap);
        g.DrawEllipse(capPen, cap);
    }
}

/// <summary>
/// Пасхалка Этапа 4: ностальгическая ретро-консоль MagicTray на чистом GDI+ (0 внешних файлов).
/// Первой и по умолчанию всегда открывается игра для активного языка, а верхняя полоска
/// картриджей позволяет переключиться на любую из 5 мини-игр.
/// </summary>
internal sealed class EasterEggForm : Form
{
    private const string SettingsPath = @"Software\MagicTray";
    private const string UnlockTokenValueName = "AuxConsoleToken";
    internal const int RelaySolvedState = 0xFF;

    internal sealed record ScienceMilestone(
        AppLanguage Language,
        int Day,
        int Month,
        int Year,
        string Clue,
        string Title,
        string Fact);

    private static readonly ScienceMilestone[] ScienceMilestones =
    [
        // Русский (наука и космос)
        new(AppLanguage.Russian, 12, 4, 1961,
            "Первый человек покинул Землю: 108 минут на орбите и один виток вокруг планеты.",
            "Первый полёт человека в космос",
            "Юрий Гагарин на корабле «Восток-1» стартовал с Байконура и открыл дорогу человечеству в космос."),
        new(AppLanguage.Russian, 4, 10, 1957,
            "Короткий радиосигнал «бип-бип» с околоземной орбиты впервые услышала вся планета.",
            "Запуск «Спутника-1»",
            "Первый в истории искусственный спутник Земли положил начало космической эре человечества."),
        new(AppLanguage.Russian, 7, 5, 1895,
            "В Петербурге впервые публично продемонстрирована передача радиосигнала без проводов.",
            "Демонстрация первого радиоприёмника",
            "Александр Попов представил прибор для приёма электромагнитных волн — эта дата стала Днём радио."),

        // English (science & space)
        new(AppLanguage.English, 20, 7, 1969,
            "First footprints on another world: two explorers descend to the Sea of Tranquility.",
            "Apollo 11 Moon Landing",
            "Neil Armstrong and Buzz Aldrin landed Lunar Module Eagle on the Moon, fulfilling a centuries-old dream."),
        new(AppLanguage.English, 17, 12, 1903,
            "Twelve seconds above sandy dunes — the first powered, controlled heavier-than-air flight.",
            "First Powered Airplane Flight",
            "Orville and Wilbur Wright flew the Wright Flyer at Kitty Hawk, launching the age of modern aviation."),
        new(AppLanguage.English, 12, 3, 1989,
            "A quiet memo at CERN proposes hypertext across networks, planting the seed of the Web.",
            "Proposal for the World Wide Web",
            "Tim Berners-Lee wrote 'Information Management: A Proposal', laying the blueprint for the modern Web."),

        // 中文（科学与航天）
        new(AppLanguage.Chinese, 15, 10, 2003,
            "首位中国航天员飞入太空，绕地球飞行十四圈后平安返回。",
            "神舟五号首次载人航天",
            "杨利伟搭乘神舟五号从酒泉升空，中国成为世界上第三个独立掌握载人航天技术的国家。"),
        new(AppLanguage.Chinese, 24, 4, 1970,
            "中国首颗人造地球卫星进入轨道，太空首次播送熟悉的乐曲。",
            "东方红一号发射成功",
            "东方红一号拉开中国航天探索序幕，每年的4月24日由此被定为中国航天日。"),
        new(AppLanguage.Chinese, 3, 1, 2019,
            "人类探测器首次在月球背面实现软着陆，揭开月背的神秘面纱。",
            "嫦娥四号软着陆月球背面",
            "嫦娥四号成功降落冯·卡门撞击坑，并通过“鹊桥”中继星传回人类首张月背近景影像。")
    ];

    private static readonly Lazy<int[][]> RelayStagePools = new(BuildRelayStagePools);

    private static int[][] BuildRelayStagePools()
    {
        var s2 = new List<int>();
        var s3 = new List<int>();
        var s4 = new List<int>();
        for (int state = 0; state < RelaySolvedState; state++)
        {
            switch (GetMinRelayMovesToSolve(state))
            {
                case 2: s2.Add(state); break;
                case 3: s3.Add(state); break;
                case 4: s4.Add(state); break;
            }
        }
        return [s2.ToArray(), s3.ToArray(), s4.ToArray()];
    }

    internal static int EncodeByte(bool[] levers)
    {
        if (levers is not { Length: 8 })
            return -1;

        int value = 0;
        for (int i = 0; i < 8; i++)
        {
            if (levers[i])
                value |= 1 << (7 - i);
        }
        return value;
    }

    internal static bool[] DecodeByte(int value)
    {
        var result = new bool[8];
        for (int i = 0; i < 8; i++)
            result[i] = ((value >> (7 - i)) & 1) != 0;
        return result;
    }

    internal static int GetRelayToggleMask(int index)
    {
        if (index is < 0 or > 7)
            return 0;

        int mask = 1 << (7 - index);
        if (index > 0)
            mask |= 1 << (7 - (index - 1));
        if (index < 7)
            mask |= 1 << (7 - (index + 1));
        return mask;
    }

    internal static int ApplyRelayMove(int state, int index)
        => index is >= 0 and <= 7 ? (state ^ GetRelayToggleMask(index)) & 0xFF : state & 0xFF;

    internal static int GetMinRelayMovesToSolve(int state)
    {
        if (state is < 0 or > 0xFF)
            return -1;
        if (state == RelaySolvedState)
            return 0;

        int best = int.MaxValue;
        for (int pressMask = 1; pressMask < 256; pressMask++)
        {
            int effect = 0;
            for (int i = 0; i < 8; i++)
            {
                if ((pressMask & (1 << i)) != 0)
                    effect ^= GetRelayToggleMask(i);
            }
            if (((state ^ effect) & 0xFF) == RelaySolvedState)
            {
                int moves = BitOperations.PopCount((uint)pressMask);
                if (moves < best)
                    best = moves;
            }
        }
        return best == int.MaxValue ? -1 : best;
    }

    internal static int GetTargetRelayMovesForStage(int stage) => stage switch
    {
        0 => 2,
        1 => 3,
        _ => 4
    };

    internal static int GenerateRelayStage(int stage, Random? rng = null)
    {
        int idx = Math.Clamp(stage, 0, 2);
        int[] pool = RelayStagePools.Value[idx];
        return pool.Length > 0 ? pool[(rng ?? Random.Shared).Next(pool.Length)] : 0;
    }

    internal static IReadOnlyList<ScienceMilestone> GetMilestonesForLanguage(AppLanguage lang)
        => ScienceMilestones.Where(m => m.Language == lang).ToArray();

    internal static ScienceMilestone PickRandomMilestone(AppLanguage lang, Random? rng = null)
    {
        var list = GetMilestonesForLanguage(lang);
        if (list.Count == 0)
            list = GetMilestonesForLanguage(AppLanguage.English);
        return list[(rng ?? Random.Shared).Next(list.Count)];
    }

    internal static (int Day, int Month, int Year) GenerateInitialChronographDate(ScienceMilestone target, Random? rng = null)
    {
        var r = rng ?? Random.Shared;
        int day = r.Next(1, 29);
        if (day == target.Day)
            day = (day % 28) + 1;

        int month = r.Next(1, 13);
        if (month == target.Month)
            month = (month % 12) + 1;

        int delta = r.Next(12, 29);
        int sign = r.Next(2) == 0 ? -1 : 1;
        int year = Math.Clamp(target.Year + sign * delta, 1880, 2030);
        if (year == target.Year)
            year = Math.Clamp(target.Year - sign * delta, 1880, 2030);
        if (year == target.Year)
            year = target.Year >= 2000 ? target.Year - 15 : target.Year + 15;

        return (day, month, year);
    }

    internal static (int DaySign, int MonthSign, int YearSign, double SignalQuality) EvaluateChronographAttempt(
        ScienceMilestone target, int day, int month, int year)
    {
        int daySign = Math.Sign(target.Day - day);
        int monthSign = Math.Sign(target.Month - month);
        int yearSign = Math.Sign(target.Year - year);

        if (daySign == 0 && monthSign == 0 && yearSign == 0)
            return (0, 0, 0, 1.0);

        double dScore = 1.0 - Math.Min(1.0, Math.Abs(target.Day - day) / 15.0);
        double mScore = 1.0 - Math.Min(1.0, Math.Abs(target.Month - month) / 6.0);
        double yScore = 1.0 - Math.Min(1.0, Math.Abs(target.Year - year) / 40.0);
        double quality = Math.Clamp(dScore * 0.25 + mScore * 0.25 + yScore * 0.50, 0.05, 0.96);
        return (daySign, monthSign, yearSign, quality);
    }

    internal static string ComputePuzzleEditionId(IEnumerable<string> tokens)
    {
        string combined = string.Join('|', tokens.OrderBy(static s => s, StringComparer.Ordinal));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("MT-AUX8-EDITION:" + combined));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    internal static string CurrentPuzzleEditionId => ComputePuzzleEditionId(
        ScienceMilestones
            .Select(m => $"{m.Language}:{m.Year:D4}-{m.Month:D2}-{m.Day:D2}")
            .Prepend("AUX8-RELAY-CHRONO-V3"));

    internal static bool IsUnlockedForCurrentPuzzle()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsPath);
            string? saved = key?.GetValue(UnlockTokenValueName) as string;
            return string.Equals(saved, CurrentPuzzleEditionId, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    internal static void MarkUnlockedForCurrentPuzzle()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(SettingsPath);
            key.SetValue(UnlockTokenValueName, CurrentPuzzleEditionId, RegistryValueKind.String);
        }
        catch { }
    }

    internal static void ClearUnlock()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(SettingsPath, writable: true);
            key?.DeleteValue(UnlockTokenValueName, throwOnMissingValue: false);
        }
        catch { }
    }

    internal static string GetIdleHint() => "AUX-8  •  ●";

    internal static string GetUnlockedHint() => L.T(
        "AUX-8  •  Доступ открыт! Нажмите ● для запуска ретро-консоли (ПКМ — закрыть замок)",
        "AUX-8  •  Unlocked! Click ● to launch Retro Console (right-click to re-lock)",
        "AUX-8  •  已解锁！点击 ● 启动复古主机（右键重新上锁）");

    internal static EasterEggGame GetDefaultGameForLanguage(AppLanguage lang) => lang switch
    {
        AppLanguage.Russian => EasterEggGame.FrameCatcher,
        AppLanguage.Chinese => EasterEggGame.JadeSnake,
        _ => EasterEggGame.BrickBreaker
    };

    /// <summary>Возвращает список всех 5 игр, где первой всегда стоит игра активного языка.</summary>
    internal static EasterEggGame[] GetOrderedGames(AppLanguage lang) => lang switch
    {
        AppLanguage.Russian => [EasterEggGame.FrameCatcher, EasterEggGame.TetraBlock, EasterEggGame.SpaceShield, EasterEggGame.BrickBreaker, EasterEggGame.JadeSnake],
        AppLanguage.Chinese => [EasterEggGame.JadeSnake, EasterEggGame.TetraBlock, EasterEggGame.SpaceShield, EasterEggGame.FrameCatcher, EasterEggGame.BrickBreaker],
        _ => [EasterEggGame.BrickBreaker, EasterEggGame.TetraBlock, EasterEggGame.SpaceShield, EasterEggGame.FrameCatcher, EasterEggGame.JadeSnake]
    };

    internal static string GetHintForCurrentLanguage(int stage = 0) => stage switch
    {
        1 => L.T(
            "AUX-8  [II/III]  •  Выровнять все 8 диодов → ●",
            "AUX-8  [II/III]  •  Align all 8 LEDs → ●",
            "AUX-8  [II/III]  •  点亮全部 8 颗灯 → ●"),
        2 => L.T(
            "AUX-8  [III/III]  •  Выровнять все 8 диодов → ●",
            "AUX-8  [III/III]  •  Align all 8 LEDs → ●",
            "AUX-8  [III/III]  •  点亮全部 8 颗灯 → ●"),
        _ => L.T(
            "AUX-8  [I/III]  •  Выровнять все 8 диодов → ●",
            "AUX-8  [I/III]  •  Align all 8 LEDs → ●",
            "AUX-8  [I/III]  •  点亮全部 8 颗灯 → ●")
    };

    private static string GetGameShortName(EasterEggGame game) => game switch
    {
        EasterEggGame.FrameCatcher => L.T("ИМ-26 Ловец", "IM-26 Catcher", "IM-26 捕手"),
        EasterEggGame.BrickBreaker => L.T("Арканоид '84", "Breakout '84", "打砖块 '84"),
        EasterEggGame.JadeSnake => L.T("Змейка", "Jade Snake", "翡翠蛇"),
        EasterEggGame.TetraBlock => L.T("Тетра-Блок '89", "Tetra-Block '89", "俄罗斯方块 '89"),
        _ => L.T("Космо-Щит '81", "Space Shield '81", "太空护盾 '81")
    };

    private const int TopBarHeight = 36;
    private const int ChronoLockDelayTicks = 90;

    private EasterEggGame _game;
    private readonly EasterEggGame[] _orderedGames;
    private readonly Dictionary<EasterEggGame, int> _bestScores = new();
    private readonly FlowLayoutPanel _topBar;
    private readonly List<Button> _tabButtons = [];
    private readonly Button _soundButton;
    private bool _soundEnabled;

    // Фаза 2: не-копируемый ЭЛТ-хронограф науки и космоса.
    private bool _calibrationActive;
    private bool _calibrationCompleted;
    private ScienceMilestone? _chronoTarget;
    private int _chronoDay;
    private int _chronoMonth;
    private int _chronoYear;
    private int _chronoDaySign;
    private int _chronoMonthSign;
    private int _chronoYearSign;
    private double _chronoSignalQuality;
    private int _chronoAttempts;
    private bool _chronoLocked;
    private int _chronoLockTicks;
    private int _chronoFocus; // 0=ДД, 1=ММ, 2=ГГГГ
    private string _chronoTypedBuffer = string.Empty;
    private Point _chronoMousePos = new(-1, -1);

    private readonly System.Windows.Forms.Timer _timer;
    private readonly Random _rng = new();
    private bool _gameOver;
    private bool _paused;
    private int _score;
    private int _lives = 3;
    private int _frameTick;

    // Частицы (искры, звёзды, вспышки).
    private sealed class Particle { public float X, Y, Vx, Vy, Life; public Color Color; }
    private readonly List<Particle> _particles = [];

    // --- 1. «Ловец кадров • ИМ-26» (волк, куры на насестах, яйца и цыплёнок) ---
    private int _catcherPos;
    private sealed class FallingToken { public int Lane; public float Progress; public bool IsGolden; }
    private readonly List<FallingToken> _tokens = [];
    private int _spawnCooldown;
    private int _lastMissLane = -1;
    private int _missFlashTicks;

    // --- 2. «NEON BREAKOUT '84» (синтвейв-горизонт + бонусные капсулы) ---
    private float _paddleX = 240f;
    private float _paddleW = 92f;
    private int _widePaddleTicks;
    private float _ballX, _ballY, _ballDx, _ballDy;
    private readonly Queue<PointF> _ballTrail = new();
    private readonly List<(RectangleF Rect, Color Color, bool Alive)> _bricks = [];
    private sealed class BreakoutCapsule { public float X, Y; public bool IsWide; }
    private readonly List<BreakoutCapsule> _capsules = [];
    private bool _keyLeft, _keyRight;

    // --- 3. «Нефритовый дракон» (фонарики и золотые слитки юаньбао) ---
    private const int SnakeCols = 24;
    private const int SnakeRows = 16;
    private readonly LinkedList<Point> _snake = new();
    private Point _snakeDir = new(1, 0);
    private Point _nextDir = new(1, 0);
    private Point _lantern;
    private bool _lanternIsIngot;
    private int _eatenCount;
    private int _snakeTickCounter;

    // --- 4. «ТЕТРА-БЛОК '89» ---
    private const int TetCols = 10;
    private const int TetRows = 18;
    private readonly int[,] _tetGrid = new int[TetRows, TetCols];
    private static readonly int[][,] TetShapes =
    [
        new[,] { { 1, 1, 1, 1 } },                         // I
        new[,] { { 2, 2 }, { 2, 2 } },                     // O
        new[,] { { 0, 3, 0 }, { 3, 3, 3 } },               // T
        new[,] { { 0, 4, 4 }, { 4, 4, 0 } },               // S
        new[,] { { 5, 5, 0 }, { 0, 5, 5 } },               // Z
        new[,] { { 6, 0, 0 }, { 6, 6, 6 } },               // J
        new[,] { { 0, 0, 7 }, { 7, 7, 7 } }                // L
    ];
    private int[,] _curPiece = TetShapes[0];
    private int _nextPieceIdx;
    private int _pieceX, _pieceY;
    private int _tetLines, _tetDropCounter;

    // --- 5. «КОСМО-ЩИТ '81» ---
    private float _shipX;
    private int _shipCooldown;
    private readonly List<PointF> _playerBullets = [];
    private readonly List<PointF> _enemyBullets = [];
    private sealed class Invader { public float X, Y; public int Row; public bool Alive = true; }
    private readonly List<Invader> _invaders = [];
    private float _invaderDir = 1.2f;
    private int _wave = 1;
    private bool _ufoActive;
    private float _ufoX;
    private float _ufoDir = 2.2f;
    private readonly PointF[] _stars = new PointF[48];
    private readonly List<(RectangleF Rect, int Hp)> _bunkers = [];

    private EasterEggForm(EasterEggGame initialGame, bool requireDateCalibration = false)
    {
        var lang = L.Detect(System.Globalization.CultureInfo.CurrentUICulture);
        _orderedGames = GetOrderedGames(lang);
        _game = initialGame;

        DoubleBuffered = true;
        KeyPreview = true;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        ClientSize = new Size(580, 456);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 8.5f);
        BackColor = Color.FromArgb(20, 22, 28);

        _topBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = TopBarHeight,
            BackColor = Color.FromArgb(24, 27, 34),
            Padding = new Padding(6, 4, 6, 4),
            WrapContents = false
        };

        foreach (var g in _orderedGames)
        {
            var target = g;
            var btn = new Button
            {
                Text = GetGameShortName(target),
                AutoSize = true,
                Height = 26,
                FlatStyle = FlatStyle.Flat,
                Margin = new Padding(0, 0, 5, 0),
                Cursor = Cursors.Hand,
                TabStop = false,
                Tag = target
            };
            btn.FlatAppearance.BorderSize = 1;
            btn.Click += (_, _) => SwitchGame(target);
            _tabButtons.Add(btn);
            _topBar.Controls.Add(btn);
        }

        _soundButton = new Button
        {
            Text = "🔇",
            Width = 34,
            Height = 26,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(38, 42, 52),
            ForeColor = Color.WhiteSmoke,
            Margin = new Padding(4, 0, 0, 0),
            Cursor = Cursors.Hand,
            TabStop = false
        };
        _soundButton.FlatAppearance.BorderColor = Color.FromArgb(72, 78, 92);
        _soundButton.Click += (_, _) =>
        {
            _soundEnabled = !_soundEnabled;
            _soundButton.Text = _soundEnabled ? "🔊" : "🔇";
            if (_soundEnabled) BeepAsync(880, 35);
            Focus();
        };
        _topBar.Controls.Add(_soundButton);
        Controls.Add(_topBar);

        for (int i = 0; i < _stars.Length; i++)
            _stars[i] = new PointF(_rng.Next(580), TopBarHeight + _rng.Next(420));

        ThemePalette.ApplyTitleBar(Handle, dark: true);

        if (requireDateCalibration)
        {
            _calibrationActive = true;
            _topBar.Visible = false;
            _chronoTarget = PickRandomMilestone(lang, _rng);
            (_chronoDay, _chronoMonth, _chronoYear) = GenerateInitialChronographDate(_chronoTarget, _rng);
            (_, _, _, _chronoSignalQuality) = EvaluateChronographAttempt(_chronoTarget, _chronoDay, _chronoMonth, _chronoYear);
            Text = L.T(
                "AUX-8 — Хронограф науки и космоса",
                "AUX-8 — Science & Space Chronograph",
                "AUX-8 — 科学与航天编年仪");
        }
        else
        {
            SwitchGame(initialGame);
        }

        _timer = new System.Windows.Forms.Timer { Interval = 16 };
        _timer.Tick += (_, _) => Step();
        _timer.Start();

        FormClosed += (_, _) =>
        {
            _timer.Stop();
            _timer.Dispose();
            ProcessEfficiency.TrimWorkingSet();
        };
    }

    internal static void ShowGame(EasterEggGame game, IWin32Window? owner = null)
    {
        using var form = new EasterEggForm(game);
        form.ShowDialog(owner);
    }

    internal static bool ShowCalibrationAndGame(EasterEggGame initialGame, IWin32Window? owner = null)
    {
        using var form = new EasterEggForm(initialGame, requireDateCalibration: true);
        form.ShowDialog(owner);
        return form._calibrationCompleted;
    }

    private void SwitchGame(EasterEggGame next)
    {
        _game = next;
        Text = $"MagicTray Retro Console — {GetGameShortName(next)}";
        foreach (var b in _tabButtons)
        {
            bool active = b.Tag is EasterEggGame g && g == _game;
            b.BackColor = active ? Color.FromArgb(46, 125, 220) : Color.FromArgb(38, 42, 52);
            b.ForeColor = active ? Color.White : Color.FromArgb(200, 206, 218);
            b.FlatAppearance.BorderColor = active ? Color.FromArgb(110, 180, 255) : Color.FromArgb(66, 72, 86);
        }
        ResetGame();
        Focus();
    }

    private int BestScore => _bestScores.GetValueOrDefault(_game, 0);

    private void BeepAsync(int freq, int ms)
    {
        if (!_soundEnabled) return;
        _ = Task.Run(() => { try { Console.Beep(freq, ms); } catch { } });
    }

    private void SpawnSparks(float x, float y, Color color, int count = 10)
    {
        for (int i = 0; i < count; i++)
        {
            double ang = _rng.NextDouble() * Math.PI * 2;
            float spd = 1.2f + (float)_rng.NextDouble() * 3.2f;
            _particles.Add(new Particle
            {
                X = x, Y = y,
                Vx = (float)Math.Cos(ang) * spd,
                Vy = (float)Math.Sin(ang) * spd,
                Life = 1f,
                Color = color
            });
        }
    }

    private void ResetGame()
    {
        _gameOver = false;
        _paused = false;
        _score = 0;
        _lives = 3;
        _particles.Clear();
        _keyLeft = _keyRight = false;

        switch (_game)
        {
            case EasterEggGame.FrameCatcher:
                _catcherPos = 0;
                _tokens.Clear();
                _spawnCooldown = 18;
                _lastMissLane = -1;
                _missFlashTicks = 0;
                break;

            case EasterEggGame.BrickBreaker:
                _paddleW = 92f;
                _widePaddleTicks = 0;
                _capsules.Clear();
                _paddleX = (ClientSize.Width - _paddleW) / 2f;
                ResetBall();
                _bricks.Clear();
                Color[] rowColors =
                [
                    Color.FromArgb(255, 71, 87),
                    Color.FromArgb(255, 159, 67),
                    Color.FromArgb(254, 202, 87),
                    Color.FromArgb(29, 209, 161),
                    Color.FromArgb(72, 219, 251)
                ];
                float pad = 6f;
                float bw = (ClientSize.Width - 48f - pad * 7) / 8f;
                for (int r = 0; r < 5; r++)
                    for (int c = 0; c < 8; c++)
                        _bricks.Add((new RectangleF(24f + c * (bw + pad), TopBarHeight + 50f + r * 24f, bw, 18f), rowColors[r], true));
                break;

            case EasterEggGame.JadeSnake:
                _snake.Clear();
                _snake.AddLast(new Point(10, 8));
                _snake.AddLast(new Point(9, 8));
                _snake.AddLast(new Point(8, 8));
                _snakeDir = new Point(1, 0);
                _nextDir = new Point(1, 0);
                _snakeTickCounter = 0;
                _eatenCount = 0;
                _lanternIsIngot = false;
                SpawnLantern();
                break;

            case EasterEggGame.TetraBlock:
                Array.Clear(_tetGrid);
                _tetLines = 0;
                _tetDropCounter = 0;
                _nextPieceIdx = _rng.Next(TetShapes.Length);
                SpawnTetPiece();
                break;

            case EasterEggGame.SpaceShield:
                _wave = 1;
                _shipX = ClientSize.Width / 2f;
                _shipCooldown = 0;
                _ufoActive = false;
                _playerBullets.Clear();
                _enemyBullets.Clear();
                SpawnInvaderWave();
                _bunkers.Clear();
                for (int i = 0; i < 3; i++)
                    _bunkers.Add((new RectangleF(105f + i * 160f, ClientSize.Height - 86f, 54f, 16f), 4));
                break;
        }
        Invalidate();
    }

    private void ResetBall()
    {
        _paddleW = 92f;
        _widePaddleTicks = 0;
        _ballX = _paddleX + _paddleW / 2f;
        _ballY = ClientSize.Height - 54f;
        _ballDx = _rng.Next(2) == 0 ? 3.8f : -3.8f;
        _ballDy = -4.0f;
        _ballTrail.Clear();
    }

    private void SpawnLantern()
    {
        for (int i = 0; i < 200; i++)
        {
            var pt = new Point(_rng.Next(SnakeCols), _rng.Next(SnakeRows));
            if (!_snake.Contains(pt)) { _lantern = pt; return; }
        }
        _lantern = new Point(0, 0);
    }

    private void SpawnTetPiece()
    {
        _curPiece = (int[,])TetShapes[_nextPieceIdx].Clone();
        _nextPieceIdx = _rng.Next(TetShapes.Length);
        _pieceX = (TetCols - _curPiece.GetLength(1)) / 2;
        _pieceY = 0;
        if (!CanPlaceTet(_curPiece, _pieceX, _pieceY))
            _gameOver = true;
    }

    private bool CanPlaceTet(int[,] shape, int px, int py)
    {
        int rows = shape.GetLength(0), cols = shape.GetLength(1);
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                if (shape[r, c] == 0) continue;
                int gx = px + c, gy = py + r;
                if (gx < 0 || gx >= TetCols || gy < 0 || gy >= TetRows) return false;
                if (_tetGrid[gy, gx] != 0) return false;
            }
        }
        return true;
    }

    private static int[,] RotateCW(int[,] m)
    {
        int rows = m.GetLength(0), cols = m.GetLength(1);
        var res = new int[cols, rows];
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                res[c, rows - 1 - r] = m[r, c];
        return res;
    }

    private void LockTetPiece()
    {
        int rows = _curPiece.GetLength(0), cols = _curPiece.GetLength(1);
        for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
                if (_curPiece[r, c] != 0 && _pieceY + r >= 0 && _pieceY + r < TetRows)
                    _tetGrid[_pieceY + r, _pieceX + c] = _curPiece[r, c];

        int cleared = 0;
        for (int r = TetRows - 1; r >= 0; r--)
        {
            bool full = true;
            for (int c = 0; c < TetCols; c++)
                if (_tetGrid[r, c] == 0) { full = false; break; }

            if (full)
            {
                cleared++;
                for (int y = r; y > 0; y--)
                    for (int c = 0; c < TetCols; c++)
                        _tetGrid[y, c] = _tetGrid[y - 1, c];
                for (int c = 0; c < TetCols; c++) _tetGrid[0, c] = 0;
                r++;
            }
        }

        if (cleared > 0)
        {
            _tetLines += cleared;
            _score += cleared switch { 1 => 100, 2 => 300, 3 => 500, _ => 800 };
            BeepAsync(980, 60);
            SpawnSparks(210, TopBarHeight + 220, Color.FromArgb(250, 204, 21), 16);
        }
        else
        {
            _score += 5;
        }
        SpawnTetPiece();
    }

    private void SpawnInvaderWave()
    {
        _invaders.Clear();
        _invaderDir = 1.1f + Math.Min(1.4f, (_wave - 1) * 0.25f);
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 8; c++)
                _invaders.Add(new Invader { X = 68f + c * 56f, Y = TopBarHeight + 54f + r * 34f, Row = r });
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_calibrationActive && keyData is Keys.Tab or (Keys.Tab | Keys.Shift) or Keys.Enter
            or Keys.PageUp or Keys.PageDown or (Keys.Up | Keys.Shift) or (Keys.Down | Keys.Shift))
        {
            OnKeyDown(new KeyEventArgs(keyData));
            return true;
        }
        if (keyData is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Space)
        {
            OnKeyDown(new KeyEventArgs(keyData));
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) { Close(); return; }

        if (_calibrationActive)
        {
            HandleChronoKeyDown(e);
            return;
        }

        if (e.KeyCode == Keys.R) { ResetGame(); return; }
        if (e.KeyCode == Keys.P && !_gameOver) { _paused = !_paused; Invalidate(); return; }
        if (_gameOver && e.KeyCode == Keys.Enter) { ResetGame(); return; }

        if (_paused || _gameOver) return;

        switch (_game)
        {
            case EasterEggGame.FrameCatcher:
                if (e.KeyCode == Keys.Space) { _paused = !_paused; return; }
                if (e.KeyCode is Keys.Q or Keys.NumPad7) _catcherPos = 0;
                else if (e.KeyCode is Keys.A or Keys.NumPad1) _catcherPos = 1;
                else if (e.KeyCode is Keys.E or Keys.NumPad9) _catcherPos = 2;
                else if (e.KeyCode is Keys.D or Keys.NumPad3) _catcherPos = 3;
                else if (e.KeyCode == Keys.Left) _catcherPos = (_catcherPos is 0 or 2) ? 0 : 1;
                else if (e.KeyCode == Keys.Right) _catcherPos = (_catcherPos is 0 or 2) ? 2 : 3;
                else if (e.KeyCode == Keys.Up) _catcherPos = (_catcherPos is 0 or 1) ? 0 : 2;
                else if (e.KeyCode == Keys.Down) _catcherPos = (_catcherPos is 0 or 1) ? 1 : 3;
                break;

            case EasterEggGame.BrickBreaker:
                if (e.KeyCode == Keys.Space) { _paused = !_paused; return; }
                if (e.KeyCode is Keys.Left or Keys.A) _keyLeft = true;
                if (e.KeyCode is Keys.Right or Keys.D) _keyRight = true;
                break;

            case EasterEggGame.JadeSnake:
                if (e.KeyCode == Keys.Space) { _paused = !_paused; return; }
                if ((e.KeyCode is Keys.Up or Keys.W) && _snakeDir.Y != 1) _nextDir = new Point(0, -1);
                else if ((e.KeyCode is Keys.Down or Keys.S) && _snakeDir.Y != -1) _nextDir = new Point(0, 1);
                else if ((e.KeyCode is Keys.Left or Keys.A) && _snakeDir.X != 1) _nextDir = new Point(-1, 0);
                else if ((e.KeyCode is Keys.Right or Keys.D) && _snakeDir.X != -1) _nextDir = new Point(1, 0);
                break;

            case EasterEggGame.TetraBlock:
                if (e.KeyCode is Keys.Left or Keys.A && CanPlaceTet(_curPiece, _pieceX - 1, _pieceY)) _pieceX--;
                else if (e.KeyCode is Keys.Right or Keys.D && CanPlaceTet(_curPiece, _pieceX + 1, _pieceY)) _pieceX++;
                else if (e.KeyCode is Keys.Down or Keys.S)
                {
                    if (CanPlaceTet(_curPiece, _pieceX, _pieceY + 1)) _pieceY++;
                    else LockTetPiece();
                }
                else if (e.KeyCode is Keys.Up or Keys.W)
                {
                    var rot = RotateCW(_curPiece);
                    if (CanPlaceTet(rot, _pieceX, _pieceY)) _curPiece = rot;
                    else if (CanPlaceTet(rot, _pieceX - 1, _pieceY)) { _pieceX--; _curPiece = rot; }
                    else if (CanPlaceTet(rot, _pieceX + 1, _pieceY)) { _pieceX++; _curPiece = rot; }
                }
                else if (e.KeyCode == Keys.Space)
                {
                    while (CanPlaceTet(_curPiece, _pieceX, _pieceY + 1)) _pieceY++;
                    LockTetPiece();
                }
                Invalidate();
                break;

            case EasterEggGame.SpaceShield:
                if (e.KeyCode is Keys.Left or Keys.A) _keyLeft = true;
                if (e.KeyCode is Keys.Right or Keys.D) _keyRight = true;
                if (e.KeyCode is Keys.Space or Keys.Up or Keys.W) FirePlayerLaser();
                break;
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (e.KeyCode is Keys.Left or Keys.A) _keyLeft = false;
        if (e.KeyCode is Keys.Right or Keys.D) _keyRight = false;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_calibrationActive)
        {
            _chronoMousePos = ToChronoLogicalPoint(e.Location);
            return;
        }
        if (_paused || _gameOver || e.Y < TopBarHeight) return;

        if (_game == EasterEggGame.BrickBreaker)
            _paddleX = Math.Clamp(e.X - _paddleW / 2f, 12f, ClientSize.Width - _paddleW - 12f);
        else if (_game == EasterEggGame.FrameCatcher)
        {
            bool right = e.X >= ClientSize.Width / 2;
            bool bottom = e.Y >= TopBarHeight + (ClientSize.Height - TopBarHeight) / 2;
            _catcherPos = (right ? 2 : 0) + (bottom ? 1 : 0);
        }
        else if (_game == EasterEggGame.SpaceShield)
            _shipX = Math.Clamp(e.X, 28f, ClientSize.Width - 28f);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_calibrationActive)
        {
            HandleChronoMouseDown(ToChronoLogicalPoint(e.Location));
            return;
        }
        if (_game == EasterEggGame.SpaceShield && !_paused && !_gameOver && e.Y >= TopBarHeight)
            FirePlayerLaser();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (!_calibrationActive || _chronoLocked || e.Delta == 0)
            return;

        Point pt = ToChronoLogicalPoint(e.Location);
        int col = _chronoFocus;
        for (int i = 0; i < 3; i++)
        {
            var (_, box, _, _, _) = GetChronoDrumHitboxes(i);
            var band = new Rectangle(box.X - 36, box.Y - 32, box.Width + 72, box.Height + 68);
            if (band.Contains(pt))
            {
                col = i;
                _chronoFocus = i;
                break;
            }
        }
        AdjustChronoField(col, e.Delta > 0 ? 1 : -1);
    }

    private void FirePlayerLaser()
    {
        if (_shipCooldown > 0) return;
        _playerBullets.Add(new PointF(_shipX, ClientSize.Height - 44f));
        _shipCooldown = 14;
        BeepAsync(1100, 25);
    }

    private void Step()
    {
        _frameTick++;
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.X += p.Vx; p.Y += p.Vy; p.Life -= 0.045f;
            if (p.Life <= 0f) _particles.RemoveAt(i);
        }

        if (_calibrationActive)
        {
            if (_chronoLocked && _chronoLockTicks < ChronoLockDelayTicks)
                _chronoLockTicks++;
            Invalidate();
            return;
        }

        if (_paused || _gameOver)
        {
            if (_particles.Count > 0) Invalidate();
            return;
        }

        switch (_game)
        {
            case EasterEggGame.FrameCatcher: StepFrameCatcher(); break;
            case EasterEggGame.BrickBreaker: StepBrickBreaker(); break;
            case EasterEggGame.JadeSnake: StepJadeSnake(); break;
            case EasterEggGame.TetraBlock: StepTetraBlock(); break;
            case EasterEggGame.SpaceShield: StepSpaceShield(); break;
        }

        if (_score > BestScore)
            _bestScores[_game] = _score;
        Invalidate();
    }

    private void StepFrameCatcher()
    {
        if (_missFlashTicks > 0) _missFlashTicks--;

        float speed = 0.010f + Math.Min(0.017f, _score * 0.00022f);
        if (--_spawnCooldown <= 0)
        {
            _tokens.Add(new FallingToken { Lane = _rng.Next(4), Progress = 0f, IsGolden = _rng.Next(6) == 0 });
            _spawnCooldown = Math.Max(22, 60 - _score / 2);
        }

        PointF[] ends = [new(212, TopBarHeight + 176), new(212, TopBarHeight + 280), new(ClientSize.Width - 212, TopBarHeight + 176), new(ClientSize.Width - 212, TopBarHeight + 280)];
        for (int i = _tokens.Count - 1; i >= 0; i--)
        {
            var t = _tokens[i];
            t.Progress += speed;
            if (t.Progress >= 1f)
            {
                if (t.Lane == _catcherPos)
                {
                    _score += t.IsGolden ? 2 : 1;
                    BeepAsync(t.IsGolden ? 1050 : 780, 30);
                    SpawnSparks(ends[t.Lane].X, ends[t.Lane].Y, Color.FromArgb(35, 50, 32), 7);
                }
                else
                {
                    _lives--;
                    _lastMissLane = t.Lane;
                    _missFlashTicks = 60;
                    BeepAsync(240, 90);
                    if (_lives <= 0) _gameOver = true;
                }
                _tokens.RemoveAt(i);
            }
        }
    }

    private void StepBrickBreaker()
    {
        if (_widePaddleTicks > 0)
        {
            _widePaddleTicks--;
            if (_widePaddleTicks == 0)
            {
                _paddleW = 92f;
                _paddleX = Math.Clamp(_paddleX, 12f, ClientSize.Width - _paddleW - 12f);
            }
        }

        if (_keyLeft) _paddleX = Math.Max(12f, _paddleX - 7f);
        if (_keyRight) _paddleX = Math.Min(ClientSize.Width - _paddleW - 12f, _paddleX + 7f);

        _ballTrail.Enqueue(new PointF(_ballX, _ballY));
        while (_ballTrail.Count > 8) _ballTrail.Dequeue();

        _ballX += _ballDx;
        _ballY += _ballDy;

        if (_ballX <= 12f) { _ballX = 12f; _ballDx = Math.Abs(_ballDx); BeepAsync(520, 20); }
        if (_ballX >= ClientSize.Width - 12f) { _ballX = ClientSize.Width - 12f; _ballDx = -Math.Abs(_ballDx); BeepAsync(520, 20); }
        if (_ballY <= TopBarHeight + 36f) { _ballY = TopBarHeight + 36f; _ballDy = Math.Abs(_ballDy); BeepAsync(520, 20); }

        float paddleY = ClientSize.Height - 38f;
        if (_ballDy > 0 && _ballY + 7f >= paddleY && _ballY - 7f <= paddleY + 12f
            && _ballX >= _paddleX - 6f && _ballX <= _paddleX + _paddleW + 6f)
        {
            float hit = (_ballX - (_paddleX + _paddleW / 2f)) / (_paddleW / 2f);
            _ballDx = Math.Clamp(hit * 5.4f, -5.8f, 5.8f);
            _ballDy = -Math.Min(6.8f, Math.Abs(_ballDy) * 1.015f);
            BeepAsync(660, 25);
        }

        // Падающие бонусные капсулы (расширение биты / доп. очки).
        for (int i = _capsules.Count - 1; i >= 0; i--)
        {
            var cap = _capsules[i];
            cap.Y += 2.6f;
            if (cap.Y > ClientSize.Height + 12f) { _capsules.RemoveAt(i); continue; }
            if (cap.Y + 8f >= paddleY && cap.Y - 8f <= paddleY + 14f && cap.X >= _paddleX - 8f && cap.X <= _paddleX + _paddleW + 8f)
            {
                if (cap.IsWide)
                {
                    _paddleW = 132f;
                    _paddleX = Math.Clamp(_paddleX - 20f, 12f, ClientSize.Width - _paddleW - 12f);
                    _widePaddleTicks = 600;
                }
                else
                {
                    _score += 30;
                }
                BeepAsync(1040, 45);
                SpawnSparks(cap.X, paddleY, cap.IsWide ? Color.Cyan : Color.Gold, 10);
                _capsules.RemoveAt(i);
            }
        }

        int alive = 0;
        for (int i = 0; i < _bricks.Count; i++)
        {
            var b = _bricks[i];
            if (!b.Alive) continue;
            alive++;
            if (b.Rect.Contains(_ballX, _ballY))
            {
                _bricks[i] = (b.Rect, b.Color, false);
                _ballDy = -_ballDy;
                _score += 10;
                alive--;
                BeepAsync(880, 30);
                float bx = b.Rect.X + b.Rect.Width / 2f;
                float by = b.Rect.Y + b.Rect.Height / 2f;
                SpawnSparks(bx, by, b.Color, 12);
                if (_rng.Next(5) == 0 && _capsules.Count < 3)
                    _capsules.Add(new BreakoutCapsule { X = bx, Y = by, IsWide = _rng.Next(2) == 0 });
                break;
            }
        }

        if (alive == 0)
        {
            int saved = _score;
            ResetGame();
            _score = saved + 50;
            return;
        }

        if (_ballY > ClientSize.Height + 10f)
        {
            _lives--;
            BeepAsync(220, 100);
            if (_lives <= 0) _gameOver = true;
            else ResetBall();
        }
    }

    private void StepJadeSnake()
    {
        int stepEvery = Math.Max(4, 10 - _score / 40);
        if (++_snakeTickCounter < stepEvery) return;
        _snakeTickCounter = 0;

        _snakeDir = _nextDir;
        var head = _snake.First!.Value;
        var next = new Point(head.X + _snakeDir.X, head.Y + _snakeDir.Y);

        if (next.X < 0 || next.X >= SnakeCols || next.Y < 0 || next.Y >= SnakeRows || _snake.Contains(next))
        {
            _gameOver = true;
            BeepAsync(220, 120);
            return;
        }

        _snake.AddFirst(next);
        if (next == _lantern)
        {
            _eatenCount++;
            _score += _lanternIsIngot ? 25 : 10;
            BeepAsync(_lanternIsIngot ? 1120 : 920, 35);
            int cell = 20;
            int offX = (ClientSize.Width - SnakeCols * cell) / 2;
            int offY = TopBarHeight + 50;
            SpawnSparks(offX + _lantern.X * cell + 10, offY + _lantern.Y * cell + 10, Color.FromArgb(255, 215, 80), _lanternIsIngot ? 18 : 12);
            _lanternIsIngot = (_eatenCount % 5 == 4);
            SpawnLantern();
        }
        else
        {
            _snake.RemoveLast();
        }
    }

    private void StepTetraBlock()
    {
        int dropEvery = Math.Max(8, 34 - (_tetLines / 4) * 3);
        if (++_tetDropCounter < dropEvery) return;
        _tetDropCounter = 0;

        if (CanPlaceTet(_curPiece, _pieceX, _pieceY + 1)) _pieceY++;
        else LockTetPiece();
    }

    private void StepSpaceShield()
    {
        if (_shipCooldown > 0) _shipCooldown--;
        if (_keyLeft) _shipX = Math.Max(28f, _shipX - 5.5f);
        if (_keyRight) _shipX = Math.Min(ClientSize.Width - 28f, _shipX + 5.5f);

        // Бонусная летающая тарелка-НЛО по верхнему краю.
        if (_ufoActive)
        {
            _ufoX += _ufoDir;
            if (_ufoX < -30f || _ufoX > ClientSize.Width + 30f) _ufoActive = false;
        }
        else if (_rng.Next(460) == 0)
        {
            _ufoActive = true;
            bool fromLeft = _rng.Next(2) == 0;
            _ufoX = fromLeft ? -20f : ClientSize.Width + 20f;
            _ufoDir = fromLeft ? 2.4f : -2.4f;
        }

        for (int i = _playerBullets.Count - 1; i >= 0; i--)
        {
            var b = _playerBullets[i];
            b.Y -= 7.5f;
            if (b.Y < TopBarHeight + 22f) { _playerBullets.RemoveAt(i); continue; }
            _playerBullets[i] = b;

            if (_ufoActive && Math.Abs(b.X - _ufoX) < 20f && Math.Abs(b.Y - (TopBarHeight + 36f)) < 12f)
            {
                _ufoActive = false;
                _score += 150;
                BeepAsync(1240, 60);
                SpawnSparks(_ufoX, TopBarHeight + 36f, Color.Magenta, 20);
                _playerBullets.RemoveAt(i);
                continue;
            }

            bool hit = false;
            foreach (var inv in _invaders)
            {
                if (!inv.Alive) continue;
                if (Math.Abs(b.X - inv.X) < 16f && Math.Abs(b.Y - inv.Y) < 12f)
                {
                    inv.Alive = false;
                    _score += (4 - inv.Row) * 10;
                    BeepAsync(740, 30);
                    SpawnSparks(inv.X, inv.Y, Color.FromArgb(120, 255, 180), 12);
                    _playerBullets.RemoveAt(i);
                    hit = true;
                    break;
                }
            }
            if (hit) continue;
        }

        // Движение строя и стрельба.
        bool hitWall = false;
        var aliveInvaders = _invaders.Where(x => x.Alive).ToList();
        if (aliveInvaders.Count == 0)
        {
            _wave++;
            _score += 100;
            SpawnInvaderWave();
            return;
        }

        foreach (var inv in aliveInvaders)
        {
            inv.X += _invaderDir;
            if (inv.X < 28f || inv.X > ClientSize.Width - 28f) hitWall = true;
        }
        if (hitWall)
        {
            _invaderDir = -_invaderDir * 1.04f;
            foreach (var inv in aliveInvaders)
            {
                inv.Y += 14f;
                if (inv.Y >= ClientSize.Height - 72f) _gameOver = true;
            }
        }

        if (_rng.Next(42) == 0 && _enemyBullets.Count < 4)
        {
            var shooter = aliveInvaders[_rng.Next(aliveInvaders.Count)];
            _enemyBullets.Add(new PointF(shooter.X, shooter.Y + 12f));
        }

        for (int i = _enemyBullets.Count - 1; i >= 0; i--)
        {
            var eb = _enemyBullets[i];
            eb.Y += 4.2f;
            if (eb.Y > ClientSize.Height) { _enemyBullets.RemoveAt(i); continue; }
            _enemyBullets[i] = eb;

            bool blocked = false;
            for (int k = 0; k < _bunkers.Count; k++)
            {
                if (_bunkers[k].Hp > 0 && _bunkers[k].Rect.Contains(eb))
                {
                    _bunkers[k] = (_bunkers[k].Rect, _bunkers[k].Hp - 1);
                    SpawnSparks(eb.X, eb.Y, Color.FromArgb(72, 219, 251), 6);
                    _enemyBullets.RemoveAt(i);
                    blocked = true;
                    break;
                }
            }
            if (blocked) continue;

            if (Math.Abs(eb.X - _shipX) < 18f && Math.Abs(eb.Y - (ClientSize.Height - 36f)) < 12f)
            {
                _enemyBullets.RemoveAt(i);
                _lives--;
                BeepAsync(200, 120);
                SpawnSparks(_shipX, ClientSize.Height - 36f, Color.OrangeRed, 16);
                if (_lives <= 0) _gameOver = true;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (_calibrationActive)
        {
            float sx = Math.Max(0.5f, ClientSize.Width / 580f);
            float sy = Math.Max(0.5f, ClientSize.Height / 456f);
            var saved = g.Save();
            g.ScaleTransform(sx, sy);
            PaintChronograph(g);
            foreach (var p in _particles)
            {
                int alpha = Math.Clamp((int)(p.Life * 255), 0, 255);
                using var br = new SolidBrush(Color.FromArgb(alpha, p.Color));
                g.FillEllipse(br, p.X - 2.5f, p.Y - 2.5f, 5f, 5f);
            }
            g.Restore(saved);
            return;
        }

        g.SetClip(new Rectangle(0, TopBarHeight, ClientSize.Width, ClientSize.Height - TopBarHeight));

        switch (_game)
        {
            case EasterEggGame.FrameCatcher: PaintFrameCatcher(g); break;
            case EasterEggGame.BrickBreaker: PaintBrickBreaker(g); break;
            case EasterEggGame.JadeSnake: PaintJadeSnake(g); break;
            case EasterEggGame.TetraBlock: PaintTetraBlock(g); break;
            case EasterEggGame.SpaceShield: PaintSpaceShield(g); break;
        }

        // Частицы поверх поля.
        foreach (var p in _particles)
        {
            int alpha = Math.Clamp((int)(p.Life * 255), 0, 255);
            using var br = new SolidBrush(Color.FromArgb(alpha, p.Color));
            g.FillEllipse(br, p.X - 2.5f, p.Y - 2.5f, 5f, 5f);
        }

        if (_paused || _gameOver)
        {
            using var dim = new SolidBrush(Color.FromArgb(175, 14, 16, 22));
            g.FillRectangle(dim, 0, TopBarHeight, ClientSize.Width, ClientSize.Height - TopBarHeight);
            string title = _gameOver
                ? L.T($"ИГРА ОКОНЧЕНА  •  Счёт: {_score}", $"GAME OVER  •  Score: {_score}", $"游戏结束  •  得分：{_score}")
                : L.T("ПАУЗА", "PAUSED", "已暂停");
            string sub = L.T("Enter / R — заново  •  P — пауза  •  Esc — выход", "Enter / R — restart  •  P — pause  •  Esc — close", "Enter / R — 重来  •  P — 暂停  •  Esc — 退出");
            using var fBig = new Font("Segoe UI", 15f, FontStyle.Bold);
            using var fSmall = new Font("Segoe UI", 9.5f);
            var s1 = g.MeasureString(title, fBig);
            var s2 = g.MeasureString(sub, fSmall);
            float midY = TopBarHeight + (ClientSize.Height - TopBarHeight) / 2f;
            g.DrawString(title, fBig, Brushes.White, (ClientSize.Width - s1.Width) / 2f, midY - 24f);
            g.DrawString(sub, fSmall, Brushes.LightGray, (ClientSize.Width - s2.Width) / 2f, midY + 12f);
        }
    }

    private Point ToChronoLogicalPoint(Point p)
    {
        float sx = Math.Max(0.5f, ClientSize.Width / 580f);
        float sy = Math.Max(0.5f, ClientSize.Height / 456f);
        return new Point((int)Math.Round(p.X / sx), (int)Math.Round(p.Y / sy));
    }

    private static (Rectangle Up, Rectangle Box, Rectangle Down, Rectangle Minus10, Rectangle Plus10) GetChronoDrumHitboxes(int col) => col switch
    {
        0 => (new Rectangle(66, 260, 86, 22), new Rectangle(66, 286, 86, 44), new Rectangle(66, 334, 86, 22), Rectangle.Empty, Rectangle.Empty),
        1 => (new Rectangle(196, 260, 86, 22), new Rectangle(196, 286, 86, 44), new Rectangle(196, 334, 86, 22), Rectangle.Empty, Rectangle.Empty),
        _ => (new Rectangle(358, 260, 114, 22), new Rectangle(358, 286, 114, 44), new Rectangle(358, 334, 114, 22), new Rectangle(322, 286, 32, 44), new Rectangle(476, 286, 32, 44))
    };

    private static Rectangle GetChronoActionButtonRect() => new(130, 396, 320, 40);

    private void AdjustChronoField(int col, int delta)
    {
        if (_chronoLocked)
            return;

        _chronoFocus = Math.Clamp(col, 0, 2);
        _chronoTypedBuffer = string.Empty;
        switch (_chronoFocus)
        {
            case 0:
                _chronoDay = Math.Clamp(_chronoDay + delta, 1, 31);
                break;
            case 1:
                _chronoMonth = Math.Clamp(_chronoMonth + delta, 1, 12);
                break;
            case 2:
                _chronoYear = Math.Clamp(_chronoYear + delta, 1880, 2030);
                break;
        }

        if (_chronoTarget is not null)
            (_, _, _, _chronoSignalQuality) = EvaluateChronographAttempt(_chronoTarget, _chronoDay, _chronoMonth, _chronoYear);
        BeepAsync(520 + _chronoFocus * 90, 18);
        Invalidate();
    }

    private void SubmitChronoCheck()
    {
        if (_chronoTarget is null || _chronoLocked)
            return;

        _chronoTypedBuffer = string.Empty;
        _chronoAttempts++;
        (_chronoDaySign, _chronoMonthSign, _chronoYearSign, _chronoSignalQuality) =
            EvaluateChronographAttempt(_chronoTarget, _chronoDay, _chronoMonth, _chronoYear);

        if (_chronoDaySign == 0 && _chronoMonthSign == 0 && _chronoYearSign == 0)
        {
            _chronoLocked = true;
            _chronoLockTicks = 0;
            SpawnSparks(290f, 88f, Color.FromArgb(74, 222, 128), 22);
            SpawnSparks(290f, 195f, Color.FromArgb(250, 204, 21), 16);
            BeepAsync(1046, 80);
        }
        else
        {
            int matchedCount = (_chronoDaySign == 0 ? 1 : 0) + (_chronoMonthSign == 0 ? 1 : 0) + (_chronoYearSign == 0 ? 1 : 0);
            BeepAsync(340 + matchedCount * 140, 45);
        }

        Invalidate();
    }

    private void FinishChronographAndOpenConsole()
    {
        if (!_chronoLocked || _chronoLockTicks < ChronoLockDelayTicks)
            return;

        _calibrationCompleted = true;
        _calibrationActive = false;
        _topBar.Visible = true;
        MarkUnlockedForCurrentPuzzle();
        SwitchGame(_game);
    }

    private void HandleChronoKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            if (!_chronoLocked)
                SubmitChronoCheck();
            else if (_chronoLockTicks >= ChronoLockDelayTicks)
                FinishChronographAndOpenConsole();
            return;
        }

        if (_chronoLocked)
            return;

        if (e.KeyCode == Keys.Tab)
        {
            _chronoFocus = (_chronoFocus + (e.Shift ? 2 : 1)) % 3;
            _chronoTypedBuffer = string.Empty;
            Invalidate();
            return;
        }
        if (e.KeyCode == Keys.Left)
        {
            _chronoFocus = (_chronoFocus + 2) % 3;
            _chronoTypedBuffer = string.Empty;
            Invalidate();
            return;
        }
        if (e.KeyCode == Keys.Right)
        {
            _chronoFocus = (_chronoFocus + 1) % 3;
            _chronoTypedBuffer = string.Empty;
            Invalidate();
            return;
        }

        int step10 = (_chronoFocus == 2) ? 10 : 3;
        if (e.KeyCode == Keys.Up) { AdjustChronoField(_chronoFocus, e.Shift ? step10 : 1); return; }
        if (e.KeyCode == Keys.Down) { AdjustChronoField(_chronoFocus, -(e.Shift ? step10 : 1)); return; }
        if (e.KeyCode == Keys.PageUp) { AdjustChronoField(_chronoFocus, step10); return; }
        if (e.KeyCode == Keys.PageDown) { AdjustChronoField(_chronoFocus, -step10); return; }

        if (e.KeyCode == Keys.Back)
        {
            if (_chronoTypedBuffer.Length > 0)
            {
                _chronoTypedBuffer = _chronoTypedBuffer[..^1];
                Invalidate();
            }
            return;
        }

        int? digit = e.KeyCode switch
        {
            >= Keys.D0 and <= Keys.D9 => e.KeyCode - Keys.D0,
            >= Keys.NumPad0 and <= Keys.NumPad9 => e.KeyCode - Keys.NumPad0,
            _ => null
        };
        if (digit is null)
            return;

        string nextBuf = _chronoTypedBuffer + digit.Value;
        if (_chronoFocus is 0 or 1)
        {
            int maxVal = _chronoFocus == 0 ? 31 : 12;
            if (nextBuf.Length > 2)
                nextBuf = digit.Value.ToString();

            int parsed = int.Parse(nextBuf);
            if (nextBuf.Length == 1)
            {
                _chronoTypedBuffer = nextBuf;
                if (parsed >= 1)
                {
                    if (_chronoFocus == 0) _chronoDay = parsed;
                    else _chronoMonth = parsed;
                }
            }
            else
            {
                if (parsed >= 1 && parsed <= maxVal)
                {
                    if (_chronoFocus == 0) _chronoDay = parsed;
                    else _chronoMonth = parsed;
                    _chronoTypedBuffer = string.Empty;
                }
                else if (digit.Value >= 1)
                {
                    if (_chronoFocus == 0) _chronoDay = digit.Value;
                    else _chronoMonth = digit.Value;
                    _chronoTypedBuffer = digit.Value.ToString();
                }
                else
                {
                    _chronoTypedBuffer = string.Empty;
                }
            }
        }
        else
        {
            if (nextBuf.Length > 4)
                nextBuf = digit.Value.ToString();
            _chronoTypedBuffer = nextBuf;
            if (_chronoTypedBuffer.Length == 4)
            {
                _chronoYear = Math.Clamp(int.Parse(_chronoTypedBuffer), 1880, 2030);
                _chronoTypedBuffer = string.Empty;
            }
        }

        if (_chronoTarget is not null)
            (_, _, _, _chronoSignalQuality) = EvaluateChronographAttempt(_chronoTarget, _chronoDay, _chronoMonth, _chronoYear);
        Invalidate();
    }

    private void HandleChronoMouseDown(Point pt)
    {
        var btnRect = GetChronoActionButtonRect();
        if (btnRect.Contains(pt))
        {
            if (!_chronoLocked)
                SubmitChronoCheck();
            else if (_chronoLockTicks >= ChronoLockDelayTicks)
                FinishChronographAndOpenConsole();
            return;
        }

        if (_chronoLocked)
            return;

        for (int col = 0; col < 3; col++)
        {
            var (up, box, down, minus10, plus10) = GetChronoDrumHitboxes(col);
            if (up.Contains(pt)) { AdjustChronoField(col, 1); return; }
            if (down.Contains(pt)) { AdjustChronoField(col, -1); return; }
            if (!minus10.IsEmpty && minus10.Contains(pt)) { AdjustChronoField(col, -10); return; }
            if (!plus10.IsEmpty && plus10.Contains(pt)) { AdjustChronoField(col, 10); return; }
            if (box.Contains(pt))
            {
                _chronoFocus = col;
                _chronoTypedBuffer = string.Empty;
                Invalidate();
                return;
            }
        }
    }

    private void PaintChronograph(Graphics g)
    {
        // Тёмно-изумрудный ЭЛТ-фон и тонкие сканлайны.
        g.Clear(Color.FromArgb(10, 18, 14));
        using (var scanPen = new Pen(Color.FromArgb(16, 120, 255, 175), 1f))
        {
            for (int y = 0; y < 456; y += 3)
                g.DrawLine(scanPen, 0, y, 580, y);
        }

        using var outerPen = new Pen(Color.FromArgb(36, 98, 66), 2f);
        g.DrawRoundedRectangleSafe(outerPen, 10, 10, 560, 436, 10f);

        using var fHeader = new Font("Consolas", 9.5f, FontStyle.Bold);
        using var fSmall = new Font("Segoe UI", 8.5f);
        using var fClue = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        using var fFact = new Font("Segoe UI", 8.75f);
        using var fDrumVal = new Font("Consolas", 19f, FontStyle.Bold);
        using var fDrumLabel = new Font("Consolas", 8.5f, FontStyle.Bold);
        using var fBadge = new Font("Consolas", 8f, FontStyle.Bold);
        using var fBtn = new Font("Segoe UI", 10f, FontStyle.Bold);

        // Верхняя строка телеметрии.
        using (var emeraldText = new SolidBrush(Color.FromArgb(110, 231, 168)))
            g.DrawString("AUX-8 // TELEMETRY CHRONOGRAPH", fHeader, emeraldText, 26, 18);

        int pct = (int)Math.Round(_chronoSignalQuality * 100);
        Color sigColor = _chronoLocked || _chronoSignalQuality >= 0.85
            ? Color.FromArgb(74, 222, 128)
            : _chronoSignalQuality >= 0.55
                ? Color.FromArgb(250, 204, 21)
                : Color.FromArgb(248, 113, 113);
        string sigText = L.T($"СИГНАЛ {pct}%", $"SIGNAL {pct}%", $"信号 {pct}%");
        var sigSize = g.MeasureString(sigText, fHeader);
        using (var sigBrush = new SolidBrush(sigColor))
            g.DrawString(sigText, fHeader, sigBrush, 554 - sigSize.Width, 18);

        // Окно осциллографа.
        var scopeRect = new Rectangle(26, 44, 528, 86);
        using (var scopeBg = new SolidBrush(Color.FromArgb(7, 13, 10)))
            g.FillRoundedRectangleSafe(scopeBg, scopeRect.X, scopeRect.Y, scopeRect.Width, scopeRect.Height, 6f);
        using (var gridPen = new Pen(Color.FromArgb(32, 74, 222, 128), 1f))
        {
            for (int gx = scopeRect.Left + 44; gx < scopeRect.Right; gx += 44)
                g.DrawLine(gridPen, gx, scopeRect.Top + 4, gx, scopeRect.Bottom - 4);
            for (int gy = scopeRect.Top + 21; gy < scopeRect.Bottom; gy += 21)
                g.DrawLine(gridPen, scopeRect.Left + 4, gy, scopeRect.Right - 4, gy);
        }
        using (var scopePen = new Pen(Color.FromArgb(44, 112, 74), 1.5f))
            g.DrawRoundedRectangleSafe(scopePen, scopeRect.X, scopeRect.Y, scopeRect.Width, scopeRect.Height, 6f);

        // Волна осциллографа: чем ближе дата, тем ровнее и стабильнее синусоида.
        double q = _chronoLocked ? 1.0 : _chronoSignalQuality;
        double noiseAmp = (1.0 - q) * 18.0;
        double waveAmp = 8.0 + q * 22.0;
        float midY = scopeRect.Top + scopeRect.Height / 2f;
        var pts = new PointF[132];
        for (int i = 0; i < pts.Length; i++)
        {
            float t = i / (float)(pts.Length - 1);
            float x = scopeRect.Left + 10 + t * (scopeRect.Width - 20);
            double phase = t * (4.0 + (1.0 - q) * 9.0) * Math.PI - _frameTick * (0.09 + (1.0 - q) * 0.14);
            double harm = Math.Sin(t * 23.0 + _frameTick * 0.37) * noiseAmp
                        + Math.Cos(t * 41.0 - _frameTick * 0.51) * (noiseAmp * 0.55);
            float y = midY - (float)(Math.Sin(phase) * waveAmp + harm);
            pts[i] = new PointF(x, Math.Clamp(y, scopeRect.Top + 6f, scopeRect.Bottom - 6f));
        }
        using (var glowPen = new Pen(Color.FromArgb(75, sigColor), 4.5f))
            g.DrawLines(glowPen, pts);
        using (var wavePen = new Pen(sigColor, 1.8f))
            g.DrawLines(wavePen, pts);

        // Панель исторической загадки или памятной карточки.
        var cardRect = new Rectangle(26, 140, 528, 108);
        using (var cardBg = new SolidBrush(_chronoLocked ? Color.FromArgb(14, 34, 24) : Color.FromArgb(14, 24, 19)))
            g.FillRoundedRectangleSafe(cardBg, cardRect.X, cardRect.Y, cardRect.Width, cardRect.Height, 6f);
        using (var cardBorder = new Pen(_chronoLocked ? Color.FromArgb(74, 222, 128) : Color.FromArgb(46, 108, 74), _chronoLocked ? 2f : 1.2f))
            g.DrawRoundedRectangleSafe(cardBorder, cardRect.X, cardRect.Y, cardRect.Width, cardRect.Height, 6f);

        using var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        if (_chronoTarget is not null)
        {
            if (!_chronoLocked)
            {
                var clueBox = new RectangleF(cardRect.X + 16, cardRect.Y + 10, cardRect.Width - 32, 62);
                using var clueBrush = new SolidBrush(Color.FromArgb(220, 248, 232));
                g.DrawString(_chronoTarget.Clue, fClue, clueBrush, clueBox, centerFmt);

                string howTo = L.T(
                    "Настройте дату события: ДД • ММ • ГГГГ  (▲/▼, колёсико, цифры, Enter)",
                    "Tune event date: DD • MM • YYYY  (▲/▼, wheel, digits, Enter)",
                    "调节事件日期：日 • 月 • 年  （▲/▼、滚轮、数字键、Enter）");
                var hintBox = new RectangleF(cardRect.X + 12, cardRect.Bottom - 28, cardRect.Width - 24, 22);
                using var hintBrush = new SolidBrush(Color.FromArgb(132, 194, 158));
                g.DrawString(howTo, fSmall, hintBrush, hintBox, centerFmt);
            }
            else
            {
                string titleLine = $"{_chronoTarget.Day:D2}.{_chronoTarget.Month:D2}.{_chronoTarget.Year:D4}  —  {_chronoTarget.Title}";
                var titleBox = new RectangleF(cardRect.X + 14, cardRect.Y + 10, cardRect.Width - 28, 30);
                using (var titleBrush = new SolidBrush(Color.FromArgb(110, 250, 168)))
                    g.DrawString(titleLine, fClue, titleBrush, titleBox, centerFmt);

                var factBox = new RectangleF(cardRect.X + 16, cardRect.Y + 42, cardRect.Width - 32, 58);
                using (var factBrush = new SolidBrush(Color.FromArgb(220, 248, 232)))
                    g.DrawString(_chronoTarget.Fact, fFact, factBrush, factBox, centerFmt);
            }
        }

        // Три барабана: День / Месяц / Год.
        string[] labels =
        [
            L.T("ДД", "DD", "日"),
            L.T("ММ", "MM", "月"),
            L.T("ГГГГ", "YYYY", "年")
        ];
        int[] signs = [_chronoDaySign, _chronoMonthSign, _chronoYearSign];
        string yearDisplay = (_chronoFocus == 2 && _chronoTypedBuffer.Length > 0)
            ? _chronoTypedBuffer.PadRight(4, '_')
            : $"{_chronoYear:D4}";
        string[] values = [$"{_chronoDay:D2}", $"{_chronoMonth:D2}", yearDisplay];

        for (int col = 0; col < 3; col++)
        {
            var (up, box, down, minus10, plus10) = GetChronoDrumHitboxes(col);
            bool focused = !_chronoLocked && _chronoFocus == col;

            using (var lblBrush = new SolidBrush(focused ? Color.FromArgb(134, 239, 172) : Color.FromArgb(118, 172, 140)))
                g.DrawString(labels[col], fDrumLabel, lblBrush, new RectangleF(box.X, 248, box.Width, 14), centerFmt);

            void DrawMiniBtn(Rectangle r, string caption)
            {
                if (r.IsEmpty) return;
                bool hov = !_chronoLocked && r.Contains(_chronoMousePos);
                using var bBg = new SolidBrush(hov ? Color.FromArgb(30, 62, 44) : Color.FromArgb(16, 30, 23));
                using var bPen = new Pen(hov ? Color.FromArgb(74, 222, 128) : Color.FromArgb(42, 92, 64), 1f);
                using var bTxt = new SolidBrush(_chronoLocked ? Color.FromArgb(70, 110, 86) : Color.FromArgb(167, 243, 208));
                g.FillRoundedRectangleSafe(bBg, r.X, r.Y, r.Width, r.Height, 4f);
                g.DrawRoundedRectangleSafe(bPen, r.X, r.Y, r.Width, r.Height, 4f);
                g.DrawString(caption, fBadge, bTxt, r, centerFmt);
            }

            DrawMiniBtn(up, "▲");
            DrawMiniBtn(down, "▼");
            DrawMiniBtn(minus10, "-10");
            DrawMiniBtn(plus10, "+10");

            bool drumOk = _chronoAttempts > 0 && signs[col] == 0;
            Color boxBorderColor = drumOk
                ? Color.FromArgb(74, 222, 128)
                : focused
                    ? Color.FromArgb(110, 231, 183)
                    : Color.FromArgb(46, 98, 68);
            using (var boxBg = new SolidBrush(Color.FromArgb(12, 22, 17)))
                g.FillRoundedRectangleSafe(boxBg, box.X, box.Y, box.Width, box.Height, 6f);
            using (var boxPen = new Pen(boxBorderColor, focused || drumOk ? 1.8f : 1f))
                g.DrawRoundedRectangleSafe(boxPen, box.X, box.Y, box.Width, box.Height, 6f);
            using (var valBrush = new SolidBrush(drumOk ? Color.FromArgb(110, 250, 168) : Color.FromArgb(228, 252, 238)))
                g.DrawString(values[col], fDrumVal, valBrush, box, centerFmt);

            if (_chronoAttempts > 0)
            {
                string statusText = signs[col] switch
                {
                    > 0 => L.T("▲ ПОЗЖЕ", "▲ LATER", "▲ 偏晚"),
                    < 0 => L.T("▼ РАНЬШЕ", "▼ EARLIER", "▼ 偏早"),
                    _ => L.T("✓ ЗАХВАТ", "✓ LOCKED", "✓ 锁定")
                };
                Color statusColor = signs[col] switch
                {
                    > 0 => Color.FromArgb(251, 191, 36),
                    < 0 => Color.FromArgb(56, 189, 248),
                    _ => Color.FromArgb(74, 222, 128)
                };
                using var stBrush = new SolidBrush(statusColor);
                g.DrawString(statusText, fBadge, stBrush, new RectangleF(box.X - 10, 362, box.Width + 20, 20), centerFmt);
            }
        }

        // Нижняя кнопка проверки / входа в ретро-консоль.
        var actRect = GetChronoActionButtonRect();
        bool actHover = actRect.Contains(_chronoMousePos);
        bool readyToOpen = _chronoLocked && _chronoLockTicks >= ChronoLockDelayTicks;

        Color btnFill = readyToOpen
            ? (actHover ? Color.FromArgb(34, 138, 82) : Color.FromArgb(22, 108, 62))
            : _chronoLocked
                ? Color.FromArgb(18, 44, 30)
                : (actHover ? Color.FromArgb(28, 72, 48) : Color.FromArgb(18, 48, 32));
        Color btnBorder = readyToOpen ? Color.FromArgb(110, 250, 168) : Color.FromArgb(62, 158, 104);

        using (var bBrush = new SolidBrush(btnFill))
            g.FillRoundedRectangleSafe(bBrush, actRect.X, actRect.Y, actRect.Width, actRect.Height, 7f);

        if (_chronoLocked && !readyToOpen)
        {
            float progress = Math.Clamp(_chronoLockTicks / (float)ChronoLockDelayTicks, 0f, 1f);
            float fillW = Math.Max(4f, (actRect.Width - 4) * progress);
            using var progBrush = new SolidBrush(Color.FromArgb(110, 34, 197, 94));
            g.FillRoundedRectangleSafe(progBrush, actRect.X + 2, actRect.Y + 2, fillW, actRect.Height - 4, 5f);
        }

        using (var bPen = new Pen(btnBorder, 1.6f))
            g.DrawRoundedRectangleSafe(bPen, actRect.X, actRect.Y, actRect.Width, actRect.Height, 7f);

        string btnLabel = !_chronoLocked
            ? L.T("ПРОВЕРИТЬ СИГНАЛ  (Enter)", "CHECK SIGNAL  (Enter)", "校准信号  (Enter)")
            : readyToOpen
                ? L.T("ЗАПОМНИЛ — ОТКРЫТЬ КОНСОЛЬ (Enter)", "REMEMBERED — OPEN CONSOLE (Enter)", "已记住 — 启动复古主机 (Enter)")
                : L.T("ЗАПОМИНАЕМ ДАТУ…", "LOCKING MEMORY…", "正在铭记日期…");

        using (var txtBrush = new SolidBrush(_chronoLocked && !readyToOpen ? Color.FromArgb(180, 236, 200) : Color.White))
            g.DrawString(btnLabel, fBtn, txtBrush, actRect, centerFmt);
    }

    // --- 1. «Ловец • ИМ-26» (винтажная ЖК-игра: лесной волк с корзинкой, куры и яйца) ---
    private void PaintFrameCatcher(Graphics g)
    {
        // Бордово-металлический корпус карманной консоли + серебристая рамка.
        g.Clear(Color.FromArgb(92, 30, 42));
        using var silverFrame = new Pen(Color.FromArgb(205, 210, 218), 3f);
        g.DrawRoundedRectangleSafe(silverFrame, 12, TopBarHeight + 10, ClientSize.Width - 24, ClientSize.Height - TopBarHeight - 20, 14f);

        var lcdRect = new Rectangle(28, TopBarHeight + 36, ClientSize.Width - 56, ClientSize.Height - TopBarHeight - 66);
        using var lcdBg = new LinearGradientBrush(lcdRect, Color.FromArgb(194, 208, 170), Color.FromArgb(174, 190, 150), 90f);
        g.FillRoundedRectangleSafe(lcdBg, lcdRect.X, lcdRect.Y, lcdRect.Width, lcdRect.Height, 8f);
        using var lcdBorder = new Pen(Color.FromArgb(72, 82, 64), 2f);
        g.DrawRoundedRectangleSafe(lcdBorder, lcdRect.X, lcdRect.Y, lcdRect.Width, lcdRect.Height, 8f);

        using var brandFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        string brandTitle = L.T(
            "MAGICTRAY  •  ИМ-26 «ЛОВЕЦ КАДРОВ»",
            "MAGICTRAY  •  IM-26 FRAME CATCHER",
            "MAGICTRAY  •  IM-26 捕帧掌机");
        string gameModeLabel = L.T("ИГРА А", "GAME A", "游戏 A");
        g.DrawString(brandTitle, brandFont, Brushes.Gainsboro, 30, TopBarHeight + 15);
        var modeSize = g.MeasureString(gameModeLabel, brandFont);
        g.DrawString(gameModeLabel, brandFont, Brushes.Khaki, ClientSize.Width - 28 - modeSize.Width, TopBarHeight + 15);

        using var lcdDark = new SolidBrush(Color.FromArgb(28, 38, 26));
        using var lcdLight = new SolidBrush(Color.FromArgb(184, 200, 162));
        using var lcdGhost = new SolidBrush(Color.FromArgb(24, 28, 38, 26));
        using var lcdGhostPen = new Pen(Color.FromArgb(28, 28, 38, 26), 2f);
        using var railPen = new Pen(Color.FromArgb(46, 58, 42), 3.5f);

        // 7-сегментное табло счёта + «призрачные» сегменты 8888.
        DrawSevenSegNumber(g, lcdRect.Right - 108, lcdRect.Top + 10, _score, 4, lcdDark, lcdGhost);
        using var hudFont = new Font("Consolas", 9f, FontStyle.Bold);
        g.DrawString($"HI {_bestScores.GetValueOrDefault(EasterEggGame.FrameCatcher):D3}", hudFont, lcdDark, lcdRect.Left + 14, lcdRect.Top + 12);

        // Иконки оставшихся попыток (3 ЖК-яйца сверху слева).
        for (int i = 0; i < 3; i++)
            DrawLcdEgg(g, lcdRect.Left + 22 + i * 20, lcdRect.Top + 36, 0f, i < _lives ? lcdDark : lcdGhost, false, lcdLight);

        // 4 лотка-насеста (верх-лево, низ-лево, верх-право, низ-право).
        PointF[] starts =
        [
            new(lcdRect.Left + 52, TopBarHeight + 120),
            new(lcdRect.Left + 52, TopBarHeight + 224),
            new(lcdRect.Right - 52, TopBarHeight + 120),
            new(lcdRect.Right - 52, TopBarHeight + 224)
        ];
        PointF[] ends =
        [
            new(212, TopBarHeight + 176),
            new(212, TopBarHeight + 280),
            new(ClientSize.Width - 212, TopBarHeight + 176),
            new(ClientSize.Width - 212, TopBarHeight + 280)
        ];

        // 4 курочки на деревянных насестах по краям экрана.
        DrawLcdChicken(g, lcdRect.Left + 30, TopBarHeight + 114, facingRight: true, lcdDark, lcdLight);
        DrawLcdChicken(g, lcdRect.Left + 30, TopBarHeight + 218, facingRight: true, lcdDark, lcdLight);
        DrawLcdChicken(g, lcdRect.Right - 30, TopBarHeight + 114, facingRight: false, lcdDark, lcdLight);
        DrawLcdChicken(g, lcdRect.Right - 30, TopBarHeight + 218, facingRight: false, lcdDark, lcdLight);

        for (int i = 0; i < 4; i++)
        {
            // Полочка насеста + наклонный лоток.
            bool left = i < 2;
            g.DrawLine(railPen, left ? lcdRect.Left + 10 : lcdRect.Right - 10, starts[i].Y, starts[i].X, starts[i].Y);
            g.DrawLine(railPen, starts[i], ends[i]);

            // 5 «призрачных» ЖК-позиций катящихся яиц на каждом лотке.
            for (int step = 0; step < 5; step++)
            {
                float p = (step + 0.5f) / 5f;
                float gx = starts[i].X + (ends[i].X - starts[i].X) * p;
                float gy = starts[i].Y + (ends[i].Y - starts[i].Y) * p - 7f;
                DrawLcdEgg(g, gx, gy, (left ? 1 : -1) * step * 28f, lcdGhost, false, lcdLight);
            }

            // Призрачная корзинка в конце лотка.
            DrawLcdBasket(g, ends[i].X, ends[i].Y + 4f, lcdGhost, lcdGhostPen);
        }

        // Оригинальный ЖК-силуэт остроухого лесного волка (активная сторона + «призрак» противоположной).
        float cx = ClientSize.Width / 2f;
        float cy = TopBarHeight + 230f;
        bool wolfRight = _catcherPos >= 2;
        DrawLcdWolf(g, cx, cy, facingRight: !wolfRight, lcdGhost, lcdLight);
        DrawLcdWolf(g, cx, cy, facingRight: wolfRight, lcdDark, lcdLight);

        // Активные лапы и плетёная корзинка в выбранной позиции.
        var catchPt = ends[_catcherPos];
        using var armPen = new Pen(Color.FromArgb(28, 38, 26), 5.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        float shoulderX = cx + (wolfRight ? 10f : -10f);
        g.DrawLine(armPen, shoulderX, cy - 10f, catchPt.X + (wolfRight ? -12f : 12f), catchPt.Y + 2f);
        using var basketPen = new Pen(Color.FromArgb(184, 200, 162), 1.3f);
        DrawLcdBasket(g, catchPt.X, catchPt.Y + 4f, lcdDark, basketPen);

        // Катящиеся яйца (с дискретным поворотом, как на настоящем ЖК-сегменте!).
        foreach (var t in _tokens)
        {
            int seg = Math.Clamp((int)(t.Progress * 5f), 0, 4);
            float p = (seg + 0.5f) / 5f;
            float x = starts[t.Lane].X + (ends[t.Lane].X - starts[t.Lane].X) * p;
            float y = starts[t.Lane].Y + (ends[t.Lane].Y - starts[t.Lane].Y) * p - 7f;
            float angle = (t.Lane < 2 ? 1f : -1f) * seg * 28f;
            DrawLcdEgg(g, x, y, angle, lcdDark, t.IsGolden, lcdLight);
        }

        // Классическая ЖК-сценка промаха внизу: разбитая скорлупка и выбегающий цыплёнок!
        float floorY = lcdRect.Bottom - 20f;
        bool missLeftActive = _missFlashTicks > 0 && _lastMissLane is 0 or 1 && (_missFlashTicks / 8) % 2 == 0;
        bool missRightActive = _missFlashTicks > 0 && _lastMissLane is 2 or 3 && (_missFlashTicks / 8) % 2 == 0;
        DrawLcdBrokenEgg(g, 140f, floorY, facingLeft: true, missLeftActive ? lcdDark : lcdGhost, lcdLight);
        DrawLcdBrokenEgg(g, ClientSize.Width - 140f, floorY, facingLeft: false, missRightActive ? lcdDark : lcdGhost, lcdLight);

        using var hintFont = new Font("Segoe UI", 8f);
        g.DrawString(L.T("Q / A / E / D, стрелки или мышь  •  P — пауза", "Q/A/E/D, arrows or mouse  •  P — pause", "Q/A/E/D、方向键或鼠标  •  P 暂停"),
            hintFont, Brushes.Gainsboro, 30, ClientSize.Height - 22);
    }

    private static void DrawLcdChicken(Graphics g, float x, float y, bool facingRight, Brush fill, Brush eyeBg)
    {
        float dir = facingRight ? 1f : -1f;
        // Тельце курочки.
        g.FillEllipse(fill, x - 13, y - 10, 26, 17);
        // Хвостик-веер.
        PointF[] tail = [new(x - dir * 10, y - 4), new(x - dir * 20, y - 15), new(x - dir * 16, y - 2), new(x - dir * 20, y + 2)];
        g.FillPolygon(fill, tail);
        // Голова, гребешок и клюв к лотку.
        float hx = x + dir * 9f, hy = y - 15f;
        g.FillEllipse(fill, hx - 7, hy - 7, 14, 14);
        g.FillEllipse(fill, hx - 4, hy - 11, 5, 5);
        g.FillEllipse(fill, hx, hy - 10, 4, 5);
        PointF[] beak = [new(hx + dir * 6, hy - 2), new(hx + dir * 12, hy + 1), new(hx + dir * 6, hy + 4)];
        g.FillPolygon(fill, beak);
        g.FillEllipse(eyeBg, hx + dir * 2 - 1.5f, hy - 3, 3, 3);
    }

    private static void DrawLcdWolf(Graphics g, float cx, float cy, bool facingRight, Brush fill, Brush eyeBg)
    {
        float d = facingRight ? 1f : -1f;
        // Пушистый волчий хвост сзади.
        PointF[] tail = [new(cx - d * 12, cy + 16), new(cx - d * 34, cy + 8), new(cx - d * 26, cy + 24), new(cx - d * 10, cy + 24)];
        g.FillPolygon(fill, tail);
        // Поджарое туловище и лапы.
        g.FillRoundedRectangleSafe(fill, cx - 15, cy - 20, 30, 46, 9f);
        PointF[] legL = [new(cx - 10, cy + 22), new(cx - 2, cy + 22), new(cx - 12, cy + 54), new(cx - 21, cy + 54)];
        PointF[] legR = [new(cx + 2, cy + 22), new(cx + 10, cy + 22), new(cx + 21, cy + 54), new(cx + 12, cy + 54)];
        g.FillPolygon(fill, legL);
        g.FillPolygon(fill, legR);
        // Голова лесного волка: два острых уха + вытянутая мордочка.
        float hx = cx + d * 4f, hy = cy - 38f;
        g.FillEllipse(fill, hx - 13, hy - 13, 26, 24);
        PointF[] ear1 = [new(hx - d * 8, hy - 9), new(hx - d * 12, hy - 26), new(hx - d * 1, hy - 12)];
        PointF[] ear2 = [new(hx - d * 1, hy - 10), new(hx + d * 4, hy - 25), new(hx + d * 8, hy - 10)];
        g.FillPolygon(fill, ear1);
        g.FillPolygon(fill, ear2);
        PointF[] snout = [new(hx + d * 8, hy - 6), new(hx + d * 25, hy - 1), new(hx + d * 23, hy + 6), new(hx + d * 7, hy + 8)];
        g.FillPolygon(fill, snout);
        // Глаз-вырезка на ЖК.
        g.FillEllipse(eyeBg, hx + d * 5 - 2f, hy - 5, 4.5f, 4.5f);
    }

    private static void DrawLcdBasket(Graphics g, float x, float y, Brush fill, Pen weavePen)
    {
        g.FillPie(fill, x - 20, y - 13, 40, 26, 0, 180);
        g.DrawLine(weavePen, x - 16, y + 3, x + 16, y + 3);
        g.DrawLine(weavePen, x - 11, y + 7, x + 11, y + 7);
        g.DrawLine(weavePen, x - 6, y, x - 4, y + 11);
        g.DrawLine(weavePen, x + 6, y, x + 4, y + 11);
    }

    private static void DrawLcdEgg(Graphics g, float x, float y, float angleDeg, Brush fill, bool isGolden, Brush innerBg)
    {
        var state = g.Save();
        g.TranslateTransform(x, y);
        g.RotateTransform(angleDeg);
        g.FillEllipse(fill, -7f, -9f, 14f, 18f);
        if (isGolden)
            g.FillEllipse(innerBg, -3f, -3f, 6f, 6f);
        g.Restore(state);
    }

    private static void DrawLcdBrokenEgg(Graphics g, float x, float y, bool facingLeft, Brush fill, Brush eyeBg)
    {
        float d = facingLeft ? -1f : 1f;
        // Треснувшая скорлупка.
        PointF[] shell = [new(x - 10, y + 6), new(x - 8, y - 2), new(x - 3, y + 2), new(x, y - 3), new(x + 4, y + 2), new(x + 9, y - 2), new(x + 11, y + 6)];
        g.FillPolygon(fill, shell);
        // Выбегающий цыплёнок рядом со скорлупкой.
        float cx = x + d * 24f;
        g.FillEllipse(fill, cx - 7, y - 4, 14, 10);
        g.FillEllipse(fill, cx + d * 4 - 5, y - 12, 10, 10);
        PointF[] beak = [new(cx + d * 8, y - 8), new(cx + d * 13, y - 6), new(cx + d * 8, y - 4)];
        g.FillPolygon(fill, beak);
        g.FillEllipse(eyeBg, cx + d * 5 - 1.5f, y - 9, 2.5f, 2.5f);
    }

    private static void DrawSevenSegNumber(Graphics g, float x, float y, int value, int digits, Brush on, Brush off)
    {
        byte[] map = [0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F];
        string txt = Math.Clamp(value, 0, 9999).ToString().PadLeft(digits, '0');
        for (int i = 0; i < digits; i++)
        {
            byte m = map[txt[i] - '0'];
            float dx = x + i * 24f;
            g.FillRectangle((m & 0x01) != 0 ? on : off, dx + 3, y, 12, 3);
            g.FillRectangle((m & 0x02) != 0 ? on : off, dx + 15, y + 3, 3, 10);
            g.FillRectangle((m & 0x04) != 0 ? on : off, dx + 15, y + 16, 3, 10);
            g.FillRectangle((m & 0x08) != 0 ? on : off, dx + 3, y + 26, 12, 3);
            g.FillRectangle((m & 0x10) != 0 ? on : off, dx, y + 16, 3, 10);
            g.FillRectangle((m & 0x20) != 0 ? on : off, dx, y + 3, 3, 10);
            g.FillRectangle((m & 0x40) != 0 ? on : off, dx + 3, y + 13, 12, 3);
        }
    }

    // --- 2. «NEON BREAKOUT '84» (синтвейв-горизонт 80-х + полосатое солнце + капсулы) ---
    private void PaintBrickBreaker(Graphics g)
    {
        float horizonY = TopBarHeight + 255f;
        using var bg = new LinearGradientBrush(new Rectangle(0, TopBarHeight, ClientSize.Width, ClientSize.Height - TopBarHeight),
            Color.FromArgb(14, 10, 38), Color.FromArgb(42, 12, 62), 90f);
        g.FillRectangle(bg, 0, TopBarHeight, ClientSize.Width, ClientSize.Height - TopBarHeight);

        // Полосатое неоновое солнце синтвейв 80-х на горизонте.
        float sunR = 64f, sunCx = ClientSize.Width / 2f, sunCy = horizonY - 22f;
        using var sunBrush = new LinearGradientBrush(
            new RectangleF(sunCx - sunR, sunCy - sunR, sunR * 2, sunR * 2),
            Color.FromArgb(150, 255, 210, 70), Color.FromArgb(145, 255, 45, 130), 90f);
        g.FillEllipse(sunBrush, sunCx - sunR, sunCy - sunR, sunR * 2, sunR * 2);
        using var cutBrush = new SolidBrush(Color.FromArgb(26, 11, 48));
        for (int s = 0; s < 5; s++)
            g.FillRectangle(cutBrush, sunCx - sunR - 2, sunCy + 6 + s * 11, sunR * 2 + 4, 2.2f + s * 0.8f);

        // Перспективная неоновая сетка горизонта.
        using var gridPen = new Pen(Color.FromArgb(65, 236, 72, 153), 1f);
        for (int row = 0; row <= 6; row++)
        {
            float gy = horizonY + row * row * 4.4f;
            if (gy <= ClientSize.Height) g.DrawLine(gridPen, 0, gy, ClientSize.Width, gy);
        }
        for (int col = -6; col <= 6; col++)
            g.DrawLine(gridPen, sunCx + col * 24f, horizonY, sunCx + col * 110f, ClientSize.Height);

        // Тонкие CRT-сканлайны.
        using var scanPen = new Pen(Color.FromArgb(24, 0, 0, 0), 1f);
        for (int y = TopBarHeight; y < ClientSize.Height; y += 4)
            g.DrawLine(scanPen, 0, y, ClientSize.Width, y);

        using var hudFont = new Font("Consolas", 10.5f, FontStyle.Bold);
        string wideTag = _widePaddleTicks > 0 ? "  [WIDE]" : "";
        g.DrawString($"NEON '84   SCORE {_score:D4}   BEST {BestScore:D4}   ♥ {_lives}{wideTag}", hudFont, Brushes.Cyan, 20, TopBarHeight + 12);

        foreach (var b in _bricks)
        {
            if (!b.Alive) continue;
            using var glow = new SolidBrush(Color.FromArgb(55, b.Color));
            g.FillRoundedRectangleSafe(glow, b.Rect.X - 2, b.Rect.Y - 2, b.Rect.Width + 4, b.Rect.Height + 4, 4f);
            using var br = new SolidBrush(b.Color);
            g.FillRoundedRectangleSafe(br, b.Rect.X, b.Rect.Y, b.Rect.Width, b.Rect.Height, 3f);
            using var hi = new Pen(Color.FromArgb(165, Color.White), 1.5f);
            g.DrawLine(hi, b.Rect.X + 3, b.Rect.Y + 2, b.Rect.Right - 3, b.Rect.Y + 2);
        }

        // Бонусные капсулы (W = широкая бита, ★ = очки).
        using var capFont = new Font("Consolas", 8f, FontStyle.Bold);
        foreach (var cap in _capsules)
        {
            var col = cap.IsWide ? Color.FromArgb(34, 211, 238) : Color.FromArgb(250, 204, 21);
            using var cb = new SolidBrush(col);
            g.FillRoundedRectangleSafe(cb, cap.X - 13, cap.Y - 7, 26, 14, 7f);
            g.DrawString(cap.IsWide ? "W" : "★", capFont, Brushes.Black, cap.X - 4.5f, cap.Y - 6f);
        }

        // Шлейф плазменного мяча.
        int ti = 0;
        foreach (var pt in _ballTrail)
        {
            ti++;
            int a = ti * 22;
            float r = 2.5f + ti * 0.5f;
            using var tb = new SolidBrush(Color.FromArgb(a, 72, 219, 251));
            g.FillEllipse(tb, pt.X - r, pt.Y - r, r * 2, r * 2);
        }

        // Хромированная бита-капсула с неоновыми боковыми соплами.
        float py = ClientSize.Height - 38f;
        using var padGlow = new SolidBrush(Color.FromArgb(70, 56, 189, 248));
        g.FillRoundedRectangleSafe(padGlow, _paddleX - 4, py - 3, _paddleW + 8, 18, 8f);
        using var padBrush = new LinearGradientBrush(new RectangleF(_paddleX, py, _paddleW, 12),
            Color.FromArgb(230, 240, 252), Color.FromArgb(100, 120, 152), 90f);
        g.FillRoundedRectangleSafe(padBrush, _paddleX, py, _paddleW, 12, 6f);
        using var capEnd = new SolidBrush(Color.FromArgb(244, 63, 94));
        g.FillRoundedRectangleSafe(capEnd, _paddleX, py, 12, 12, 5f);
        g.FillRoundedRectangleSafe(capEnd, _paddleX + _paddleW - 12, py, 12, 12, 5f);
        g.FillRectangle(Brushes.Cyan, _paddleX + 16, py + 4, _paddleW - 32, 3);

        g.FillEllipse(Brushes.White, _ballX - 7f, _ballY - 7f, 14f, 14f);
    }

    // --- 3. «Нефритовый дракон» (алый шёлк, дракон с усами и рожками, фонарики и юаньбао) ---
    private void PaintJadeSnake(Graphics g)
    {
        using var bg = new LinearGradientBrush(new Rectangle(0, TopBarHeight, ClientSize.Width, ClientSize.Height - TopBarHeight),
            Color.FromArgb(76, 14, 20), Color.FromArgb(42, 8, 12), 90f);
        g.FillRectangle(bg, 0, TopBarHeight, ClientSize.Width, ClientSize.Height - TopBarHeight);

        using var goldBrush = new SolidBrush(Color.FromArgb(248, 205, 82));
        using var hudFont = new Font("Consolas", 10.5f, FontStyle.Bold);
        g.DrawString($"翡翠龙 JADE DRAGON   SCORE {_score:D3}   BEST {BestScore:D3}", hudFont, goldBrush, 20, TopBarHeight + 12);

        int cell = 20;
        int offX = (ClientSize.Width - SnakeCols * cell) / 2;
        int offY = TopBarHeight + 50;
        int w = SnakeCols * cell, h = SnakeRows * cell;

        // Традиционная двойная золотая рамка с угловыми орнаментами.
        using var outerGold = new Pen(Color.FromArgb(225, 175, 58), 2.5f);
        using var innerGold = new Pen(Color.FromArgb(115, 225, 175, 58), 1f);
        g.DrawRectangle(outerGold, offX - 5, offY - 5, w + 10, h + 10);
        g.DrawRectangle(innerGold, offX - 1, offY - 1, w + 2, h + 2);
        foreach (var (cx0, cy0) in new[] { (offX - 5, offY - 5), (offX + w - 5, offY - 5), (offX - 5, offY + h - 5), (offX + w - 5, offY + h - 5) })
            g.DrawRectangle(outerGold, cx0, cy0, 10, 10);

        // Добыча: красный бумажный фонарик ИЛИ золотой слиток удачи (юаньбао).
        float lx = offX + _lantern.X * cell + 10;
        float ly = offY + _lantern.Y * cell + 10;
        using var lGlow = new SolidBrush(Color.FromArgb(80, 255, 210, 60));
        g.FillEllipse(lGlow, lx - 14, ly - 14, 28, 28);
        if (_lanternIsIngot)
        {
            // Золотой слиток-лодочка юаньбао (+25).
            g.FillEllipse(goldBrush, lx - 5, ly - 8, 10, 9);
            PointF[] boat = [new(lx - 10, ly - 2), new(lx + 10, ly - 2), new(lx + 7, ly + 7), new(lx - 7, ly + 7)];
            g.FillPolygon(goldBrush, boat);
            using var ingotHi = new Pen(Color.FromArgb(255, 250, 190), 1.5f);
            g.DrawLine(ingotHi, lx - 7, ly, lx + 7, ly);
        }
        else
        {
            using var lRed = new SolidBrush(Color.FromArgb(235, 52, 52));
            g.FillEllipse(lRed, lx - 8, ly - 7, 16, 14);
            g.FillRectangle(goldBrush, lx - 4, ly - 9, 8, 3);
            g.FillRectangle(goldBrush, lx - 4, ly + 6, 8, 3);
            g.DrawLine(outerGold, lx, ly + 9, lx, ly + 13);
        }

        // Нефритовый дракон: голова с рожками и усами, чешуйчатый гребень, сужающийся хвост.
        int idx = 0;
        int total = Math.Max(1, _snake.Count);
        using var whiskerPen = new Pen(Color.FromArgb(248, 215, 95), 1.6f);
        foreach (var seg in _snake)
        {
            float t = (float)idx / total;
            float inset = idx == total - 1 ? 4f : (idx == 0 ? 0.5f : 1.5f);
            var col = Color.FromArgb((int)(38 + t * 24), (int)(220 - t * 80), (int)(130 - t * 35));
            using var sb = new SolidBrush(col);
            var r = new RectangleF(offX + seg.X * cell + inset, offY + seg.Y * cell + inset, cell - inset * 2f, cell - inset * 2f);
            g.FillRoundedRectangleSafe(sb, r.X, r.Y, r.Width, r.Height, idx == 0 ? 7f : 4f);

            if (idx == 0)
            {
                float hx = r.X + r.Width / 2f, hy = r.Y + r.Height / 2f;
                // Рожки и золотые усы дракона, ориентированные по направлению движения.
                float dx = _snakeDir.X, dy = _snakeDir.Y;
                float px = -dy, py = dx;
                g.DrawLine(whiskerPen, hx - dx * 5 + px * 5, hy - dy * 5 + py * 5, hx - dx * 11 + px * 9, hy - dy * 11 + py * 9);
                g.DrawLine(whiskerPen, hx - dx * 5 - px * 5, hy - dy * 5 - py * 5, hx - dx * 11 - px * 9, hy - dy * 11 - py * 9);
                g.DrawLine(whiskerPen, hx + dx * 6 + px * 4, hy + dy * 6 + py * 4, hx + dx * 12 + px * 9, hy + dy * 12 + py * 9);
                g.DrawLine(whiskerPen, hx + dx * 6 - px * 4, hy + dy * 6 - py * 4, hx + dx * 12 - px * 9, hy + dy * 12 - py * 9);
                g.FillEllipse(goldBrush, hx + dx * 2 + px * 4 - 2f, hy + dy * 2 + py * 4 - 2f, 4f, 4f);
                g.FillEllipse(goldBrush, hx + dx * 2 - px * 4 - 2f, hy + dy * 2 - py * 4 - 2f, 4f, 4f);
            }
            else if (idx % 2 == 1)
            {
                g.FillEllipse(goldBrush, r.X + r.Width / 2f - 2f, r.Y + r.Height / 2f - 2f, 4f, 4f);
            }
            idx++;
        }
    }

    // --- 4. «ТЕТРА-БЛОК '89» (культовый ЖК-стиль карманного «Brick Game 9999-in-1») ---
    private void PaintTetraBlock(Graphics g)
    {
        // Тёмно-графитовый пластиковый корпус портативной приставки 90-х.
        g.Clear(Color.FromArgb(44, 48, 56));
        using var bezelPen = new Pen(Color.FromArgb(232, 188, 52), 2.5f);
        g.DrawRoundedRectangleSafe(bezelPen, 16, TopBarHeight + 10, ClientSize.Width - 32, ClientSize.Height - TopBarHeight - 20, 12f);

        using var logoFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        g.DrawString("BRICK-89  •  9999-IN-1  SUPER", logoFont, Brushes.Gold, 30, TopBarHeight + 14);

        // Оливково-зелёный ЖК-экран.
        var lcd = new Rectangle(34, TopBarHeight + 34, ClientSize.Width - 68, ClientSize.Height - TopBarHeight - 54);
        using var lcdBg = new LinearGradientBrush(lcd, Color.FromArgb(182, 198, 160), Color.FromArgb(164, 182, 142), 90f);
        g.FillRoundedRectangleSafe(lcdBg, lcd.X, lcd.Y, lcd.Width, lcd.Height, 6f);
        using var lcdFrame = new Pen(Color.FromArgb(62, 74, 56), 2f);
        g.DrawRoundedRectangleSafe(lcdFrame, lcd.X, lcd.Y, lcd.Width, lcd.Height, 6f);

        int cell = 18;
        int boardX = lcd.X + 26;
        int boardY = lcd.Y + 14;
        int boardW = TetCols * cell;
        int boardH = TetRows * cell;

        var lcdOn = Color.FromArgb(28, 38, 24);
        var lcdGhost = Color.FromArgb(30, 28, 38, 24);
        using var onBrush = new SolidBrush(lcdOn);
        using var ghostBrush = new SolidBrush(lcdGhost);
        using var boardBorder = new Pen(lcdOn, 2f);
        g.DrawRectangle(boardBorder, boardX - 3, boardY - 3, boardW + 6, boardH + 6);

        // Вся сетка 10x18: фирменные «двойные» ЖК-квадраты (вкл / призрак).
        for (int r = 0; r < TetRows; r++)
            for (int c = 0; c < TetCols; c++)
                DrawBrickGameCell(g, boardX + c * cell, boardY + r * cell, cell, _tetGrid[r, c] != 0 ? lcdOn : lcdGhost);

        // Тень приземления (пунктирный контур).
        int ghostY = _pieceY;
        while (CanPlaceTet(_curPiece, _pieceX, ghostY + 1)) ghostY++;
        using var dropPen = new Pen(Color.FromArgb(120, 28, 38, 24), 1.5f) { DashStyle = DashStyle.Dot };
        for (int r = 0; r < _curPiece.GetLength(0); r++)
            for (int c = 0; c < _curPiece.GetLength(1); c++)
                if (_curPiece[r, c] != 0)
                    g.DrawRectangle(dropPen, boardX + (_pieceX + c) * cell + 2, boardY + (ghostY + r) * cell + 2, cell - 4, cell - 4);

        // Активная фигура.
        for (int r = 0; r < _curPiece.GetLength(0); r++)
            for (int c = 0; c < _curPiece.GetLength(1); c++)
                if (_curPiece[r, c] != 0)
                    DrawBrickGameCell(g, boardX + (_pieceX + c) * cell, boardY + (_pieceY + r) * cell, cell, lcdOn);

        // Правая ЖК-панель: 7-сегментный SCORE, HI-SCORE, NEXT-сетка 4x4, LINES / SPEED.
        int sideX = boardX + boardW + 30;
        using var fHdr = new Font("Consolas", 9.5f, FontStyle.Bold);
        using var fSub = new Font("Segoe UI", 8f, FontStyle.Bold);

        g.DrawString("SCORE", fHdr, onBrush, sideX, boardY);
        DrawSevenSegNumber(g, sideX, boardY + 18, _score, 4, onBrush, ghostBrush);

        g.DrawString("HI-SCORE", fHdr, onBrush, sideX, boardY + 58);
        DrawSevenSegNumber(g, sideX, boardY + 76, BestScore, 4, onBrush, ghostBrush);

        g.DrawString("NEXT", fHdr, onBrush, sideX, boardY + 118);
        var nextShape = TetShapes[_nextPieceIdx];
        int nr = nextShape.GetLength(0), nc = nextShape.GetLength(1);
        for (int r = 0; r < 3; r++)
            for (int c = 0; c < 4; c++)
            {
                bool lit = r < nr && c < nc && nextShape[r, c] != 0;
                DrawBrickGameCell(g, sideX + c * 16, boardY + 138 + r * 16, 16, lit ? lcdOn : lcdGhost);
            }

        g.DrawString($"LINES: {_tetLines:D3}   SPD: {1 + _tetLines / 4}", fHdr, onBrush, sideX, boardY + 200);
        g.DrawString(L.T("← → сдвиг  •  ↑ поворот\n↓ быстрее  •  Space сброс", "← → move  •  ↑ rotate\n↓ faster  •  Space drop", "← → 移动  •  ↑ 旋转\n↓ 加速  •  空格 速降"),
            fSub, onBrush, sideX, boardY + 232);
    }

    private static void DrawBrickGameCell(Graphics g, int x, int y, int size, Color c)
    {
        using var pen = new Pen(c, 1.5f);
        using var br = new SolidBrush(c);
        g.DrawRectangle(pen, x + 2, y + 2, size - 4, size - 4);
        g.FillRectangle(br, x + 5, y + 5, size - 9, size - 9);
    }

    // --- 5. «КОСМО-ЩИТ '81» (8-битные пиксельные пришельцы, НЛО-босс и планета Сатурн) ---
    private static readonly string[][] AlienSpritesA =
    [
        // Ряд 0: космо-кальмар (кадр A)
        ["...##...", "..####..", ".######.", "##.##.##", "########", "..#..#..", ".#.##.#."],
        // Ряд 1-2: звёздный краб (кадр A)
        [".#.....#", "..#...#.", ".#######", "##.###.#", "########", ".#.#.#.#", "#......."],
        // Ряд 3: медуза-охотник (кадр A)
        ["..####..", ".######.", "##.##.##", "########", ".##..##.", "#..##..#", ".#....#."]
    ];
    private static readonly string[][] AlienSpritesB =
    [
        // Ряд 0: космо-кальмар (кадр B)
        ["...##...", "..####..", ".######.", "##.##.##", "########", ".#....#.", "#..##..#"],
        // Ряд 1-2: звёздный краб (кадр B)
        [".#.....#", "#.#...#.", "########", "##.###.#", ".#######", "..#...#.", ".#.....#"],
        // Ряд 3: медуза-охотник (кадр B)
        ["..####..", ".######.", "##.##.##", "########", "..####..", ".#....#.", "#......#"]
    ];

    private void PaintSpaceShield(Graphics g)
    {
        g.Clear(Color.FromArgb(7, 9, 20));
        for (int i = 0; i < _stars.Length; i++)
        {
            int bright = 90 + ((_frameTick * 3 + i * 37) % 165);
            using var sb = new SolidBrush(i % 5 == 0 ? Color.FromArgb(bright, 255, 220, 150) : Color.FromArgb(bright, 190, 220, 255));
            g.FillRectangle(sb, _stars[i].X, _stars[i].Y, 2, 2);
        }

        // Далёкая планета Сатурн с кольцом на фоне.
        using var saturnBody = new SolidBrush(Color.FromArgb(55, 245, 190, 110));
        using var saturnRing = new Pen(Color.FromArgb(75, 210, 180, 130), 2.5f);
        g.FillEllipse(saturnBody, ClientSize.Width - 110, TopBarHeight + 48, 34, 34);
        g.DrawArc(saturnRing, ClientSize.Width - 126, TopBarHeight + 58, 66, 14, -20, 220);

        using var hudFont = new Font("Consolas", 10.5f, FontStyle.Bold);
        g.DrawString($"WAVE {_wave}   SCORE {_score:D4}   BEST {BestScore:D4}   ♥ {_lives}", hudFont, Brushes.LimeGreen, 18, TopBarHeight + 10);

        // Бонусная летающая тарелка-НЛО.
        if (_ufoActive)
        {
            float uy = TopBarHeight + 36f;
            using var ufoGlow = new SolidBrush(Color.FromArgb(65, 236, 72, 153));
            g.FillEllipse(ufoGlow, _ufoX - 24, uy - 10, 48, 20);
            using var ufoDome = new SolidBrush(Color.FromArgb(244, 114, 182));
            using var ufoHull = new SolidBrush(Color.FromArgb(225, 29, 72));
            g.FillEllipse(ufoDome, _ufoX - 10, uy - 9, 20, 12);
            g.FillEllipse(ufoHull, _ufoX - 19, uy - 3, 38, 10);
            for (int k = -1; k <= 1; k++)
                g.FillEllipse(Brushes.Yellow, _ufoX + k * 9 - 2, uy, 4, 4);
        }

        // Арочные защитные бункеры.
        foreach (var (rect, hp) in _bunkers)
        {
            if (hp <= 0) continue;
            using var bb = new SolidBrush(Color.FromArgb(70 + hp * 45, 56, 220, 160));
            g.FillRoundedRectangleSafe(bb, rect.X, rect.Y, rect.Width, rect.Height, 5f);
            using var arch = new SolidBrush(Color.FromArgb(7, 9, 20));
            g.FillEllipse(arch, rect.X + rect.Width / 2f - 10f, rect.Y + rect.Height - 9f, 20f, 16f);
        }

        // 3 вида оригинальных 8-битных пиксельных пришельцев (2 кадра анимации).
        bool altFrame = (_frameTick / 18) % 2 == 0;
        Color[] rowCols = [Color.FromArgb(255, 107, 129), Color.FromArgb(255, 179, 45), Color.FromArgb(110, 238, 158), Color.FromArgb(100, 185, 255)];
        foreach (var inv in _invaders)
        {
            if (!inv.Alive) continue;
            int species = inv.Row == 0 ? 0 : (inv.Row <= 2 ? 1 : 2);
            string[] sprite = (altFrame ? AlienSpritesA : AlienSpritesB)[species];
            using var ib = new SolidBrush(rowCols[inv.Row % rowCols.Length]);
            DrawPixelSprite(g, sprite, inv.X, inv.Y, 3f, ib);
        }

        // Лазерный истребитель игрока + мерцающее пламя двигателя.
        float sy = ClientSize.Height - 34f;
        using var shipBrush = new SolidBrush(Color.FromArgb(76, 209, 255));
        PointF[] hull =
        [
            new(_shipX, sy - 15),
            new(_shipX + 5, sy - 5),
            new(_shipX + 18, sy + 7),
            new(_shipX + 6, sy + 5),
            new(_shipX - 6, sy + 5),
            new(_shipX - 18, sy + 7),
            new(_shipX - 5, sy - 5)
        ];
        g.FillPolygon(shipBrush, hull);
        g.FillRectangle(Brushes.White, _shipX - 2, sy - 8, 4, 7);
        float flameH = 5f + (_frameTick % 4) * 1.5f;
        g.FillPolygon(Brushes.Orange, [new PointF(_shipX - 4, sy + 5), new PointF(_shipX + 4, sy + 5), new PointF(_shipX, sy + 5 + flameH)]);

        // Лазеры.
        foreach (var b in _playerBullets) g.FillRectangle(Brushes.Yellow, b.X - 1.5f, b.Y - 6, 3, 12);
        foreach (var eb in _enemyBullets) g.FillRectangle(Brushes.OrangeRed, eb.X - 2f, eb.Y - 5, 4, 10);
    }

    private static void DrawPixelSprite(Graphics g, string[] rows, float cx, float cy, float px, Brush brush)
    {
        int h = rows.Length;
        int w = rows[0].Length;
        float startX = cx - (w * px) / 2f;
        float startY = cy - (h * px) / 2f;
        for (int r = 0; r < h; r++)
            for (int c = 0; c < w; c++)
                if (rows[r][c] == '#')
                    g.FillRectangle(brush, startX + c * px, startY + r * px, px - 0.3f, px - 0.3f);
    }
}

internal static class GraphicsHelperExtensions
{
    internal static void FillRoundedRectangleSafe(this Graphics g, Brush brush, float x, float y, float w, float h, float r)
    {
        using var path = CreateRoundedPath(x, y, w, h, r);
        g.FillPath(brush, path);
    }

    internal static void DrawRoundedRectangleSafe(this Graphics g, Pen pen, float x, float y, float w, float h, float r)
    {
        using var path = CreateRoundedPath(x, y, w, h, r);
        g.DrawPath(pen, path);
    }

    private static GraphicsPath CreateRoundedPath(float x, float y, float w, float h, float r)
    {
        float d = Math.Min(r * 2f, Math.Min(w, h));
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + w - d, y, d, d, 270, 90);
        path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        path.AddArc(x, y + h - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
