using System.Runtime.InteropServices;

namespace GodotPlugins.Game;

public static class Main
{
    public static int Called;

    [UnmanagedCallersOnly(EntryPoint = "godotsharp_game_main_init")]
    private static byte InitializeFromGameProject(nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize)
    {
        Called = 42 + unmanagedCallbacksSize;
        return unmanagedCallbacksSize < 0 ? (byte)0 : (byte)1;
    }
}
