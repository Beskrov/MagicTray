using System.Management;

namespace MagicTray;

internal sealed class HonorWmiCommandException(int errorCode, string message) : InvalidOperationException(message)
{
    internal int ErrorCode { get; } = errorCode;
}

/// <summary>
/// Reusable HONOR BIOS WMI connection. Connecting to the scope and locating the
/// OemWMIMethod instance is expensive, so a single session can be shared across
/// several commands (e.g. one sensor refresh) instead of reconnecting per call.
/// </summary>
internal sealed class HonorWmiSession : IDisposable
{
    // Экземпляров OemWMIMethod бывает два (HWMI_0 и HWMI_1), а порядок перечисления
    // WMI ничем не гарантирован. PC Manager обращается к HWMI_0.
    private const string PreferredInstance = "HWMI_0";

    private ManagementObject? _instance;

    /// <summary>Выбирает индекс HWMI_0, а если его нет - 0 (или -1 для пустого списка).</summary>
    internal static int SelectInstanceIndex(IReadOnlyList<string?> instanceNames)
    {
        if (instanceNames.Count == 0)
            return -1;

        for (int i = 0; i < instanceNames.Count; i++)
        {
            if (instanceNames[i] is { } name
                && name.EndsWith(PreferredInstance, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return 0;
    }

    /// <summary>Выбирает HWMI_0, а если его нет - первый найденный экземпляр.</summary>
    internal static bool IsInterfacePresent()
    {
        try
        {
            var scope = new ManagementScope(@"\\.\root\wmi");
            scope.Options.Timeout = TimeSpan.FromSeconds(10);
            scope.Connect();
            var enumOptions = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10) };
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT InstanceName FROM OemWMIMethod"), enumOptions);
            using var instances = searcher.Get();
            return instances.Count > 0;
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.AccessDenied)
        {
            // Интерфейс OemWMIMethod есть, но доступ без прав администратора ограничен политикой WMI.
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal static ManagementObject? SelectInstance(IEnumerable<ManagementObject> instances)
    {
        var list = instances as IReadOnlyList<ManagementObject> ?? instances.ToList();
        if (list.Count == 0)
            return null;

        var names = new string?[list.Count];
        for (int i = 0; i < list.Count; i++)
            names[i] = list[i]["InstanceName"] as string;

        var index = SelectInstanceIndex(names);
        var selected = index >= 0 ? list[index] : null;
        for (int i = 0; i < list.Count; i++)
        {
            if (i != index)
                list[i].Dispose();
        }
        return selected;
    }

    private ManagementObject GetInstance()
    {
        if (_instance is not null)
            return _instance;

        var scope = new ManagementScope(@"\\.\root\wmi");
        scope.Options.EnablePrivileges = true;
        scope.Options.Timeout = TimeSpan.FromSeconds(10);
        scope.Connect();

        var enumOptions = new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10) };
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM OemWMIMethod"), enumOptions);
        using var instances = searcher.Get();
        return _instance = SelectInstance(instances.Cast<ManagementObject>())
            ?? throw new InvalidOperationException(L.T(
                "Интерфейс HONOR BIOS WMI не найден.",
                "HONOR BIOS WMI interface was not found.",
                "未找到 HONOR BIOS WMI 接口。"));
    }

    internal static bool IsAccessDeniedError(ManagementException exception)
        => exception.ErrorCode == ManagementStatus.AccessDenied;

    internal static bool IsTimeoutError(ManagementException exception)
        => exception.ErrorCode == ManagementStatus.Timedout;

    internal byte[] Call(ulong command, bool silentOnRejected = false)
    {
        _ = ProcessEfficiency.OptWmiThreadOutOfEfficiencyMode();

        Exception? lastError = null;

        for (var attempt = 0; attempt < 2; attempt++)
        {
            bool invokeStarted = false;
            try
            {
                var instance = GetInstance();
                using var parameters = instance.GetMethodParameters("OemWMIfun");
                var input = new byte[64];
                BitConverter.GetBytes(command).CopyTo(input, 0);
                parameters["u8Input"] = input;
                var invokeOptions = new InvokeMethodOptions(null, TimeSpan.FromSeconds(10));
                invokeStarted = true;
                using var result = instance.InvokeMethod("OemWMIfun", parameters, invokeOptions);
                var output = (byte[]?)result?["u8Output"]
                    ?? throw new InvalidOperationException(L.T(
                        "BIOS не вернул ответ.",
                        "BIOS did not return a response.",
                        "BIOS 未返回响应。"));

                if (output.Length > 0 && output[0] == 0)
                    return output;

                // BIOS ответил отказом - команда дошла, повторять её незачем.
                var errorCode = output.Length > 0 ? output[0] : 255;
                lastError = new HonorWmiCommandException(errorCode, L.T(
                    $"BIOS отклонил команду (код {errorCode}).",
                    $"BIOS rejected the command (code {errorCode}).",
                    $"BIOS 拒绝了该命令（代码 {errorCode}）。"));
                break;
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new InvalidOperationException(L.T(
                    "Для обращения к HONOR BIOS нужны права администратора.",
                    "Administrator privileges are required to access HONOR BIOS.",
                    "访问 HONOR BIOS 需要管理员权限。"), exception);
            }
            catch (ManagementException exception) when (IsAccessDeniedError(exception))
            {
                throw new InvalidOperationException(L.T(
                    "Для обращения к HONOR BIOS нужны права администратора.",
                    "Administrator privileges are required to access HONOR BIOS.",
                    "访问 HONOR BIOS 需要管理员权限。"), exception);
            }
            catch (ManagementException exception)
            {
                lastError = new InvalidOperationException(L.T(
                    "Ошибка HONOR BIOS WMI: ",
                    "HONOR BIOS WMI error: ",
                    "HONOR BIOS WMI 错误：") + exception.Message, exception);
                // Drop the cached instance so the next attempt reconnects.
                _instance?.Dispose();
                _instance = null;
                // Do not retry InvokeMethod timeout: BIOS write may already have taken effect.
                if (invokeStarted && IsTimeoutError(exception))
                    break;
            }
        }

        var finalError = lastError ?? new InvalidOperationException(L.T(
            "Команда BIOS не выполнена.",
            "BIOS command was not executed.",
            "BIOS 命令未执行。"));
        if (silentOnRejected && finalError is HonorWmiCommandException cmdEx)
            AppLog.Info($"BIOS capability probe 0x{command:X} not supported (code {cmdEx.ErrorCode})");
        else
            AppLog.Error($"HONOR WMI command 0x{command:X} failed", finalError);
        throw finalError;
    }

    public void Dispose()
    {
        _instance?.Dispose();
        _instance = null;
    }
}

internal static class HonorWmi
{
    internal static byte[] Call(ulong command, bool silentOnRejected = false)
    {
        using var session = new HonorWmiSession();
        return session.Call(command, silentOnRejected);
    }
}
