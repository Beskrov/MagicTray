namespace MagicTray;

/// <summary>
/// Единое подменю трея «Тачпад»: интенсивность виброотклика и жесты на краях экрана.
/// Обе группы живут в прошивке тачпада и переприменяются в одних и тех же точках.
/// </summary>
internal static class TouchpadMenu
{
    internal static void Build(NativePopupMenu menu)
    {
        menu.AddItem(L.T("Интенсивность вибрации", "Vibration strength", "振动强度"), null, enabled: false);
        TouchpadHapticsMenu.Build(menu);

        menu.AddSeparator();

        var sensSub = menu.AddSubMenu(
            L.T("Чувствительность нажатия", "Press sensitivity", "按压力度"),
            L.T("Порог силы нажатия на силовой тачпад Goodix.",
                "Click force threshold for the Goodix force touchpad.",
                "Goodix 压感触控板的按压灵敏度。"));
        var curSens = HardwareSettings.TouchpadPressSensitivity ?? TouchpadHapticsLevel.Medium;
        foreach (var (lvl, ru, en, zh) in new[]
        {
            (TouchpadHapticsLevel.Low, "Мягкое нажатие", "Light press", "轻按"),
            (TouchpadHapticsLevel.Medium, "Среднее", "Medium", "中等"),
            (TouchpadHapticsLevel.High, "Жёсткое нажатие", "Firm press", "重按")
        })
        {
            var target = lvl;
            sensSub.AddItem(L.T(ru, en, zh), () =>
            {
                try
                {
                    TouchpadHapticsController.SetPressSensitivity(target);
                    HardwareSettings.TouchpadPressSensitivity = target;
                }
                catch (Exception ex)
                {
                    AppLog.Error("Failed to set touchpad press sensitivity", ex);
                    MessageBox.Show(ex.Message, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }, @checked: curSens == target);
        }

        menu.AddSeparator();

        menu.AddItem(L.T("Жесты тачпада", "Touchpad gestures", "触控板手势"), null, enabled: false);
        TouchpadGesturesMenu.Build(menu);
    }
}
