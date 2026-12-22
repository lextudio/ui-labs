using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Hosting.WPF;
using Microsoft.Maui.Hosting;
using Microsoft.Maui.Platforms.Windows.WPF.Essentials;
namespace Microsoft.Maui.Platforms.Windows.WPF.Sample
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp() => MauiApp.CreateBuilder().UseMauiAppWPF<MainApp>().UseWPFEssentials()
            .ConfigureFonts(SampleFontRegistration.Configure).Build();
    }
}
namespace Microsoft.Maui.Platforms.Windows.WPF.Sample.Pages
{
    public class BlazorPage : ContentPage { public BlazorPage() { Content = new Label { Text = "Blazor: not mapped" }; } }
}
