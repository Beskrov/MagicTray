using System.Collections.Specialized;
using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace MagicTray;

internal enum TargetKeyboardLayout
{
    None = 0,
    Russian = 1,
    English = 2
}

/// <summary>
/// Перевод раскладки выделенного текста (RU ↔ EN) и исправление случайного CapsLock / смена регистра
/// строго по горячей клавише пользователя (Win32 RegisterHotKey + SendInput).
/// Без фонового перехвата клавиатуры и без слежки за вводом; по умолчанию клавиши не назначены.
/// </summary>
internal sealed class TextLayoutSwitchService : IDisposable
{
    internal const int LayoutHotkeyId = 0x509B;
    internal const int CaseHotkeyId = 0x509C;

    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;

    private const uint InputKeyboard = 1;
    private const uint KeyeventfExtendedkey = 0x0001;
    private const uint KeyeventfKeyup = 0x0002;

    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkLeft = 0x25;
    private const ushort VkC = 0x43;
    private const ushort VkV = 0x56;
    private const ushort VkLWin = 0x5B;
    private const ushort VkRWin = 0x5C;
    private const ushort VkLShift = 0xA0;
    private const ushort VkRShift = 0xA1;
    private const ushort VkLControl = 0xA2;
    private const ushort VkRControl = 0xA3;
    private const ushort VkLMenu = 0xA4;
    private const ushort VkRMenu = 0xA5;

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;
    private const int ErrorAccessDenied = 5;

