using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>
/// Explains how one element reaches the device's pixels: its full transform, the properties that decide sharpness and where
/// each one was set, and findings in plain words. Call it on the UI thread.
/// </summary>
internal static class ElementDrawing
{
    private const double Tolerance = 0.01;

    public static JsonObject Explain(Visual visual, Func<DependencyObject, string> getId)
    {
        var findings = new List<string>();
        var result = new JsonObject { ["element"] = getId(visual), ["type"] = visual.GetType().Name };
        if (PresentationSource.FromVisual(visual) is not { CompositionTarget: { } target, RootVisual: { } root })
        {
            result["findings"] = new JsonArray((JsonNode)"The element is not shown in a window.");
            return result;
        }

        var dpi = target.TransformToDevice;
        var placement = Place(visual, root, dpi);
        result["dpiScale"] = Round(dpi.M11);
        if (placement is null)
        {
            findings.Add("The element's place in the window cannot be calculated: one of its transforms cannot be inverted.");
        }
        else
        {
            var place = placement.Value;
            result["devicePosition"] = Pair(place.X, place.Y);
            result["pixelFraction"] = Pair(Fraction(place.X), Fraction(place.Y));
            result["scale"] = Pair(place.ScaleX, place.ScaleY);
            result["rotation"] = Round(place.Rotation);
            AddPlacement(place, findings);
        }

        var properties = new JsonObject();
        result["properties"] = properties;
        AddProperty(properties, visual, "useLayoutRounding", FrameworkElement.UseLayoutRoundingProperty, getId);
        AddProperty(properties, visual, "snapsToDevicePixels", UIElement.SnapsToDevicePixelsProperty, getId);
        AddProperty(properties, visual, "textFormattingMode", TextOptions.TextFormattingModeProperty, getId);
        AddProperty(properties, visual, "textRenderingMode", TextOptions.TextRenderingModeProperty, getId);
        AddProperty(properties, visual, "textHintingMode", TextOptions.TextHintingModeProperty, getId);
        AddProperty(properties, visual, "bitmapScalingMode", RenderOptions.BitmapScalingModeProperty, getId);
        AddProperty(properties, visual, "edgeMode", RenderOptions.EdgeModeProperty, getId);

        if (placement is { } known)
        {
            AddText(visual, known, dpi, result, findings);
            AddImage(visual, known, dpi, result, findings);
            AddBorder(visual, known, dpi, findings);
            AddAncestors(visual, known, findings, getId);
        }

        if (findings.Count == 0)
            findings.Add("Nothing found that would make this element look blurred or uneven.");
        result["findings"] = new JsonArray(findings.Select(finding => (JsonNode?)finding).ToArray());
        return result;
    }

    /// <summary>Position in device pixels, and the scale and rotation that the application adds to the display's own scale.</summary>
    private readonly record struct Placement(double X, double Y, double ScaleX, double ScaleY, double Rotation)
    {
        public bool IsScaled => Math.Abs(ScaleX - 1) > Tolerance || Math.Abs(ScaleY - 1) > Tolerance;
    }

