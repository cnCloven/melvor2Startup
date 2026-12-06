using System.Runtime.InteropServices;

namespace GodotPlugins.Game;

public static class Main
{
    [UnmanagedCallersOnly(EntryPoint = "godotsharp_game_main_init")]
    public static byte InitializeFromGameProject(nint godotDllHandle, nint outManagedCallbacks, nint unmanagedCallbacks, int unmanagedCallbacksSize)
        => MelvorLoader.Loader.Run(AppContext.BaseDirectory, godotDllHandle, outManagedCallbacks, unmanagedCallbacks, unmanagedCallbacksSize);
}
