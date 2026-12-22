namespace Microsoft.Extensions.DependencyInjection;

/// <summary>Stands in for the Blazor registration the upstream host builder calls; BlazorWebView is not mapped.</summary>
internal static class BlazorServices
{
    public static void AddWpfBlazorWebView(this IServiceCollection services) { }
}