    private const uint WmInputLangChangeRequest = 0x0050;
    private const int PrimaryLangRussian = 0x19;
    private const int PrimaryLangEnglish = 0x09;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int nBuff, [Out] IntPtr[]? lpList);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, out uint tokenInformation, int tokenInformationLength, out int returnLength);

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
        [FieldOffset(8)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private enum ConversionDirection
    {
        ToRussian,
        ToEnglish
    }

    private static readonly Dictionary<char, char> EnToRuMap = BuildEnToRuMap();
    private static readonly Dictionary<char, char> RuToEnMap = BuildRuToEnMap(EnToRuMap);

    private readonly IntPtr _hwnd;
    private Action<string>? _notify;
    private bool _layoutRegistered;
    private bool _caseRegistered;
    private int _busy;
    private bool _disposed;

    internal static bool? LastLayoutHotkeyRegistered { get; private set; }
    internal static bool? LastCaseHotkeyRegistered { get; private set; }

    internal bool LayoutHotkeyActive => _layoutRegistered;
    internal bool LayoutHotkeyConflicted => GetHotkeyConflict(isCaseAction: false).HasConflict;
    internal bool CaseHotkeyActive => _caseRegistered;
    internal bool CaseHotkeyConflicted => GetHotkeyConflict(isCaseAction: true).HasConflict;

    internal CustomHotkeyManager.HotkeyValidationResult GetHotkeyConflict(bool isCaseAction)
    {
        uint mods = isCaseAction ? HardwareSettings.TextCaseHotkeyModifiers : HardwareSettings.TextLayoutHotkeyModifiers;
        uint key = isCaseAction ? HardwareSettings.TextCaseHotkeyKey : HardwareSettings.TextLayoutHotkeyKey;
        if (key == 0 || (mods == 0 && !IsStandaloneKeyAllowed((Keys)key)))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);

        if (CustomHotkeyManager.TryGetReservedShortcutReason(mods, key, out string? reservedReason))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.ReservedSystemOrEditor, reservedReason);

        string ownerKey = isCaseAction ? "text_case" : "text_layout";
        if (CustomHotkeyManager.TryFindInternalMagicTrayOwner(mods, key, ownerKey, out string? internalOwner))
            return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.UsedByMagicTray, internalOwner);

        bool registered = isCaseAction ? _caseRegistered : _layoutRegistered;
        if (!registered)
        {
            return new CustomHotkeyManager.HotkeyValidationResult(
                CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp,
                L.T("Другая программа в Windows", "Another app in Windows", "Windows 中的其他程序"));
        }

        return new CustomHotkeyManager.HotkeyValidationResult(CustomHotkeyManager.HotkeyConflictKind.None, null);
    }

    internal TextLayoutSwitchService(IntPtr messageWindowHandle)
    {
        _hwnd = messageWindowHandle;
        RegisterHotkeys();
    }

    internal void SetNotifier(Action<string> notify) => _notify = notify;

    private static Dictionary<char, char> BuildEnToRuMap() => new()
    {
        ['`'] = 'ё', ['~'] = 'Ё',
        ['q'] = 'й', ['w'] = 'ц', ['e'] = 'у', ['r'] = 'к', ['t'] = 'е', ['y'] = 'н', ['u'] = 'г', ['i'] = 'ш', ['o'] = 'щ', ['p'] = 'з', ['['] = 'х', [']'] = 'ъ',
        ['a'] = 'ф', ['s'] = 'ы', ['d'] = 'в', ['f'] = 'а', ['g'] = 'п', ['h'] = 'р', ['j'] = 'о', ['k'] = 'л', ['l'] = 'д', [';'] = 'ж', ['\''] = 'э',
        ['z'] = 'я', ['x'] = 'ч', ['c'] = 'с', ['v'] = 'м', ['b'] = 'и', ['n'] = 'т', ['m'] = 'ь', [','] = 'б', ['.'] = 'ю', ['/'] = '.',
        ['Q'] = 'Й', ['W'] = 'Ц', ['E'] = 'У', ['R'] = 'К', ['T'] = 'Е', ['Y'] = 'Н', ['U'] = 'Г', ['I'] = 'Ш', ['O'] = 'Щ', ['P'] = 'З', ['{'] = 'Х', ['}'] = 'Ъ',
        ['A'] = 'Ф', ['S'] = 'Ы', ['D'] = 'В', ['F'] = 'А', ['G'] = 'П', ['H'] = 'Р', ['J'] = 'О', ['K'] = 'Л', ['L'] = 'Д', [':'] = 'Ж', ['"'] = 'Э',
        ['Z'] = 'Я', ['X'] = 'Ч', ['C'] = 'С', ['V'] = 'М', ['B'] = 'И', ['N'] = 'Т', ['M'] = 'Ь', ['<'] = 'Б', ['>'] = 'Ю', ['?'] = ',',
        ['@'] = '"', ['#'] = '№', ['$'] = ';', ['^'] = ':', ['&'] = '?'
    };

    private static Dictionary<char, char> BuildRuToEnMap(Dictionary<char, char> enToRu)
    {
        var map = new Dictionary<char, char>(enToRu.Count);
        foreach (var (en, ru) in enToRu)
            map[ru] = en;
        return map;
    }

    private static bool IsCyrillicLetter(char ch)
        => (ch >= 'А' && ch <= 'Я') || (ch >= 'а' && ch <= 'я') || ch == 'Ё' || ch == 'ё';

    private static bool IsLatinLetter(char ch)
        => (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');

    internal static string ConvertLayout(string input, out TargetKeyboardLayout targetLayout)
    {
        targetLayout = TargetKeyboardLayout.None;
        if (string.IsNullOrEmpty(input))
            return input;

        int totalCyr = 0;
        int totalLat = 0;
        foreach (char ch in input)
        {
            if (IsCyrillicLetter(ch)) totalCyr++;
            else if (IsLatinLetter(ch)) totalLat++;
        }

        ConversionDirection globalFallback = totalCyr > totalLat
            ? ConversionDirection.ToEnglish
            : ConversionDirection.ToRussian;
        ConversionDirection lastDirection = globalFallback;

        var sb = new StringBuilder(input.Length);
        int toRuLetters = 0;
        int toEnLetters = 0;
        int i = 0;

        while (i < input.Length)
        {
            if (char.IsWhiteSpace(input[i]))
            {
                sb.Append(input[i]);
                i++;
                continue;
            }

            int start = i;
            int tokenCyr = 0;
            int tokenLat = 0;
            while (i < input.Length && !char.IsWhiteSpace(input[i]))
            {
                char ch = input[i];
                if (IsCyrillicLetter(ch)) tokenCyr++;
                else if (IsLatinLetter(ch)) tokenLat++;
                i++;
            }

            ConversionDirection dir;
            if (tokenCyr > 0 && tokenLat == 0)
                dir = ConversionDirection.ToEnglish;
            else if (tokenLat > 0 && tokenCyr == 0)
                dir = ConversionDirection.ToRussian;
            else if (tokenCyr > 0 || tokenLat > 0)
                dir = tokenCyr >= tokenLat ? ConversionDirection.ToEnglish : ConversionDirection.ToRussian;
            else
                dir = lastDirection;

            lastDirection = dir;
            var map = dir == ConversionDirection.ToRussian ? EnToRuMap : RuToEnMap;
            for (int j = start; j < i; j++)
            {
                char ch = input[j];
                if (map.TryGetValue(ch, out char mapped))
                {
                    sb.Append(mapped);
                    if (dir == ConversionDirection.ToRussian)
                    {
                        if (IsLatinLetter(ch)) toRuLetters++;
                    }
                    else
                    {
                        if (IsCyrillicLetter(ch)) toEnLetters++;
                    }
                }
                else
                {
                    sb.Append(ch);
                }
            }
        }

        if (toRuLetters > toEnLetters)
            targetLayout = TargetKeyboardLayout.Russian;
        else if (toEnLetters > toRuLetters)
            targetLayout = TargetKeyboardLayout.English;
        else if (totalLat > 0 || totalCyr > 0)
            targetLayout = totalLat >= totalCyr ? TargetKeyboardLayout.Russian : TargetKeyboardLayout.English;

        return sb.ToString();
    }

    internal static bool IsInvertedCapsLock(string input)
    {
        if (string.IsNullOrEmpty(input))
            return false;

        bool firstSeen = false;
        bool firstLower = false;
        int restLetters = 0;
        int restUpper = 0;

        foreach (char ch in input)
        {
            if (!char.IsLetter(ch))
                continue;

            if (!firstSeen)
            {
                firstSeen = true;
                firstLower = char.IsLower(ch);
                if (!firstLower)
                    return false;
            }
            else
            {
                restLetters++;
                if (char.IsUpper(ch))
                    restUpper++;
            }
        }

        return firstSeen && firstLower && restUpper >= 1 && restUpper * 10 >= restLetters * 7;
    }

    internal static string CycleCase(string input)
    {
        if (string.IsNullOrEmpty(input))
            return input;

        bool hasUpper = false;
        bool hasLower = false;
        foreach (char ch in input)
        {
            if (!char.IsLetter(ch))
                continue;
            if (char.IsUpper(ch)) hasUpper = true;
            else if (char.IsLower(ch)) hasLower = true;
        }

        if (!hasUpper && !hasLower)
            return input;

        if (IsInvertedCapsLock(input))
            return ToSentenceCase(input);
        if (hasUpper && !hasLower)
            return ToSentenceCase(input);
        if (hasLower && !hasUpper)
            return input.ToUpper(CultureInfo.CurrentCulture);
        return input.ToLower(CultureInfo.CurrentCulture);
    }

    private static string ToSentenceCase(string input)
    {
        var sb = new StringBuilder(input.Length);
        bool capNext = true;
        foreach (char ch in input)
        {
            if (char.IsLetter(ch))
            {
                sb.Append(capNext
                    ? char.ToUpper(ch, CultureInfo.CurrentCulture)
                    : char.ToLower(ch, CultureInfo.CurrentCulture));
                capNext = false;
            }
            else
            {
                sb.Append(ch);
                if (ch is '.' or '!' or '?' or '\r' or '\n')
                    capNext = true;
            }
        }
        return sb.ToString();
    }

    internal static bool IsStandaloneKeyAllowed(Keys key)
        => key is Keys.Pause or Keys.Scroll or Keys.Insert || (key >= Keys.F1 && key <= Keys.F24);

    internal static string FormatHotkeyLabel(uint mods, uint key)
    {
        if (key == 0)
            return L.T("Не назначено", "Not assigned", "未设置");

        if (mods == 0 && !IsStandaloneKeyAllowed((Keys)key))
            return L.T("Не назначено", "Not assigned", "未设置");

        var parts = new List<string>(4);
        if ((mods & ModControl) != 0) parts.Add("Ctrl");
        if ((mods & ModAlt) != 0) parts.Add("Alt");
        if ((mods & ModShift) != 0) parts.Add("Shift");

        parts.Add(CustomHotkeyManager.FormatKeyName((Keys)key));
        return string.Join(" + ", parts);
    }

    internal bool RegisterHotkeys()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return false;

        if (_layoutRegistered)
        {
            _ = UnregisterHotKey(_hwnd, LayoutHotkeyId);
            _layoutRegistered = false;
        }
        if (_caseRegistered)
        {
            _ = UnregisterHotKey(_hwnd, CaseHotkeyId);
            _caseRegistered = false;
        }

        uint layoutMods = HardwareSettings.TextLayoutHotkeyModifiers;
        uint layoutKey = HardwareSettings.TextLayoutHotkeyKey;
        if (layoutKey != 0
            && (layoutMods != 0 || IsStandaloneKeyAllowed((Keys)layoutKey))
            && !CustomHotkeyManager.TryGetReservedShortcutReason(layoutMods, layoutKey, out _))
        {
            _layoutRegistered = RegisterHotKey(_hwnd, LayoutHotkeyId, layoutMods | ModNoRepeat, layoutKey);
        }
        LastLayoutHotkeyRegistered = layoutKey == 0 ? null : _layoutRegistered;

        uint caseMods = HardwareSettings.TextCaseHotkeyModifiers;
        uint caseKey = HardwareSettings.TextCaseHotkeyKey;
        if (caseKey != 0
            && (caseMods != 0 || IsStandaloneKeyAllowed((Keys)caseKey))
            && !CustomHotkeyManager.TryGetReservedShortcutReason(caseMods, caseKey, out _))
        {
            _caseRegistered = RegisterHotKey(_hwnd, CaseHotkeyId, caseMods | ModNoRepeat, caseKey);
        }
        LastCaseHotkeyRegistered = caseKey == 0 ? null : _caseRegistered;

        return true;
    }

    internal void SuspendHotkeys()
    {
        if (_disposed || _hwnd == IntPtr.Zero)
            return;
        if (_layoutRegistered)
        {
            _ = UnregisterHotKey(_hwnd, LayoutHotkeyId);
            _layoutRegistered = false;
        }
        if (_caseRegistered)
        {
            _ = UnregisterHotKey(_hwnd, CaseHotkeyId);
            _caseRegistered = false;
        }
    }

    private bool ProbeHotkeyAvailability(bool isCaseAction, uint mods, uint key)
    {
        if (_disposed || _hwnd == IntPtr.Zero || key == 0 || (mods == 0 && !IsStandaloneKeyAllowed((Keys)key)))
            return true;

        int id = isCaseAction ? CaseHotkeyId : LayoutHotkeyId;
        bool wasRegistered = isCaseAction ? _caseRegistered : _layoutRegistered;
        if (wasRegistered)
        {
            _ = UnregisterHotKey(_hwnd, id);
            if (isCaseAction) _caseRegistered = false;
            else _layoutRegistered = false;
        }

        bool free = RegisterHotKey(_hwnd, id, mods | ModNoRepeat, key);
        if (free)
            _ = UnregisterHotKey(_hwnd, id);

        if (wasRegistered)
            _ = RegisterHotkeys();

        return free;
    }

    internal bool HandleHotkeyMessage(int id)
    {
        if (_disposed)
            return false;

        if (id == LayoutHotkeyId && _layoutRegistered)
        {
            TriggerLayoutConvert();
            return true;
        }
        if (id == CaseHotkeyId && _caseRegistered)
        {
            TriggerCaseCycle();
            return true;
        }
        return false;
    }

    internal void TriggerLayoutConvert() => _ = TransformSelectionAsync(caseOnly: false);

    internal void TriggerCaseCycle() => _ = TransformSelectionAsync(caseOnly: true);

    private async Task TransformSelectionAsync(bool caseOnly)
    {
        if (_disposed || Interlocked.Exchange(ref _busy, 1) != 0)
            return;

        ClipboardSnapshot? savedClipboard = null;
        bool clipboardModified = false;
        try
        {
            if (IsForegroundWindowHigherIntegrity())
            {
                _notify?.Invoke(L.T(
                    "Активное окно запущено от Администратора — Windows блокирует замену текста из обычного процесса. Нажмите «🛡» в Пульте, чтобы перезапустить MagicTray от Администратора.",
                    "The active window is running as Administrator — Windows blocks text replacement from a standard process. Click \"🛡\" in Control Deck to elevate MagicTray.",
                    "当前窗口以管理员权限运行，Windows 阻止普通进程替换文本。请点击控制台中的「🛡」以管理员身份重启 MagicTray。"));
                return;
            }

            uint triggerVk = caseOnly ? HardwareSettings.TextCaseHotkeyKey : HardwareSettings.TextLayoutHotkeyKey;
            await WaitForModifierReleaseAsync(triggerVk);
            ReleaseStuckModifiers();

            savedClipboard = CaptureClipboardSnapshot();

            uint seq0 = GetClipboardSequenceNumber();
            SendKeyChord(VkControl, VkC);

            bool copied = await WaitClipboardSequenceChangeAsync(seq0, 280);
            if (GetClipboardSequenceNumber() != seq0)
                clipboardModified = true;
            if (!copied && HardwareSettings.TextLayoutLastWordFallback)
            {
                SendCtrlShiftLeft();
                await Task.Delay(60);
                uint seq1 = GetClipboardSequenceNumber();
                SendKeyChord(VkControl, VkC);
                copied = await WaitClipboardSequenceChangeAsync(seq1, 280);
                if (GetClipboardSequenceNumber() != seq1)
                    clipboardModified = true;
            }

            if (!copied || !Clipboard.ContainsText())
                return;

            string original = Clipboard.GetText();
            if (string.IsNullOrEmpty(original))
                return;

            TargetKeyboardLayout targetLayout = TargetKeyboardLayout.None;
            string converted = caseOnly
                ? CycleCase(original)
                : ConvertLayout(original, out targetLayout);

            if (string.IsNullOrEmpty(converted) || string.Equals(converted, original, StringComparison.Ordinal))
            {
                if (!caseOnly && HardwareSettings.TextLayoutAutoSwitchKeyboard && targetLayout != TargetKeyboardLayout.None)
                    SwitchForegroundKeyboardLayout(targetLayout);
                return;
            }

            clipboardModified = true;
            SetClipboardTextNoHistory(converted);
            await Task.Delay(30);
            SendKeyChord(VkControl, VkV);
            await Task.Delay(220);

            if (!caseOnly && HardwareSettings.TextLayoutAutoSwitchKeyboard && targetLayout != TargetKeyboardLayout.None)
                SwitchForegroundKeyboardLayout(targetLayout);
        }
        catch (Exception ex)
        {
            AppLog.Error("Text layout/case transform failed", ex);
        }
        finally
        {
            if (savedClipboard is not null)
            {
                if (clipboardModified && !savedClipboard.CaptureFailed)
                    RestoreClipboardSnapshot(savedClipboard);
                savedClipboard.Dispose();
            }
            Interlocked.Exchange(ref _busy, 0);
        }
    }

    /// <summary>
    /// Проверяет Windows UIPI: обычный (не-админский) процесс не может отправлять SendInput
    /// в окно программы, запущенной от имени Администратора.
    /// </summary>
    internal static bool IsForegroundWindowHigherIntegrity()
    {
        if (ExtendedTools.IsAdmin())
            return false;

        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
                return false;

            _ = GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == (uint)Environment.ProcessId)
                return false;

            IntPtr hProc = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (hProc == IntPtr.Zero)
                return Marshal.GetLastWin32Error() == ErrorAccessDenied;

            try
            {
                if (!OpenProcessToken(hProc, TokenQuery, out IntPtr hTok))
                    return Marshal.GetLastWin32Error() == ErrorAccessDenied;

                try
                {
                    if (GetTokenInformation(hTok, TokenElevationClass, out uint elevated, sizeof(uint), out _))
                        return elevated != 0;
                    return false;
                }
                finally
                {
                    CloseHandle(hTok);
                }
            }
            finally
            {
                CloseHandle(hProc);
            }
        }
        catch
        {
            return false;
        }
    }

    private static async Task WaitForModifierReleaseAsync(uint triggerVk)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            bool triggerDown = triggerVk != 0 && (GetAsyncKeyState((int)triggerVk) & 0x8000) != 0;
            if (!IsAnyModifierPressed() && !triggerDown)
                break;
            await Task.Delay(15);
        }
    }

    private static bool IsAnyModifierPressed()
        => (GetAsyncKeyState(VkControl) & 0x8000) != 0
        || (GetAsyncKeyState(VkShift) & 0x8000) != 0
        || (GetAsyncKeyState(VkMenu) & 0x8000) != 0
        || (GetAsyncKeyState(VkLWin) & 0x8000) != 0
        || (GetAsyncKeyState(VkRWin) & 0x8000) != 0;

    private static INPUT MakeKeyInput(ushort vk, bool keyUp, bool extended = false)
    {
        uint flags = (keyUp ? KeyeventfKeyup : 0u) | (extended ? KeyeventfExtendedkey : 0u);
        return new INPUT
        {
            type = InputKeyboard,
            ki = new KEYBDINPUT
            {
                wVk = vk,
                wScan = (ushort)MapVirtualKeyW(vk, 0),
                dwFlags = flags
            }
        };
    }

    private static void ReleaseStuckModifiers()
    {
        var ups = new List<INPUT>(8);
        (ushort Vk, bool Extended)[] mods =
        [
            (VkLControl, false), (VkRControl, true),
            (VkLShift, false), (VkRShift, true),
            (VkLMenu, false), (VkRMenu, true),
            (VkLWin, true), (VkRWin, true)
        ];
        foreach (var (vk, ext) in mods)
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0)
                ups.Add(MakeKeyInput(vk, keyUp: true, extended: ext));
        }
        if (ups.Count > 0)
            _ = SendInput((uint)ups.Count, ups.ToArray(), Marshal.SizeOf<INPUT>());
    }

    private static void SendKeyChord(ushort modifierVk, ushort keyVk)
    {
        ushort actualMod = modifierVk == VkControl ? VkLControl : modifierVk;
        var inputs = new INPUT[]
        {
            MakeKeyInput(actualMod, keyUp: false),
            MakeKeyInput(keyVk, keyUp: false),
            MakeKeyInput(keyVk, keyUp: true),
            MakeKeyInput(actualMod, keyUp: true)
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static void SendCtrlShiftLeft()
    {
        var inputs = new INPUT[]
        {
            MakeKeyInput(VkLControl, keyUp: false),
            MakeKeyInput(VkLShift, keyUp: false),
            MakeKeyInput(VkLeft, keyUp: false, extended: true),
            MakeKeyInput(VkLeft, keyUp: true, extended: true),
            MakeKeyInput(VkLShift, keyUp: true),
            MakeKeyInput(VkLControl, keyUp: true)
        };
        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private static async Task<bool> WaitClipboardSequenceChangeAsync(uint initialSequence, int maxWaitMs)
    {
        int elapsed = 0;
        while (elapsed < maxWaitMs)
        {
            if (GetClipboardSequenceNumber() != initialSequence)
                return true;
            await Task.Delay(15);
            elapsed += 15;
        }
        return GetClipboardSequenceNumber() != initialSequence;
    }

    private static void SwitchForegroundKeyboardLayout(TargetKeyboardLayout target)
    {
        try
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero)
                return;

            int wantedLang = target == TargetKeyboardLayout.Russian ? PrimaryLangRussian : PrimaryLangEnglish;
            int count = GetKeyboardLayoutList(0, null);
            if (count <= 0)
                return;

            var list = new IntPtr[count];
            int filled = GetKeyboardLayoutList(count, list);
            for (int i = 0; i < filled; i++)
            {
                int primaryLang = (int)(list[i].ToInt64() & 0x3FF);
                if (primaryLang == wantedLang)
                {
                    _ = PostMessage(fg, WmInputLangChangeRequest, IntPtr.Zero, list[i]);
                    return;
                }
            }
        }
        catch
        {
        }
    }

    private sealed class ClipboardSnapshot : IDisposable
    {
        public string? Text { get; init; }
        public Bitmap? Image { get; init; }
        public StringCollection? FileDropList { get; init; }
        public bool WasEmpty { get; init; }
        public bool CaptureFailed { get; init; }

        public void Dispose() => Image?.Dispose();
    }

    private static ClipboardSnapshot CaptureClipboardSnapshot()
    {
        try
        {
            if (Clipboard.ContainsText())
                return new ClipboardSnapshot { Text = Clipboard.GetText() };
            if (Clipboard.ContainsImage())
            {
                using var img = Clipboard.GetImage();
                if (img is not null)
                    return new ClipboardSnapshot { Image = new Bitmap(img) };
            }
            if (Clipboard.ContainsFileDropList())
                return new ClipboardSnapshot { FileDropList = Clipboard.GetFileDropList() };

            var dataObj = Clipboard.GetDataObject();
            bool hasOtherFormats = dataObj is not null && dataObj.GetFormats(autoConvert: false).Length > 0;
            return new ClipboardSnapshot
            {
                WasEmpty = !hasOtherFormats,
                CaptureFailed = hasOtherFormats
            };
        }
        catch
        {
            return new ClipboardSnapshot { CaptureFailed = true };
        }
    }

    private static void SetClipboardTextNoHistory(string text)
    {
        try
        {
            var data = new DataObject();
            data.SetText(text);
            using var msHistory = new MemoryStream([0, 0, 0, 0]);
            using var msExclude = new MemoryStream([0, 0, 0, 0]);
            data.SetData("CanIncludeInClipboardHistory", msHistory);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", msExclude);
            Clipboard.SetDataObject(data, copy: true);
        }
        catch
        {
            try { Clipboard.SetText(text); } catch { }
        }
    }

    private static void RestoreClipboardSnapshot(ClipboardSnapshot snapshot)
    {
        try
        {
            if (snapshot.Text is not null)
            {
                SetClipboardTextNoHistory(snapshot.Text);
                return;
            }
            if (snapshot.Image is not null)
            {
                var data = new DataObject();
                data.SetImage(snapshot.Image);
                using var msHistory = new MemoryStream([0, 0, 0, 0]);
                data.SetData("CanIncludeInClipboardHistory", msHistory);
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            if (snapshot.FileDropList is { Count: > 0 })
            {
                var data = new DataObject();
                data.SetFileDropList(snapshot.FileDropList);
                using var msHistory = new MemoryStream([0, 0, 0, 0]);
                data.SetData("CanIncludeInClipboardHistory", msHistory);
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            if (snapshot.WasEmpty)
                Clipboard.Clear();
        }
        catch
        {
        }
    }

    internal Form BuildHotkeyPickerFormForTest(bool isCaseAction = false)
        => CreateHotkeyPickerForm(isCaseAction, owner: null, out _);

    private Form CreateHotkeyPickerForm(bool isCaseAction, IWin32Window? owner, out Func<(uint Mods, uint Key)> getPickedCombo)
    {
        var form = new Form
        {
            Text = isCaseAction
                ? L.T("Хоткей смены регистра (CapsLock)", "Letter case toggle hotkey (CapsLock)", "大小写切换快捷键 (CapsLock)")
                : L.T("Хоткей перевода раскладки (RU ↔ EN)", "Text layout switch hotkey (RU ↔ EN)", "文本布局转换快捷键 (RU ↔ EN)"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = owner is null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            TopMost = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            KeyPreview = true
        };
        form.Padding = ThemePalette.ScalePadding(form, 14);

        uint pickedMod = isCaseAction ? HardwareSettings.TextCaseHotkeyModifiers : HardwareSettings.TextLayoutHotkeyModifiers;
        uint pickedKey = isCaseAction ? HardwareSettings.TextCaseHotkeyKey : HardwareSettings.TextLayoutHotkeyKey;

        var root = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill
        };
        root.Controls.Add(new Label
        {
            Text = L.T(
                "Нажмите сочетание (Ctrl / Alt / Shift + клавиша)\nили одиночную клавишу: Pause/Break, ScrollLock, Insert, F1–F24:",
                "Press a shortcut (Ctrl / Alt / Shift + key)\nor standalone Pause/Break, ScrollLock, Insert, F1–F24:",
                "请按下组合键（Ctrl / Alt / Shift + 按键）\n或单独使用 Pause/Break、ScrollLock、Insert、F1–F24："),
            AutoSize = true,
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 8)
        });

        var box = new TextBox
        {
            Width = ThemePalette.Scale(form, 340),
            ReadOnly = true,
            TextAlign = HorizontalAlignment.Center,
            Font = ThemePalette.TitleFont,
            Text = FormatHotkeyLabel(pickedMod, pickedKey),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6)
        };
        var lblStatus = new Label
        {
            AutoSize = true,
            Font = ThemePalette.SmallFont,
            MaximumSize = new Size(ThemePalette.Scale(form, 340), 0),
            Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 10)
        };

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, WrapContents = true, AutoSize = true, MaximumSize = new Size(ThemePalette.Scale(form, 420), 0) };
        var btnSave = new Button { Text = L.T("Сохранить", "Save", "保存"), Tag = "primary", AutoSize = true, Padding = ThemePalette.ScalePadding(form, 12, 3, 12, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6), DialogResult = DialogResult.OK };
        var btnDisable = new Button { Text = L.T("Очистить (Выкл)", "Clear (Off)", "清除（关闭）"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 8, 6) };
        var btnCancel = new Button { Text = L.T("Отмена", "Cancel", "取消"), AutoSize = true, Padding = ThemePalette.ScalePadding(form, 10, 3, 10, 3), Margin = ThemePalette.ScalePadding(form, 0, 0, 0, 6), DialogResult = DialogResult.Cancel };
        btns.Controls.AddRange([btnSave, btnDisable, btnCancel]);

        string ownerKey = isCaseAction ? "text_case" : "text_layout";
        uint curMods = isCaseAction ? HardwareSettings.TextCaseHotkeyModifiers : HardwareSettings.TextLayoutHotkeyModifiers;
        uint curKey = isCaseAction ? HardwareSettings.TextCaseHotkeyKey : HardwareSettings.TextLayoutHotkeyKey;
        bool curReg = isCaseAction ? _caseRegistered : _layoutRegistered;

        void UpdateStatus()
        {
            if (pickedKey == 0 || (pickedMod == 0 && !IsStandaloneKeyAllowed((Keys)pickedKey)))
            {
                lblStatus.Text = L.T("Хоткей будет отключён.", "Hotkey will be disabled.", "快捷键将被禁用。");
                lblStatus.Tag = "muted";
                btnSave.Enabled = true;
            }
            else
            {
                var check = CustomHotkeyManager.ValidateCandidateHotkey(
                    pickedMod,
                    pickedKey,
                    ownerKey,
                    (m, k) => (curReg && (m & 0x000Fu) == (curMods & 0x000Fu) && k == curKey)
                        || ProbeHotkeyAvailability(isCaseAction, m, k));
                lblStatus.Text = CustomHotkeyManager.FormatValidationMessage(check);
                lblStatus.Tag = check.HasConflict ? "danger" : "success";
                btnSave.Enabled = check.Kind is CustomHotkeyManager.HotkeyConflictKind.None
                    or CustomHotkeyManager.HotkeyConflictKind.OccupiedByOtherApp;
            }
            ThemePalette.Apply(lblStatus);
            if (form.IsHandleCreated)
                ThemePalette.EnsureFormFitsContent(form);
        }

        btnDisable.Click += (_, _) =>
        {
            pickedMod = 0;
            pickedKey = 0;
            box.Text = FormatHotkeyLabel(0, 0);
            UpdateStatus();
        };

        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                form.DialogResult = DialogResult.Cancel;
                form.Close();
                return;
            }
            if (e.KeyCode == Keys.Return && !e.Control && !e.Alt && !e.Shift)
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                if (btnSave.Enabled)
                {
                    form.DialogResult = DialogResult.OK;
                    form.Close();
                }
                return;
            }

            e.SuppressKeyPress = true;
            e.Handled = true;
            if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
                return;

            uint mod = 0;
            if (e.Control) mod |= ModControl;
            if (e.Alt) mod |= ModAlt;
            if (e.Shift) mod |= ModShift;
            if (mod == 0 && !IsStandaloneKeyAllowed(e.KeyCode))
            {
                box.Text = L.T("Нужен Ctrl, Alt, Shift (или Pause / F1–F24)", "Requires Ctrl, Alt, Shift (or Pause / F1–F24)", "需要 Ctrl、Alt、Shift（或 Pause / F1–F24）");
                return;
            }

            pickedMod = mod;
            pickedKey = (uint)e.KeyCode;
            box.Text = FormatHotkeyLabel(pickedMod, pickedKey);
            UpdateStatus();
        };

        root.Controls.Add(box);
        root.Controls.Add(lblStatus);
        root.Controls.Add(btns);
        form.Controls.Add(root);
        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;
        UpdateStatus();
        ThemePalette.Apply(form);
        ThemePalette.ClampFormToWorkingArea(form);
        form.Shown += (_, _) => ThemePalette.EnsureFormFitsContent(form);
        form.DpiChanged += (_, _) => ThemePalette.EnsureFormFitsContent(form);

        getPickedCombo = () => (pickedMod, pickedKey);
        return form;
    }

    internal bool ShowHotkeyPickerDialog(bool isCaseAction, IWin32Window? owner = null)
    {
        using var captureSuspension = CustomHotkeyManager.SuspendAllHotkeysForCapture();
        using var form = CreateHotkeyPickerForm(isCaseAction, owner, out var getPickedCombo);

        if (ThemePalette.ShowDialogSafe(form, owner) == DialogResult.OK)
        {
            var (pickedMod, pickedKey) = getPickedCombo();
            if (isCaseAction)
            {
                HardwareSettings.TextCaseHotkeyModifiers = pickedMod;
                HardwareSettings.TextCaseHotkeyKey = pickedKey;
            }
            else
            {
                HardwareSettings.TextLayoutHotkeyModifiers = pickedMod;
                HardwareSettings.TextLayoutHotkeyKey = pickedKey;
            }

            RegisterHotkeys();
            bool conflicted = isCaseAction ? CaseHotkeyConflicted : LayoutHotkeyConflicted;
            if (conflicted)
            {
                _notify?.Invoke(L.T(
                    "Сочетание клавиш занято другой программой.",
                    "Shortcut is already in use by another app.",
                    "此快捷键已被其他程序占用。"));
            }
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_hwnd != IntPtr.Zero)
        {
            if (_layoutRegistered)
            {
                _ = UnregisterHotKey(_hwnd, LayoutHotkeyId);
                _layoutRegistered = false;
            }
            if (_caseRegistered)
            {
                _ = UnregisterHotKey(_hwnd, CaseHotkeyId);
                _caseRegistered = false;
            }
        }
    }
}
