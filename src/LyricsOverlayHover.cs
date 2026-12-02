using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AMLyrics {
 internal static class LyricsOverlayHover {
  const int DwmwaCloaked = 14;

  internal static bool IsHandleCloaked(IntPtr hwnd) {
   if (hwnd == IntPtr.Zero) return false;
   int cloaked;
   return DwmGetWindowAttribute(hwnd, DwmwaCloaked, out cloaked, sizeof(int)) == 0 && cloaked != 0;
  }

  internal static bool IsWindowCloaked(Window window) {
   if (window == null) return false;
   var source = PresentationSource.FromVisual(window) as HwndSource;
   return source != null && IsHandleCloaked(source.Handle);
  }

  internal static bool IsPointerInside(Window window, FrameworkElement toolbarSurface = null, double activeHorizontalWidthDip = double.NaN) {
   if (window == null || !window.IsVisible || window.WindowState == WindowState.Minimized) return false;

   var source = PresentationSource.FromVisual(window) as HwndSource;
   if (source == null || source.Handle == IntPtr.Zero) return false;
   if (!IsWindowVisible(source.Handle) || IsHandleCloaked(source.Handle)) return false;

   ScreenPoint pointer;
   ScreenRect bounds;
   if (!GetCursorPos(out pointer) || !GetWindowRect(source.Handle, out bounds)) return false;

   ScreenRect hitBounds = bounds;
   if (!double.IsNaN(activeHorizontalWidthDip) && !double.IsInfinity(activeHorizontalWidthDip) && activeHorizontalWidthDip > 0) {
    double scaleX = 1.0;
    if (source.CompositionTarget != null) {
     double m11 = source.CompositionTarget.TransformToDevice.M11;
     if (!double.IsNaN(m11) && !double.IsInfinity(m11) && m11 > 0) {
      scaleX = m11;
     }
    }
    int windowWidthPx = Math.Max(0, bounds.Right - bounds.Left);
    double scaledWidth = Math.Round(activeHorizontalWidthDip * scaleX);
    int requestedWpx = scaledWidth >= windowWidthPx ? windowWidthPx : Math.Max(1, (int)scaledWidth);
    int activeWpx = Math.Min(windowWidthPx, requestedWpx);
    int centerX = bounds.Left + (bounds.Right - bounds.Left) / 2;
    hitBounds.Left = centerX - activeWpx / 2;
    hitBounds.Right = hitBounds.Left + activeWpx;
    hitBounds.Top = bounds.Top;
    hitBounds.Bottom = bounds.Bottom;
   }
   if (Contains(hitBounds, pointer)) return true;

   if (toolbarSurface == null || !toolbarSurface.IsVisible) return false;
   var toolbarSource = PresentationSource.FromVisual(toolbarSurface) as HwndSource;
   if (toolbarSource == null || toolbarSource.Handle == IntPtr.Zero || toolbarSource.Handle == source.Handle) return false;

   return GetWindowRect(toolbarSource.Handle, out bounds) && Contains(bounds, pointer);
  }

  internal static bool IsPointerInsideElement(FrameworkElement element) {
   if (element == null || !element.IsVisible) return false;
   var source = PresentationSource.FromVisual(element) as HwndSource;
   if (source == null || source.Handle == IntPtr.Zero) return false;
   ScreenPoint pointer;
   ScreenRect bounds;
   return GetCursorPos(out pointer) && GetWindowRect(source.Handle, out bounds) && Contains(bounds, pointer);
  }

  static bool Contains(ScreenRect bounds, ScreenPoint pointer) {
   return pointer.X >= bounds.Left && pointer.X < bounds.Right &&
          pointer.Y >= bounds.Top && pointer.Y < bounds.Bottom;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct ScreenPoint {
   internal int X, Y;
  }

  [StructLayout(LayoutKind.Sequential)]
  struct ScreenRect {
   internal int Left, Top, Right, Bottom;
  }

  [DllImport("user32.dll", ExactSpelling = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool GetCursorPos(out ScreenPoint point);

  [DllImport("user32.dll", ExactSpelling = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool GetWindowRect(IntPtr window, out ScreenRect bounds);

  [DllImport("user32.dll", ExactSpelling = true)]
  [return: MarshalAs(UnmanagedType.Bool)]
  static extern bool IsWindowVisible(IntPtr window);

  [DllImport("dwmapi.dll", ExactSpelling = true)]
  static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
 }
}
