using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Экспериментальное переключение сцен микрофона APO (HonorAPO / AwinicAPO) при наличии ключей драйвера.
/// </summary>
internal static class MicApoController
{
    private const string HonorApoPath = @"SOFTWARE\HonorAPO";
    private const string HonorMicValue = "MicSceneMode";
    private const string AwinicApoPath = @"SOFTWARE\AwinicAPO\mic";
    private const string AwinicMicValue = "mode";

    internal static readonly (int Id, string Ru, string En, string Zh)[] Scenes =
    [
        (0, "Стандарт (Авто)", "Standard (Auto)", "标准 (自动)"),
        (1, "Голос / Шумоподавление", "Voice Clarity / ENC", "清晰人声降噪"),
        (2, "Конференция 360°", "Conference 360°", "会议全向拾音"),
        (3, "Студия / Запись", "Studio / Raw", "录音室原声")
    ];

    internal static bool IsSupported() => DetectTargetKey() is not null;

    internal static int GetCurrentScene()
    {
        var target = DetectTargetKey();
        if (target is null)
            return HardwareSettings.ExperimentalMicApoScene;

        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(target.Value.Path, false);
            if (k?.GetValue(target.Value.ValueName) is int v)
                return Math.Clamp(v, 0, 3);
        }
        catch { }
        return HardwareSettings.ExperimentalMicApoScene;
    }

    internal static bool SetScene(int sceneId)
    {
        int clamped = Math.Clamp(sceneId, 0, 3);
        HardwareSettings.ExperimentalMicApoScene = clamped;
        var target = DetectTargetKey();
        if (target is null)
            return false;

        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(target.Value.Path, true);
            k?.SetValue(target.Value.ValueName, clamped, RegistryValueKind.DWord);
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("MicApoController.SetScene failed", ex);
            return false;
        }
    }

    private static (string Path, string ValueName)? DetectTargetKey()
    {
        try
        {
            using var hk = Registry.CurrentUser.OpenSubKey(HonorApoPath, false);
            if (hk?.GetValue(HonorMicValue) is not null)
                return (HonorApoPath, HonorMicValue);
            using var ak = Registry.CurrentUser.OpenSubKey(AwinicApoPath, false);
            if (ak is not null)
                return (AwinicApoPath, AwinicMicValue);
        }
        catch { }
        return null;
    }
}
