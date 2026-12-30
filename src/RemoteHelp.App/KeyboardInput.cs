using RemoteHelp.Core;
using System.Windows;
using System.Windows.Input;

namespace RemoteHelp.App;

public partial class MainWindow
{
    private ClipboardSession? clipboard;
    private bool keyboardAllowed;
    private bool CanType => keyboardAllowed && IsActive && Picture.IsKeyboardFocused;

    private void KeyboardFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!CanType)
            pendingEvents.RemoveAll(item => item.Action is InputAction.Key or InputAction.Text);
        KeyboardStatus.Text = CanType ? "Tastatur aktiv" : "Zum Tippen ins Bild klicken";
    }

    private void TypeText(object sender, TextCompositionEventArgs e)
    {
        if (!CanType) return;
        foreach (char ch in e.Text)
            if (!char.IsControl(ch)) Enqueue(new(InputAction.Text, ch, 0));
        e.Handled = true;
    }

    private void TypeKey(object sender, KeyEventArgs e)
    {
        if (!CanType || e.Key == Key.F11 || (e.Key == Key.Escape && WindowStyle == WindowStyle.None)) return;
        var mods = Keyboard.Modifiers;
        if ((mods & (ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
        if (mods == ModifierKeys.Control && e.Key is Key.C or Key.V && clipboard != null)
        {
            e.Handled = true;
            if (e.IsRepeat) return;
            if (e.Key == Key.V) _ = clipboard.SendAsync();
            else if (clipboard.RequestCopy() is { } copy) Enqueue(copy);
            return;
        }
        bool ctrl = mods.HasFlag(ModifierKeys.Control);
        int key = KeyInterop.VirtualKeyFromKey(e.Key);
        bool command = key is 8 or 9 or 13 or 27 or (>= 33 and <= 40) or 45 or 46 or (>= 112 and <= 123);
        if (!command && !(ctrl && key is (>= 48 and <= 57) or (>= 65 and <= 90))) return;
        ushort flags = (ushort)((ctrl ? 1 : 0) | (mods.HasFlag(ModifierKeys.Shift) ? 2 : 0));
        Enqueue(new(InputAction.Key, (ushort)key, flags));
        e.Handled = true;
    }
}
