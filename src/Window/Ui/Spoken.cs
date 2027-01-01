using System.Runtime.CompilerServices;
using Forms = System.Windows.Forms;
using Gdi = System.Drawing;

namespace TaskManager.Window.Ui;

// What screen readers and other assistive programs get to know: every button and text in view, in reading order.
internal partial class Host
{
    protected override Forms.AccessibleObject CreateAccessibilityInstance() => new Spoken(this);

    private readonly ConditionalWeakTable<Element, Part> _parts = [];

    private List<Element> Readable() => Layers.SelectMany(l => l.All).Where(e => e.Shown && (e is Focusable || e is TextBlock t && t.AllText.Trim() != "" && !t.Symbol && !InNamed(t))).ToList();
    // A button's name already says what is written on it.
    private static bool InNamed(Element e) { for (var p = e.Parent; p != null; p = p.Parent) if (p is Button or TextEntry) return true; return false; }

    private void SayFocus(Element e)
    {
        if (IsHandleCreated && Readable().IndexOf(e) is >= 0 and int i) AccessibilityNotifyClients(Forms.AccessibleEvents.Focus, i);
    }

    /// <summary>For a change that a person who can't see it should hear.</summary>
    public void SayChanged(Element e)
    {
        if (IsHandleCreated && Readable().IndexOf(e) is >= 0 and int i) AccessibilityNotifyClients(Forms.AccessibleEvents.NameChange, i);
    }

    private sealed class Spoken(Host host) : ControlAccessibleObject(host)
    {
        private Part Of(Element e) => host._parts.GetValue(e, x => new Part(host, x));
        public override Forms.AccessibleRole Role => Forms.AccessibleRole.Window;
        public override int GetChildCount() => host.Readable().Count + (host._box?.Visible == true ? 1 : 0);
        public override Forms.AccessibleObject? GetChild(int index)
        {
            var all = host.Readable();
            return index >= 0 && index < all.Count ? Of(all[index]) : index == all.Count && host._box?.Visible == true ? host._box.AccessibilityObject : null;
        }
        public override Forms.AccessibleObject? GetFocused() => host._box?.Focused == true ? host._box.AccessibilityObject : host._focused is { } f ? Of(f) : this;
        public override Forms.AccessibleObject? HitTest(int x, int y)
        {
            var p = host.Units(host.PointToClient(new Gdi.Point(x, y)));
            return host.Readable().LastOrDefault(e => e.Bounds.Contains(p)) is { } e ? Of(e) : this;
        }
    }

    private sealed class Part(Host host, Element element) : Forms.AccessibleObject
    {
        public override Forms.AccessibleObject Parent => host.AccessibilityObject;
        public override Gdi.Rectangle Bounds
        {
            get { var r = Px.Of(element.Bounds); return host.RectangleToScreen(new Gdi.Rectangle(r.Left, r.Top, r.Width, r.Height)); }
        }
        public override string? Name
        {
            get => element.SpokenName ?? (element is TextBlock t ? t.AllText : string.Join(" ", element.All.OfType<TextBlock>().Where(x => x.Shown && !x.Symbol).Select(x => x.AllText)));
            set { }
        }
        public override string? Description => element.ToolTip;
        public override Forms.AccessibleRole Role => element is Button ? Forms.AccessibleRole.PushButton : element is TextEntry ? Forms.AccessibleRole.Text : element is Focusable ? Forms.AccessibleRole.ListItem : Forms.AccessibleRole.StaticText;
        public override string? Value { get => element is TextEntry e ? e.Text : null; set { if (element is TextEntry e) e.Text = value ?? ""; } }
        private bool OutOfView => Chain(element.Parent).OfType<ScrollViewer>().Any(s => element.Bounds.Bottom <= s.Bounds.Y || element.Bounds.Y >= s.Bounds.Bottom);
        public override Forms.AccessibleStates State => (OutOfView ? Forms.AccessibleStates.Offscreen : 0) | Own;
        private Forms.AccessibleStates Own => element is not Focusable f ? Forms.AccessibleStates.ReadOnly
            : (f.IsEnabled ? Forms.AccessibleStates.Focusable : Forms.AccessibleStates.Unavailable) | (host._focused == f ? Forms.AccessibleStates.Focused : 0);
        public override string? DefaultAction => element is Button ? "Press" : null;
        public override void DoDefaultAction() { if (element is Button b) host.BeginInvoke(b.Push); }
        public override void Select(Forms.AccessibleSelection flags) { if (flags.HasFlag(Forms.AccessibleSelection.TakeFocus) && element is Focusable f) host.SetFocus(f, FocusState.Keyboard); }
        public override Forms.AccessibleObject? Navigate(Forms.AccessibleNavigation to)
        {
            var all = host.Readable();
            int i = all.IndexOf(element) + (to == Forms.AccessibleNavigation.Next ? 1 : to == Forms.AccessibleNavigation.Previous ? -1 : int.MinValue / 2);
            return i >= 0 && i < all.Count ? host._parts.GetValue(all[i], x => new Part(host, x)) : null;
        }
    }
}
