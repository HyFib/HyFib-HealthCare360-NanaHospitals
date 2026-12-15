using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace HyFib.HealthCare360.Desktop;

/// <summary>
/// Keeps an HC360 window inside the screen it is on. A window's MinWidth and MinHeight are what it needs on a usual
/// screen, but at 125% or 150% Windows scaling a small screen (1024x768, 1280x720, 1366x768) has less room than that, and
/// a window that may not be made smaller than its minimum then runs past the screen's edge, even maximised. So the
/// minimum is lowered to the screen's work area (the screen less the taskbar) there, and a window that opens larger than
/// the work area is made to fit it.
/// </summary>
internal static class WindowFit
{
    /// <summary>The minimum and size a window gets on a work area, all in device-independent pixels.</summary>
    internal readonly record struct Fitted(double MinWidth, double MinHeight, double Width, double Height);

    /// <param name="designMin">The window's own MinWidth and MinHeight, from its XAML.</param>
    /// <param name="size">The window's size now.</param>
    /// <param name="workArea">The work area of the screen the window is on.</param>
    internal static Fitted Fit(Size designMin, Size size, Size workArea)
    {
        var minWidth = Math.Min(designMin.Width, workArea.Width);
        var minHeight = Math.Min(designMin.Height, workArea.Height);
        var width = Math.Max(minWidth, Math.Min(size.Width, workArea.Width));
        var height = Math.Max(minHeight, Math.Min(size.Height, workArea.Height));
        return new Fitted(minWidth, minHeight, width, height);
    }

    /// <summary>Fits <paramref name="window"/> to its screen once it has one, and again when it moves to another.</summary>
    internal static void KeepOnScreen(Window window)
    {
        var designMin = new Size(window.MinWidth, window.MinHeight);
        Screen? screen = null;
        var first = true;

        void Apply()
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero)
            {
                return;
            }

            var now = Screen.FromHandle(handle);
            if (!first && Equals(now, screen))
            {
                return;
            }

            screen = now;
            var opening = first;
            first = false;
            var dpi = VisualTreeHelper.GetDpi(window);
            var area = now.WorkingArea;
            var work = new Rect(area.Left / dpi.DpiScaleX, area.Top / dpi.DpiScaleY, area.Width / dpi.DpiScaleX, area.Height / dpi.DpiScaleY);
            var fitted = Fit(designMin, new Size(window.Width, window.Height), work.Size);

            window.MinWidth = fitted.MinWidth;
            window.MinHeight = fitted.MinHeight;
            if (window.WindowState == WindowState.Normal && (fitted.Width < window.Width || fitted.Height < window.Height))
            {
                window.Width = fitted.Width;
                window.Height = fitted.Height;
                if (opening)
                {
                    // Opened larger than the screen: centre it in the work area, as CenterScreen would have.
                    window.Left = work.Left + (work.Width - fitted.Width) / 2;
                    window.Top = work.Top + (work.Height - fitted.Height) / 2;
                }
            }
        }

        window.SourceInitialized += (_, _) => Apply();
        window.DpiChanged += (_, _) =>
        {
            screen = null;
            Apply();
        };
        window.LocationChanged += (_, _) => Apply();
    }
}
