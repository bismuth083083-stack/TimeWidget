using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Foundation;
using Windows.Graphics.Effects;
using Windows.System;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace TimeWidget.Services;

internal sealed unsafe class LiveWidgetBackdrop : IDisposable
{
    private const float BlurStandardDeviation = 20.0f;

    private const int WS_POPUP = unchecked((int)0x80000000);
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int WM_ERASEBKGND = 0x0014;
    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int WM_WINDOWPOSCHANGED = 0x0047;
    private const int WM_NCHITTEST = 0x0084;
    private const int WM_DPICHANGED = 0x02E0;

    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_HIDEWINDOW = 0x0080;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;

    private const int DWMWA_USE_HOSTBACKDROPBRUSH = 17;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_BORDER_COLOR = 34;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    private const string BackdropClassName = "TimeWidgetDCompBackdropHost";

    private static readonly object ClassLock = new();
    private static bool _classRegistered;

    [ThreadStatic]
    private static IntPtr _dispatcherQueueController;
    [ThreadStatic]
    private static Compositor? _sharedCompositor;
    [ThreadStatic]
    private static CompositionEffectFactory? _sharedBlurFactory;

    private readonly Window _window;
    private readonly Border _card;
    private readonly HwndSource _foreground;
    private readonly DependencyPropertyDescriptor _layoutTransformDescriptor =
        DependencyPropertyDescriptor.FromProperty(FrameworkElement.LayoutTransformProperty, typeof(Border));
    private readonly DependencyPropertyDescriptor _cornerRadiusDescriptor =
        DependencyPropertyDescriptor.FromProperty(Border.CornerRadiusProperty, typeof(Border));

    private IntPtr _backdropHwnd;
    private DesktopWindowTarget? _target;
    private SpriteVisual? _visual;
    private CompositionBackdropBrush? _backdropBrush;
    private CompositionEffectBrush? _effectBrush;
    private CompositionRoundedRectangleGeometry? _clipGeometry;
    private CompositionGeometricClip? _clip;
    private (int Width, int Height, float Radius) _shape;
    private DispatcherOperation? _pending;
    private bool _disposed;

