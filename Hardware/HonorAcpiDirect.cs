using System.Management;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Прямой вызов ACPI-WMI Honor из обычного пользовательского процесса:
/// OemWMIMethod.OemWMIfun, вход 64 байта `&lt;группа&gt; &lt;команда&gt; &lt;значение&gt;`.
/// Тем же путём идёт Honor PC Manager (снято хуком IWbemServices::ExecMethod
/// в MBAMessageCenter.exe).
///
/// Этот путь нужен там, где команда идёт в ответ на нажатие клавиши и обязана
/// отработать сразу: круг через привилегированную задачу стоит сотни
/// миллисекунд, и шаг яркости или индикатор микрофона заметно отставали бы.
/// Блок данных по умолчанию доступен только администраторам, поэтому право
/// вызывать его выдаётся текущему пользователю один раз - привилегированной
/// задачей. Разрешение выдаётся на весь блок, поэтому одной выдачи хватает
/// всем командам этого пути.
/// </summary>
internal static class HonorAcpiDirect
{
    private const string Namespace = @"root\WMI";
    private const string ClassName = "OemWMIMethod";
    private const string MethodName = "OemWMIfun";
    private const int InputLength = 64;

    // GUID блока данных ACPI-WMI (класс OemWMIMethod).
    private const string DataBlockGuid = "abbc0f5b-8ea1-11d1-a000-c90629100000";
    private const string SecurityKeyPath = @"SYSTEM\CurrentControlSet\Control\WMI\Security";

    private static readonly Lock Gate = new();
    private static ManagementObject? _method;
    private static bool _accessDenied;
    private static bool _grantRequested;

    /// <summary>
    /// Возвращает false, если прямой путь недоступен - вызывающий решает,
    /// чем его заменить: яркость откатывается на WmiSetBrightness,
    /// индикатор микрофона просто остаётся как есть.
    /// </summary>
    internal static bool TryCall(byte group, byte command, byte value)
    {
        lock (Gate)
        {
            if (_accessDenied)
                return false;

            try
            {
                return CallCore(group, command, value);
            }
            catch (Exception firstException)
            {
                if (IsAccessDenied(firstException))
                {
                    _accessDenied = true;
                    RequestAccessOnce();
                    return false;
                }

                if (firstException is ManagementException mex && mex.ErrorCode == ManagementStatus.Timedout)
                {
                    Reset();
                    AppLog.Error(
                        $"Honor ACPI direct command {group:X2} {command:X2} timed out",
                        firstException);
                    return false;
                }

                // Кэш мог устареть (перезапуск WMI) - одна повторная попытка с нуля.
                Reset();
                try
                {
                    return CallCore(group, command, value);
                }
                catch (Exception retryException)
                {
                    if (IsAccessDenied(retryException))
                    {
                        _accessDenied = true;
                        RequestAccessOnce();
                    }
                    else
                    {
                        Reset();
                    }
                    AppLog.Error(
                        $"Honor ACPI direct command {group:X2} {command:X2} unavailable",
                        retryException);
                    return false;
                }
            }
        }
    }

    private static bool IsAccessDenied(Exception ex)
        => ex is UnauthorizedAccessException
            || (ex is ManagementException mex && mex.ErrorCode == ManagementStatus.AccessDenied);

    private static bool CallCore(byte group, byte command, byte value)
    {
        _method ??= FindInstance();
        if (_method is null)
            return false;

        var input = new byte[InputLength];
        input[0] = group;
        input[1] = command;
        input[2] = value;

        // Параметры и ответ - COM-объекты WMI: без Dispose они держатся до
        // сборки мусора, а жест яркости вызывает метод десятки раз подряд.
        using var parameters = _method.GetMethodParameters(MethodName);
        parameters["u8Input"] = input;
        using var result = _method.InvokeMethod(MethodName, parameters, null);
        return true;
    }

    private static ManagementObject? FindInstance()
    {
        using var searcher = new ManagementObjectSearcher(Namespace, $"SELECT * FROM {ClassName}");
        using var results = searcher.Get();
        return HonorWmiSession.SelectInstance(results.Cast<ManagementObject>());
    }

    private static void Reset()
    {
        _method?.Dispose();
        _method = null;
    }

    // Один раз за сеанс просит привилегированную задачу выдать текущему пользователю
    // право вызывать блок данных. После успеха путь снова становится доступен.
    private static void RequestAccessOnce()
    {
        if (_grantRequested)
            return;
        _grantRequested = true;

        _ = Task.Run(() =>
        {
            try
            {
                if (!PrivilegedHardware.TryRunGrantBrightnessAccessTask())
                    return;
            }
            catch (Exception exception)
            {
                // В том числе отказ от запроса UAC: остаётся запасной путь яркости.
                AppLog.Error("Could not grant Honor ACPI direct access", exception);
                return;
            }
            lock (Gate)
            {
                _accessDenied = false;
                Reset();
            }
            AppLog.Info("Honor ACPI direct access granted");
        });
    }

    private const int UserDirectAccessMask = 0x2001f;

    internal static byte[] MergeDirectAccessDescriptor(byte[]? existingBinary, SecurityIdentifier userSid)
    {
        CommonSecurityDescriptor csd;
        if (existingBinary is { Length: > 0 })
        {
            try
            {
                csd = new CommonSecurityDescriptor(isContainer: false, isDS: false, existingBinary, 0);
                if (!csd.IsDiscretionaryAclCanonical)
                    csd = CreateDefaultAdminDescriptor();
            }
            catch
            {
                csd = CreateDefaultAdminDescriptor();
            }
        }
        else
        {
            csd = CreateDefaultAdminDescriptor();
        }

        try
        {
            csd.DiscretionaryAcl ??= new DiscretionaryAcl(isContainer: false, isDS: false, capacity: 4);
            csd.DiscretionaryAcl.AddAccess(AccessControlType.Allow, userSid, UserDirectAccessMask, InheritanceFlags.None, PropagationFlags.None);
        }
        catch
        {
            csd = CreateDefaultAdminDescriptor();
            csd.DiscretionaryAcl!.AddAccess(AccessControlType.Allow, userSid, UserDirectAccessMask, InheritanceFlags.None, PropagationFlags.None);
        }

        var binary = new byte[csd.BinaryLength];
        csd.GetBinaryForm(binary, 0);
        return binary;
    }

    private static CommonSecurityDescriptor CreateDefaultAdminDescriptor()
        => new(isContainer: false, isDS: false, "O:BAG:BAD:(A;;0x1fffff;;;SY)(A;;0x1fffff;;;BA)");

    // Выполняется в привилегированном экземпляре приложения.
    internal static void GrantAccess()
    {
        var sid = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException(L.T("Не удалось определить SID пользователя.", "Could not determine user SID.", "无法获取当前用户 SID。"));

        using var key = Registry.LocalMachine.CreateSubKey(SecurityKeyPath, true)
            ?? throw new InvalidOperationException(L.T("Не удалось открыть ветку безопасности WMI.", "Could not open the WMI security registry key.", "无法打开 WMI 安全注册表项。"));

        var existing = key.GetValue(DataBlockGuid) as byte[];
        var binary = MergeDirectAccessDescriptor(existing, sid);
        key.SetValue(DataBlockGuid, binary, RegistryValueKind.Binary);
    }
}
