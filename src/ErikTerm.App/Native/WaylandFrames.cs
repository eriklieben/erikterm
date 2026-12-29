using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ErikTerm.App.Host;

namespace ErikTerm.App.Native;

/// <summary>
/// The compositor's frame callbacks for one window, which drive its <see cref="FrameClock"/>. For Vulkan on Wayland:
/// there a wait for vsync has no end while the window isn't shown, and SDL has no limit on it (it has for OpenGL).
/// SDL dispatches the callbacks on the main thread, as it reads its events.
/// </summary>
#pragma warning disable S6640 // libwayland-client is a C library: its listener is a table of function pointers
internal sealed unsafe partial class WaylandFrames : IDisposable
#pragma warning restore S6640
{
    private const string Lib = "libwayland-client.so.0", CallbackInterface = "wl_callback_interface";
    private const uint SurfaceFrame = 3; // wl_surface.frame

    /// <summary>struct wl_callback_listener: its one function. Never freed, as every callback uses it.</summary>
    private static readonly nint* s_listener = Listener();
    private static nint s_interface;

    private readonly nint _surface;
    private GCHandle _self;
    private nint _callback;

    public FrameClock Clock { get; }

    private WaylandFrames(nint surface, Action wake)
    {
        _surface = surface;
        _self = GCHandle.Alloc(this);
        Clock = new FrameClock(Ask, wake);
    }

    /// <summary>Null when the window isn't drawn with Vulkan on Wayland: vsync paces it.</summary>
    public static WaylandFrames? For(nint window, nint renderer, Action wake)
    {
        if (!OperatingSystem.IsLinux() || Sdl.GetRendererName(renderer) != "vulkan") return null;
        nint surface = Sdl.GetPointerProperty(Sdl.GetWindowProperties(window), "SDL.window.wayland.surface", 0);
        if (surface == 0) return null;
        if (s_interface == 0 && !(NativeLibrary.TryLoad(Lib, out nint lib) && NativeLibrary.TryGetExport(lib, CallbackInterface, out s_interface))) return null;
        return new WaylandFrames(surface, wake);
    }

    private static nint* Listener()
    {
        var listener = (nint*)NativeMemory.Alloc((nuint)sizeof(nint));
        *listener = (nint)(delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&Done;
        return listener;
    }

    /// <summary>Goes along with the surface's next commit, which presenting makes.</summary>
    private void Ask()
    {
        long newId = 0; // union wl_argument
        _callback = MarshalConstructor(_surface, SurfaceFrame, &newId, s_interface, GetVersion(_surface));
        if (_callback != 0) _ = AddListener(_callback, s_listener, GCHandle.ToIntPtr(_self));
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Done(nint self, nint callback, uint time)
    {
        if (GCHandle.FromIntPtr(self).Target is not WaylandFrames frames) return;
        frames.Forget();
        frames.Clock.Shown();
    }

    private void Forget()
    {
        if (_callback != 0) Destroy(_callback);
        _callback = 0;
    }

    /// <summary>Before the window goes, and its surface with it.</summary>
    public void Dispose()
    {
        Forget();
        if (_self.IsAllocated) _self.Free();
    }

    [LibraryImport(Lib, EntryPoint = "wl_proxy_marshal_array_constructor_versioned")]
    private static partial nint MarshalConstructor(nint proxy, uint opcode, long* args, nint type, uint version);

    [LibraryImport(Lib, EntryPoint = "wl_proxy_get_version")]
    private static partial uint GetVersion(nint proxy);

    [LibraryImport(Lib, EntryPoint = "wl_proxy_add_listener")]
    private static partial int AddListener(nint proxy, nint* listener, nint data);

    [LibraryImport(Lib, EntryPoint = "wl_proxy_destroy")]
    private static partial void Destroy(nint proxy);
}