    public LiveWidgetBackdrop(Window window, Border card)
    {
        _window = window;
        _card = card;
        _foreground = (HwndSource)PresentationSource.FromVisual(window)!;

        try
        {
            EnsureWindowClassRegistered();
            EnsureCompositorAndEffectFactory();

            _backdropHwnd = CreateWindowExW(
                WS_EX_NOREDIRECTIONBITMAP | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT,
                BackdropClassName,
                "TimeWidget blur",
                WS_POPUP,
                0, 0, 1, 1,
                IntPtr.Zero,
                IntPtr.Zero,
                GetModuleHandleW(null),
                IntPtr.Zero);

            if (_backdropHwnd == IntPtr.Zero)
            {
                throw new InvalidOperationException($"CreateWindowExW failed with error {Marshal.GetLastWin32Error()}.");
            }

            // Enable Win11 HostBackdropBrush sampling on this Win32 popup HWND, and disable DWM's native
            // 8px corner rounding and border so CompositionRoundedRectangleGeometry owns the exact 16px clip.
            int useHostBackdrop = 1;
            DwmSetWindowAttribute(_backdropHwnd, DWMWA_USE_HOSTBACKDROPBRUSH, ref useHostBackdrop, sizeof(int));
            int doNotRound = DWMWCP_DONOTROUND;
            DwmSetWindowAttribute(_backdropHwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref doNotRound, sizeof(int));
            uint noBorder = DWMWA_COLOR_NONE;
            DwmSetWindowAttribute(_backdropHwnd, DWMWA_BORDER_COLOR, ref noBorder, sizeof(uint));

            Compositor compositor = _sharedCompositor!;
            _target = CreateDesktopWindowTarget(compositor, _backdropHwnd, isTopmost: false);

            _backdropBrush = compositor.CreateHostBackdropBrush();
            _effectBrush = _sharedBlurFactory!.CreateBrush();
            _effectBrush.SetSourceParameter("backdrop", _backdropBrush);

            _visual = compositor.CreateSpriteVisual();
            _visual.Brush = _effectBrush;

            _clipGeometry = compositor.CreateRoundedRectangleGeometry();
            _clip = compositor.CreateGeometricClip(_clipGeometry);
            _visual.Clip = _clip;

            _target.Root = _visual;

            _foreground.AddHook(ForegroundMessage);
            _card.SizeChanged += CardSizeChanged;
            _window.IsVisibleChanged += VisibilityChanged;
            _layoutTransformDescriptor.AddValueChanged(_card, OnCardPropertyChanged);
            _cornerRadiusDescriptor.AddValueChanged(_card, OnCardPropertyChanged);
            Update();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static void EnsureWindowClassRegistered()
    {
        if (_classRegistered) return;
        lock (ClassLock)
        {
            if (_classRegistered) return;
            fixed (char* classNamePtr = BackdropClassName)
            {
                WNDCLASSEXW wc = new()
                {
                    cbSize = (uint)sizeof(WNDCLASSEXW),
                    lpfnWndProc = &BackdropWndProc,
                    hInstance = GetModuleHandleW(null),
                    lpszClassName = classNamePtr
                };
                ushort atom = RegisterClassExW(ref wc);
                if (atom == 0)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                    {
                        throw new InvalidOperationException($"RegisterClassExW failed with error {err}.");
                    }
                }
            }
            _classRegistered = true;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static IntPtr BackdropWndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        return msg switch
        {
            WM_NCHITTEST => new IntPtr(-1), // HTTRANSPARENT
            WM_MOUSEACTIVATE => new IntPtr(3), // MA_NOACTIVATE
            WM_ERASEBKGND => new IntPtr(1),
            _ => DefWindowProcW(hwnd, msg, wParam, lParam)
        };
    }

    private static void EnsureCompositorAndEffectFactory()
    {
        if (_sharedCompositor is not null && _sharedBlurFactory is not null)
        {
            return;
        }

        if (DispatcherQueue.GetForCurrentThread() is null)
        {
            DispatcherQueueOptions options = new()
            {
                dwSize = sizeof(DispatcherQueueOptions),
                threadType = 2, // DQTYPE_THREAD_CURRENT
                apartmentType = 0 // DQTAT_COM_NONE (WPF UI thread is already STA)
            };
            int hr = CreateDispatcherQueueController(options, out IntPtr controller);
            if (hr < 0)
            {
                Marshal.ThrowExceptionForHR(hr);
            }
            _dispatcherQueueController = controller;
        }

        _sharedCompositor ??= new Compositor();
        if (_sharedBlurFactory is null)
        {
            IGraphicsEffect effect = GaussianBlurEffectInterop.Create(
                BlurStandardDeviation,
                optimization: 1u, // D2D1_GAUSSIANBLUR_OPTIMIZATION_BALANCED
                borderMode: 1u,   // D2D1_BORDER_MODE_HARD
                sourceName: "backdrop");
            CompositionEffectFactory factory = _sharedCompositor.CreateEffectFactory(effect);
            CompositionEffectFactoryLoadStatus status = factory.LoadStatus;
            if (status != CompositionEffectFactoryLoadStatus.Success && status != CompositionEffectFactoryLoadStatus.Pending)
            {
                Exception? inner = factory.ExtendedError;
                factory.Dispose();
                throw new InvalidOperationException(
                    $"Composition GaussianBlur effect failed to compile ({status}): {inner?.Message}", inner);
            }
            _sharedBlurFactory = factory;
        }
    }

    private static DesktopWindowTarget CreateDesktopWindowTarget(Compositor compositor, IntPtr hwnd, bool isTopmost)
    {
        IntPtr compAbi = MarshalInspectable<Compositor>.FromManaged(compositor);
        try
        {
            Guid iid = new("29E691FA-4567-4DCA-B319-D0F207EB6807"); // ICompositorDesktopInterop
            int hr = Marshal.QueryInterface(compAbi, in iid, out IntPtr interopPtr);
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
            try
            {
                IntPtr* vtbl = *(IntPtr**)interopPtr;
                var createTarget = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, out IntPtr, int>)vtbl[3];
                hr = createTarget(interopPtr, hwnd, isTopmost ? 1 : 0, out IntPtr targetAbi);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                try
                {
                    return MarshalInterface<DesktopWindowTarget>.FromAbi(targetAbi);
                }
                finally
                {
                    Marshal.Release(targetAbi);
                }
            }
            finally
            {
                Marshal.Release(interopPtr);
            }
        }
        finally
        {
            Marshal.Release(compAbi);
        }
    }

    private IntPtr ForegroundMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_WINDOWPOSCHANGED)
        {
            Update();
            ScheduleUpdate();
        }
        else if (message == WM_DPICHANGED)
        {
            ScheduleUpdate();
        }
        return IntPtr.Zero;
    }

    private void CardSizeChanged(object sender, SizeChangedEventArgs e) => ScheduleUpdate();
    private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => ScheduleUpdate();
    private void OnCardPropertyChanged(object? sender, EventArgs e) => ScheduleUpdate();

    private void ScheduleUpdate()
    {
        if (_disposed || _pending?.Status == DispatcherOperationStatus.Pending) return;
        _pending = _window.Dispatcher.InvokeAsync(Update, DispatcherPriority.Render);
    }

    private void Update()
    {
        if (_disposed || _backdropHwnd == IntPtr.Zero || _visual is null || _clipGeometry is null) return;

        if (!_window.IsVisible || _window.WindowState == WindowState.Minimized || !_card.IsLoaded
            || _card.ActualWidth <= 0 || _card.ActualHeight <= 0)
        {
            SetWindowPos(_backdropHwnd, IntPtr.Zero, 0, 0, 0, 0,
                SWP_HIDEWINDOW | SWP_NOACTIVATE | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER);
            return;
        }

        System.Windows.Point topLeft;
        System.Windows.Point bottomRight;
        try
        {
            topLeft = _card.PointToScreen(new System.Windows.Point(0, 0));
            bottomRight = _card.PointToScreen(new System.Windows.Point(_card.ActualWidth, _card.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return;
        }

        int x = (int)Math.Round(topLeft.X);
        int y = (int)Math.Round(topLeft.Y);
        int width = Math.Max(1, (int)Math.Round(bottomRight.X) - x);
        int height = Math.Max(1, (int)Math.Round(bottomRight.Y) - y);

        // PointToScreen includes both Mini Mode LayoutTransform scaling and per-monitor DPI scaling.
        double effectiveScaleX = (bottomRight.X - topLeft.X) / _card.ActualWidth;
        double effectiveScaleY = (bottomRight.Y - topLeft.Y) / _card.ActualHeight;
        double effectiveScale = Math.Min(effectiveScaleX, effectiveScaleY);
        float maxRadius = Math.Min(width, height) * 0.5f;
        float radiusPx = Math.Clamp((float)(_card.CornerRadius.TopLeft * effectiveScale), 0f, maxRadius);

        var shape = (width, height, radiusPx);
        if (_shape != shape)
        {
            Vector2 size = new(width, height);
            _visual.Size = size;
            _clipGeometry.Size = size;
            _clipGeometry.CornerRadius = new Vector2(radiusPx, radiusPx);
            _shape = shape;
        }

        SetWindowPos(_backdropHwnd, _foreground.Handle, x, y, width, height, SWP_SHOWWINDOW | SWP_NOACTIVATE);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _pending?.Abort();
        _card.SizeChanged -= CardSizeChanged;
        _window.IsVisibleChanged -= VisibilityChanged;
        _layoutTransformDescriptor.RemoveValueChanged(_card, OnCardPropertyChanged);
        _cornerRadiusDescriptor.RemoveValueChanged(_card, OnCardPropertyChanged);
        _foreground.RemoveHook(ForegroundMessage);

        if (_target is not null)
        {
            try { _target.Root = null; } catch { }
            _target.Dispose();
            _target = null;
        }

        _clip?.Dispose();
        _clip = null;
        _clipGeometry?.Dispose();
        _clipGeometry = null;
        _visual?.Dispose();
        _visual = null;
        _effectBrush?.Dispose();
        _effectBrush = null;
        _backdropBrush?.Dispose();
        _backdropBrush = null;

        if (_backdropHwnd != IntPtr.Zero)
        {
            DestroyWindow(_backdropHwnd);
            _backdropHwnd = IntPtr.Zero;
        }
    }

    /// <summary>
    /// Zero-dependency unmanaged COM implementation of IGraphicsEffect + IGraphicsEffectSource + IGraphicsEffectD2D1Interop
    /// targeting CLSID_D2D1GaussianBlur, avoiding CsWinRT [GeneratedComClass] / [ComImport] QI mismatches.
    /// </summary>
    private static unsafe class GaussianBlurEffectInterop
    {
        private static readonly Guid IidIUnknown = new("00000000-0000-0000-C000-000000000046");
        private static readonly Guid IidIInspectable = new("AF86E2E0-B12D-4C6A-9C5A-D7AA65101E90");
        private static readonly Guid IidIAgileObject = new("94EA2B94-E9CC-49E0-C0FF-EE64CA8F5B90");
        private static readonly Guid IidIGraphicsEffect = new("CB51C0CE-8FE6-4636-B202-861FAA07D8F3");
        private static readonly Guid IidIGraphicsEffectSource = new("2D8F9DDC-4339-4EB9-9216-F9DEB75658A2");
        private static readonly Guid IidIGraphicsEffectD2D1Interop = new("2FC57384-A068-44D7-A331-30982FCF7177");
        private static readonly Guid IidIPropertyValue = new("4BD682DD-7554-40E9-9A9B-82654EDE7E62");
        private static readonly Guid ClsidD2D1GaussianBlur = new("1FEB6D69-2FE6-4AC9-8C58-1D7F93E7A6A5");

        private const int S_OK = 0;
        private const int E_POINTER = unchecked((int)0x80004003);
        private const int E_NOINTERFACE = unchecked((int)0x80004002);
        private const int E_INVALIDARG = unchecked((int)0x80070057);
        private const int GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT = 1;

        private static readonly IntPtr EffectVtblPtr;
        private static readonly IntPtr InteropVtblPtr;

        static GaussianBlurEffectInterop()
        {
            IntPtr* effectVtbl = (IntPtr*)NativeMemory.Alloc(8, (nuint)sizeof(IntPtr));
            effectVtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, Guid*, void**, int>)&Effect_QueryInterface;
            effectVtbl[1] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, uint>)&Effect_AddRef;
            effectVtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, uint>)&Effect_Release;
            effectVtbl[3] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, uint*, Guid**, int>)&Effect_GetIids;
            effectVtbl[4] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, IntPtr*, int>)&Effect_GetRuntimeClassName;
            effectVtbl[5] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, int*, int>)&Effect_GetTrustLevel;
            effectVtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, IntPtr*, int>)&Effect_GetName;
            effectVtbl[7] = (IntPtr)(delegate* unmanaged[Stdcall]<NativeObject*, IntPtr, int>)&Effect_PutName;
            EffectVtblPtr = (IntPtr)effectVtbl;

            IntPtr* interopVtbl = (IntPtr*)NativeMemory.Alloc(9, (nuint)sizeof(IntPtr));
            interopVtbl[0] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, Guid*, void**, int>)&Interop_QueryInterface;
            interopVtbl[1] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint>)&Interop_AddRef;
            interopVtbl[2] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint>)&Interop_Release;
            interopVtbl[3] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, Guid*, int>)&Interop_GetEffectId;
            interopVtbl[4] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, char*, uint*, int*, int>)&Interop_GetNamedPropertyMapping;
            interopVtbl[5] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint*, int>)&Interop_GetPropertyCount;
            interopVtbl[6] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint, IntPtr*, int>)&Interop_GetProperty;
            interopVtbl[7] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint, IntPtr*, int>)&Interop_GetSource;
            interopVtbl[8] = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr*, uint*, int>)&Interop_GetSourceCount;
            InteropVtblPtr = (IntPtr)interopVtbl;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeObject
        {
            public IntPtr EffectVtbl;
            public IntPtr InteropVtbl;
            public int RefCount;
            public IntPtr NameHString;
            public IntPtr Prop0;   // IPropertyValue* (StandardDeviation: float)
            public IntPtr Prop1;   // IPropertyValue* (Optimization: uint)
            public IntPtr Prop2;   // IPropertyValue* (BorderMode: uint)
            public IntPtr Source0; // IGraphicsEffectSource*
        }

        public static IGraphicsEffect Create(float standardDeviation, uint optimization, uint borderMode, string sourceName)
        {
            NativeObject* obj = (NativeObject*)NativeMemory.AllocZeroed(1, (nuint)sizeof(NativeObject));
            obj->EffectVtbl = EffectVtblPtr;
            obj->InteropVtbl = InteropVtblPtr;
            obj->RefCount = 1;

            try
            {
                obj->Prop0 = CreatePropertyValueAbi(PropertyValue.CreateSingle(standardDeviation));
                obj->Prop1 = CreatePropertyValueAbi(PropertyValue.CreateUInt32(optimization));
                obj->Prop2 = CreatePropertyValueAbi(PropertyValue.CreateUInt32(borderMode));
                obj->Source0 = MarshalInterface<IGraphicsEffectSource>.FromManaged(new CompositionEffectSourceParameter(sourceName));

                // FromAbi AddRefs the unmanaged pointer; release our initial ref in finally.
                return MarshalInterface<IGraphicsEffect>.FromAbi((IntPtr)obj);
            }
            finally
            {
                ReleaseImpl(obj);
            }
        }

        private static IntPtr CreatePropertyValueAbi(object propValue)
        {
            IntPtr insp = MarshalInspectable<object>.FromManaged(propValue);
            try
            {
                Guid iid = IidIPropertyValue;
                int hr = Marshal.QueryInterface(insp, in iid, out IntPtr pv);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                return pv;
            }
            finally
            {
                Marshal.Release(insp);
            }
        }

        private static NativeObject* FromInterop(IntPtr* interopThis)
            => (NativeObject*)((byte*)interopThis - sizeof(IntPtr));

        private static int QueryInterfaceImpl(NativeObject* self, Guid* riid, void** ppv)
        {
            if (riid == null || ppv == null) return E_POINTER;
            Guid g = *riid;
            if (g == IidIUnknown || g == IidIInspectable || g == IidIAgileObject || g == IidIGraphicsEffect || g == IidIGraphicsEffectSource)
            {
                *ppv = self;
                AddRefImpl(self);
                return S_OK;
            }
            if (g == IidIGraphicsEffectD2D1Interop)
            {
                *ppv = &self->InteropVtbl;
                AddRefImpl(self);
                return S_OK;
            }
            *ppv = null;
            return E_NOINTERFACE;
        }

        private static uint AddRefImpl(NativeObject* self)
            => (uint)Interlocked.Increment(ref self->RefCount);

        private static uint ReleaseImpl(NativeObject* self)
        {
            uint rc = (uint)Interlocked.Decrement(ref self->RefCount);
            if (rc == 0)
            {
                if (self->NameHString != IntPtr.Zero) WindowsDeleteString(self->NameHString);
                if (self->Prop0 != IntPtr.Zero) Marshal.Release(self->Prop0);
                if (self->Prop1 != IntPtr.Zero) Marshal.Release(self->Prop1);
                if (self->Prop2 != IntPtr.Zero) Marshal.Release(self->Prop2);
                if (self->Source0 != IntPtr.Zero) Marshal.Release(self->Source0);
                NativeMemory.Free(self);
            }
            return rc;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Effect_QueryInterface(NativeObject* self, Guid* riid, void** ppv)
            => QueryInterfaceImpl(self, riid, ppv);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Effect_AddRef(NativeObject* self)
            => AddRefImpl(self);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Effect_Release(NativeObject* self)
            => ReleaseImpl(self);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Effect_GetIids(NativeObject* self, uint* count, Guid** iids)
        {
            if (count == null || iids == null) return E_POINTER;
            Guid* buf = (Guid*)Marshal.AllocCoTaskMem(2 * sizeof(Guid));
            buf[0] = IidIGraphicsEffect;
            buf[1] = IidIGraphicsEffectSource;
            *count = 2;
            *iids = buf;
            return S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Effect_GetRuntimeClassName(NativeObject* self, IntPtr* className)
        {
            if (className == null) return E_POINTER;
            const string name = "TimeWidget.GaussianBlurEffect";
            fixed (char* p = name)
            {
                return WindowsCreateString(p, (uint)name.Length, className);
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Effect_GetTrustLevel(NativeObject* self, int* trustLevel)
        {
            if (trustLevel == null) return E_POINTER;
            *trustLevel = 0; // BaseTrust
            return S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Effect_GetName(NativeObject* self, IntPtr* name)
        {
            if (name == null) return E_POINTER;
            if (self->NameHString == IntPtr.Zero)
            {
                *name = IntPtr.Zero;
                return S_OK;
            }
            return WindowsDuplicateString(self->NameHString, name);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Effect_PutName(NativeObject* self, IntPtr name)
        {
            if (self->NameHString != IntPtr.Zero)
            {
                WindowsDeleteString(self->NameHString);
                self->NameHString = IntPtr.Zero;
            }
            if (name == IntPtr.Zero) return S_OK;
            return WindowsDuplicateString(name, &self->NameHString);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_QueryInterface(IntPtr* interopThis, Guid* riid, void** ppv)
            => QueryInterfaceImpl(FromInterop(interopThis), riid, ppv);

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Interop_AddRef(IntPtr* interopThis)
            => AddRefImpl(FromInterop(interopThis));

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Interop_Release(IntPtr* interopThis)
            => ReleaseImpl(FromInterop(interopThis));

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_GetEffectId(IntPtr* interopThis, Guid* id)
        {
            if (id == null) return E_POINTER;
            *id = ClsidD2D1GaussianBlur;
            return S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_GetNamedPropertyMapping(IntPtr* interopThis, char* name, uint* index, int* mapping)
        {
            if (name == null || index == null || mapping == null) return E_POINTER;
            string? propName = Marshal.PtrToStringUni((IntPtr)name);
            switch (propName)
            {
                case "BlurAmount":
                case "StandardDeviation":
                    *index = 0;
                    *mapping = GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT;
                    return S_OK;
                case "Optimization":
                    *index = 1;
                    *mapping = GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT;
                    return S_OK;
                case "BorderMode":
                    *index = 2;
                    *mapping = GRAPHICS_EFFECT_PROPERTY_MAPPING_DIRECT;
                    return S_OK;
                default:
                    return E_INVALIDARG;
            }
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_GetPropertyCount(IntPtr* interopThis, uint* count)
        {
            if (count == null) return E_POINTER;
            *count = 3;
            return S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_GetProperty(IntPtr* interopThis, uint index, IntPtr* value)
        {
            if (value == null) return E_POINTER;
            NativeObject* self = FromInterop(interopThis);
            IntPtr ptr = index switch
            {
                0 => self->Prop0,
                1 => self->Prop1,
                2 => self->Prop2,
                _ => IntPtr.Zero
            };
            if (ptr == IntPtr.Zero)
            {
                *value = IntPtr.Zero;
                return E_INVALIDARG;
            }
            Marshal.AddRef(ptr);
            *value = ptr;
            return S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_GetSource(IntPtr* interopThis, uint index, IntPtr* source)
        {
            if (source == null) return E_POINTER;
            if (index != 0)
            {
                *source = IntPtr.Zero;
                return E_INVALIDARG;
            }
            NativeObject* self = FromInterop(interopThis);
            Marshal.AddRef(self->Source0);
            *source = self->Source0;
            return S_OK;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Interop_GetSourceCount(IntPtr* interopThis, uint* count)
        {
            if (count == null) return E_POINTER;
            *count = 1;
            return S_OK;
        }

        [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
        private static extern int WindowsCreateString(char* sourceString, uint length, IntPtr* hstring);

        [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
        private static extern int WindowsDuplicateString(IntPtr sourceString, IntPtr* newString);

        [DllImport("api-ms-win-core-winrt-string-l1-1-0.dll")]
        private static extern int WindowsDeleteString(IntPtr hstring);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int dwSize;
        public int threadType;
        public int apartmentType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, IntPtr> lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public char* lpszMenuName;
        public char* lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(DispatcherQueueOptions options, out IntPtr dispatcherQueueController);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref uint attrValue, int attrSize);
}
