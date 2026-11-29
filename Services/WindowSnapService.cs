using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace TimeWidget.Services;

public static class WindowSnapService
{
    private const double SnapDistance = 14;
    private const double WidgetGap = 12;
    private const double ScreenEdgeMargin = 12;
    private const int WmMoving = 0x0216;
    private const int WmExitSizeMove = 0x0232;

    /// <summary>
    /// Attaches real-time magnetic snapping (WM_MOVING) and live alignment guides to any widget window.
    /// Hold Alt while dragging to temporarily bypass magnetic snapping.
    /// </summary>
    public static void AttachLiveMagneticSnap(Window window, Border card)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source) return;

        IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMoving && lParam != IntPtr.Zero)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
                {
                    SnapGuideService.HideAll();
                    return IntPtr.Zero;
                }

                RECT rect = Marshal.PtrToStructure<RECT>(lParam);
                if (TryMagneticSnapRect(window, card, ref rect, out double? guideX, out double? guideY))
                {
                    Marshal.StructureToPtr(rect, lParam, false);
                }

                if (guideX.HasValue) SnapGuideService.ShowVertical(guideX.Value, autoHide: false);
                else SnapGuideService.HideVertical();

                if (guideY.HasValue) SnapGuideService.ShowHorizontal(guideY.Value, autoHide: false);
                else SnapGuideService.HideHorizontal();
            }
            else if (msg == WmExitSizeMove)
            {
                SnapGuideService.HideAll();
            }

            return IntPtr.Zero;
        }

        source.AddHook(Hook);
        window.Closed += (_, _) =>
        {
            source.RemoveHook(Hook);
            SnapGuideService.HideAll();
        };
    }

    private static bool TryMagneticSnapRect(Window movingWindow, Border card, ref RECT rectPx, out double? guideX, out double? guideY)
    {
        guideX = null;
        guideY = null;

        DpiScale dpi = VisualTreeHelper.GetDpi(movingWindow);
        double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;

        double winLeft = rectPx.Left / sx;
        double winTop = rectPx.Top / sy;
        double winWidth = (rectPx.Right - rectPx.Left) / sx;
        double winHeight = (rectPx.Bottom - rectPx.Top) / sy;

        Thickness inset = GetCardInsetsDip(card);
        Rect cardRect = new(
            winLeft + inset.Left,
            winTop + inset.Top,
            Math.Max(1, winWidth - inset.Left - inset.Right),
            Math.Max(1, winHeight - inset.Top - inset.Bottom));

        ComputeSnap(movingWindow, cardRect, out SnapCandidate? bestX, out SnapCandidate? bestY);

        bool changed = false;
        if (bestX.HasValue)
        {
            double snappedWinLeft = bestX.Value.TargetCardPos - inset.Left;
            int newLeftPx = (int)Math.Round(snappedWinLeft * sx);
            int widthPx = rectPx.Right - rectPx.Left;
            rectPx.Left = newLeftPx;
            rectPx.Right = newLeftPx + widthPx;
            guideX = bestX.Value.GuideLinePos;
            changed = true;
        }

        if (bestY.HasValue)
        {
            double snappedWinTop = bestY.Value.TargetCardPos - inset.Top;
            int newTopPx = (int)Math.Round(snappedWinTop * sy);
            int heightPx = rectPx.Bottom - rectPx.Top;
            rectPx.Top = newTopPx;
            rectPx.Bottom = newTopPx + heightPx;
            guideY = bestY.Value.GuideLinePos;
            changed = true;
        }

        return changed;
    }

    public static void SnapToScreen(Window window)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0)
        {
            KeepWindowOnScreen(window);
            return;
        }

        Thickness inset = GetCardInsetsDip(window.Content as Border);
        double width = GetWindowWidth(window);
        double height = GetWindowHeight(window);
        Rect cardRect = new(
            window.Left + inset.Left,
            window.Top + inset.Top,
            Math.Max(1, width - inset.Left - inset.Right),
            Math.Max(1, height - inset.Top - inset.Bottom));

        ComputeSnap(window, cardRect, out SnapCandidate? bestX, out SnapCandidate? bestY);

        if (bestX.HasValue) window.Left = bestX.Value.TargetCardPos - inset.Left;
        if (bestY.HasValue) window.Top = bestY.Value.TargetCardPos - inset.Top;

        KeepWindowOnScreen(window);
    }

    private static void ComputeSnap(Window movingWindow, Rect movingCard, out SnapCandidate? bestX, out SnapCandidate? bestY)
    {
        bestX = null;
        bestY = null;

        double mLeft = movingCard.Left;
        double mRight = movingCard.Right;
        double mCenterX = mLeft + movingCard.Width / 2;
        double mTop = movingCard.Top;
        double mBottom = movingCard.Bottom;
        double mCenterY = mTop + movingCard.Height / 2;

        // 1. Snap to other visible widgets (edge align, center align, and 12px uniform gap).
        foreach (Window other in Application.Current.Windows)
        {
            if (ReferenceEquals(movingWindow, other) || !other.IsVisible || !IsWidgetWindow(other)) continue;

            Rect oCard = GetCardRectDip(other);
            double oLeft = oCard.Left;
            double oRight = oCard.Right;
            double oCenterX = oLeft + oCard.Width / 2;
            double oTop = oCard.Top;
            double oBottom = oCard.Bottom;
            double oCenterY = oTop + oCard.Height / 2;

            // X alignment: Left-Left, Right-Right, CenterX-CenterX
            TryCandidate(ref bestX, mLeft, oLeft, oLeft, oLeft);
            TryCandidate(ref bestX, mRight, oRight, oRight - movingCard.Width, oRight);
            TryCandidate(ref bestX, mCenterX, oCenterX, oCenterX - movingCard.Width / 2, oCenterX);

            // X spacing (12px gap) & flush touch when vertically near
            if (RangesOverlap(mTop, mBottom, oTop, oBottom, 64))
            {
                TryCandidate(ref bestX, mLeft, oRight + WidgetGap, oRight + WidgetGap, oRight + WidgetGap / 2);
                TryCandidate(ref bestX, mRight, oLeft - WidgetGap, oLeft - WidgetGap - movingCard.Width, oLeft - WidgetGap / 2);
                TryCandidate(ref bestX, mLeft, oRight, oRight, oRight);
                TryCandidate(ref bestX, mRight, oLeft, oLeft - movingCard.Width, oLeft);
            }

            // Y alignment: Top-Top, Bottom-Bottom, CenterY-CenterY
            TryCandidate(ref bestY, mTop, oTop, oTop, oTop);
            TryCandidate(ref bestY, mBottom, oBottom, oBottom - movingCard.Height, oBottom);
            TryCandidate(ref bestY, mCenterY, oCenterY, oCenterY - movingCard.Height / 2, oCenterY);

            // Y spacing (12px gap) & flush touch when horizontally near
            if (RangesOverlap(mLeft, mRight, oLeft, oRight, 64))
            {
                TryCandidate(ref bestY, mTop, oBottom + WidgetGap, oBottom + WidgetGap, oBottom + WidgetGap / 2);
                TryCandidate(ref bestY, mBottom, oTop - WidgetGap, oTop - WidgetGap - movingCard.Height, oTop - WidgetGap / 2);
                TryCandidate(ref bestY, mTop, oBottom, oBottom, oBottom);
                TryCandidate(ref bestY, mBottom, oTop, oTop - movingCard.Height, oTop);
            }
        }

        // 2. Snap to current monitor work area edges & center.
        Rect workArea = GetMonitorWorkAreaDip(movingWindow);
        double waLeft = workArea.Left + ScreenEdgeMargin;
        double waRight = workArea.Right - ScreenEdgeMargin;
        double waTop = workArea.Top + ScreenEdgeMargin;
        double waBottom = workArea.Bottom - ScreenEdgeMargin;
        double waCenterX = workArea.Left + workArea.Width / 2;
        double waCenterY = workArea.Top + workArea.Height / 2;

        TryCandidate(ref bestX, mLeft, waLeft, waLeft, waLeft);
        TryCandidate(ref bestX, mRight, waRight, waRight - movingCard.Width, waRight);
        TryCandidate(ref bestX, mCenterX, waCenterX, waCenterX - movingCard.Width / 2, waCenterX);

        TryCandidate(ref bestY, mTop, waTop, waTop, waTop);
        TryCandidate(ref bestY, mBottom, waBottom, waBottom - movingCard.Height, waBottom);
        TryCandidate(ref bestY, mCenterY, waCenterY, waCenterY - movingCard.Height / 2, waCenterY);
    }

    public static void KeepWindowOnScreen(Window window)
    {
        Thickness inset = GetCardInsetsDip(window.Content as Border);
        double minLeft = SystemParameters.VirtualScreenLeft + ScreenEdgeMargin - inset.Left;
        double minTop = SystemParameters.VirtualScreenTop + ScreenEdgeMargin - inset.Top;
        double maxLeft = SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - GetWindowWidth(window) - ScreenEdgeMargin + inset.Right;
        double maxTop = SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - GetWindowHeight(window) - ScreenEdgeMargin + inset.Bottom;

        if (maxLeft >= minLeft) window.Left = Math.Clamp(window.Left, minLeft, maxLeft);
        if (maxTop >= minTop) window.Top = Math.Clamp(window.Top, minTop, maxTop);
    }

    public static void SnapResize(Window window)
    {
        Thickness inset = GetCardInsetsDip(window.Content as Border);
        double width = GetWindowWidth(window);
        double height = GetWindowHeight(window);
        double cardLeft = window.Left + inset.Left;
        double cardTop = window.Top + inset.Top;
        double cardRight = window.Left + width - inset.Right;
        double cardBottom = window.Top + height - inset.Bottom;
        double targetWidth = width;
        double targetHeight = height;
        double? verticalGuide = null;
        double? horizontalGuide = null;

        Rect workArea = GetMonitorWorkAreaDip(window);
        double screenRightTarget = workArea.Right - ScreenEdgeMargin;
        double screenBottomTarget = workArea.Bottom - ScreenEdgeMargin;

        if (IsNear(cardRight, screenRightTarget))
        {
            targetWidth = Math.Max(window.MinWidth, screenRightTarget - window.Left + inset.Right);
            verticalGuide = screenRightTarget;
        }

        if (IsNear(cardBottom, screenBottomTarget))
        {
            targetHeight = Math.Max(window.MinHeight, screenBottomTarget - window.Top + inset.Bottom);
            horizontalGuide = screenBottomTarget;
        }

        foreach (Window other in Application.Current.Windows)
        {
            if (ReferenceEquals(window, other) || !other.IsVisible || !IsWidgetWindow(other)) continue;

            Rect oCard = GetCardRectDip(other);
            if (RangesOverlap(cardTop, cardBottom, oCard.Top, oCard.Bottom, SnapDistance))
            {
                if (IsNear(cardRight, oCard.Right))
                {
                    targetWidth = Math.Max(window.MinWidth, oCard.Right - window.Left + inset.Right);
                    verticalGuide = oCard.Right;
                }
                else if (IsNear(cardRight, oCard.Left - WidgetGap))
                {
                    targetWidth = Math.Max(window.MinWidth, oCard.Left - WidgetGap - window.Left + inset.Right);
                    verticalGuide = oCard.Left - WidgetGap;
                }
            }

            if (RangesOverlap(cardLeft, cardRight, oCard.Left, oCard.Right, SnapDistance))
            {
                if (IsNear(cardBottom, oCard.Bottom))
                {
                    targetHeight = Math.Max(window.MinHeight, oCard.Bottom - window.Top + inset.Bottom);
                    horizontalGuide = oCard.Bottom;
                }
                else if (IsNear(cardBottom, oCard.Top - WidgetGap))
                {
                    targetHeight = Math.Max(window.MinHeight, oCard.Top - WidgetGap - window.Top + inset.Bottom);
                    horizontalGuide = oCard.Top - WidgetGap;
                }
            }
        }

        if (Math.Abs(targetWidth - width) > 0.5) window.Width = targetWidth;
        if (Math.Abs(targetHeight - height) > 0.5) window.Height = targetHeight;

        KeepWindowOnScreen(window);

        if (verticalGuide.HasValue) SnapGuideService.ShowVertical(verticalGuide.Value);
        if (horizontalGuide.HasValue) SnapGuideService.ShowHorizontal(horizontalGuide.Value);
    }

    private static Rect GetCardRectDip(Window window)
    {
        Thickness inset = GetCardInsetsDip(window.Content as Border);
        double w = GetWindowWidth(window);
        double h = GetWindowHeight(window);
        return new Rect(
            window.Left + inset.Left,
            window.Top + inset.Top,
            Math.Max(1, w - inset.Left - inset.Right),
            Math.Max(1, h - inset.Top - inset.Bottom));
    }

    private static Thickness GetCardInsetsDip(Border? card)
    {
        if (card is null) return new Thickness(14);
        double scaleX = 1.0, scaleY = 1.0;
        if (card.LayoutTransform is ScaleTransform st)
        {
            scaleX = st.ScaleX > 0 ? st.ScaleX : 1.0;
            scaleY = st.ScaleY > 0 ? st.ScaleY : 1.0;
        }
        return new Thickness(
            card.Margin.Left * scaleX,
            card.Margin.Top * scaleY,
            card.Margin.Right * scaleX,
            card.Margin.Bottom * scaleY);
    }

    private static Rect GetMonitorWorkAreaDip(Window window)
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                IntPtr monitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
                MONITORINFO info = new() { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
                {
                    DpiScale dpi = VisualTreeHelper.GetDpi(window);
                    double sx = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
                    double sy = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
                    return new Rect(
                        info.rcWork.Left / sx,
                        info.rcWork.Top / sy,
                        (info.rcWork.Right - info.rcWork.Left) / sx,
                        (info.rcWork.Bottom - info.rcWork.Top) / sy);
                }
            }
        }
        catch { }

        return SystemParameters.WorkArea;
    }

    private static bool IsWidgetWindow(Window window)
    {
        return window is MainWindow
            or FolderWidgetWindow
            or MediaWidgetWindow
            or WeatherWidgetWindow
            or AlarmWidgetWindow
            or AlarmTimerWidgetWindow
            or TimerWidgetWindow
            or AiSearchWidgetWindow
            or CalendarWidgetWindow
            or ScheduleWidgetWindow
            or VpnWidgetWindow
            or SettingsWidgetWindow
            or PerformanceWidgetWindow
            or NetworkTrafficWidgetWindow
            or AudioControlWidgetWindow
            or FinanceWidgetWindow;
    }

    private static bool RangesOverlap(double aStart, double aEnd, double bStart, double bEnd, double margin) =>
        aStart <= bEnd + margin && aEnd >= bStart - margin;

    private static void TryCandidate(ref SnapCandidate? best, double currentEdge, double targetEdge, double targetCardPos, double guidePos)
    {
        double dist = Math.Abs(currentEdge - targetEdge);
        if (dist > SnapDistance) return;
        if (!best.HasValue || dist < best.Value.Distance)
        {
            best = new SnapCandidate(targetCardPos, guidePos, dist);
        }
    }

    private static double GetWindowWidth(Window window) => window.ActualWidth > 0 ? window.ActualWidth : window.Width;
    private static double GetWindowHeight(Window window) => window.ActualHeight > 0 ? window.ActualHeight : window.Height;
    private static bool IsNear(double value, double target) => Math.Abs(value - target) <= SnapDistance;

    private readonly record struct SnapCandidate(double TargetCardPos, double GuideLinePos, double Distance);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);
}
