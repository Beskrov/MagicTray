using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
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
        SetStyle(ControlStyles.StandardDoubleClick, false);
        ApplyDpiScale();
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    private float GetDpiScale()
        => ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

    internal void RefreshDpiScale()
    {
        ApplyDpiScale();
        Invalidate();
    }

    private void ApplyDpiScale()
    {
        float s = GetDpiScale();
        Size = new Size(Math.Max(16, (int)Math.Round(21f * s)), Math.Max(26, (int)Math.Round(34f * s)));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiScale();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RefreshDpiScale();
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
        float s = GetDpiScale();

        // Плашка корпуса тумблера.
        float ins = Math.Max(1f, 1f * s);
        var plate = new RectangleF(ins, ins, Math.Max(2f, Width - ins * 2f - 1f), Math.Max(2f, Height - ins * 2f - 1f));
        float penW = Math.Max(1f, 1f * s);
        using var plateBrush = new LinearGradientBrush(
            plate,
            dark ? Color.FromArgb(56, 62, 74) : Color.FromArgb(228, 232, 238),
            dark ? Color.FromArgb(36, 40, 48) : Color.FromArgb(196, 202, 212),
            90f);
        using var platePen = new Pen(_hovered
            ? (dark ? Color.FromArgb(115, 175, 245) : Color.FromArgb(65, 130, 210))
            : (dark ? Color.FromArgb(84, 92, 108) : Color.FromArgb(158, 166, 178)), penW);
        g.FillRoundedRectangleSafe(plateBrush, plate.X, plate.Y, plate.Width, plate.Height, 4f * s);
        g.DrawRoundedRectangleSafe(platePen, plate.X, plate.Y, plate.Width, plate.Height, 4f * s);

        // Крошечный LED-индикатор сверху.
        float ledSz = 5f * s;
        var ledRect = new RectangleF((Width - ledSz) * 0.5f, 4f * s, ledSz, ledSz);
        if (_isUp)
        {
            float pad = 2f * s;
            using var glow = new SolidBrush(Color.FromArgb(90, 52, 211, 153));
            g.FillEllipse(glow, ledRect.X - pad, ledRect.Y - pad, ledRect.Width + pad * 2f, ledRect.Height + pad * 2f);
            using var ledOn = new SolidBrush(Color.FromArgb(52, 211, 153));
            g.FillEllipse(ledOn, ledRect);
        }
        else
        {
            using var ledOff = new SolidBrush(dark ? Color.FromArgb(72, 40, 44) : Color.FromArgb(150, 120, 124));
            g.FillEllipse(ledOff, ledRect);
        }

        // Прорезь хода рычажка.
        float slotW = 6f * s;
        float slotH = 17f * s;
        var slot = new RectangleF((Width - slotW) * 0.5f, 12f * s, slotW, slotH);
        using var slotBrush = new SolidBrush(dark ? Color.FromArgb(18, 20, 24) : Color.FromArgb(115, 122, 132));
        g.FillRoundedRectangleSafe(slotBrush, slot.X, slot.Y, slot.Width, slot.Height, 2.5f * s);

        // Металлическая рукоятка тумблера (вверх или вниз).
        float knobW = 10f * s;
        float knobH = 8f * s;
        float knobY = (_isUp ? 12f : 21f) * s;
        var knob = new RectangleF((Width - knobW) * 0.5f, knobY, knobW, knobH);
        using var knobBrush = new LinearGradientBrush(
            knob,
            Color.FromArgb(242, 246, 250),
            Color.FromArgb(148, 158, 172),
            90f);
        using var knobPen = new Pen(Color.FromArgb(88, 96, 110), penW);
        g.FillRoundedRectangleSafe(knobBrush, knob.X, knob.Y, knob.Width, knob.Height, 3f * s);
        g.DrawRoundedRectangleSafe(knobPen, knob.X, knob.Y, knob.Width, knob.Height, 3f * s);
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
        ApplyDpiScale();
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    private float GetDpiScale()
        => ThemePalette.DpiScaleOverrideForTest ?? Math.Max(1f, (DeviceDpi > 0 ? DeviceDpi : 96f) / 96f);

    internal void RefreshDpiScale()
    {
        ApplyDpiScale();
        Invalidate();
    }

    private void ApplyDpiScale()
    {
        float s = GetDpiScale();
        Size = new Size(Math.Max(28, (int)Math.Round(36f * s)), Math.Max(26, (int)Math.Round(34f * s)));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiScale();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RefreshDpiScale();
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
        float s = GetDpiScale();

        float ins = Math.Max(1f, 1f * s);
        float penW = Math.Max(1f, 1f * s);
        var plate = new RectangleF(ins, ins, Math.Max(2f, Width - ins * 2f - 1f), Math.Max(2f, Height - ins * 2f - 1f));
        using var plateBrush = new LinearGradientBrush(
            plate,
            dark ? Color.FromArgb(56, 62, 74) : Color.FromArgb(228, 232, 238),
            dark ? Color.FromArgb(36, 40, 48) : Color.FromArgb(196, 202, 212),
            90f);
        using var platePen = new Pen(_hovered
            ? (dark ? Color.FromArgb(245, 158, 11) : Color.FromArgb(215, 110, 20))
            : (dark ? Color.FromArgb(84, 92, 108) : Color.FromArgb(158, 166, 178)), penW);
        g.FillRoundedRectangleSafe(plateBrush, plate.X, plate.Y, plate.Width, plate.Height, 4f * s);
        g.DrawRoundedRectangleSafe(platePen, plate.X, plate.Y, plate.Width, plate.Height, 4f * s);

        // Три миниатюрных светодиода прогресса этапов (I, II, III) сверху.
        float ledSz = 4.5f * s;
        float ledGlowPad = 1.5f * s;
        float[] ledXs = [7f * s, 15.75f * s, 24.5f * s];
        for (int i = 0; i < 3; i++)
        {
            var led = new RectangleF(ledXs[i], 4.5f * s, ledSz, ledSz);
            if (_stage == -1)
            {
                using var errGlow = new SolidBrush(Color.FromArgb(85, 239, 68, 68));
                g.FillEllipse(errGlow, led.X - ledGlowPad, led.Y - ledGlowPad, led.Width + ledGlowPad * 2f, led.Height + ledGlowPad * 2f);
                using var err = new SolidBrush(Color.FromArgb(239, 68, 68));
                g.FillEllipse(err, led);
            }
            else if (_stage >= 3)
            {
                using var okGlow = new SolidBrush(Color.FromArgb(100, 52, 211, 153));
                g.FillEllipse(okGlow, led.X - ledGlowPad, led.Y - ledGlowPad, led.Width + ledGlowPad * 2f, led.Height + ledGlowPad * 2f);
                using var ok = new SolidBrush(Color.FromArgb(52, 211, 153));
                g.FillEllipse(ok, led);
            }
            else if (i < _stage)
            {
                using var ambGlow = new SolidBrush(Color.FromArgb(95, 245, 158, 11));
                g.FillEllipse(ambGlow, led.X - ledGlowPad, led.Y - ledGlowPad, led.Width + ledGlowPad * 2f, led.Height + ledGlowPad * 2f);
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
        float btnSize = (_pressed ? 12.5f : 14.5f) * s;
        var cap = new RectangleF((Width - btnSize) * 0.5f, (13.5f + (_pressed ? 1f : 0f)) * s, btnSize, btnSize);
        using var capBrush = new LinearGradientBrush(
            cap,
            Color.FromArgb(235, 76, 66),
            Color.FromArgb(165, 28, 28),
            90f);
        using var capPen = new Pen(Color.FromArgb(95, 22, 22), penW);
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
    private const int Pbkdf2Iterations = 50_000;
    private static readonly byte[] UnifiedSalt = Encoding.UTF8.GetBytes("MagicTray.AUX8.Unified.v5");

    internal sealed record ScienceMilestone(
        AppLanguage Language,
        int Day,
        int Month,
        int Year,
        string Quote,
        string Title,
        string Fact);

    internal sealed record DeclassifiedArchive(
        AppLanguage Language,
        EasterEggGame Game,
        int Century,
        string Quote,
        string Title,
        string Fact);

    // Единый PBKDF2-SHA256 замок на всю тройку байтов: даты не хранятся в открытом виде
    // и не могут проверяться по одному этапу.
    private static readonly Dictionary<string, DeclassifiedArchive> UnifiedCodeDigests = new(StringComparer.Ordinal)
    {
        ["142ed9c7ec8d78d179f42bd0451778971866f15b307a302e41ef1c4b10ed07e2"] = new(
            AppLanguage.Russian,
            EasterEggGame.FrameCatcher,
            1900,
            "«Поехали!»",
            "Первый полёт человека в космос",
            "Юрий Гагарин на корабле «Восток-1» стартовал с Байконура (45°55′N 63°20′E), совершил первый орбитальный виток (108 мин) и открыл дорогу человечеству в космос."),
        ["09ee7349b8a9a472cca228448fd880f6466078c5589a2de6b34a426fae585d33"] = new(
            AppLanguage.English,
            EasterEggGame.BrickBreaker,
            1900,
            "\"The Eagle has landed.\"",
            "Apollo 11 Moon Landing",
            "Neil Armstrong and Buzz Aldrin touched down at Tranquility Base (0°40′N 23°28′E, 384 400 km from Earth), taking humanity's first steps on the Moon."),
        ["448aa0969a522c2a28155efbc963d11420412e7b2075a6f521b8f225d49b55ad"] = new(
            AppLanguage.Chinese,
            EasterEggGame.JadeSnake,
            2000,
            "「感觉良好」",
            "神舟五号首次载人航天",
            "杨利伟搭乘神舟五号从酒泉（40°57′N 100°17′E）升空，绕地 14 圈平安着陆，开启中国载人航天新纪元。")
    };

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

    internal static string ComputeUnifiedDigest(int s1, int s2, int s3)
    {
        byte[] password = Encoding.UTF8.GetBytes($"MT-AUX8:V5:{s1 & 0xFF:X2}:{s2 & 0xFF:X2}:{s3 & 0xFF:X2}");
        byte[] derived = Rfc2898DeriveBytes.Pbkdf2(password, UnifiedSalt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        return Convert.ToHexString(derived).ToLowerInvariant();
    }

    internal static (EasterEggGame Game, ScienceMilestone Milestone)? MatchUnifiedCode(int s1, int s2, int s3)
    {
        if (s1 is < 0 or > 255 || s2 is < 0 or > 255 || s3 is < 0 or > 255)
            return null;

        if (!UnifiedCodeDigests.TryGetValue(ComputeUnifiedDigest(s1, s2, s3), out var archive))
            return null;

        var milestone = new ScienceMilestone(
            archive.Language,
            s1,
            s2,
            archive.Century + s3,
            archive.Quote,
            archive.Title,
            archive.Fact);
        return (archive.Game, milestone);
    }

    internal static IReadOnlyList<DeclassifiedArchive> GetArchives() => [.. UnifiedCodeDigests.Values];

    internal static string ComputePuzzleEditionId(IEnumerable<string> tokens)
    {
        string combined = string.Join('|', tokens.OrderBy(static s => s, StringComparer.Ordinal));
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes("MT-AUX8-EDITION:" + combined));
        return Convert.ToHexString(hash).ToLowerInvariant()[..16];
    }

    internal static string CurrentPuzzleEditionId => ComputePuzzleEditionId(
        UnifiedCodeDigests.Keys.Prepend("AUX8-SCATTERED-V5"));

    internal static bool IsUnlockedForCurrentPuzzle()
    {
        string? saved = AppSettingsStore.GetString(UnlockTokenValueName);
        return string.Equals(saved, CurrentPuzzleEditionId, StringComparison.Ordinal);
    }

    internal static void MarkUnlockedForCurrentPuzzle()
        => AppSettingsStore.SetString(UnlockTokenValueName, CurrentPuzzleEditionId);

    internal static void ClearUnlock()
        => AppSettingsStore.DeleteValue(UnlockTokenValueName);

    internal static string GetLockedSwitchHint() => "AUX-8";

    internal static string GetScatteredClue(int index) => index switch
    {
        0 => L.T(
            "AUX-8  [I/III]  •  45°55′N",
            "AUX-8  [I/III]  •  0°40′N",
            "AUX-8  [I/III]  •  40°57′N"),
        1 => L.T(
            "AUX-8  [II/III]  •  63°20′E",
            "AUX-8  [II/III]  •  23°28′E",
            "AUX-8  [II/III]  •  100°17′E"),
        _ => L.T(
            "AUX-8  [III/III]  •  1 виток",
            "AUX-8  [III/III]  •  384 400 km",
            "AUX-8  [III/III]  •  14 圈")
    };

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

    private static string GetGameShortName(EasterEggGame game) => game switch
    {
        EasterEggGame.FrameCatcher => L.T("ИМ-26 Ловец", "IM-26 Catcher", "IM-26 捕手"),
        EasterEggGame.BrickBreaker => L.T("Арканоид '84", "Breakout '84", "打砖块 '84"),
        EasterEggGame.JadeSnake => L.T("Змейка", "Jade Snake", "翡翠蛇"),
        EasterEggGame.TetraBlock => L.T("Тетра-Блок '89", "Tetra-Block '89", "俄罗斯方块 '89"),
        _ => L.T("Космо-Щит '81", "Space Shield '81", "太空护盾 '81")
    };

    private const int TopBarHeight = 36;
    private const int LogicalWidth = 580;
    private const int LogicalHeight = 456;
    private const int LogicalPlayHeight = LogicalHeight - TopBarHeight;

    private EasterEggGame _game;
    private readonly EasterEggGame[] _orderedGames;
    private readonly Dictionary<EasterEggGame, int> _bestScores = new();
    private readonly bool _persistBestScores;
    private readonly FlowLayoutPanel _topBar;
    private readonly List<Button> _tabButtons = [];
    private readonly Button _soundButton;
    private readonly ToolTip _uiToolTip;
    private readonly RetroSoundEngine _soundEngine = new();
    private Font? _barFont;
    private bool _soundEnabled;
    private int _initialBestBeforeRun;
    private bool _newBestCelebrated;
    private int _newBestBannerTicks;

    // Финальное ЭЛТ-досье науки и космоса (рисуется строго в GraphicsUnit.Pixel).
    private bool _dossierActive;
    private ScienceMilestone? _dossierMilestone;
    private Point _dossierMousePos = new(-1, -1);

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
    private readonly List<Point> _prevSnake = [];
    private Point _snakeDir = new(1, 0);
    private readonly Queue<Point> _snakeInputQueue = new();
    private Point _lantern;
    private bool _lanternIsIngot;
    private int _eatenCount;
    private int _snakeStepEvery = 8;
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

    private EasterEggForm(
        EasterEggGame initialGame,
        ScienceMilestone? declassifiedMilestone = null,
        float? dpiScaleOverride = null,
        Size? workingAreaOverride = null,
        bool persistBestScores = true)
    {
        var lang = L.OverrideForTests ?? L.Detect(System.Globalization.CultureInfo.CurrentUICulture);
        _orderedGames = GetOrderedGames(lang);
        _game = initialGame;
        _persistBestScores = persistBestScores;
        if (_persistBestScores)
        {
            try
            {
                foreach (var kv in HardwareSettings.AuxBestScores)
                {
                    if (kv.Value > 0)
                        _bestScores[kv.Key] = kv.Value;
                }
            }
            catch { }
        }

        DoubleBuffered = true;
        KeyPreview = true;
        SetStyle(ControlStyles.StandardDoubleClick, false);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        TopMost = true;
        AutoScaleMode = AutoScaleMode.None;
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
                AutoSize = false,
                Padding = Padding.Empty,
                TextAlign = ContentAlignment.MiddleCenter,
                UseCompatibleTextRendering = false,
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
            AutoSize = false,
            Padding = Padding.Empty,
            TextAlign = ContentAlignment.MiddleCenter,
            UseCompatibleTextRendering = false,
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
        _soundButton.Click += (_, _) => ToggleSound();
        _uiToolTip = new ToolTip();
        _uiToolTip.SetToolTip(_soundButton, L.T("Звук вкл/выкл (M)", "Toggle sound (M)", "开关音效 (M)"));
        _topBar.Controls.Add(_soundButton);
        Controls.Add(_topBar);

        ApplyResponsiveLayout(dpiScaleOverride ?? (DeviceDpi / 96f), workingAreaOverride);

        for (int i = 0; i < _stars.Length; i++)
            _stars[i] = new PointF(_rng.Next(LogicalWidth), TopBarHeight + _rng.Next(LogicalPlayHeight));

        ThemePalette.ApplyTitleBar(Handle, dark: true);

        if (declassifiedMilestone is not null)
        {
            _dossierActive = true;
            _dossierMilestone = declassifiedMilestone;
            _topBar.Visible = false;
            Text = L.T(
                "AUX-8 — Досье рассекречено",
                "AUX-8 — Archive Declassified",
                "AUX-8 — 档案已解密");
            SpawnSparks(290f, 110f, Color.FromArgb(74, 222, 128), 22);
            SpawnSparks(290f, 250f, Color.FromArgb(250, 204, 21), 14);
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
            CommitScoreAndCheckBest();
            _timer.Stop();
            _timer.Dispose();
            _soundEngine.Dispose();
            _uiToolTip.Dispose();
            _barFont?.Dispose();
            _barFont = null;
            ProcessEfficiency.TrimWorkingSet();
        };
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyResponsiveLayout(e.DeviceDpiNew / 96f);
        Invalidate();
    }

    private void ApplyResponsiveLayout(float rawDpiScale, Size? workingAreaOverride = null)
    {
        float dpiScale = Math.Clamp(rawDpiScale, 1.0f, 2.25f);
        Size wa = workingAreaOverride ?? Screen.FromPoint(Cursor.Position).WorkingArea.Size;
        int maxClientW = Math.Max(LogicalWidth, (int)(wa.Width * 0.90f) - 24);
        int maxClientH = Math.Max(LogicalHeight, (int)(wa.Height * 0.90f) - 56);

        int padX = Math.Max(6, (int)Math.Round(7 * dpiScale));
        int padY = Math.Max(4, (int)Math.Round(5 * dpiScale));
        int gap = Math.Max(4, (int)Math.Round(5 * dpiScale));
        int soundGap = Math.Max(2, gap / 2);
        int barPadX = Math.Max(6, (int)Math.Round(6 * dpiScale));
        int barPadY = Math.Max(4, (int)Math.Round(4 * dpiScale));

        Font? chosenFont = null;
        var chosenTabWidths = new int[_tabButtons.Count];
        int chosenSoundW = 0;
        int chosenBtnH = 0;
        int chosenBarH = 0;
        int chosenBarW = 0;

        float fontPx = Math.Max(11f, 11.5f * dpiScale);
        while (true)
        {
            var candidateFont = new Font("Segoe UI", fontPx, FontStyle.Regular, GraphicsUnit.Pixel);
            int maxTextH = 0;
            int totalButtonsW = 0;

            for (int i = 0; i < _tabButtons.Count; i++)
            {
                var sz = TextRenderer.MeasureText(
                    _tabButtons[i].Text,
                    candidateFont,
                    Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                maxTextH = Math.Max(maxTextH, sz.Height);
                int w = sz.Width + padX * 2 + 4;
                chosenTabWidths[i] = w;
                totalButtonsW += w + gap;
            }

            var muteSz = TextRenderer.MeasureText("🔇", candidateFont, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            var unmuteSz = TextRenderer.MeasureText("🔊", candidateFont, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
            int soundTextW = Math.Max(muteSz.Width, unmuteSz.Width);
            maxTextH = Math.Max(maxTextH, Math.Max(muteSz.Height, unmuteSz.Height));

            chosenBtnH = Math.Max((int)Math.Round(26 * dpiScale), maxTextH + padY * 2 + 2);
            chosenSoundW = Math.Max((int)Math.Round(34 * dpiScale), soundTextW + padX * 2 + 6);
            chosenBarH = chosenBtnH + barPadY * 2;
            chosenBarW = barPadX * 2 + totalButtonsW + soundGap + chosenSoundW;

            if (chosenBarW + 4 <= maxClientW || fontPx <= 9.5f)
            {
                chosenFont = candidateFont;
                break;
            }

            candidateFont.Dispose();
            fontPx = Math.Max(9.5f, fontPx - 1f);
        }

        _barFont?.Dispose();
        _barFont = chosenFont;

        _topBar.SuspendLayout();
        _topBar.Padding = new Padding(barPadX, barPadY, barPadX, barPadY);
        _topBar.Height = chosenBarH;

        for (int i = 0; i < _tabButtons.Count; i++)
        {
            var btn = _tabButtons[i];
            btn.Font = chosenFont;
            btn.Size = new Size(chosenTabWidths[i], chosenBtnH);
            btn.Margin = new Padding(0, 0, gap, 0);
        }

        _soundButton.Font = chosenFont;
        _soundButton.Size = new Size(chosenSoundW, chosenBtnH);
        _soundButton.Margin = new Padding(soundGap, 0, 0, 0);
        _topBar.ResumeLayout(false);

        int targetW = Math.Max((int)Math.Round(LogicalWidth * dpiScale), chosenBarW + 6);
        int targetPlayH = (int)Math.Round(LogicalPlayHeight * (targetW / (float)LogicalWidth));
        int targetH = chosenBarH + targetPlayH;

        if (targetW > maxClientW || targetH > maxClientH)
        {
            float fitScale = Math.Clamp(
                Math.Min(maxClientW / (float)targetW, (maxClientH - chosenBarH) / (float)Math.Max(1, targetPlayH)),
                0.5f,
                1.0f);
            targetW = Math.Min(maxClientW, Math.Max(chosenBarW + 4, (int)Math.Round(targetW * fitScale)));
            targetPlayH = Math.Max(240, Math.Min(maxClientH - chosenBarH, (int)Math.Round(LogicalPlayHeight * (targetW / (float)LogicalWidth))));
            targetH = chosenBarH + targetPlayH;
        }

        ClientSize = new Size(targetW, targetH);
        _topBar.PerformLayout();
    }

    internal static void ShowGame(EasterEggGame game, IWin32Window? owner = null)
    {
        using var form = new EasterEggForm(game);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    internal static void ShowDeclassifiedAndGame(ScienceMilestone milestone, EasterEggGame initialGame, IWin32Window? owner = null)
    {
        using var form = new EasterEggForm(initialGame, milestone);
        _ = ThemePalette.ShowDialogSafe(form, owner);
    }

    private void SwitchGame(EasterEggGame next)
    {
        _soundEngine.Stop();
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
        ActiveControl = null;
        Focus();
    }

    private int BestScore => _bestScores.GetValueOrDefault(_game, 0);

    internal static EasterEggForm CreateForTests(EasterEggGame initialGame, int seedBestScore = 0)
    {
        var form = new EasterEggForm(initialGame, null, 1.0f, new Size(1920, 1040), persistBestScores: false);
        if (seedBestScore > 0)
        {
            form._bestScores[initialGame] = seedBestScore;
            form.ResetGame();
        }
        return form;
    }

    internal bool SimulateCmdKeyForTests(Keys keyData)
    {
        Message msg = default;
        return ProcessCmdKey(ref msg, keyData);
    }

    internal void ClickSoundButtonForTests()
    {
        typeof(Control)
            .GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(_soundButton, [EventArgs.Empty]);
    }
    internal void SetScoreAndAdvanceForTests(int score, bool gameOver = false)
    {
        _score = score;
        _gameOver = gameOver;
        CommitScoreAndCheckBest();
    }
    internal bool IsGameOverForTests => _gameOver;
    internal bool SoundEnabledForTests => _soundEnabled;
    internal bool NewBestCelebratedForTests => _newBestCelebrated;
    internal int NewBestBannerTicksForTests => _newBestBannerTicks;
    internal int BestScoreForTests => BestScore;

    private void ToggleSound()
    {
        _soundEnabled = !_soundEnabled;
        _soundButton.Text = _soundEnabled ? "🔊" : "🔇";
        if (_soundEnabled)
            PlayTone(780, 1046, 85, priority: true);
        else
            _soundEngine.Stop();
        ActiveControl = null;
        Focus();
    }

    private void PlayTone(int startFreqHz, int endFreqHz, int durationMs, bool priority = false)
    {
        if (!_soundEnabled) return;
        _soundEngine.Play(startFreqHz, endFreqHz, durationMs, priority);
    }

    internal sealed class RetroSoundEngine : IDisposable
    {
        private const int SampleRate = 44100;
        private const int BlockSamples = 882; // 20 ms at 44100 Hz
        private const int BufferCount = 4;
        private const int MaxVoices = 10;
        private const uint WaveMapper = uint.MaxValue;
        private const uint WHDR_DONE = 0x00000001u;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveOutOpen(out IntPtr hwo, uint uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveOutWrite(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveOutReset(IntPtr hwo);

        [DllImport("winmm.dll")]
        private static extern uint waveOutClose(IntPtr hwo);

        internal sealed class SynthVoice
        {
            public int StartFreqHz;
            public int EndFreqHz;
            public int TotalSamples;
            public int ElapsedSamples;
            public double Phase;
            public float Volume;
        }

        internal static volatile bool SuppressAudioOutput;
        private readonly object _voiceLock = new();
        private readonly List<SynthVoice> _voices = new(MaxVoices);
        private Thread? _audioThread;
        private volatile bool _running;
        private bool _disposed;

        internal static void MixVoicesBlock(List<SynthVoice> voices, short[] output, int sampleRate = SampleRate)
        {
            if (voices.Count == 0)
            {
                Array.Clear(output);
                return;
            }

            int fadeInSamples = Math.Max(1, (int)Math.Round(sampleRate * 0.004));
            int fadeOutSamples = Math.Max(1, (int)Math.Round(sampleRate * 0.008));

            for (int s = 0; s < output.Length; s++)
            {
                double sum = 0.0;
                for (int vi = 0; vi < voices.Count; vi++)
                {
                    var v = voices[vi];
                    if (v.ElapsedSamples >= v.TotalSamples)
                        continue;

                    double t = v.TotalSamples > 1 ? v.ElapsedSamples / (double)(v.TotalSamples - 1) : 1.0;
                    double freq = v.StartFreqHz + (v.EndFreqHz - v.StartFreqHz) * t;
                    v.Phase += 2.0 * Math.PI * freq / sampleRate;

                    double wave = (Math.Sin(v.Phase) + 0.28 * Math.Sin(3.0 * v.Phase) + 0.12 * Math.Sin(5.0 * v.Phase)) / 1.15;
                    double fIn = v.ElapsedSamples < fadeInSamples ? v.ElapsedSamples / (double)fadeInSamples : 1.0;
                    int remain = v.TotalSamples - 1 - v.ElapsedSamples;
                    double fOut = remain < fadeOutSamples ? remain / (double)fadeOutSamples : 1.0;
                    double decay = Math.Pow(1.0 - t, 1.25);

                    sum += wave * v.Volume * fIn * fOut * decay;
                    v.ElapsedSamples++;
                }

                double limited = Math.Tanh(sum) * 0.90;
                output[s] = (short)Math.Clamp((int)Math.Round(limited * short.MaxValue), short.MinValue, short.MaxValue);
            }

            for (int vi = voices.Count - 1; vi >= 0; vi--)
            {
                if (voices[vi].ElapsedSamples >= voices[vi].TotalSamples)
                    voices.RemoveAt(vi);
            }
        }

        internal static byte[] BuildRetroToneWav(int startFreqHz, int endFreqHz, int durationMs, float volume = 0.22f)
        {
            int clampedMs = Math.Clamp(durationMs, 65, 260);
            int clampedStart = Math.Clamp(startFreqHz, 80, 4000);
            int clampedEnd = Math.Clamp(endFreqHz, 80, 4000);
            float clampedVol = Math.Clamp(volume, 0.05f, 0.30f);

            int sampleCount = Math.Max(1, (int)Math.Round(SampleRate * (clampedMs / 1000.0)));
            var samples = new short[sampleCount];
            var voices = new List<SynthVoice>(1)
            {
                new()
                {
                    StartFreqHz = clampedStart,
                    EndFreqHz = clampedEnd,
                    TotalSamples = sampleCount,
                    Volume = clampedVol
                }
            };
            MixVoicesBlock(voices, samples, SampleRate);

            int dataBytes = sampleCount * 2;
            var wav = new byte[44 + dataBytes];
            Encoding.ASCII.GetBytes("RIFF", wav.AsSpan(0, 4));
            BitConverter.TryWriteBytes(wav.AsSpan(4, 4), 36 + dataBytes);
            Encoding.ASCII.GetBytes("WAVE", wav.AsSpan(8, 4));
            Encoding.ASCII.GetBytes("fmt ", wav.AsSpan(12, 4));
            BitConverter.TryWriteBytes(wav.AsSpan(16, 4), 16);
            BitConverter.TryWriteBytes(wav.AsSpan(20, 2), (short)1);
            BitConverter.TryWriteBytes(wav.AsSpan(22, 2), (short)1);
            BitConverter.TryWriteBytes(wav.AsSpan(24, 4), SampleRate);
            BitConverter.TryWriteBytes(wav.AsSpan(28, 4), SampleRate * 2);
            BitConverter.TryWriteBytes(wav.AsSpan(32, 2), (short)2);
            BitConverter.TryWriteBytes(wav.AsSpan(34, 2), (short)16);
            Encoding.ASCII.GetBytes("data", wav.AsSpan(36, 4));
            BitConverter.TryWriteBytes(wav.AsSpan(40, 4), dataBytes);
            Buffer.BlockCopy(samples, 0, wav, 44, dataBytes);
            return wav;
        }

        internal void Play(int startFreqHz, int endFreqHz, int durationMs, bool priority = false)
        {
            if (SuppressAudioOutput) return;
            int clampedMs = Math.Clamp(durationMs, 65, 260);
            int clampedStart = Math.Clamp(startFreqHz, 80, 4000);
            int clampedEnd = Math.Clamp(endFreqHz, 80, 4000);
            int totalSamples = Math.Max(1, (int)Math.Round(SampleRate * (clampedMs / 1000.0)));

            lock (_voiceLock)
            {
                if (_disposed) return;

                EnsureAudioThreadLocked();
                if (_voices.Count >= MaxVoices)
                    _voices.RemoveAt(0);

                _voices.Add(new SynthVoice
                {
                    StartFreqHz = clampedStart,
                    EndFreqHz = clampedEnd,
                    TotalSamples = totalSamples,
                    Volume = priority ? 0.24f : 0.19f
                });
            }
        }

        private void EnsureAudioThreadLocked()
        {
            if (_running || _disposed) return;
            _running = true;
            _audioThread = new Thread(AudioLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.AboveNormal,
                Name = "MagicTray.RetroAudio"
            };
            _audioThread.Start();
        }

        private void AudioLoop()
        {
            var fmt = new WAVEFORMATEX
            {
                wFormatTag = 1,
                nChannels = 1,
                nSamplesPerSec = SampleRate,
                wBitsPerSample = 16,
                nBlockAlign = 2,
                nAvgBytesPerSec = SampleRate * 2,
                cbSize = 0
            };

            if (waveOutOpen(out IntPtr hwo, WaveMapper, ref fmt, IntPtr.Zero, IntPtr.Zero, 0u) != 0 || hwo == IntPtr.Zero)
            {
                _running = false;
                return;
            }

            uint hdrSize = (uint)Marshal.SizeOf<WAVEHDR>();
            int bufBytes = BlockSamples * 2;
            var hdrPtrs = new IntPtr[BufferCount];
            var dataPtrs = new IntPtr[BufferCount];
            var prepared = new bool[BufferCount];
            var mixBuf = new short[BlockSamples];
            var byteBuf = new byte[bufBytes];

            try
            {
                for (int i = 0; i < BufferCount; i++)
                {
                    dataPtrs[i] = Marshal.AllocHGlobal(bufBytes);
                    Marshal.Copy(byteBuf, 0, dataPtrs[i], bufBytes);
                    hdrPtrs[i] = Marshal.AllocHGlobal((int)hdrSize);
                    var hdr = new WAVEHDR
                    {
                        lpData = dataPtrs[i],
                        dwBufferLength = (uint)bufBytes
                    };
                    Marshal.StructureToPtr(hdr, hdrPtrs[i], false);
                    if (waveOutPrepareHeader(hwo, hdrPtrs[i], hdrSize) == 0)
                    {
                        prepared[i] = true;
                        _ = waveOutWrite(hwo, hdrPtrs[i], hdrSize);
                    }
                }

                while (_running)
                {
                    bool wroteAny = false;
                    for (int i = 0; i < BufferCount; i++)
                    {
                        if (!prepared[i]) continue;
                        var hdr = Marshal.PtrToStructure<WAVEHDR>(hdrPtrs[i]);
                        if ((hdr.dwFlags & WHDR_DONE) == 0)
                            continue;

                        lock (_voiceLock)
                        {
                            MixVoicesBlock(_voices, mixBuf, SampleRate);
                        }

                        Buffer.BlockCopy(mixBuf, 0, byteBuf, 0, bufBytes);
                        Marshal.Copy(byteBuf, 0, dataPtrs[i], bufBytes);
                        _ = waveOutWrite(hwo, hdrPtrs[i], hdrSize);
                        wroteAny = true;
                    }

                    Thread.Sleep(wroteAny ? 2 : 5);
                }
            }
            catch
            {
            }
            finally
            {
                try { _ = waveOutReset(hwo); } catch { }
                for (int i = 0; i < BufferCount; i++)
                {
                    if (prepared[i] && hdrPtrs[i] != IntPtr.Zero)
                    {
                        try { _ = waveOutUnprepareHeader(hwo, hdrPtrs[i], hdrSize); } catch { }
                    }
                    if (hdrPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(hdrPtrs[i]);
                    if (dataPtrs[i] != IntPtr.Zero) Marshal.FreeHGlobal(dataPtrs[i]);
                }
                try { _ = waveOutClose(hwo); } catch { }
            }
        }

        internal void Stop()
        {
            lock (_voiceLock)
            {
                _voices.Clear();
            }
        }

        public void Dispose()
        {
            Thread? threadToJoin;
            lock (_voiceLock)
            {
                if (_disposed) return;
                _disposed = true;
                _running = false;
                _voices.Clear();
                threadToJoin = _audioThread;
                _audioThread = null;
            }

            if (threadToJoin is { IsAlive: true })
            {
                try { threadToJoin.Join(500); } catch { }
            }
        }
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
        _initialBestBeforeRun = BestScore;
        _newBestCelebrated = false;
        _newBestBannerTicks = 0;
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
                _paddleX = (LogicalWidth - _paddleW) / 2f;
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
                float bw = (LogicalWidth - 48f - pad * 7) / 8f;
                for (int r = 0; r < 5; r++)
                    for (int c = 0; c < 8; c++)
                        _bricks.Add((new RectangleF(24f + c * (bw + pad), TopBarHeight + 50f + r * 24f, bw, 18f), rowColors[r], true));
                break;

            case EasterEggGame.JadeSnake:
                _snake.Clear();
                _snake.AddLast(new Point(10, 8));
                _snake.AddLast(new Point(9, 8));
                _snake.AddLast(new Point(8, 8));
                _prevSnake.Clear();
                _prevSnake.AddRange(_snake);
                _snakeDir = new Point(1, 0);
                _snakeInputQueue.Clear();
                _snakeStepEvery = 8;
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
                _shipX = LogicalWidth / 2f;
                _shipCooldown = 0;
                _ufoActive = false;
                _playerBullets.Clear();
                _enemyBullets.Clear();
                SpawnInvaderWave();
                _bunkers.Clear();
                for (int i = 0; i < 3; i++)
                    _bunkers.Add((new RectangleF(105f + i * 160f, LogicalHeight - 86f, 54f, 16f), 4));
                break;
        }
        Invalidate();
    }

    private void ResetBall()
    {
        _paddleW = 92f;
        _widePaddleTicks = 0;
        _ballX = _paddleX + _paddleW / 2f;
        _ballY = LogicalHeight - 54f;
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
            PlayTone(720, 1180, 110, priority: true);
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
        Keys key = keyData & Keys.KeyCode;
        if (_dossierActive && key is Keys.Enter or Keys.Return or Keys.Space)
        {
            OnKeyDown(new KeyEventArgs(key));
            return true;
        }
        if (key is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Space or Keys.Enter or Keys.Return)
        {
            OnKeyDown(new KeyEventArgs(key));
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode == Keys.Escape) { Close(); return; }

        if (_dossierActive)
        {
            if (e.KeyCode is Keys.Enter or Keys.Space)
                EnterConsoleFromDossier();
            return;
        }

        if (e.KeyCode == Keys.M) { ToggleSound(); return; }
        if (e.KeyCode == Keys.R) { ResetGame(); return; }
        if (e.KeyCode == Keys.P && !_gameOver)
        {
            _paused = !_paused;
            if (_paused) _soundEngine.Stop();
            Invalidate();
            return;
        }
        if (_gameOver && e.KeyCode == Keys.Enter) { ResetGame(); return; }

        if (_paused || _gameOver) return;

        switch (_game)
        {
            case EasterEggGame.FrameCatcher:
                if (e.KeyCode == Keys.Space) { _paused = !_paused; _soundEngine.Stop(); Invalidate(); return; }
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
                if (e.KeyCode == Keys.Space) { _paused = !_paused; _soundEngine.Stop(); Invalidate(); return; }
                if (e.KeyCode is Keys.Left or Keys.A) _keyLeft = true;
                if (e.KeyCode is Keys.Right or Keys.D) _keyRight = true;
                break;

            case EasterEggGame.JadeSnake:
                if (e.KeyCode == Keys.Space) { _paused = !_paused; _soundEngine.Stop(); Invalidate(); return; }
                if (e.KeyCode is Keys.Up or Keys.W) TryEnqueueSnakeDirection(_snakeInputQueue, _snakeDir, new Point(0, -1));
                else if (e.KeyCode is Keys.Down or Keys.S) TryEnqueueSnakeDirection(_snakeInputQueue, _snakeDir, new Point(0, 1));
                else if (e.KeyCode is Keys.Left or Keys.A) TryEnqueueSnakeDirection(_snakeInputQueue, _snakeDir, new Point(-1, 0));
                else if (e.KeyCode is Keys.Right or Keys.D) TryEnqueueSnakeDirection(_snakeInputQueue, _snakeDir, new Point(1, 0));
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
        CommitScoreAndCheckBest();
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
        if (_dossierActive)
        {
            _dossierMousePos = ToDossierLogicalPoint(e.Location);
            return;
        }
        int barH = _topBar.Visible ? _topBar.Height : 0;
        if (_paused || _gameOver || e.Y < barH) return;

        var lp = ToGameLogicalPoint(e.Location);
        if (_game == EasterEggGame.BrickBreaker)
            _paddleX = Math.Clamp(lp.X - _paddleW / 2f, 12f, LogicalWidth - _paddleW - 12f);
        else if (_game == EasterEggGame.FrameCatcher)
        {
            bool right = lp.X >= LogicalWidth / 2f;
            bool bottom = lp.Y >= TopBarHeight + LogicalPlayHeight / 2f;
            _catcherPos = (right ? 2 : 0) + (bottom ? 1 : 0);
        }
        else if (_game == EasterEggGame.SpaceShield)
            _shipX = Math.Clamp(lp.X, 28f, LogicalWidth - 28f);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (_dossierActive)
        {
            if (GetDossierButtonRect().Contains(ToDossierLogicalPoint(e.Location)))
                EnterConsoleFromDossier();
            return;
        }
        int barH = _topBar.Visible ? _topBar.Height : 0;
        if (_game == EasterEggGame.SpaceShield && !_paused && !_gameOver && e.Y >= barH)
            FirePlayerLaser();
    }

    private void FirePlayerLaser()
    {
        if (_shipCooldown > 0) return;
        _playerBullets.Add(new PointF(_shipX, LogicalHeight - 44f));
        _shipCooldown = 14;
        PlayTone(1180, 480, 75);
    }

    private void CommitScoreAndCheckBest()
    {
        if (_score <= BestScore)
            return;

        bool brokePreviousRecord = _initialBestBeforeRun > 0 && !_newBestCelebrated && _score > _initialBestBeforeRun;
        _bestScores[_game] = _score;
        if (_persistBestScores)
        {
            try { HardwareSettings.AuxBestScores = _bestScores; }
            catch { }
        }
        if (brokePreviousRecord)
            TriggerNewRecordCelebration();
    }

    private void TriggerNewRecordCelebration()
    {
        _newBestCelebrated = true;
        _newBestBannerTicks = 145;
        PlayTone(988, 1568, 125, priority: true);

        switch (_game)
        {
            case EasterEggGame.FrameCatcher:
                SpawnSparks(500f, TopBarHeight + 56f, Color.FromArgb(46, 58, 42), 10);
                SpawnSparks(500f, TopBarHeight + 56f, Color.FromArgb(148, 130, 56), 6);
                break;
            case EasterEggGame.BrickBreaker:
                SpawnSparks(250f, TopBarHeight + 18f, Color.FromArgb(250, 204, 21), 10);
                SpawnSparks(262f, TopBarHeight + 18f, Color.Cyan, 8);
                break;
            case EasterEggGame.JadeSnake:
                SpawnSparks(320f, TopBarHeight + 18f, Color.FromArgb(250, 204, 21), 12);
                SpawnSparks(332f, TopBarHeight + 18f, Color.FromArgb(52, 211, 153), 6);
                break;
            case EasterEggGame.TetraBlock:
                SpawnSparks(338f, TopBarHeight + 136f, Color.FromArgb(46, 58, 42), 10);
                SpawnSparks(338f, TopBarHeight + 136f, Color.FromArgb(165, 138, 46), 6);
                break;
            case EasterEggGame.SpaceShield:
                SpawnSparks(265f, TopBarHeight + 18f, Color.LimeGreen, 10);
                SpawnSparks(275f, TopBarHeight + 18f, Color.FromArgb(250, 204, 21), 8);
                break;
        }
    }

    private void Step()
    {
        _frameTick++;
        if (_newBestBannerTicks > 0) _newBestBannerTicks--;
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.X += p.Vx; p.Y += p.Vy; p.Life -= 0.045f;
            if (p.Life <= 0f) _particles.RemoveAt(i);
        }

        if (_dossierActive)
        {
            Invalidate();
            return;
        }

        if (_paused || _gameOver)
        {
            if (_particles.Count > 0 || _newBestBannerTicks > 0) Invalidate();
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

        CommitScoreAndCheckBest();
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

        PointF[] ends = [new(212, TopBarHeight + 176), new(212, TopBarHeight + 280), new(LogicalWidth - 212, TopBarHeight + 176), new(LogicalWidth - 212, TopBarHeight + 280)];
        for (int i = _tokens.Count - 1; i >= 0; i--)
        {
            var t = _tokens[i];
            t.Progress += speed;
            if (t.Progress >= 1f)
            {
                if (t.Lane == _catcherPos)
                {
                    _score += t.IsGolden ? 2 : 1;
                    PlayTone(t.IsGolden ? 960 : 740, t.IsGolden ? 1320 : 920, t.IsGolden ? 95 : 75, priority: t.IsGolden);
                    SpawnSparks(ends[t.Lane].X, ends[t.Lane].Y, Color.FromArgb(35, 50, 32), 7);
                }
                else
                {
                    _lives--;
                    _lastMissLane = t.Lane;
                    _missFlashTicks = 60;
                    PlayTone(300, 150, 150, priority: true);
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
                _paddleX = Math.Clamp(_paddleX, 12f, LogicalWidth - _paddleW - 12f);
            }
        }

        if (_keyLeft) _paddleX = Math.Max(12f, _paddleX - 7f);
        if (_keyRight) _paddleX = Math.Min(LogicalWidth - _paddleW - 12f, _paddleX + 7f);

        _ballTrail.Enqueue(new PointF(_ballX, _ballY));
        while (_ballTrail.Count > 8) _ballTrail.Dequeue();

        _ballX += _ballDx;
        _ballY += _ballDy;

        if (_ballX <= 12f) { _ballX = 12f; _ballDx = Math.Abs(_ballDx); PlayTone(520, 480, 65); }
        if (_ballX >= LogicalWidth - 12f) { _ballX = LogicalWidth - 12f; _ballDx = -Math.Abs(_ballDx); PlayTone(520, 480, 65); }
        if (_ballY <= TopBarHeight + 36f) { _ballY = TopBarHeight + 36f; _ballDy = Math.Abs(_ballDy); PlayTone(520, 480, 65); }

        float paddleY = LogicalHeight - 38f;
        if (_ballDy > 0 && _ballY + 7f >= paddleY && _ballY - 7f <= paddleY + 12f
            && _ballX >= _paddleX - 6f && _ballX <= _paddleX + _paddleW + 6f)
        {
            float hit = (_ballX - (_paddleX + _paddleW / 2f)) / (_paddleW / 2f);
            _ballDx = Math.Clamp(hit * 5.4f, -5.8f, 5.8f);
            _ballDy = -Math.Min(6.8f, Math.Abs(_ballDy) * 1.015f);
            PlayTone(640, 780, 70);
        }

        // Падающие бонусные капсулы (расширение биты / доп. очки).
        for (int i = _capsules.Count - 1; i >= 0; i--)
        {
            var cap = _capsules[i];
            cap.Y += 2.6f;
            if (cap.Y > LogicalHeight + 12f) { _capsules.RemoveAt(i); continue; }
            if (cap.Y + 8f >= paddleY && cap.Y - 8f <= paddleY + 14f && cap.X >= _paddleX - 8f && cap.X <= _paddleX + _paddleW + 8f)
            {
                if (cap.IsWide)
                {
                    _paddleW = 132f;
                    _paddleX = Math.Clamp(_paddleX - 20f, 12f, LogicalWidth - _paddleW - 12f);
                    _widePaddleTicks = 600;
                }
                else
                {
                    _score += 30;
                }
                PlayTone(920, 1340, 100, priority: true);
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
                PlayTone(840, 1020, 75);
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

        if (_ballY > LogicalHeight + 10f)
        {
            _lives--;
            PlayTone(280, 140, 160, priority: true);
            if (_lives <= 0) _gameOver = true;
            else ResetBall();
        }
    }

    internal static bool TryEnqueueSnakeDirection(Queue<Point> queue, Point currentDir, Point requestedDir)
    {
        if (queue.Count >= 3)
            return false;

        Point reference = queue.Count > 0 ? queue.Last() : currentDir;
        if (requestedDir == reference)
            return false;
        if (requestedDir.X == -reference.X && requestedDir.Y == -reference.Y)
            return false;

        queue.Enqueue(requestedDir);
        return true;
    }

    private void StepJadeSnake()
    {
        _snakeStepEvery = Math.Max(4, 8 - _score / 60);
        if (++_snakeTickCounter < _snakeStepEvery) return;
        _snakeTickCounter = 0;

        if (_snakeInputQueue.Count > 0)
            _snakeDir = _snakeInputQueue.Dequeue();

        var head = _snake.First!.Value;
        var next = new Point(head.X + _snakeDir.X, head.Y + _snakeDir.Y);

        if (next.X < 0 || next.X >= SnakeCols || next.Y < 0 || next.Y >= SnakeRows || _snake.Contains(next))
        {
            _gameOver = true;
            PlayTone(260, 120, 170, priority: true);
            return;
        }

        _prevSnake.Clear();
        _prevSnake.AddRange(_snake);

        _snake.AddFirst(next);
        if (next == _lantern)
        {
            _eatenCount++;
            _score += _lanternIsIngot ? 25 : 10;
            PlayTone(_lanternIsIngot ? 980 : 820, _lanternIsIngot ? 1420 : 1080, _lanternIsIngot ? 110 : 80, priority: _lanternIsIngot);
            int cell = 20;
            int offX = (LogicalWidth - SnakeCols * cell) / 2;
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
        if (_keyRight) _shipX = Math.Min(LogicalWidth - 28f, _shipX + 5.5f);

        // Бонусная летающая тарелка-НЛО по верхнему краю.
        if (_ufoActive)
        {
            _ufoX += _ufoDir;
            if (_ufoX < -30f || _ufoX > LogicalWidth + 30f) _ufoActive = false;
        }
        else if (_rng.Next(460) == 0)
        {
            _ufoActive = true;
            bool fromLeft = _rng.Next(2) == 0;
            _ufoX = fromLeft ? -20f : LogicalWidth + 20f;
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
                PlayTone(1100, 1560, 120, priority: true);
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
                    PlayTone(700, 420, 80);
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
            if (inv.X < 28f || inv.X > LogicalWidth - 28f) hitWall = true;
        }
        if (hitWall)
        {
            _invaderDir = -_invaderDir * 1.04f;
            foreach (var inv in aliveInvaders)
            {
                inv.Y += 14f;
                if (inv.Y >= LogicalHeight - 72f) _gameOver = true;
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
            if (eb.Y > LogicalHeight) { _enemyBullets.RemoveAt(i); continue; }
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

            if (Math.Abs(eb.X - _shipX) < 18f && Math.Abs(eb.Y - (LogicalHeight - 36f)) < 12f)
            {
                _enemyBullets.RemoveAt(i);
                _lives--;
                PlayTone(240, 110, 170, priority: true);
                SpawnSparks(_shipX, LogicalHeight - 36f, Color.OrangeRed, 16);
                if (_lives <= 0) _gameOver = true;
            }
        }
    }

    protected override void OnPaint(PaintEventArgs e) => RenderFrameToGraphics(e.Graphics);

    internal void RenderFrameToGraphics(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;

        if (_dossierActive)
        {
            float dx = Math.Max(0.5f, ClientSize.Width / (float)LogicalWidth);
            float dy = Math.Max(0.5f, ClientSize.Height / (float)LogicalHeight);
            var savedDossier = g.Save();
            g.ScaleTransform(dx, dy);
            PaintDossier(g);
            foreach (var p in _particles)
            {
                int alpha = Math.Clamp((int)(p.Life * 255), 0, 255);
                using var br = new SolidBrush(Color.FromArgb(alpha, p.Color));
                g.FillEllipse(br, p.X - 2.5f, p.Y - 2.5f, 5f, 5f);
            }
            g.Restore(savedDossier);
            return;
        }

        int barH = _topBar.Visible ? _topBar.Height : 0;
        int playPxH = Math.Max(1, ClientSize.Height - barH);
        float sx = Math.Max(0.5f, ClientSize.Width / (float)LogicalWidth);
        float sy = Math.Max(0.5f, playPxH / (float)LogicalPlayHeight);

        var saved = g.Save();
        g.SetClip(new Rectangle(0, barH, ClientSize.Width, playPxH));
        g.TranslateTransform(0, barH - TopBarHeight * sy);
        g.ScaleTransform(sx, sy);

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

        if (_newBestBannerTicks > 0 && !_gameOver)
            PaintNewBestBadge(g);

        if (_paused || _gameOver)
        {
            using var dim = new SolidBrush(Color.FromArgb(175, 14, 16, 22));
            g.FillRectangle(dim, 0, TopBarHeight, LogicalWidth, LogicalPlayHeight);
            string title = _gameOver
                ? L.T($"ИГРА ОКОНЧЕНА  •  Счёт: {_score}", $"GAME OVER  •  Score: {_score}", $"游戏结束  •  得分：{_score}")
                : L.T("ПАУЗА", "PAUSED", "已暂停");
            string sub = L.T("Enter / R — заново  •  P — пауза  •  Esc — выход", "Enter / R — restart  •  P — pause  •  Esc — close", "Enter / R — 重来  •  P — 暂停  •  Esc — 退出");
            using var fBig = new Font("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fSmall = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            float midY = TopBarHeight + LogicalPlayHeight / 2f;
            g.DrawString(title, fBig, Brushes.White, new RectangleF(16f, midY - 34f, LogicalWidth - 32f, 34f), centerFmt);
            g.DrawString(sub, fSmall, Brushes.LightGray, new RectangleF(16f, midY + 6f, LogicalWidth - 32f, 28f), centerFmt);
        }

        g.Restore(saved);
    }

    private Point ToDossierLogicalPoint(Point p)
    {
        float sx = Math.Max(0.5f, ClientSize.Width / (float)LogicalWidth);
        float sy = Math.Max(0.5f, ClientSize.Height / (float)LogicalHeight);
        return new Point((int)Math.Round(p.X / sx), (int)Math.Round(p.Y / sy));
    }

    private PointF ToGameLogicalPoint(Point p)
    {
        int barH = _topBar.Visible ? _topBar.Height : 0;
        int playPxH = Math.Max(1, ClientSize.Height - barH);
        float sx = Math.Max(0.5f, ClientSize.Width / (float)LogicalWidth);
        float sy = Math.Max(0.5f, playPxH / (float)LogicalPlayHeight);
        return new PointF(p.X / sx, TopBarHeight + (p.Y - barH) / sy);
    }

    private static Rectangle GetDossierButtonRect() => new(115, 390, 350, 42);

    private void EnterConsoleFromDossier()
    {
        if (!_dossierActive)
            return;

        _dossierActive = false;
        _topBar.Visible = true;
        PlayTone(880, 1175, 95, priority: true);
        SwitchGame(_game);
    }

    private void PaintNewBestBadge(Graphics g)
    {
        float fade = Math.Clamp(Math.Min(_newBestBannerTicks / 24f, (145 - _newBestBannerTicks + 6) / 10f), 0f, 1f);
        int alpha = Math.Clamp((int)(fade * 225f), 0, 225);
        if (alpha <= 8) return;

        string text = L.T("★ НОВЫЙ РЕКОРД!", "★ NEW BEST!", "★ 新纪录!");
        using var font = new Font("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };

        RectangleF pill = _game switch
        {
            EasterEggGame.FrameCatcher => new RectangleF(195f, TopBarHeight + 46f, 190f, 18f),
            EasterEggGame.TetraBlock => new RectangleF(LogicalWidth - 186f, TopBarHeight + 11f, 152f, 18f),
            _ => new RectangleF(LogicalWidth - 156f, TopBarHeight + 8f, 140f, 19f)
        };

        if (_game == EasterEggGame.FrameCatcher)
        {
            using var bg = new SolidBrush(Color.FromArgb(Math.Min(190, alpha), 34, 46, 30));
            using var fg = new SolidBrush(Color.FromArgb(alpha, 212, 226, 186));
            g.FillRoundedRectangleSafe(bg, pill.X, pill.Y, pill.Width, pill.Height, 4f);
            g.DrawString(text, font, fg, pill, fmt);
            return;
        }

        Color accent = _game switch
        {
            EasterEggGame.BrickBreaker => Color.FromArgb(244, 114, 182),
            EasterEggGame.JadeSnake => Color.FromArgb(250, 204, 21),
            EasterEggGame.TetraBlock => Color.FromArgb(232, 188, 52),
            _ => Color.FromArgb(74, 222, 128)
        };
        using var pillBg = new SolidBrush(Color.FromArgb(Math.Min(155, alpha), 20, 24, 34));
        using var pillPen = new Pen(Color.FromArgb(alpha, accent), 1.2f);
        using var textBrush = new SolidBrush(Color.FromArgb(alpha, accent));
        g.FillRoundedRectangleSafe(pillBg, pill.X, pill.Y, pill.Width, pill.Height, 5f);
        g.DrawRoundedRectangleSafe(pillPen, pill.X, pill.Y, pill.Width, pill.Height, 5f);
        g.DrawString(text, font, textBrush, pill, fmt);
    }

    internal static (bool AllFit, string FailureDetails) VerifyConsoleLayoutAtScale(AppLanguage language, float dpiScale, Size workingArea)
    {
        var previousOverride = L.OverrideForTests;
        L.OverrideForTests = language;
        try
        {
            using var form = new EasterEggForm(GetOrderedGames(language)[0], null, dpiScale, workingArea, persistBestScores: false);
            form.PerformLayout();
            form._topBar.PerformLayout();

            if (form.ClientSize.Width > workingArea.Width || form.ClientSize.Height > workingArea.Height)
            {
                return (false, $"{language}@{dpiScale:F2}: ClientSize {form.ClientSize} exceeds working area {workingArea}");
            }

            int prevRight = 0;
            foreach (Control ctrl in form._topBar.Controls)
            {
                if (ctrl.Left < 0 || ctrl.Right > form._topBar.ClientSize.Width ||
                    ctrl.Top < 0 || ctrl.Bottom > form._topBar.ClientSize.Height)
                {
                    return (false, $"{language}@{dpiScale:F2}: top bar button '{ctrl.Text}' bounds {ctrl.Bounds} exceed bar client {form._topBar.ClientSize}");
                }
                if (ctrl.Left < prevRight)
                {
                    return (false, $"{language}@{dpiScale:F2}: top bar button '{ctrl.Text}' overlaps previous button (left={ctrl.Left} < prevRight={prevRight})");
                }
                prevRight = ctrl.Right;

                var measured = TextRenderer.MeasureText(
                    ctrl.Text,
                    ctrl.Font,
                    Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                if (measured.Width > ctrl.Width - 6 || measured.Height > ctrl.Height - 4)
                {
                    return (false, $"{language}@{dpiScale:F2}: top bar text '{ctrl.Text}' ({measured}) clipped inside button {ctrl.Size}");
                }
            }

            using var bmp = new Bitmap(Math.Max(1, form.ClientSize.Width), Math.Max(1, form.ClientSize.Height));
            using var g = Graphics.FromImage(bmp);

            foreach (var game in Enum.GetValues<EasterEggGame>())
            {
                form.SwitchGame(game);
                form._paused = false;
                form._gameOver = false;
                form.RenderFrameToGraphics(g);

                form._paused = true;
                form.RenderFrameToGraphics(g);

                form._paused = false;
                form._gameOver = true;
                form.RenderFrameToGraphics(g);
            }

            using var fcBrandFont = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fcHintFont = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
            string fcBrand = L.T("MAGICTRAY  •  ИМ-26 «ЛОВЕЦ КАДРОВ»", "MAGICTRAY  •  IM-26 FRAME CATCHER", "MAGICTRAY  •  IM-26 捕帧掌机");
            string fcMode = L.T("ИГРА А", "GAME A", "游戏 A");
            string fcHint = L.T("Q / A / E / D, стрелки или мышь  •  P — пауза", "Q/A/E/D, arrows or mouse  •  P — pause", "Q/A/E/D、方向键或鼠标  •  P 暂停");
            if (g.MeasureString(fcBrand, fcBrandFont).Width + g.MeasureString(fcMode, fcBrandFont).Width > LogicalWidth - 64f)
                return (false, $"{language}@{dpiScale:F2}: FrameCatcher header overflows");
            if (g.MeasureString(fcHint, fcHintFont).Width > LogicalWidth - 48f)
                return (false, $"{language}@{dpiScale:F2}: FrameCatcher hint overflows");

            using var hudFont = new Font("Consolas", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            if (g.MeasureString("NEON '84   SCORE 9999   BEST 9999   ♥ 3  [WIDE]", hudFont).Width > LogicalWidth - 40f ||
                g.MeasureString("翡翠龙 JADE DRAGON   SCORE 999   BEST 999", hudFont).Width > LogicalWidth - 40f ||
                g.MeasureString("WAVE 99   SCORE 9999   BEST 9999   ♥ 3", hudFont).Width > LogicalWidth - 36f)
            {
                return (false, $"{language}@{dpiScale:F2}: arcade HUD overflows");
            }

            var lcd = new Rectangle(34, TopBarHeight + 34, LogicalWidth - 68, LogicalPlayHeight - 54);
            int boardX = lcd.X + 26;
            int boardY = lcd.Y + 14;
            int sideX = boardX + TetCols * 18 + 30;
            float tetraSideW = lcd.Right - sideX - 10f;
            float tetraHintMaxH = lcd.Bottom - (boardY + 232) - 6f;
            using var fHdr = new Font("Consolas", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fSub = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
            string tetHint = L.T("← → сдвиг  •  ↑ поворот\n↓ быстрее  •  Space сброс", "← → move  •  ↑ rotate\n↓ faster  •  Space drop", "← → 移动  •  ↑ 旋转\n↓ 加速  •  空格 速降");
            if (g.MeasureString("LINES: 999   SPD: 99", fHdr).Width > tetraSideW ||
                g.MeasureString(tetHint, fSub, (int)tetraSideW).Height > tetraHintMaxH)
            {
                return (false, $"{language}@{dpiScale:F2}: TetraBlock right panel overflows");
            }

            using var fBig = new Font("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fSmall = new Font("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
            using var fBestBadge = new Font("Segoe UI", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var fStamp = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel);
            string overTitle = L.T("ИГРА ОКОНЧЕНА  •  Счёт: 9999", "GAME OVER  •  Score: 9999", "游戏结束  •  得分：9999");
            string overSub = L.T("Enter / R — заново  •  P — пауза  •  Esc — выход", "Enter / R — restart  •  P — pause  •  Esc — close", "Enter / R — 重来  •  P — 暂停  •  Esc — 退出");
            string bestBadge = L.T("★ НОВЫЙ РЕКОРД!", "★ NEW BEST!", "★ 新纪录!");
            string fcStamp = L.T("ЭЛЕКТРОНИКА • ЦЕНА 25₽", "POCKET LCD • MADE IN 1984", "电子掌机 • 童年 1984");
            string tetStamp = L.T("9999-В-1  •  2×AA  •  КИРПИЧИК '89", "9999-IN-1  •  2×AA  •  BRICK GAME '89", "9999合一  •  2×AA  •  俄罗斯方块 '89");
            if (g.MeasureString(overTitle, fBig).Width > LogicalWidth - 32f ||
                g.MeasureString(overSub, fSmall).Width > LogicalWidth - 32f ||
                g.MeasureString(bestBadge, fBestBadge).Width > 134f ||
                g.MeasureString(fcStamp, fStamp).Width > 236f ||
                g.MeasureString(tetStamp, fStamp).Width > LogicalWidth - 76f)
            {
                return (false, $"{language}@{dpiScale:F2}: Pause/GameOver overlay overflows");
            }

            return (true, string.Empty);
        }
        finally
        {
            L.OverrideForTests = previousOverride;
        }
    }

    internal static bool VerifyDossierTextFits(ScienceMilestone milestone)
    {
        using var bmp = new Bitmap(1, 1);
        using var g = Graphics.FromImage(bmp);
        using var fQuote = new Font("Segoe UI", 17f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel);
        using var fTitle = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fFact = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel);

        var quoteSingle = g.MeasureString(milestone.Quote, fQuote);
        var quoteBox = g.MeasureString(milestone.Quote, fQuote, 508);
        var titleSize = g.MeasureString(milestone.Title, fTitle, 496);
        var factSize = g.MeasureString(milestone.Fact, fFact, 496);

        return quoteSingle.Width <= 508f
            && quoteBox.Height <= 36f
            && titleSize.Height <= 42f
            && factSize.Height <= 108f;
    }

    private void PaintDossier(Graphics g)
    {
        // Тёмно-изумрудный ЭЛТ-фон и тонкие сканлайны.
        using (var dossierBg = new SolidBrush(Color.FromArgb(10, 18, 14)))
            g.FillRectangle(dossierBg, 0, 0, LogicalWidth, LogicalHeight);
        using (var scanPen = new Pen(Color.FromArgb(16, 120, 255, 175), 1f))
        {
            for (int y = 0; y < 456; y += 3)
                g.DrawLine(scanPen, 0, y, 580, y);
        }

        using var outerPen = new Pen(Color.FromArgb(36, 98, 66), 2f);
        g.DrawRoundedRectangleSafe(outerPen, 10, 10, 560, 436, 10f);

        using var fHeader = new Font("Consolas", 13f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fDate = new Font("Consolas", 34f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fQuote = new Font("Segoe UI", 17f, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel);
        using var fTitle = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fFact = new Font("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fBtn = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);

        using (var emeraldText = new SolidBrush(Color.FromArgb(110, 231, 168)))
            g.DrawString("AUX-8 // DECLASSIFIED TELEMETRY", fHeader, emeraldText, 26, 18);

        string badgeStatus = L.T("СТАТУС: ОТКРЫТО", "STATUS: UNLOCKED", "状态：已解密");
        var statusSz = g.MeasureString(badgeStatus, fHeader);
        using (var statusBrush = new SolidBrush(Color.FromArgb(74, 222, 128)))
            g.DrawString(badgeStatus, fHeader, statusBrush, 554 - statusSz.Width, 18);

        // Верхний блок с орбитальной анимацией и крупной датой.
        var scopeRect = new Rectangle(26, 44, 528, 92);
        using (var scopeBg = new SolidBrush(Color.FromArgb(7, 14, 11)))
            g.FillRoundedRectangleSafe(scopeBg, scopeRect.X, scopeRect.Y, scopeRect.Width, scopeRect.Height, 6f);
        using (var gridPen = new Pen(Color.FromArgb(26, 74, 222, 128), 1f))
        {
            for (int gx = scopeRect.Left + 44; gx < scopeRect.Right; gx += 44)
                g.DrawLine(gridPen, gx, scopeRect.Top + 4, gx, scopeRect.Bottom - 4);
            for (int gy = scopeRect.Top + 23; gy < scopeRect.Bottom; gy += 23)
                g.DrawLine(gridPen, scopeRect.Left + 4, gy, scopeRect.Right - 4, gy);
        }

        // Живая волна несущей частоты на фоне.
        float waveMidY = scopeRect.Top + scopeRect.Height / 2f;
        var wavePts = new PointF[120];
        for (int i = 0; i < wavePts.Length; i++)
        {
            float t = i / (float)(wavePts.Length - 1);
            float wx = scopeRect.Left + 10 + t * (scopeRect.Width - 20);
            float wy = waveMidY + (float)(Math.Sin(t * 14.0 - _frameTick * 0.08) * 14.0);
            wavePts[i] = new PointF(wx, wy);
        }
        using (var wavePen = new Pen(Color.FromArgb(46, 74, 222, 128), 1.5f))
            g.DrawLines(wavePen, wavePts);

        // Анимированная планета и спутник на орбите слева.
        float planetCx = scopeRect.Left + 62f;
        float planetCy = waveMidY;
        using (var orbitPen = new Pen(Color.FromArgb(110, 74, 222, 128), 1.2f))
            g.DrawEllipse(orbitPen, planetCx - 30f, planetCy - 14f, 60f, 28f);
        using (var planetBrush = new SolidBrush(Color.FromArgb(32, 92, 62)))
            g.FillEllipse(planetBrush, planetCx - 14f, planetCy - 14f, 28f, 28f);
        using (var planetRim = new Pen(Color.FromArgb(110, 231, 168), 1.4f))
            g.DrawEllipse(planetRim, planetCx - 14f, planetCy - 14f, 28f, 28f);
        double satAng = _frameTick * 0.055;
        float satX = planetCx + (float)(Math.Cos(satAng) * 30.0);
        float satY = planetCy + (float)(Math.Sin(satAng) * 14.0);
        using (var satGlow = new SolidBrush(Color.FromArgb(120, 250, 204, 21)))
            g.FillEllipse(satGlow, satX - 5f, satY - 5f, 10f, 10f);
        using (var satCore = new SolidBrush(Color.FromArgb(254, 240, 138)))
            g.FillEllipse(satCore, satX - 2.5f, satY - 2.5f, 5f, 5f);

        using (var scopePen = new Pen(Color.FromArgb(48, 128, 84), 1.5f))
            g.DrawRoundedRectangleSafe(scopePen, scopeRect.X, scopeRect.Y, scopeRect.Width, scopeRect.Height, 6f);

        using var centerFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        if (_dossierMilestone is not null)
        {
            string dateText = $"{_dossierMilestone.Day:D2}.{_dossierMilestone.Month:D2}.{_dossierMilestone.Year:D4}";
            var dateRect = new RectangleF(scopeRect.X + 74, scopeRect.Y, scopeRect.Width - 90, scopeRect.Height);
            using (var dateShadow = new SolidBrush(Color.FromArgb(90, 34, 197, 94)))
                g.DrawString(dateText, fDate, dateShadow, new RectangleF(dateRect.X + 1.5f, dateRect.Y + 1.5f, dateRect.Width, dateRect.Height), centerFmt);
            using (var dateBrush = new SolidBrush(Color.FromArgb(167, 250, 204)))
                g.DrawString(dateText, fDate, dateBrush, dateRect, centerFmt);

            // Полоса легендарной фразы миссии («Поехали!» и т.д.).
            var quoteRect = new Rectangle(26, 146, 528, 36);
            using (var qBg = new SolidBrush(Color.FromArgb(14, 26, 20)))
                g.FillRoundedRectangleSafe(qBg, quoteRect.X, quoteRect.Y, quoteRect.Width, quoteRect.Height, 5f);
            using (var qPen = new Pen(Color.FromArgb(44, 108, 72), 1f))
                g.DrawRoundedRectangleSafe(qPen, quoteRect.X, quoteRect.Y, quoteRect.Width, quoteRect.Height, 5f);
            using (var qBrush = new SolidBrush(Color.FromArgb(250, 204, 21)))
                g.DrawString(_dossierMilestone.Quote, fQuote, qBrush, new RectangleF(quoteRect.X + 10, quoteRect.Y, quoteRect.Width - 20, quoteRect.Height), centerFmt);

            // Карточка события.
            var cardRect = new Rectangle(26, 192, 528, 182);
            using (var cBg = new SolidBrush(Color.FromArgb(14, 30, 22)))
                g.FillRoundedRectangleSafe(cBg, cardRect.X, cardRect.Y, cardRect.Width, cardRect.Height, 6f);
            using (var cPen = new Pen(Color.FromArgb(74, 222, 128), 1.5f))
                g.DrawRoundedRectangleSafe(cPen, cardRect.X, cardRect.Y, cardRect.Width, cardRect.Height, 6f);

            var titleBox = new RectangleF(42, 202, 496, 42);
            using (var titleBrush = new SolidBrush(Color.FromArgb(110, 250, 168)))
                g.DrawString(_dossierMilestone.Title, fTitle, titleBrush, titleBox, centerFmt);

            using (var divPen = new Pen(Color.FromArgb(56, 74, 222, 128), 1f))
                g.DrawLine(divPen, 56, 248, 524, 248);

            var factBox = new RectangleF(42, 256, 496, 108);
            using (var factBrush = new SolidBrush(Color.FromArgb(224, 248, 234)))
                g.DrawString(_dossierMilestone.Fact, fFact, factBrush, factBox, centerFmt);
        }

        // Нижняя кнопка перехода в консоль.
        var btnRect = GetDossierButtonRect();
        bool hov = btnRect.Contains(_dossierMousePos);
        using (var bBrush = new SolidBrush(hov ? Color.FromArgb(34, 138, 82) : Color.FromArgb(22, 108, 62)))
            g.FillRoundedRectangleSafe(bBrush, btnRect.X, btnRect.Y, btnRect.Width, btnRect.Height, 7f);
        using (var bPen = new Pen(Color.FromArgb(110, 250, 168), 1.6f))
            g.DrawRoundedRectangleSafe(bPen, btnRect.X, btnRect.Y, btnRect.Width, btnRect.Height, 7f);

        string btnLabel = L.T(
            "ОТКРЫТЬ РЕТРО-КОНСОЛЬ (5 ИГР)  •  Enter",
            "OPEN RETRO CONSOLE (5 GAMES)  •  Enter",
            "启动复古主机（5 款游戏） •  Enter");
        g.DrawString(btnLabel, fBtn, Brushes.White, btnRect, centerFmt);
    }

    // --- 1. «Ловец • ИМ-26» (винтажная ЖК-игра: лесной волк с корзинкой, куры и яйца) ---
    private void PaintFrameCatcher(Graphics g)
    {
        // Бордово-металлический корпус карманной консоли + серебристая рамка.
        using (var caseBg = new SolidBrush(Color.FromArgb(92, 30, 42)))
            g.FillRectangle(caseBg, 0, TopBarHeight, LogicalWidth, LogicalPlayHeight);
        using var silverFrame = new Pen(Color.FromArgb(205, 210, 218), 3f);
        g.DrawRoundedRectangleSafe(silverFrame, 12, TopBarHeight + 10, LogicalWidth - 24, LogicalPlayHeight - 20, 14f);

        var lcdRect = new Rectangle(28, TopBarHeight + 36, LogicalWidth - 56, LogicalPlayHeight - 68);
        using var lcdBg = new LinearGradientBrush(lcdRect, Color.FromArgb(194, 208, 170), Color.FromArgb(174, 190, 150), 90f);
        g.FillRoundedRectangleSafe(lcdBg, lcdRect.X, lcdRect.Y, lcdRect.Width, lcdRect.Height, 8f);
        using var lcdBorder = new Pen(Color.FromArgb(72, 82, 64), 2f);
        g.DrawRoundedRectangleSafe(lcdBorder, lcdRect.X, lcdRect.Y, lcdRect.Width, lcdRect.Height, 8f);

        using var brandFont = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        string brandTitle = L.T(
            "MAGICTRAY  •  ИМ-26 «ЛОВЕЦ КАДРОВ»",
            "MAGICTRAY  •  IM-26 FRAME CATCHER",
            "MAGICTRAY  •  IM-26 捕帧掌机");
        string gameModeLabel = L.T("ИГРА А", "GAME A", "游戏 A");
        g.DrawString(brandTitle, brandFont, Brushes.Gainsboro, 30, TopBarHeight + 14);
        var modeSize = g.MeasureString(gameModeLabel, brandFont);
        g.DrawString(gameModeLabel, brandFont, Brushes.Khaki, LogicalWidth - 28 - modeSize.Width, TopBarHeight + 14);

        using var lcdDark = new SolidBrush(Color.FromArgb(28, 38, 26));
        using var lcdLight = new SolidBrush(Color.FromArgb(184, 200, 162));
        using var lcdGhost = new SolidBrush(Color.FromArgb(24, 28, 38, 26));
        using var lcdGhostPen = new Pen(Color.FromArgb(28, 28, 38, 26), 2f);
        using var railPen = new Pen(Color.FromArgb(46, 58, 42), 3.5f);

        // Ненавязчивое ностальгическое клеймо на заднем стекле ЖК-экрана (под спрайтами).
        using (var stampBrush = new SolidBrush(Color.FromArgb(44, 28, 38, 26)))
        using (var stampFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var stampFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            string stamp = L.T("ЭЛЕКТРОНИКА • ЦЕНА 25₽", "POCKET LCD • MADE IN 1984", "电子掌机 • 童年 1984");
            g.DrawString(stamp, stampFont, stampBrush, new RectangleF(165f, lcdRect.Bottom - 23f, 250f, 16f), stampFmt);
        }

        // 7-сегментное табло счёта + «призрачные» сегменты 8888.
        DrawSevenSegNumber(g, lcdRect.Right - 108, lcdRect.Top + 10, _score, 4, lcdDark, lcdGhost);
        using var hudFont = new Font("Consolas", 12f, FontStyle.Bold, GraphicsUnit.Pixel);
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
            new(LogicalWidth - 212, TopBarHeight + 176),
            new(LogicalWidth - 212, TopBarHeight + 280)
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
        float cx = LogicalWidth / 2f;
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
        DrawLcdBrokenEgg(g, LogicalWidth - 140f, floorY, facingLeft: false, missRightActive ? lcdDark : lcdGhost, lcdLight);

        using var hintFont = new Font("Segoe UI", 11f, FontStyle.Regular, GraphicsUnit.Pixel);
        using var hintFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(L.T("Q / A / E / D, стрелки или мышь  •  P — пауза", "Q/A/E/D, arrows or mouse  •  P — pause", "Q/A/E/D、方向键或鼠标  •  P 暂停"),
            hintFont, Brushes.Gainsboro, new RectangleF(24f, LogicalHeight - 28f, LogicalWidth - 48f, 18f), hintFmt);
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
        using var bg = new LinearGradientBrush(new Rectangle(0, TopBarHeight, LogicalWidth, LogicalPlayHeight),
            Color.FromArgb(14, 10, 38), Color.FromArgb(42, 12, 62), 90f);
        g.FillRectangle(bg, 0, TopBarHeight, LogicalWidth, LogicalPlayHeight);

        // Полосатое неоновое солнце синтвейв 80-х на горизонте.
        float sunR = 64f, sunCx = LogicalWidth / 2f, sunCy = horizonY - 22f;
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
            if (gy <= LogicalHeight) g.DrawLine(gridPen, 0, gy, LogicalWidth, gy);
        }
        for (int col = -6; col <= 6; col++)
            g.DrawLine(gridPen, sunCx + col * 24f, horizonY, sunCx + col * 110f, LogicalHeight);

        // Тонкие CRT-сканлайны.
        using var scanPen = new Pen(Color.FromArgb(24, 0, 0, 0), 1f);
        for (int y = TopBarHeight; y < LogicalHeight; y += 4)
            g.DrawLine(scanPen, 0, y, LogicalWidth, y);

        // Тихий ностальгический силуэт аудиокассеты / VHS на левом краю горизонта.
        using (var retroPen = new Pen(Color.FromArgb(42, 244, 114, 182), 1.1f))
        using (var retroBrush = new SolidBrush(Color.FromArgb(42, 244, 114, 182)))
        using (var retroFont = new Font("Consolas", 9f, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            float cx0 = 32f, cy0 = horizonY - 38f;
            g.DrawRoundedRectangleSafe(retroPen, cx0, cy0, 58f, 34f, 3f);
            g.DrawRectangle(retroPen, cx0 + 7f, cy0 + 6f, 44f, 15f);
            g.DrawEllipse(retroPen, cx0 + 14f, cy0 + 9f, 8f, 8f);
            g.DrawEllipse(retroPen, cx0 + 36f, cy0 + 9f, 8f, 8f);
            g.DrawLine(retroPen, cx0 + 10f, cy0 + 34f, cx0 + 16f, cy0 + 27f);
            g.DrawLine(retroPen, cx0 + 48f, cy0 + 34f, cx0 + 42f, cy0 + 27f);
            g.DrawLine(retroPen, cx0 + 16f, cy0 + 27f, cx0 + 42f, cy0 + 27f);
            string label = L.T("МК-60 • A", "MIX '84 • A", "C-60 • A");
            g.DrawString(label, retroFont, retroBrush, cx0 + 6f, cy0 - 13f);
        }

        using var hudFont = new Font("Consolas", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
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
        using var capFont = new Font("Consolas", 10.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var capFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        foreach (var cap in _capsules)
        {
            var col = cap.IsWide ? Color.FromArgb(34, 211, 238) : Color.FromArgb(250, 204, 21);
            using var cb = new SolidBrush(col);
            g.FillRoundedRectangleSafe(cb, cap.X - 13, cap.Y - 7, 26, 14, 7f);
            g.DrawString(cap.IsWide ? "W" : "★", capFont, Brushes.Black, new RectangleF(cap.X - 13, cap.Y - 7, 26, 14), capFmt);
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
        float py = LogicalHeight - 38f;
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
        using var bg = new LinearGradientBrush(new Rectangle(0, TopBarHeight, LogicalWidth, LogicalPlayHeight),
            Color.FromArgb(76, 14, 20), Color.FromArgb(42, 8, 12), 90f);
        g.FillRectangle(bg, 0, TopBarHeight, LogicalWidth, LogicalPlayHeight);

        using var goldBrush = new SolidBrush(Color.FromArgb(248, 205, 82));
        using var hudFont = new Font("Consolas", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
        g.DrawString($"翡翠龙 JADE DRAGON   SCORE {_score:D3}   BEST {BestScore:D3}", hudFont, goldBrush, 20, TopBarHeight + 12);

        int cell = 20;
        int offX = (LogicalWidth - SnakeCols * cell) / 2;
        int offY = TopBarHeight + 50;
        int w = SnakeCols * cell, h = SnakeRows * cell;

        // Традиционная двойная золотая рамка с угловыми орнаментами.
        using var outerGold = new Pen(Color.FromArgb(225, 175, 58), 2.5f);
        using var innerGold = new Pen(Color.FromArgb(115, 225, 175, 58), 1f);
        g.DrawRectangle(outerGold, offX - 5, offY - 5, w + 10, h + 10);
        g.DrawRectangle(innerGold, offX - 1, offY - 1, w + 2, h + 2);
        foreach (var (cx0, cy0) in new[] { (offX - 5, offY - 5), (offX + w - 5, offY - 5), (offX - 5, offY + h - 5), (offX + w - 5, offY + h - 5) })
            g.DrawRectangle(outerGold, cx0, cy0, 10, 10);

        // Тонкая «шёлковая» печать-напутствие в правом нижнем углу поля (под змейкой).
        using (var sealPen = new Pen(Color.FromArgb(30, 255, 220, 120), 1f))
        using (var sealBrush = new SolidBrush(Color.FromArgb(30, 255, 220, 120)))
        using (var sealFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var sealFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            float sx = offX + w - 138f, sy = offY + h - 30f;
            g.DrawRectangle(sealPen, sx, sy, 22f, 22f);
            g.DrawRectangle(sealPen, sx + 2f, sy + 2f, 18f, 18f);
            g.DrawString(L.T("97", "97", "福"), sealFont, sealBrush, new RectangleF(sx, sy, 22f, 22f), sealFmt);
            g.DrawString(L.T("МОНОХРОМ 3310", "POCKET 3310", "吉祥如意"), sealFont, sealBrush, sx + 27f, sy + 5f);
        }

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

        // Нефритовый дракон: плавная 60 FPS интерполяция между клетками, рожки, усы и бесшовные повороты.
        var curSegments = _snake.ToList();
        int total = Math.Max(1, curSegments.Count);
        float sub = (_paused || _gameOver)
            ? 1f
            : Math.Clamp(_snakeTickCounter / (float)Math.Max(1, _snakeStepEvery), 0f, 1f);

        using var whiskerPen = new Pen(Color.FromArgb(248, 215, 95), 1.6f);
        for (int idx = total - 1; idx >= 0; idx--)
        {
            Point cur = curSegments[idx];
            Point prev = _prevSnake.Count > 0
                ? _prevSnake[Math.Min(idx, _prevSnake.Count - 1)]
                : cur;

            float fx = prev.X + (cur.X - prev.X) * sub;
            float fy = prev.Y + (cur.Y - prev.Y) * sub;

            float t = (float)idx / total;
            float inset = idx == total - 1 ? 4f : (idx == 0 ? 0.5f : 1.5f);
            var col = Color.FromArgb((int)(38 + t * 24), (int)(220 - t * 80), (int)(130 - t * 35));
            using var sb = new SolidBrush(col);

            // Заполняем угловой сустав, чтобы при резком повороте на 90° не было зазора между головой и шеей.
            if (idx > 0 && cur != prev && _prevSnake.Count > idx)
            {
                Point prevPrev = curSegments[idx - 1];
                if (prevPrev.X != cur.X && prevPrev.Y != cur.Y)
                {
                    var cornerRect = new RectangleF(offX + cur.X * cell + 1.5f, offY + cur.Y * cell + 1.5f, cell - 3f, cell - 3f);
                    g.FillRoundedRectangleSafe(sb, cornerRect.X, cornerRect.Y, cornerRect.Width, cornerRect.Height, 4f);
                }
            }

            var r = new RectangleF(offX + fx * cell + inset, offY + fy * cell + inset, cell - inset * 2f, cell - inset * 2f);
            g.FillRoundedRectangleSafe(sb, r.X, r.Y, r.Width, r.Height, idx == 0 ? 7f : 4f);

            if (idx == 0)
            {
                float hx = r.X + r.Width / 2f, hy = r.Y + r.Height / 2f;
                // Рожки и золотые усы дракона, ориентированные по фактическому направлению движения головы.
                float dx = cur.X - prev.X;
                float dy = cur.Y - prev.Y;
                if (Math.Abs(dx) < 0.01f && Math.Abs(dy) < 0.01f)
                {
                    dx = _snakeDir.X;
                    dy = _snakeDir.Y;
                }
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
        }
    }

    // --- 4. «ТЕТРА-БЛОК '89» (культовый ЖК-стиль карманного «Brick Game 9999-in-1») ---
    private void PaintTetraBlock(Graphics g)
    {
        // Тёмно-графитовый пластиковый корпус портативной приставки 90-х.
        using (var caseBg = new SolidBrush(Color.FromArgb(44, 48, 56)))
            g.FillRectangle(caseBg, 0, TopBarHeight, LogicalWidth, LogicalPlayHeight);
        using var bezelPen = new Pen(Color.FromArgb(232, 188, 52), 2.5f);
        g.DrawRoundedRectangleSafe(bezelPen, 16, TopBarHeight + 10, LogicalWidth - 32, LogicalPlayHeight - 20, 12f);

        using var logoFont = new Font("Segoe UI", 11.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        g.DrawString("BRICK-89  •  9999-IN-1  SUPER", logoFont, Brushes.Gold, 30, TopBarHeight + 14);

        // Оливково-зелёный ЖК-экран.
        var lcd = new Rectangle(34, TopBarHeight + 34, LogicalWidth - 68, LogicalPlayHeight - 54);
        using var lcdBg = new LinearGradientBrush(lcd, Color.FromArgb(182, 198, 160), Color.FromArgb(164, 182, 142), 90f);
        g.FillRoundedRectangleSafe(lcdBg, lcd.X, lcd.Y, lcd.Width, lcd.Height, 6f);
        using var lcdFrame = new Pen(Color.FromArgb(62, 74, 56), 2f);
        g.DrawRoundedRectangleSafe(lcdFrame, lcd.X, lcd.Y, lcd.Width, lcd.Height, 6f);

        // Тиснение на нижней пластиковой кромке корпуса (как на настоящей приставке 90-х).
        using (var moldBrush = new SolidBrush(Color.FromArgb(105, 112, 126)))
        using (var moldFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        using (var moldFmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
        {
            string moldText = L.T("9999-В-1  •  2×AA  •  КИРПИЧИК '89", "9999-IN-1  •  2×AA  •  BRICK GAME '89", "9999合一  •  2×AA  •  俄罗斯方块 '89");
            g.DrawString(moldText, moldFont, moldBrush, new RectangleF(34f, LogicalHeight - 20f, LogicalWidth - 68f, 14f), moldFmt);
        }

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
        using var fHdr = new Font("Consolas", 12.5f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var fSub = new Font("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);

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
            fSub, onBrush, new RectangleF(sideX, boardY + 232, lcd.Right - sideX - 10, lcd.Bottom - (boardY + 232) - 6));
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
        using (var spaceBg = new SolidBrush(Color.FromArgb(7, 9, 20)))
            g.FillRectangle(spaceBg, 0, TopBarHeight, LogicalWidth, LogicalPlayHeight);
        for (int i = 0; i < _stars.Length; i++)
        {
            int bright = 90 + ((_frameTick * 3 + i * 37) % 165);
            using var sb = new SolidBrush(i % 5 == 0 ? Color.FromArgb(bright, 255, 220, 150) : Color.FromArgb(bright, 190, 220, 255));
            g.FillRectangle(sb, _stars[i].X, _stars[i].Y, 2, 2);
        }

        // Далёкая планета Сатурн с кольцом на фоне.
        using var saturnBody = new SolidBrush(Color.FromArgb(55, 245, 190, 110));
        using var saturnRing = new Pen(Color.FromArgb(75, 210, 180, 130), 2.5f);
        g.FillEllipse(saturnBody, LogicalWidth - 110, TopBarHeight + 48, 34, 34);
        g.DrawArc(saturnRing, LogicalWidth - 126, TopBarHeight + 58, 66, 14, -20, 220);

        // Тихий пролёт исторического зонда/спутника на заднем плане глубокого космоса.
        using (var probePen = new Pen(Color.FromArgb(44, 148, 197, 255), 1.1f))
        using (var probeBrush = new SolidBrush(Color.FromArgb(44, 148, 197, 255)))
        using (var probeFont = new Font("Consolas", 9.5f, FontStyle.Bold, GraphicsUnit.Pixel))
        {
            float px = 48f + (_frameTick * 0.22f) % 360f;
            float py = TopBarHeight + 50f;
            g.DrawEllipse(probePen, px - 4f, py - 4f, 8f, 8f);
            g.DrawLine(probePen, px - 3f, py - 2f, px - 14f, py - 8f);
            g.DrawLine(probePen, px - 3f, py + 2f, px - 15f, py + 6f);
            g.DrawLine(probePen, px + 3f, py - 2f, px - 10f, py - 10f);
            g.DrawLine(probePen, px + 3f, py + 2f, px - 11f, py + 9f);
            g.DrawString(L.T("ПС-1", "VGR-1", "DFH-1"), probeFont, probeBrush, px + 8f, py - 6f);
        }

        using var hudFont = new Font("Consolas", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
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
        float sy = LogicalHeight - 34f;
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
