using System.Runtime.CompilerServices;

namespace MagicTray.Tests;

/// <summary>
/// Перенаправляет AppLog всех модульных тестов во временный файл в %TEMP%,
/// чтобы прогон dotnet test никогда не загрязнял пользовательский MagicTray.log.
/// </summary>
internal static class TestLogIsolation
{
    internal static string TestLogPath { get; } = Path.Combine(
        Path.GetTempPath(),
        "MagicTray.Tests.log");

    [ModuleInitializer]
    internal static void Initialize()
    {
        AppLog.SetLogFilePathForTests(TestLogPath);
    }
}