    private static Placement? Place(Visual visual, Visual root, Matrix dpi)
    {
        GeneralTransform toRoot;
        try
        {
            toRoot = ReferenceEquals(visual, root) ? Transform.Identity : visual.TransformToAncestor(root);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        if (!toRoot.TryTransform(new Point(0, 0), out var origin)
            || !toRoot.TryTransform(new Point(1, 0), out var right)
            || !toRoot.TryTransform(new Point(0, 1), out var down))
            return null;

        var x = right - origin;
        var y = down - origin;
        var device = dpi.Transform(origin);
        return new(device.X, device.Y, x.Length, y.Length, Math.Atan2(x.Y, x.X) * 180 / Math.PI);
    }

    private static void AddPlacement(Placement place, List<string> findings)
    {
        if (Math.Abs(place.Rotation) > Tolerance)
            findings.Add(Text($"It is rotated by {place.Rotation:0.##} degrees, so straight edges cross pixels."));
        else if (Fraction(place.X) != 0 || Fraction(place.Y) != 0)
            findings.Add(Text($"It starts between device pixels, at {place.X:0.##}, {place.Y:0.##}. Edges and thin lines can look blurred. UseLayoutRounding on a parent, or whole-number margins, fixes this."));

        if (place.IsScaled)
            findings.Add(Text($"A transform scales it by {place.ScaleX:0.###} x {place.ScaleY:0.###} after layout."));
    }

    private static void AddText(Visual visual, Placement place, Matrix dpi, JsonObject result, List<string> findings)
    {
        double? size = visual switch
        {
            TextBlock text => text.FontSize,
            Control control => control.FontSize,
            _ => null
        };
        if (size is not { } fontSize)
            return;

        result["fontSize"] = Round(fontSize);
        result["deviceFontSize"] = Round(fontSize * place.ScaleY * dpi.M22);
        if (place.IsScaled && TextOptions.GetTextFormattingMode(visual) == TextFormattingMode.Display)
            findings.Add("Its text is laid out for whole pixels at 1x (TextFormattingMode is Display) and then scaled, so letter spacing is uneven. Use Ideal for scaled text.");
    }

    private static void AddImage(Visual visual, Placement place, Matrix dpi, JsonObject result, List<string> findings)
    {
        if (visual is not Image { Source: BitmapSource bitmap } image || image.ActualWidth <= 0 || image.ActualHeight <= 0)
            return;

        // The image's own area: a stretched image fills it, or fits inside it with the same proportions.
        var width = image.ActualWidth * place.ScaleX * dpi.M11;
        var height = image.ActualHeight * place.ScaleY * dpi.M22;
        result["imagePixels"] = Pair(bitmap.PixelWidth, bitmap.PixelHeight);
        result["shownPixels"] = Pair(width, height);
        var ratio = width / bitmap.PixelWidth;
        if (Math.Abs(width - bitmap.PixelWidth) >= 1)
            findings.Add(Text($"The image has {bitmap.PixelWidth} pixels across and is shown on {width:0.#}, a scale of {ratio:0.##}{(ratio > 1 ? ", so it looks soft" : "")}."));
    }

    private static void AddBorder(Visual visual, Placement place, Matrix dpi, List<string> findings)
    {
        if (visual is not Border { BorderBrush: not null, UseLayoutRounding: false, SnapsToDevicePixels: false } border)
            return;

        var thickness = border.BorderThickness;
        var widths = new[] { thickness.Left * place.ScaleX * dpi.M11, thickness.Right * place.ScaleX * dpi.M11, thickness.Top * place.ScaleY * dpi.M22, thickness.Bottom * place.ScaleY * dpi.M22 };
        if (widths.Any(width => Fraction(width) != 0))
            findings.Add(Text($"Its border is {widths.First(width => Fraction(width) != 0):0.##} device pixels thick, so one side of the line is blurred."));
    }

    private static void AddAncestors(Visual visual, Placement place, List<string> findings, Func<DependencyObject, string> getId)
    {
        for (DependencyObject? current = visual; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is not UIElement element)
                continue;

            var name = ReferenceEquals(current, visual) ? "The element" : $"{current.GetType().Name} '{getId(current)}' around it";
            if (element.CacheMode is BitmapCache cache && Math.Abs(place.ScaleX / cache.RenderAtScale - 1) > Tolerance)
                findings.Add(Text($"{name} is drawn into a bitmap cache at {cache.RenderAtScale:0.##}x and this element is shown at {place.ScaleX:0.###}x."));
            if (element.Effect is { } effect)
                findings.Add($"{name} has a {effect.GetType().Name}, so everything in it is drawn through a bitmap.");
        }
    }

    private static void AddProperty(JsonObject properties, DependencyObject element, string name, DependencyProperty property, Func<DependencyObject, string> getId)
    {
        var source = DependencyPropertyHelper.GetValueSource(element, property).BaseValueSource;
        var entry = new JsonObject { ["value"] = Convert.ToString(element.GetValue(property), CultureInfo.InvariantCulture), ["source"] = source.ToString() };
        if (source == BaseValueSource.Inherited)
        {
            for (var current = Parent(element); current != null; current = Parent(current))
            {
                var parentSource = DependencyPropertyHelper.GetValueSource(current, property).BaseValueSource;
                if (parentSource == BaseValueSource.Inherited)
                    continue;

                entry["setOn"] = getId(current);
                entry["setOnType"] = current.GetType().Name;
                entry["source"] = $"Inherited ({parentSource})";
                break;
            }
        }

        properties[name] = entry;
    }

    private static DependencyObject? Parent(DependencyObject element) =>
        (element as FrameworkElement)?.Parent ?? (element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element));

    private static double Fraction(double value)
    {
        var fraction = value - Math.Floor(value);
        return fraction < Tolerance || fraction > 1 - Tolerance ? 0 : Round(fraction);
    }

    private static JsonArray Pair(double x, double y) => new(Round(x), Round(y));

    private static double Round(double value) => double.IsFinite(value) ? Math.Round(value, 3) : 0;

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
