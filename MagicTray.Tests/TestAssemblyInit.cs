using System.Runtime.CompilerServices;

namespace MagicTray.Tests;

internal static class TestAssemblyInit
{
    [ModuleInitializer]
    internal static void Init()
    {
        EasterEggForm.RetroSoundEngine.SuppressAudioOutput = true;
    }
}
