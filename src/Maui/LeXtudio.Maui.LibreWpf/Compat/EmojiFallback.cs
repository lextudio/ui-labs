using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Microsoft.Maui.Platforms.Windows.WPF;

/// <summary>
/// Adds the system's emoji and symbol fonts to the default font of every window. OpenAvalon's composite fonts name
/// Segoe UI Emoji and Segoe UI Symbol for those characters, which only Windows has, so without this 12.0.0-preview.199 draws
/// boxes. Remove it with the first OpenAvalon that asks the system for a font (PortableSystemFontFallback).
/// </summary>
internal static class EmojiFallback
{
    [ModuleInitializer]
    internal static void Register()
    {
        if (OperatingSystem.IsWindows())
            return;
        EventManager.RegisterClassHandler(typeof(System.Windows.Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var window = (System.Windows.Window)sender;
            if (window.ReadLocalValue(System.Windows.Controls.Control.FontFamilyProperty) == DependencyProperty.UnsetValue)
                window.FontFamily = new FontFamily(SystemFonts.MessageFontFamily.Source
                    + ", Apple Color Emoji, Apple Symbols, Noto Color Emoji, Noto Sans Symbols 2");
        }));
    }
}
