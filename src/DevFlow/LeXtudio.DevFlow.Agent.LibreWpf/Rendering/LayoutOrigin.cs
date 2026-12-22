using System.Diagnostics;
using System.Reflection;
using System.Windows;

namespace LeXtudio.DevFlow.Agent.Wpf.Rendering;

/// <summary>The code that made WPF's empty layout queue non-empty: the application's method and what it called or set.</summary>
internal readonly record struct LayoutOrigin(string By, string? Call)
{
    private static readonly string[] FrameworkAssemblies =
        ["System", "Microsoft", "mscorlib", "netstandard", "WindowsBase", "Presentation", "ReachFramework", "UIAutomation", "OpenAvalon", "LibreWPF", "ProGPU"];

    /// <summary>
    /// Reads the current stack. WPF writes its event on the thread and inside the call that invalidated the layout, so the
    /// caller is still there. Null when nobody started a layout: a pass that measures a child also invalidates its parents.
    /// </summary>
    public static LayoutOrigin? Current() =>
        Of(new StackTrace(1, fNeedFileInfo: false).GetFrames().Select(frame => frame.GetMethod()).OfType<MethodBase>());

    /// <param name="stack">The methods, innermost first.</param>
    internal static LayoutOrigin? Of(IEnumerable<MethodBase> stack)
    {
        string? call = null;
        var animated = false;
        var invalidating = true;
        foreach (var method in stack)
        {
            var type = method.DeclaringType;
            if (!IsFramework(type))
                return new LayoutOrigin(Name(method), call);

            // Below a dispatcher callback is only the message loop, and at its end the application's Main.
            if (type?.Namespace == "System.Windows.Threading")
                break;

            // An optimized OnChildDesiredSizeChanged is not on the stack, so the first other method of an element decides.
            if (invalidating && typeof(UIElement).IsAssignableFrom(type) && method.Name is not ("InvalidateMeasure" or "OnChildDesiredSizeChanged"))
            {
                if (method.Name == "Measure")
                    return null;
                invalidating = false;
            }

            animated |= type?.FullName == "System.Windows.Media.Animation.TimeManager";
            if (type?.Namespace?.StartsWith("System.Windows", StringComparison.Ordinal) == true)
                call = Name(method);
        }

        return new LayoutOrigin(animated ? "An animation" : "WPF itself", null);
    }

    private static bool IsFramework(Type? type)
    {
        var name = type?.Assembly.GetName().Name;
        return name is null || type!.Assembly == typeof(LayoutOrigin).Assembly || FrameworkAssemblies.Any(prefix => name == prefix
            || name.StartsWith(prefix + (prefix == "Presentation" || prefix == "UIAutomation" ? "" : "."), StringComparison.Ordinal));
    }

    /// <summary>The name as it is in the source: the compiler moves lambdas and async methods to types and methods of its own.</summary>
    private static string Name(MethodBase method)
    {
        var type = method.DeclaringType;
        var name = method.Name;
        while (type?.DeclaringType is { } outer && type.Name.StartsWith('<'))
        {
            if (type.Name.IndexOf('>') is > 1 and var end)
                name = type.Name[1..end]; // An async method: <Load>d__4.MoveNext.
            type = outer;
        }

        if (name.StartsWith('<') && name.IndexOf('>') is > 1 and var stop)
            name = name[1..stop]; // A lambda or a local function: <Load>b__4_0.
        if (name.StartsWith("set_", StringComparison.Ordinal))
            name = name[4..];
        return type is null ? name : $"{type.Name}.{name}";
    }
}
