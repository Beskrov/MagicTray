using System.ComponentModel;
using System.Diagnostics;

namespace MagicTray;

/// <summary>
/// Общий сценарий применения аппаратной настройки из меню трея.
///
/// Сначала команда уходит фоновой задаче планировщика, которая уже работает
/// с правами администратора и не показывает запрос UAC. Если задача ещё
/// не установлена или не ответила, приложение перезапускается с повышением
/// прав: этот запуск и выполняет настройку, и регистрирует задачу на будущее.
/// </summary>
internal static class HardwareCommand
{
    /// <param name="tryPrivilegedTask">Попытка выполнить команду через фоновую задачу.</param>
    /// <param name="argument">Аргумент командной строки для запасного запуска с UAC.</param>
    /// <param name="value">Значение аргумента.</param>
    /// <param name="startFailedMessage">Сообщение, если процесс не удалось запустить.</param>
    /// <param name="onApplied">Вызывается только после успешного применения.</param>
    internal static async Task ApplyAsync(
        Func<Task<bool>> tryPrivilegedTask,
        string argument,
        string value,
        string startFailedMessage,
        Action onApplied)
    {
        using var _ = TrayCommandPopup.SuppressAutoCloseScope(postGraceMs: 500, restoreFocusOnExit: true);
        try
        {
            if (await tryPrivilegedTask() || await RunElevatedAsync(argument, value, startFailedMessage))
                onApplied();
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            // Пользователь отменил запрос UAC — сообщаем об отмене и не применяем состояние.
            PrivilegedHardware.NoteElevationDeclined();
            ExtendedTools.Notify(L.T(
                "Действие отменено: требуются права администратора.",
                "Action cancelled: administrator privileges are required.",
                "操作已取消：需要管理员权限。"));
        }
        catch (Exception exception)
        {
            MessageBox.Show(exception.Message, "MagicTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private static async Task<bool> RunElevatedAsync(string argument, string value, string startFailedMessage)
    {
        var executable = Environment.ProcessPath
            ?? throw new InvalidOperationException(L.T(
                "Не удалось определить путь к MagicTray.exe.",
                "Could not determine the path to MagicTray.exe.",
                "无法确定 MagicTray.exe 的路径。"));
        var startInfo = new ProcessStartInfo(executable)
        {
            UseShellExecute = true,
            Verb = "runas"
        };
        startInfo.ArgumentList.Add(argument);
        startInfo.ArgumentList.Add(value);

        using var process = await Task.Run(() => Process.Start(startInfo))
            ?? throw new InvalidOperationException(startFailedMessage);
        await process.WaitForExitAsync();
        if (process.ExitCode == 0)
            PrivilegedHardware.ResetElevationDeclined();
        return process.ExitCode == 0;
    }
}
