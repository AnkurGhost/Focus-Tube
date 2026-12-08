using Gtk;
using QuietTube.UI;

namespace QuietTube;

internal static class Program
{
    private static void Main(string[] args)
    {
        // mpv's --wid embedding uses an X11 Window ID. On Wayland desktops,
        // GTK runs through XWayland so the video remains inside the GTK widget.
        Environment.SetEnvironmentVariable("GDK_BACKEND", "x11");

        Application.Init();

        var window = new MainWindow();
        window.ShowAll();

        Application.Run();
    }
}
