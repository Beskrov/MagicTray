using System.Runtime.InteropServices;

namespace MagicTray;

/// <summary>
/// Безопасное отключение встроенной матрицы ноутбука (для внешнего монитора
/// или удалённого управления с виртуальным дисплеем).
/// </summary>
internal static class InternalDisplayController
{
    private const uint SdcTopologyExtend = 0x00000004;
    private const uint SdcTopologyExternal = 0x00000008;
    private const uint SdcApply = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        IntPtr pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        uint flags);

    internal enum DisplayToggleAction
    {
        RestoreExtend,
        SwitchToExternalOnly,
        BlackoutSingleDisplay
    }

    private static bool _externalOnlyActive;
    internal static Action? BeforeDisplayTopologyChange;

    internal static void InvalidateCache()
    {
        var (hasBuiltIn, builtInActive) = ExtendedTools.DisplayColorManager.GetBuiltInPanelPresence();
        if (!hasBuiltIn || builtInActive)
            _externalOnlyActive = false;
    }

    internal static bool IsExternalOnlyActive
    {
        get
        {
            var (hasBuiltIn, builtInActive) = ExtendedTools.DisplayColorManager.GetBuiltInPanelPresence();
            if (builtInActive)
            {
                _externalOnlyActive = false;
                return false;
            }
            if (!hasBuiltIn)
            {
                _externalOnlyActive = false;
                return false;
            }
            return true;
        }
    }

    internal static DisplayToggleAction DecideAction(
        bool hasAnyBuiltInPanel,
        bool builtInPanelActive,
        int activeScreenCount,
        bool cachedExternalOnly)
    {
        // Если встроенная матрица ноутбука существует, но сейчас отключена
        // (после перезапуска MagicTray или переключения через Win+P),
        // всегда возвращаем расширенный рабочий стол вместо чёрной шторки на внешнем мониторе.
        if (hasAnyBuiltInPanel && !builtInPanelActive)
            return DisplayToggleAction.RestoreExtend;

        if (!hasAnyBuiltInPanel && cachedExternalOnly)
            return DisplayToggleAction.RestoreExtend;

        if (activeScreenCount >= 2)
            return DisplayToggleAction.SwitchToExternalOnly;

        return DisplayToggleAction.BlackoutSingleDisplay;
    }

    internal static void ToggleBuiltInDisplay(Action<string>? notify)
    {
        try
        {
            var (hasBuiltIn, builtInActive) = ExtendedTools.DisplayColorManager.GetBuiltInPanelPresence();
            var action = DecideAction(hasBuiltIn, builtInActive, Screen.AllScreens.Length, _externalOnlyActive);

            if (action == DisplayToggleAction.RestoreExtend)
            {
                BeforeDisplayTopologyChange?.Invoke();
                int res;
                using (TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                    res = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SdcTopologyExtend | SdcApply);
                if (res == 0)
                {
                    _externalOnlyActive = false;
                    notify?.Invoke(L.T(
                        "Встроенный экран ноутбука снова включён.",
                        "Built-in laptop display re-enabled.",
                        "笔记本内置屏幕已重新开启。"));
                    return;
                }

                // Не накладываем чёрную шторку на единственный активный внешний монитор,
                // если попытка включить встроенный экран не сработала.
                notify?.Invoke(L.T(
                    $"Не удалось включить встроенный экран (код {res}). Попробуйте Win + P → Расширить.",
                    $"Could not re-enable built-in display (code {res}). Try Win + P → Extend.",
                    $"无法重新开启内置屏幕（代码 {res}）。请尝试 Win + P → 扩展。"));
                return;
            }

            if (action == DisplayToggleAction.SwitchToExternalOnly)
            {
                BeforeDisplayTopologyChange?.Invoke();
                int res;
                using (TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 1500, restoreFocusOnExit: true))
                    res = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, SdcTopologyExternal | SdcApply);
                if (res == 0)
                {
                    _externalOnlyActive = true;
                    notify?.Invoke(L.T(
                        "Встроенный экран отключён (активен только внешний/виртуальный дисплей).",
                        "Built-in display turned off (external/virtual display only).",
                        "内置屏幕已关闭（仅使用外接/虚拟显示器）。"));
                    return;
                }
            }

            // Если подключён только встроенный экран — безопасно гасим подсветку (0%) + чёрный экран без ухода в сон,
            // чтобы пользователь не потерял изображение насовсем.
            CustomHotkeyManager.TriggerBuiltInScreenOff();
            notify?.Invoke(L.T(
                "Подключён только 1 экран: включён чёрный экран + яркость 0% (нажмите любую клавишу для возврата).",
                "Single display detected: blackout + 0% brightness enabled (press any key to wake).",
                "仅检测到单个屏幕：已开启黑屏 + 0% 亮度（按任意键恢复）。"));
        }
        catch (Exception ex)
        {
            AppLog.Error("ToggleBuiltInDisplay failed", ex);
            notify?.Invoke(L.T(
                $"Не удалось переключить встроенный экран: {ex.Message}",
                $"Failed to toggle built-in display: {ex.Message}",
                $"无法切换内置屏幕：{ex.Message}"));
        }
    }
}
