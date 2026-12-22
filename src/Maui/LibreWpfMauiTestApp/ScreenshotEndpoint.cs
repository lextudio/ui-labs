using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
// Opt-in (MAUI_LIBREWPF_SCREENSHOTS=1): GET http://localhost:9225/?path=<file> renders the first window to a PNG.
static class ScreenshotEndpoint
{
    [ModuleInitializer] internal static void Init() { if (Environment.GetEnvironmentVariable("MAUI_LIBREWPF_SCREENSHOTS") == "1") _ = Task.Run(async () =>
    {
        var l = new System.Net.HttpListener(); l.Prefixes.Add("http://localhost:9225/"); l.Start();
        while (true)
        {
            var c = await l.GetContextAsync(); string r = "ok";
            try
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var w = System.Windows.Application.Current.Windows.Cast<System.Windows.Window>().First();
                    var v = (System.Windows.FrameworkElement)VisualTreeHelper.GetChild(w, 0);
                    var b = new RenderTargetBitmap((int)v.ActualWidth, (int)v.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    b.Render(v);
                    var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b));
                    using var f = System.IO.File.Create(c.Request.QueryString["path"]!); e.Save(f);
                    r = $"{b.PixelWidth}x{b.PixelHeight} windows={System.Windows.Application.Current.Windows.Count}";
                });
            }
            catch (Exception ex) { r = "ERR " + ex; }
            var d = System.Text.Encoding.UTF8.GetBytes(r); c.Response.OutputStream.Write(d); c.Response.Close();
        }
    }); }
}
