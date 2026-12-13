using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MagicTray;

/// <summary>
/// Лёгкий встроенный хост системного движка Microsoft Edge WebView2 (EmbeddedBrowserWebView.dll)
/// через прямые COM-вызовы без сторонних NuGet-пакетов. Используется для боковой панели поиска справа.
/// </summary>
internal sealed unsafe class NativeWebView2Host : IDisposable
{
    private const string RuntimeClientId = "{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}";
    private const string EdgeClientId = "{56EB18F8-B008-4CBD-B6D2-8C97FE7E9062}";

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [ComImport, Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
    {
        [PreserveSig]
        int Invoke(int errorCode, IntPtr createdEnvironment);
    }

    [ComImport, Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
    {
        [PreserveSig]
        int Invoke(int errorCode, IntPtr createdController);
    }

    [ComImport, Guid("d4c185fe-c81c-4989-97af-2d3fa7ab5651"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2NewWindowRequestedEventHandler
    {
        [PreserveSig]
        int Invoke(IntPtr sender, IntPtr args);
    }

    [ComImport, Guid("3c067f9f-5388-4772-8b48-79f7ef1ab37c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICoreWebView2SourceChangedEventHandler
    {
        [PreserveSig]
        int Invoke(IntPtr sender, IntPtr args);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int CreateEnvInternalDelegate(
        [MarshalAs(UnmanagedType.U1)] bool checkEdgeInstall,
        int runtimeType,
        [MarshalAs(UnmanagedType.LPWStr)] string? userDataFolder,
        IntPtr environmentOptions,
        IntPtr environmentCreatedHandler);

    private sealed class EnvCompletedHandler(NativeWebView2Host owner)
        : ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler
    {
        public int Invoke(int errorCode, IntPtr createdEnvironment)
        {
            owner.OnEnvironmentCreated(errorCode, createdEnvironment);
            return 0;
        }
    }

    private sealed class ControllerCompletedHandler(NativeWebView2Host owner)
        : ICoreWebView2CreateCoreWebView2ControllerCompletedHandler
    {
        public int Invoke(int errorCode, IntPtr createdController)
        {
            owner.OnControllerCreated(errorCode, createdController);
            return 0;
        }
    }

    private sealed class NewWindowRequestedHandler(NativeWebView2Host owner)
        : ICoreWebView2NewWindowRequestedEventHandler
    {
        public int Invoke(IntPtr sender, IntPtr args)
        {
            owner.OnNewWindowRequested(args);
            return 0;
        }
    }

    private sealed class SourceChangedHandler(NativeWebView2Host owner)
        : ICoreWebView2SourceChangedEventHandler
    {
        public int Invoke(IntPtr sender, IntPtr args)
        {
            owner.OnSourceChanged();
            return 0;
        }
    }

    private static readonly object LoadGate = new();
    private static IntPtr _moduleHandle;
    private static CreateEnvInternalDelegate? _createEnvFn;

    private IntPtr _parentHwnd;
    private NativeRect _bounds;
    private string _pendingUrl = "about:blank";
    private TaskCompletionSource<bool>? _initTcs;

    private IntPtr _environment;
    private IntPtr _controller;
    private IntPtr _webView;
    private long _sourceChangedToken;
    private long _newWindowToken;

    private EnvCompletedHandler? _envHandler;
    private ControllerCompletedHandler? _ctrlHandler;
    private SourceChangedHandler? _sourceHandler;
    private NewWindowRequestedHandler? _newWindowHandler;

    private bool _disposed;

    internal event Action<string>? SourceChanged;

    internal bool IsReady => !_disposed && _controller != IntPtr.Zero && _webView != IntPtr.Zero;

    internal string CurrentUrl
    {
        get
        {
            if (!IsReady)
                return _pendingUrl;

            try
            {
                // ICoreWebView2: slot 4 = get_Source(out LPWSTR*)
                var getSourceFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_webView)[4];
                IntPtr strPtr = IntPtr.Zero;
                if (getSourceFn(_webView, &strPtr) == 0 && strPtr != IntPtr.Zero)
                {
                    try
                    {
                        return Marshal.PtrToStringUni(strPtr) ?? _pendingUrl;
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(strPtr);
                    }
                }
            }
            catch
            {
            }
            return _pendingUrl;
        }
    }

    internal bool CanGoBack
    {
        get
        {
            if (!IsReady) return false;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(_webView)[38];
            int val = 0;
            return fn(_webView, &val) == 0 && val != 0;
        }
    }

    internal bool CanGoForward
    {
        get
        {
            if (!IsReady) return false;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, int*, int>)Vtbl(_webView)[39];
            int val = 0;
            return fn(_webView, &val) == 0 && val != 0;
        }
    }

    internal static string? FindRuntimeDllPath(out int runtimeType)
    {
        runtimeType = 0;

        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] runtimeRegRoots =
        [
            $@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{RuntimeClientId}",
            $@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\EdgeUpdate\Clients\{RuntimeClientId}",
            $@"HKEY_CURRENT_USER\Software\Microsoft\EdgeUpdate\Clients\{RuntimeClientId}"
        ];

        foreach (string regKey in runtimeRegRoots)
        {
            string? pv = Registry.GetValue(regKey, "pv", null) as string;
            if (string.IsNullOrWhiteSpace(pv))
                continue;

            string[] candidates =
            [
                Path.Combine(pf86, "Microsoft", "EdgeWebView", "Application", pv, "EBWebView", "x64", "EmbeddedBrowserWebView.dll"),
                Path.Combine(localAppData, "Microsoft", "EdgeWebView", "Application", pv, "EBWebView", "x64", "EmbeddedBrowserWebView.dll")
            ];
            foreach (string c in candidates)
            {
                if (File.Exists(c))
                {
                    runtimeType = 0;
                    return c;
                }
            }
        }

        string[] runtimeAppDirs =
        [
            Path.Combine(pf86, "Microsoft", "EdgeWebView", "Application"),
            Path.Combine(localAppData, "Microsoft", "EdgeWebView", "Application")
        ];
        foreach (string appDir in runtimeAppDirs)
        {
            string? scanned = FindHighestVersionDll(appDir);
            if (scanned is not null)
            {
                runtimeType = 0;
                return scanned;
            }
        }

        string[] edgeRegRoots =
        [
            $@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{EdgeClientId}",
            $@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\EdgeUpdate\Clients\{EdgeClientId}"
        ];
        foreach (string regKey in edgeRegRoots)
        {
            string? pv = Registry.GetValue(regKey, "pv", null) as string;
            if (string.IsNullOrWhiteSpace(pv))
                continue;

            string[] edgeCandidates =
            [
                Path.Combine(pf86, "Microsoft", "Edge", "Application", pv, "EBWebView", "x64", "EmbeddedBrowserWebView.dll"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", pv, "EBWebView", "x64", "EmbeddedBrowserWebView.dll")
            ];
            foreach (string c in edgeCandidates)
            {
                if (File.Exists(c))
                {
                    runtimeType = 1;
                    return c;
                }
            }
        }

        string? edgeScanned = FindHighestVersionDll(Path.Combine(pf86, "Microsoft", "Edge", "Application"))
            ?? FindHighestVersionDll(Path.Combine(pf, "Microsoft", "Edge", "Application"));
        if (edgeScanned is not null)
        {
            runtimeType = 1;
            return edgeScanned;
        }

        return null;
    }

    private static string? FindHighestVersionDll(string appDir)
    {
        if (!Directory.Exists(appDir))
            return null;

        try
        {
            var dirs = Directory.GetDirectories(appDir);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = dirs.Length - 1; i >= 0; i--)
            {
                string dll = Path.Combine(dirs[i], "EBWebView", "x64", "EmbeddedBrowserWebView.dll");
                if (File.Exists(dll))
                    return dll;
            }
        }
        catch
        {
        }
        return null;
    }

    private static bool EnsureLoaded(out int runtimeType)
    {
        runtimeType = 0;
        lock (LoadGate)
        {
            string? dllPath = FindRuntimeDllPath(out runtimeType);
            if (_createEnvFn is not null)
                return dllPath is not null || _moduleHandle != IntPtr.Zero;

            if (dllPath is null)
                return false;

            if (!NativeLibrary.TryLoad(dllPath, out IntPtr mod) || mod == IntPtr.Zero)
                return false;

            if (!NativeLibrary.TryGetExport(mod, "CreateWebViewEnvironmentWithOptionsInternal", out IntPtr exportPtr) || exportPtr == IntPtr.Zero)
                return false;

            _moduleHandle = mod;
            _createEnvFn = Marshal.GetDelegateForFunctionPointer<CreateEnvInternalDelegate>(exportPtr);
            return true;
        }
    }

    internal static string GetUserDataFolder(bool isAdmin, string? userDataFolderOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(userDataFolderOverride))
            return userDataFolderOverride;

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "MagicTray",
            isAdmin ? "WebView2Search_Admin" : "WebView2Search");
    }

    internal Task<bool> InitializeAsync(
        IntPtr parentHwnd,
        Rectangle initialBounds,
        string initialUrl,
        string? userDataFolderOverride = null)
    {
        if (_disposed)
            return Task.FromResult(false);

        if (IsReady)
        {
            Resize(initialBounds);
            Navigate(initialUrl);
            return Task.FromResult(true);
        }

        _parentHwnd = parentHwnd;
        _bounds = ToNativeRect(initialBounds);
        _pendingUrl = string.IsNullOrWhiteSpace(initialUrl) ? "about:blank" : initialUrl;

        if (_initTcs is not null)
            return _initTcs.Task;

        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.None);
        _initTcs = tcs;

        if (!EnsureLoaded(out int runtimeType) || _createEnvFn is null)
        {
            tcs.TrySetResult(false);
            return tcs.Task;
        }

        string userDataFolder = GetUserDataFolder(ExtendedTools.IsAdmin(), userDataFolderOverride);
        try
        {
            Directory.CreateDirectory(userDataFolder);
        }
        catch
        {
        }

        _envHandler = new EnvCompletedHandler(this);
        IntPtr handlerPtr = Marshal.GetComInterfaceForObject<EnvCompletedHandler, ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler>(_envHandler);
        try
        {
            int hr = _createEnvFn(
                checkEdgeInstall: false,
                runtimeType: runtimeType,
                userDataFolder: userDataFolder,
                environmentOptions: IntPtr.Zero,
                environmentCreatedHandler: handlerPtr);

            if (hr != 0)
            {
                AppLog.Error($"NativeWebView2Host.CreateEnv HRESULT=0x{hr:X8}");
                tcs.TrySetResult(false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("NativeWebView2Host.InitializeAsync failed", ex);
            tcs.TrySetResult(false);
        }
        finally
        {
            Marshal.Release(handlerPtr);
        }

        return tcs.Task;
    }

    private void OnEnvironmentCreated(int errorCode, IntPtr createdEnvironment)
    {
        if (_disposed || errorCode != 0 || createdEnvironment == IntPtr.Zero)
        {
            if (errorCode != 0)
                AppLog.Error($"NativeWebView2Host.OnEnvironmentCreated failed HRESULT=0x{errorCode:X8}");
            _initTcs?.TrySetResult(false);
            return;
        }

        Marshal.AddRef(createdEnvironment);
        _environment = createdEnvironment;

        _ctrlHandler = new ControllerCompletedHandler(this);
        IntPtr ctrlHandlerPtr = Marshal.GetComInterfaceForObject<ControllerCompletedHandler, ICoreWebView2CreateCoreWebView2ControllerCompletedHandler>(_ctrlHandler);
        try
        {
            // ICoreWebView2Environment: slot 3 = CreateCoreWebView2Controller(HWND, handler*)
            var createCtrlFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)Vtbl(_environment)[3];
            int hr = createCtrlFn(_environment, _parentHwnd, ctrlHandlerPtr);
            if (hr != 0)
            {
                AppLog.Error($"NativeWebView2Host.CreateController HRESULT=0x{hr:X8}");
                _initTcs?.TrySetResult(false);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("NativeWebView2Host.OnEnvironmentCreated exception", ex);
            _initTcs?.TrySetResult(false);
        }
        finally
        {
            Marshal.Release(ctrlHandlerPtr);
        }
    }

    private void OnControllerCreated(int errorCode, IntPtr createdController)
    {
        if (_disposed || errorCode != 0 || createdController == IntPtr.Zero)
        {
            if (errorCode != 0)
                AppLog.Error($"NativeWebView2Host.OnControllerCreated failed HRESULT=0x{errorCode:X8}");
            _initTcs?.TrySetResult(false);
            return;
        }

        Marshal.AddRef(createdController);
        _controller = createdController;

        // ICoreWebView2Controller: slot 25 = get_CoreWebView2(out ICoreWebView2*)
        var getCoreFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(_controller)[25];
        IntPtr webViewPtr = IntPtr.Zero;
        int hrCore = getCoreFn(_controller, &webViewPtr);
        if (hrCore != 0 || webViewPtr == IntPtr.Zero)
        {
            AppLog.Error($"NativeWebView2Host.get_CoreWebView2 HRESULT=0x{hrCore:X8}");
            _initTcs?.TrySetResult(false);
            return;
        }

        _webView = webViewPtr;

        AttachEventHandlers();
        ApplyBounds(_bounds);
        SetVisible(true);
        Navigate(_pendingUrl);
        _initTcs?.TrySetResult(true);
    }

    private void AttachEventHandlers()
    {
        if (_webView == IntPtr.Zero)
            return;

        _sourceHandler = new SourceChangedHandler(this);
        IntPtr srcPtr = Marshal.GetComInterfaceForObject<SourceChangedHandler, ICoreWebView2SourceChangedEventHandler>(_sourceHandler);
        try
        {
            // ICoreWebView2: slot 11 = add_SourceChanged
            var addSrcFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)Vtbl(_webView)[11];
            long token = 0;
            if (addSrcFn(_webView, srcPtr, &token) == 0)
                _sourceChangedToken = token;
        }
        finally
        {
            Marshal.Release(srcPtr);
        }

        _newWindowHandler = new NewWindowRequestedHandler(this);
        IntPtr nwPtr = Marshal.GetComInterfaceForObject<NewWindowRequestedHandler, ICoreWebView2NewWindowRequestedEventHandler>(_newWindowHandler);
        try
        {
            // ICoreWebView2: slot 44 = add_NewWindowRequested
            var addNwFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, long*, int>)Vtbl(_webView)[44];
            long token = 0;
            if (addNwFn(_webView, nwPtr, &token) == 0)
                _newWindowToken = token;
        }
        finally
        {
            Marshal.Release(nwPtr);
        }
    }

    private void OnNewWindowRequested(IntPtr args)
    {
        if (_disposed || args == IntPtr.Zero || _webView == IntPtr.Zero)
            return;

        try
        {
            // ICoreWebView2NewWindowRequestedEventArgs: slot 3 = get_uri, slot 6 = put_Handled
            var getUriFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Vtbl(args)[3];
            var putHandledFn = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtbl(args)[6];
            _ = putHandledFn(args, 1);

            IntPtr uriPtr = IntPtr.Zero;
            if (getUriFn(args, &uriPtr) == 0 && uriPtr != IntPtr.Zero)
            {
                try
                {
                    string? uri = Marshal.PtrToStringUni(uriPtr);
                    if (!string.IsNullOrWhiteSpace(uri))
                        Navigate(uri);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(uriPtr);
                }
            }
        }
        catch
        {
        }
    }

    private void OnSourceChanged()
    {
        if (_disposed)
            return;
        string url = CurrentUrl;
        _pendingUrl = url;
        SourceChanged?.Invoke(url);
    }

    internal void Navigate(string url)
    {
        if (_disposed || string.IsNullOrWhiteSpace(url))
            return;

        _pendingUrl = url;
        if (_webView == IntPtr.Zero)
            return;

        IntPtr uriPtr = Marshal.StringToCoTaskMemUni(url);
        try
        {
            // ICoreWebView2: slot 5 = Navigate(LPCWSTR)
            var navFn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Vtbl(_webView)[5];
            _ = navFn(_webView, uriPtr);
        }
        finally
        {
            Marshal.FreeCoTaskMem(uriPtr);
        }
    }

    internal void GoBack()
    {
        if (!IsReady) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(_webView)[40];
        _ = fn(_webView);
    }

    internal void GoForward()
    {
        if (!IsReady) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(_webView)[41];
        _ = fn(_webView);
    }

    internal void Reload()
    {
        if (!IsReady) return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(_webView)[31];
        _ = fn(_webView);
    }

    internal void Resize(Rectangle bounds)
    {
        _bounds = ToNativeRect(bounds);
        if (_disposed || _controller == IntPtr.Zero)
            return;
        ApplyBounds(_bounds);
    }

    internal void SetVisible(bool visible)
    {
        if (_disposed || _controller == IntPtr.Zero)
            return;
        // ICoreWebView2Controller: slot 4 = put_IsVisible(BOOL)
        var visFn = (delegate* unmanaged[Stdcall]<IntPtr, int, int>)Vtbl(_controller)[4];
        _ = visFn(_controller, visible ? 1 : 0);
    }

    internal void NotifyParentMoved()
    {
        if (_disposed || _controller == IntPtr.Zero)
            return;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(_controller)[23];
        _ = fn(_controller);
    }

    private void ApplyBounds(NativeRect rect)
    {
        if (_controller == IntPtr.Zero)
            return;
        // ICoreWebView2Controller: slot 6 = put_Bounds(RECT)
        var boundsFn = (delegate* unmanaged[Stdcall]<IntPtr, NativeRect, int>)Vtbl(_controller)[6];
        _ = boundsFn(_controller, rect);
    }

    private static NativeRect ToNativeRect(Rectangle r) => new()
    {
        Left = r.Left,
        Top = r.Top,
        Right = Math.Max(r.Left + 1, r.Right),
        Bottom = Math.Max(r.Top + 1, r.Bottom)
    };

    private static void** Vtbl(IntPtr comPtr) => *(void***)comPtr;

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _initTcs?.TrySetResult(false);

        if (_webView != IntPtr.Zero)
        {
            if (_sourceChangedToken != 0)
            {
                try
                {
                    var remSrcFn = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)Vtbl(_webView)[12];
                    _ = remSrcFn(_webView, _sourceChangedToken);
                }
                catch { }
            }
            if (_newWindowToken != 0)
            {
                try
                {
                    var remNwFn = (delegate* unmanaged[Stdcall]<IntPtr, long, int>)Vtbl(_webView)[45];
                    _ = remNwFn(_webView, _newWindowToken);
                }
                catch { }
            }
            try { Marshal.Release(_webView); } catch { }
            _webView = IntPtr.Zero;
        }

        if (_controller != IntPtr.Zero)
        {
            try
            {
                // ICoreWebView2Controller: slot 24 = Close()
                var closeFn = (delegate* unmanaged[Stdcall]<IntPtr, int>)Vtbl(_controller)[24];
                _ = closeFn(_controller);
            }
            catch { }
            try { Marshal.Release(_controller); } catch { }
            _controller = IntPtr.Zero;
        }

        if (_environment != IntPtr.Zero)
        {
            try { Marshal.Release(_environment); } catch { }
            _environment = IntPtr.Zero;
        }

        _envHandler = null;
        _ctrlHandler = null;
        _sourceHandler = null;
        _newWindowHandler = null;
    }
}
