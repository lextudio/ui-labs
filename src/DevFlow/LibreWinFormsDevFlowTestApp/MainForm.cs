using System.Windows.Forms;
using LeXtudio.DevFlow.Agent.Core;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace LibreWinFormsDevFlowTestApp;

public class MainForm : Form
{
    private readonly Label _response;

    public MainForm()
    {
        Name = "MainForm";
        Text = "LibreWinForms DevFlow Test";
        Width = 500;
        Height = 460;

        _response = new Label
        {
            Name = "ResponseLabel",
            Left = 20,
            Top = 100,
            Width = 300,
            Text = "ready"
        };

        var button = new Button
        {
            Name = "ActionButton",
            Text = "Tap Me",
            Left = 20,
            Top = 20,
            Width = 120
        };
        button.Click += (_, _) => _response.Text = "Button clicked";

        var input = new TextBox
        {
            Name = "InputBox",
            Left = 20,
            Top = 60,
            Width = 200,
            Text = "initial"
        };

        var panel = new Panel
        {
            Name = "MainScrollPanel",
            Left = 20,
            Top = 140,
            Width = 300,
            Height = 120,
            AutoScroll = true
        };
        var spacer = new Label { Name = "ScrollSpacer", Top = 220, Left = 0, Width = 200, Text = "bottom" };
        panel.Controls.Add(spacer);

        // Reports the raw input it gets, so the tests can check positions, buttons and modifiers.
        var pad = new InputPad { Name = "InputPad", Left = 340, Top = 60, Width = 120, Height = 100, BackColor = System.Drawing.Color.White };
        pad.Report += text => _response.Text = text;

        var list = new ListBox { Name = "ItemList", Left = 340, Top = 180, Width = 120, Height = 80 };
        for (var i = 0; i < 40; i++) list.Items.Add("Row " + i);
        list.SelectedIndexChanged += (_, _) => _response.Text = "selected " + list.SelectedIndex;

        var dialogButton = new Button { Name = "DialogButton", Text = "Dialog", Left = 160, Top = 20, Width = 90 };
        dialogButton.Click += (_, _) =>
        {
            using var dialog = new Form { Name = "ChildDialog", Text = "Dialog", Width = 240, Height = 140 };
            var close = new Button { Name = "CloseDialogButton", Text = "Close", Left = 20, Top = 20, DialogResult = DialogResult.OK };
            dialog.Controls.Add(close);
            _response.Text = "dialog " + dialog.ShowDialog(this);
        };

        var failing = new Button { Name = "FailingButton", Text = "Fail", Left = 260, Top = 20, Width = 70 };
        failing.Click += (_, _) => throw new InvalidOperationException("handler failure");

        var menu = new MenuStrip { Name = "MainMenu", Dock = DockStyle.Bottom };
        var file = new ToolStripMenuItem("File") { Name = "FileMenu" };
        file.DropDown.Name = "FileDropDown";
        file.DropDownItems.Add(new ToolStripMenuItem("Open", null, (_, _) => _response.Text = "menu open") { Name = "OpenCommand" });
        menu.Items.Add(file);
        Controls.Add(pad);
        Controls.Add(list);
        Controls.Add(dialogButton);
        Controls.Add(failing);
        Controls.Add(menu);

        Controls.Add(button);
        Controls.Add(input);
        Controls.Add(_response);
        Controls.Add(panel);
    }

    [DevFlowAction("librewinforms.echo", Description = "Echoes an input string for invoke API tests.")]
    public static string Echo(string value) => $"echo:{value}";
}

/// <summary>A surface that reports the pointer and key events it receives.</summary>
internal sealed class InputPad : Control
{
    private readonly List<string> _events = [];

    public InputPad() => SetStyle(ControlStyles.Selectable, true);

    public event Action<string>? Report;

    protected override bool IsInputKey(Keys keyData) => true;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        _events.Clear();
        Add($"down {e.Button} {e.X},{e.Y} {ModifierKeys}");
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (e.Button != MouseButtons.None)
            Add($"drag {e.X},{e.Y}");
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Add($"up {e.Button}");
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _events.Clear();
        Add($"wheel {e.Delta}");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        _events.Clear();
        Add($"key {e.KeyData}");
    }

    private void Add(string text)
    {
        _events.Add(text);
        Report?.Invoke(string.Join("; ", _events));
    }
}
