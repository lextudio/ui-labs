using System.Collections;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Microsoft.Maui.DevFlow.Agent.Core;

namespace LeXtudio.DevFlow.Agent.WinForms;

public sealed class WinFormsVisualTreeWalker
{
    private readonly ConditionalWeakTable<Control, string> _stableIds = new();
    private readonly Dictionary<string, Control> _byId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ItemTarget> _itemsById = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The most items reported for one control: a virtual list can hold millions.</summary>
    private const int MaxItems = 200;

    /// <summary>A control, or an item drawn by a control, with its bounds in that control's client area.</summary>
    public sealed record ItemTarget(Control Owner, Rectangle Bounds);

    public List<ElementInfo> WalkTree()
    {
        _byId.Clear();
        _itemsById.Clear();
        var roots = new List<ElementInfo>();
        foreach (Form form in Application.OpenForms)
            roots.Add(BuildElement(form, null));
        // Menus, drop-downs and context menus are windows of their own that no form contains.
        foreach (var popup in VisiblePopups())
            roots.Add(BuildElement(popup, null));
        return roots;
    }

    /// <summary>The open menus and drop-downs of this thread, in the order they were created.</summary>
    /// <remarks>
    /// Windows Forms keeps the list to itself. Without the internal property the popups are missing from the tree,
    /// and nothing else changes.
    /// </remarks>
    public static IReadOnlyList<ToolStripDropDown> VisiblePopups()
    {
        var all = typeof(ToolStripManager).GetProperty("ToolStrips", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            ?.GetValue(null) as IEnumerable;
        return all is null ? [] : [.. all.OfType<ToolStripDropDown>().Where(popup => !popup.IsDisposed && popup.IsHandleCreated && popup.Visible)];
    }

    public ElementInfo? FindElementById(string id)
    {
        foreach (var root in WalkTree())
        {
            var match = Find(root, id);
            if (match != null) return match;
        }
        return null;
    }

    public Control? ResolveControlById(string id)
    {
        _ = WalkTree();
        _byId.TryGetValue(id, out var control);
        return control;
    }

    /// <summary>Resolves a control or an item of a control.</summary>
    public ItemTarget? ResolveTargetById(string id)
        => ResolveControlById(id) is { } control
            ? new ItemTarget(control, control.ClientRectangle)
            : _itemsById.GetValueOrDefault(id);

    /// <summary>The id a control has in the tree, or null when it has not been part of one.</summary>
    public string? IdOf(Control control) => _stableIds.TryGetValue(control, out var id) ? id : null;

    private static ElementInfo? Find(ElementInfo node, string id)
    {
        if (node.Id == id) return node;
        if (node.Children == null) return null;
        foreach (var c in node.Children)
        {
            var m = Find(c, id);
            if (m != null) return m;
        }
        return null;
    }

    private static Dictionary<string, string?>? BuildFrameworkProperties(Control c)
    {
        var props = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["backColor"] = ColorToString(c.BackColor),
            ["foreColor"] = ColorToString(c.ForeColor),
        };
        if (c.TopLevelControl == c)
        {
            // What turns the window coordinates of the tree into the screen coordinates of the pointer actions.
            var origin = c.PointToScreen(Point.Empty);
            props["screenX"] = origin.X.ToString(System.Globalization.CultureInfo.InvariantCulture);
            props["screenY"] = origin.Y.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (c is ListView list)
        {
            props["view"] = list.View.ToString();
            props["itemCount"] = (list.VirtualMode ? list.VirtualListSize : list.Items.Count).ToString(System.Globalization.CultureInfo.InvariantCulture);
            props["selectedIndices"] = string.Join(",", list.SelectedIndices.Cast<int>().Take(MaxItems));
            props["columnWidths"] = string.Join(",", list.Columns.Cast<ColumnHeader>().Select(column => column.Width));
        }

        return props;
    }

    private static string ColorToString(System.Drawing.Color color)
    {
        return color.A == 255
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private ElementInfo BuildElement(Control c, string? parentId)
    {
        var id = _stableIds.GetValue(c, x => string.IsNullOrWhiteSpace(x.Name) ? $"_winforms_{Guid.NewGuid():N}" : x.Name);
        _byId[id] = c;

        var bounds = Measure(c);
        var isWindow = c.TopLevelControl == c;
        var children = c.Controls.Cast<Control>().Select(child => BuildElement(child, id)).ToList();
        children.AddRange(BuildItems(c, id));

        return new ElementInfo
        {
            Id = id,
            ParentId = parentId,
            Type = c.GetType().Name,
            FullType = c.GetType().FullName ?? c.GetType().Name,
            Framework = "winforms",
            AutomationId = c.Name,
            Text = c.Text,
            IsVisible = c.Visible,
            IsEnabled = c.Enabled,
            IsFocused = c.Focused,
            // Bounds are reported relative to the owning window's client area, and WindowBounds states the
            // area they are measured against, which is the convention the shared revision hash and the
            // layout diagnostics both assume.
            Bounds = bounds,
            WindowBounds = isWindow ? bounds : null,
            BoundsQuality = bounds is null ? null : "exact",
            FrameworkProperties = BuildFrameworkProperties(c),
            Children = children
        };
    }

    /// <summary>
    /// The items a control draws itself, so that a menu command or a list row can be found and tapped by id
    /// ("Menu.Open", "Files.item[3]") without working out its coordinates. Lists report the rows in sight.
    /// </summary>
    private IEnumerable<ElementInfo> BuildItems(Control c, string id)
    {
        // Asking for the bounds of an item would create the handle of a control that is not shown yet.
        if (!c.IsHandleCreated || !c.Visible)
            yield break;

        switch (c)
        {
            case ToolStrip strip:
                for (var i = 0; i < strip.Items.Count; i++)
                {
                    var item = strip.Items[i];
                    // A hosted control is a child of the strip and is already in the tree.
                    if (item is ToolStripControlHost || !item.Available)
                        continue;
                    var info = BuildItem(c, id, string.IsNullOrWhiteSpace(item.Name) ? $"{id}.item[{i}]" : $"{id}.{item.Name}",
                        item.GetType(), item.Text, item.Bounds, item.Enabled);
                    info.AutomationId = item.Name;
                    if (item is ToolStripMenuItem menu)
                        info.FrameworkProperties!["checked"] = menu.Checked.ToString();
                    yield return info;
                }

                break;
            case ListView list:
                foreach (var item in VisibleItems(list))
                {
                    var info = BuildItem(c, id, $"{id}.item[{item.Index}]", item.GetType(), item.Text, item.Bounds, true);
                    info.IsFocused = item.Focused;
                    info.FrameworkProperties!["selected"] = item.Selected.ToString();
                    if (list.CheckBoxes)
                        info.FrameworkProperties["checked"] = item.Checked.ToString();
                    if (list.View == View.Details)
                        info.Value = string.Join("\t", item.SubItems.Cast<ListViewItem.ListViewSubItem>().Select(sub => sub.Text));
                    yield return info;
                }

                break;
            case ListBox box:
                for (var i = box.TopIndex; i >= 0 && i < box.Items.Count && i < box.TopIndex + MaxItems; i++)
                {
                    var bounds = box.GetItemRectangle(i);
                    if (!bounds.IntersectsWith(box.ClientRectangle))
                        break;
                    var info = BuildItem(c, id, $"{id}.item[{i}]", typeof(ListBox), box.GetItemText(box.Items[i]), bounds, true);
                    info.Type = "ListBoxItem";
                    info.FrameworkProperties!["selected"] = box.GetSelected(i).ToString();
                    yield return info;
                }

                break;
        }
    }

    private static IEnumerable<ListViewItem> VisibleItems(ListView list)
    {
        var count = list.VirtualMode ? list.VirtualListSize : list.Items.Count;
        // Only these views have a first visible item; the others place their items freely, so all have to be asked.
        // Asking for every item of a virtual list could load millions, so there only the first ones are looked at.
        var ordered = list.View is View.Details or View.List && !(list.ShowGroups && list.Groups.Count > 0);
        var reported = 0;
        for (var i = ordered ? list.TopItem?.Index ?? 0 : 0; i < count && reported < MaxItems; i++)
        {
            var item = list.Items[i];
            if (item.Bounds is { Width: > 0, Height: > 0 } bounds && bounds.IntersectsWith(list.ClientRectangle))
            {
                reported++;
                yield return item;
            }
            else if (ordered || list.VirtualMode && i > MaxItems)
            {
                yield break;
            }
        }
    }

    private ElementInfo BuildItem(Control owner, string ownerId, string id, Type type, string? text, Rectangle bounds, bool enabled)
    {
        // Only the part in sight can be clicked; a row under the edge of a list has its middle outside of it.
        var visible = Rectangle.Intersect(bounds, owner.ClientRectangle);
        _itemsById[id] = new ItemTarget(owner, visible);
        var origin = OriginInWindow(owner);
        return new ElementInfo
        {
            Id = id,
            ParentId = ownerId,
            Type = type.Name,
            FullType = type.FullName ?? type.Name,
            Framework = "winforms",
            Text = text,
            IsVisible = visible is { Width: > 0, Height: > 0 },
            IsEnabled = enabled && owner.Enabled,
            Bounds = new BoundsInfo { X = origin.X + bounds.X, Y = origin.Y + bounds.Y, Width = bounds.Width, Height = bounds.Height },
            BoundsQuality = "exact",
            FrameworkProperties = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>
    /// Measures a control in the client coordinates of its window, or null when it has no meaningful size.
    /// </summary>
    private static BoundsInfo? Measure(Control c)
    {
        try
        {
            if (c.TopLevelControl == c)
            {
                var client = c.ClientSize;
                return client.Width <= 0 || client.Height <= 0 ? null : new BoundsInfo { X = 0, Y = 0, Width = client.Width, Height = client.Height };
            }

            if (c.Width <= 0 || c.Height <= 0)
            {
                return null;
            }

            var origin = c.Parent is null ? c.Location : OriginInWindow(c.Parent) + new Size(c.Location);
            return new BoundsInfo { X = origin.X, Y = origin.Y, Width = c.Width, Height = c.Height };
        }
        catch (InvalidOperationException)
        {
            // The handle or the parent chain went away mid-walk; report the control without geometry
            // rather than failing the whole tree.
            return null;
        }
    }

    /// <summary>
    /// Where the client area of a control starts in the client area of its window. Child locations already include
    /// the scroll offset of their container; a border shifts the client area inside the control.
    /// </summary>
    private static Point OriginInWindow(Control c)
    {
        var window = c.TopLevelControl;
        if (window == c)
            return Point.Empty;
        // A control that has no handle yet has no screen position to ask for.
        if (window is { IsHandleCreated: true } && c.IsHandleCreated)
            return window.PointToClient(c.PointToScreen(Point.Empty));

        var origin = Point.Empty;
        for (var current = c; current is not null && current != window; current = current.Parent)
            origin.Offset(current.Location);
        return origin;
    }
}
