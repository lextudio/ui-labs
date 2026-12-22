using System.Text.Json;
using Xunit;

namespace LeXtudio.DevFlow.Agent.LibreWinForms.Tests;

/// <summary>
/// End-to-end coverage for <c>LeXtudio.DevFlow.Agent.LibreWinForms</c> running inside a real LibreWinForms
/// app on the current machine.
/// </summary>
/// <remarks>
/// These assertions are the ones that cannot be inherited from the WinForms agent for free: they prove
/// that the parts of the WinForms agent which rely on the app model and rendering stack actually work on
/// LibreWinForms — form enumeration, <c>PerformClick</c>-based tapping, text mutation, and
/// <c>DrawToBitmap</c> screenshots.
/// </remarks>
public class LibreWinFormsAgentIntegrationTests
{
    [Fact]
    public async Task AgentStatus_ReportsRunning()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await LibreWinFormsHost.StartAsync(TestContext.Current.CancellationToken);
        using var client = host.CreateClient();

        var status = await DevFlowAssert.GetJsonAsync(client, "/api/v1/agent/status", TestContext.Current.CancellationToken);

        Assert.True(status.GetProperty("running").GetBoolean());
        Assert.Equal("LeXtudio.DevFlow.Agent", status.GetProperty("name").GetString());
        Assert.Equal("winforms", status.GetProperty("framework").GetString());
    }

    [Fact]
    public async Task UiTree_ContainsTheFormAndItsControls()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("MainForm");
        using var client = host.CreateClient();

        var tree = await DevFlowAssert.GetJsonArrayAsync(client, "/api/v1/ui/tree", TestContext.Current.CancellationToken);

        var ids = tree.EnumerateArray()
            .SelectMany(Flatten)
            .Select(element => element.GetProperty("id").GetString())
            .ToHashSet(StringComparer.Ordinal);

        Assert.Contains("MainForm", ids);
        Assert.Contains("ActionButton", ids);
        Assert.Contains("InputBox", ids);
        Assert.Contains("ResponseLabel", ids);
        Assert.Contains("MainScrollPanel", ids);
    }

    [Fact]
    public async Task GetElement_ReturnsButtonMetadata()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ActionButton");
        using var client = host.CreateClient();

        var element = await DevFlowAssert.GetJsonAsync(client, "/api/v1/ui/elements/ActionButton", TestContext.Current.CancellationToken);

        Assert.Equal("ActionButton", element.GetProperty("id").GetString());
        Assert.Equal("Button", element.GetProperty("type").GetString());
        Assert.Equal("Tap Me", element.GetProperty("text").GetString());
    }

    [Fact]
    public async Task TapButton_InvokesTheClickHandler()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ResponseLabel");
        using var client = host.CreateClient();

        Assert.Equal("ready", await DevFlowAssert.GetTextAsync(client, "ResponseLabel", TestContext.Current.CancellationToken));

        var result = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/ui/actions/tap", """{ "id": "ActionButton" }""", TestContext.Current.CancellationToken);

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal("Button clicked", await DevFlowAssert.GetTextAsync(client, "ResponseLabel", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TapButton_AcceptsElementIdAsWellAsId()
    {
        // Upstream's own AgentClient sends "elementId" for every action, while this agent originally only
        // accepted "id". Anything built on that library - the MCP server, for one - therefore failed to tap
        // at all. Both spellings must drive the same handler.
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ResponseLabel");
        using var client = host.CreateClient();

        var result = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/ui/actions/tap", """{ "elementId": "ActionButton" }""", TestContext.Current.CancellationToken);

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal("Button clicked", await DevFlowAssert.GetTextAsync(client, "ResponseLabel", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FillAndClear_UpdateTheTextBox()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("InputBox");
        using var client = host.CreateClient();

        var filled = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/ui/actions/fill", """{ "elementId": "InputBox", "text": "hello" }""", TestContext.Current.CancellationToken);
        Assert.True(filled.GetProperty("success").GetBoolean());
        Assert.Equal("hello", await DevFlowAssert.GetTextAsync(client, "InputBox", TestContext.Current.CancellationToken));

        var cleared = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/ui/actions/clear", """{ "elementId": "InputBox" }""", TestContext.Current.CancellationToken);
        Assert.True(cleared.GetProperty("success").GetBoolean());
        Assert.Equal(string.Empty, await DevFlowAssert.GetTextAsync(client, "InputBox", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ScrollPanel_AcceptsScrollRequests()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("MainScrollPanel");
        using var client = host.CreateClient();

        var result = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/ui/actions/scroll", """{ "id": "MainScrollPanel", "deltaX": 0, "deltaY": 300 }""",
            TestContext.Current.CancellationToken);

        Assert.True(result.GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task Screenshot_ReturnsWindowAndElementPngs()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ActionButton");
        using var client = host.CreateClient();

        using var windowResponse = await client.GetAsync("/api/v1/ui/screenshot", TestContext.Current.CancellationToken);
        windowResponse.EnsureSuccessStatusCode();
        Assert.Equal("image/png", windowResponse.Content.Headers.ContentType?.MediaType);

        var windowBytes = await windowResponse.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.True(DevFlowAssert.IsPng(windowBytes), "The window screenshot was not a PNG.");

        using var elementResponse = await client.GetAsync("/api/v1/ui/screenshot?id=ActionButton", TestContext.Current.CancellationToken);
        elementResponse.EnsureSuccessStatusCode();
        var elementBytes = await elementResponse.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.True(DevFlowAssert.IsPng(elementBytes), "The element screenshot was not a PNG.");
    }

    [Fact]
    public async Task InvokeAction_EchoesThroughTheAgent()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ActionButton");
        using var client = host.CreateClient();

        var actions = await DevFlowAssert.GetJsonAsync(client, "/api/v1/invoke/actions", TestContext.Current.CancellationToken);
        Assert.Contains(
            actions.GetProperty("actions").EnumerateArray(),
            action => action.GetProperty("name").GetString() == "librewinforms.echo");

        var result = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/invoke/actions/librewinforms.echo", """{ "args": ["hi"] }""", TestContext.Current.CancellationToken);

        Assert.True(result.GetProperty("success").GetBoolean());
        Assert.Equal("echo:hi", result.GetProperty("returnValue").GetString());
    }

    [Fact]
    public async Task QueryElements_AndAssert_WorkAgainstTheLiveTree()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ActionButton");
        using var client = host.CreateClient();

        var buttons = await DevFlowAssert.GetJsonAsync(client, "/api/v1/ui/elements?type=Button", TestContext.Current.CancellationToken);
        Assert.Contains(buttons.EnumerateArray(), element => element.GetProperty("id").GetString() == "ActionButton");

        var assertion = await DevFlowAssert.PostJsonAsync(
            client, "/api/v1/ui/assert", """{ "selector": "#ActionButton", "exists": true, "count": 1 }""",
            TestContext.Current.CancellationToken);

        Assert.True(assertion.GetProperty("success").GetBoolean());
        Assert.Equal(1, assertion.GetProperty("matchCount").GetInt32());
    }

    [Fact]
    public async Task Pointer_ReachesTheControlUnderThePoint()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("InputPad");
        using var client = host.CreateClient();
        var pad = (await ElementAsync(client, "InputPad")).GetProperty("bounds");
        var (x, y) = (pad.GetProperty("x").GetDouble(), pad.GetProperty("y").GetDouble());

        // Window coordinates are those of the tree.
        var click = await ActAsync(client, "click", $$"""{ "x": {{x + 10}}, "y": {{y + 20}}, "global": false }""");
        Assert.Equal("InputPad", click.GetProperty("hit").GetString());
        Assert.Equal("down Left 10,20 None; up Left", await ResponseAsync(client));

        // Screen coordinates are the window's origin plus those.
        var window = (await ElementAsync(client, "MainForm")).GetProperty("frameworkProperties");
        var (screenX, screenY) = (int.Parse(window.GetProperty("screenX").GetString()!), int.Parse(window.GetProperty("screenY").GetString()!));
        await ActAsync(client, "press", $$"""{ "x": {{screenX + x + 5}}, "y": {{screenY + y + 6}}, "button": "right" }""");
        await ActAsync(client, "drag-move", $$"""{ "x": {{screenX + x + 200}}, "y": {{screenY + y + 7}} }""");
        await ActAsync(client, "release", $$"""{ "x": {{screenX + x + 8}}, "y": {{screenY + y + 9}} }""");
        var events = await ResponseAsync(client);
        Assert.StartsWith("down Right 5,6 None; drag ", events);
        Assert.Contains("drag 200,7", events);
        Assert.EndsWith("up Right", events);

        await ActAsync(client, "drag", $$"""{ "fromId": "InputPad", "dx": 12, "dy": -4, "steps": 3 }""");
        Assert.Equal("down Left 60,50 None; drag 64,49; drag 68,48; drag 72,46; up Left", await ResponseAsync(client));

        await ActAsync(client, "right-tap", """{ "id": "InputPad" }""");
        Assert.Equal("down Right 60,50 None; up Right", await ResponseAsync(client));
    }

    [Fact]
    public async Task HeldKeysModifyThePointerAndKeysReachAnyControl()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("InputPad");
        using var client = host.CreateClient();

        await ActAsync(client, "keydown", """{ "key": "shift" }""");
        await ActAsync(client, "tap", """{ "id": "InputPad" }""");
        Assert.Equal("down Left 60,50 Shift; up Left", await ResponseAsync(client));
        await ActAsync(client, "keyup", """{ "key": "shift" }""");

        await ActAsync(client, "key", """{ "elementId": "InputPad", "key": "ctrl+Home" }""");
        Assert.Equal("key Home, Control", await ResponseAsync(client));
        await ActAsync(client, "scroll", """{ "id": "InputPad", "deltaY": 120 }""");
        Assert.Equal("wheel -120", await ResponseAsync(client));

        await ActAsync(client, "key", """{ "elementId": "InputBox", "key": "ctrl+a" }""");
        await ActAsync(client, "key", """{ "elementId": "InputBox", "text": "Hi 5" }""");
        Assert.Equal("Hi 5", await DevFlowAssert.GetTextAsync(client, "InputBox", TestContext.Current.CancellationToken));
        await ActAsync(client, "key", """{ "elementId": "InputBox", "key": "Backspace" }""");
        Assert.Equal("Hi ", await DevFlowAssert.GetTextAsync(client, "InputBox", TestContext.Current.CancellationToken));

        // A held Ctrl makes "a" the select-all shortcut, not a letter; a held Shift makes it a capital.
        await ActAsync(client, "keydown", """{ "key": "ctrl" }""");
        await ActAsync(client, "key", """{ "elementId": "InputBox", "key": "a" }""");
        await ActAsync(client, "keyup", """{ "key": "ctrl" }""");
        Assert.Equal("Hi ", await DevFlowAssert.GetTextAsync(client, "InputBox", TestContext.Current.CancellationToken));
        await ActAsync(client, "keydown", """{ "key": "shift" }""");
        await ActAsync(client, "key", """{ "elementId": "InputBox", "key": "b" }""");
        await ActAsync(client, "keyup", """{ "key": "shift" }""");
        await ActAsync(client, "key", """{ "elementId": "InputBox", "key": "c" }""");
        Assert.Equal("Bc", await DevFlowAssert.GetTextAsync(client, "InputBox", TestContext.Current.CancellationToken));

        // Both keys of a held combination stay down.
        await ActAsync(client, "keydown", """{ "key": "ctrl+shift" }""");
        await ActAsync(client, "tap", """{ "id": "InputPad" }""");
        Assert.Equal("down Left 60,50 Shift, Control; up Left", await ResponseAsync(client));
        await ActAsync(client, "keyup", """{ "key": "ctrl+shift" }""");
        await ActAsync(client, "key", """{ "elementId": "InputPad", "key": "ctrl++" }""");
        Assert.Equal("key Oemplus, Control", await ResponseAsync(client));

        Assert.Contains("unknown key", (await FailAsync(client, "key", """{ "key": "NoSuchKey" }""")).GetProperty("reason").GetString());
        Assert.Contains("no button is held", (await FailAsync(client, "release", """{ "x": 1, "y": 1 }""")).GetProperty("reason").GetString());
    }

    [Fact]
    public async Task ItemsAndMenus_AreInTheTreeAndCanBeTapped()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("ItemList");
        using var client = host.CreateClient();

        Assert.Equal("Row 2", (await ElementAsync(client, "ItemList.item[2]")).GetProperty("text").GetString());
        await ActAsync(client, "tap", """{ "id": "ItemList.item[2]" }""");
        Assert.Equal("selected 2", await ResponseAsync(client));

        await ActAsync(client, "tap", """{ "id": "MainMenu.FileMenu" }""");
        await LibreWinFormsHost.WaitForElementAsync(client, "FileDropDown.OpenCommand", TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await ActAsync(client, "tap", """{ "id": "FileDropDown.OpenCommand" }""");
        Assert.Equal("menu open", await ResponseAsync(client));
    }

    [Fact]
    public async Task ModalDialogs_BlockTheirOwnerAndDoNotBlockTheCaller()
    {
        if (SkipWhenUnsupported()) return;
        await using var host = await StartHostWithElementAsync("DialogButton");
        using var client = host.CreateClient();

        var opened = await ActAsync(client, "tap", """{ "id": "DialogButton" }""");
        Assert.True(opened.GetProperty("pending").GetBoolean());
        await LibreWinFormsHost.WaitForElementAsync(client, "CloseDialogButton", TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Contains("ChildDialog", (await FailAsync(client, "tap", """{ "id": "ActionButton" }""")).GetProperty("reason").GetString());

        await ActAsync(client, "tap", """{ "id": "CloseDialogButton" }""");
        for (var i = 0; i < 50 && await ResponseAsync(client) != "dialog OK"; i++)
            await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal("dialog OK", await ResponseAsync(client));

        var failure = await FailAsync(client, "tap", """{ "id": "FailingButton" }""");
        Assert.Contains("handler failure", failure.GetProperty("exception").GetString());
    }

    private static Task<JsonElement> ElementAsync(HttpClient client, string id)
        => DevFlowAssert.GetJsonAsync(client, "/api/v1/ui/elements/" + Uri.EscapeDataString(id), TestContext.Current.CancellationToken);

    private static Task<string> ResponseAsync(HttpClient client)
        => DevFlowAssert.GetTextAsync(client, "ResponseLabel", TestContext.Current.CancellationToken);

    private static async Task<JsonElement> ActAsync(HttpClient client, string action, string body)
    {
        var result = await DevFlowAssert.PostJsonAsync(client, "/api/v1/ui/actions/" + action, body, TestContext.Current.CancellationToken);
        Assert.True(result.GetProperty("success").GetBoolean(), result.ToString());
        return result;
    }

    private static async Task<JsonElement> FailAsync(HttpClient client, string action, string body)
    {
        var result = await DevFlowAssert.PostJsonAsync(client, "/api/v1/ui/actions/" + action, body, TestContext.Current.CancellationToken);
        Assert.False(result.GetProperty("success").GetBoolean(), result.ToString());
        return result;
    }

    /// <summary>
    /// Starts a host app and waits until the given element is present. The agent answers before the main
    /// form is shown, so interaction tests cannot assume the control tree is populated.
    /// </summary>
    private static async Task<LibreWinFormsHost> StartHostWithElementAsync(string elementId)
    {
        var host = await LibreWinFormsHost.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var client = host.CreateClient();
            // The first window has taken over 40 seconds to appear on a Windows machine.
            await LibreWinFormsHost.WaitForElementAsync(
                client, elementId, TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static IEnumerable<JsonElement> Flatten(JsonElement element)
    {
        yield return element;

        if (!element.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var child in children.EnumerateArray())
        {
            foreach (var descendant in Flatten(child))
            {
                yield return descendant;
            }
        }
    }

    private static bool SkipWhenUnsupported()
    {
        var reason = LibreWinFormsHost.SkipReason;
        if (reason is not null)
        {
            Assert.Skip(reason);
        }

        return false;
    }
}