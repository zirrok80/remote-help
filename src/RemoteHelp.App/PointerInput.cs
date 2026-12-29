using RemoteHelp.Core;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace RemoteHelp.App;

public partial class MainWindow
{
    private bool controlling;
    private readonly List<RemoteInput> pendingEvents = [];

    private RemoteInput[] DrainEvents()
    {
        var batch = pendingEvents.ToArray();
        pendingEvents.Clear();
        return batch;
    }

    private void Enqueue(RemoteInput next)
    {
        if (next.Action == InputAction.Move && pendingEvents.Count > 0 && pendingEvents[^1].Action == InputAction.Move)
            pendingEvents[^1] = next;
        else if (pendingEvents.Count < 64)
            pendingEvents.Add(next);
        else
            active?.Cancel();
    }

    private bool Forward(MouseEventArgs e, InputAction action, int delta = 0)
    {
        if (!controlling || Picture.Source is not BitmapSource image) return false;
        var point = e.GetPosition(Picture);
        var item = RemoteInput.Map(action, point.X, point.Y, Picture.ActualWidth, Picture.ActualHeight,
            image.PixelWidth, image.PixelHeight, delta);
        if (item == null) return false;
        Enqueue(item.Value);
        e.Handled = true;
        return true;
    }

    private void MovePointer(object sender, MouseEventArgs e) => Forward(e, InputAction.Move);
    private void ScrollPointer(object sender, MouseWheelEventArgs e) => Forward(e, InputAction.Wheel, e.Delta);

    private void PressPointer(object sender, MouseButtonEventArgs e)
    {
        if (keyboardAllowed) Picture.Focus();
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (Forward(e, e.ChangedButton == MouseButton.Left ? InputAction.LeftDown : InputAction.RightDown))
        {
            if (!Picture.CaptureMouse()) Enqueue(new(InputAction.Release, 0, 0));
        }
    }

    private void ReleasePointer(object sender, MouseButtonEventArgs e)
    {
        if (!controlling || !Picture.IsMouseCaptured || e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (!Forward(e, e.ChangedButton == MouseButton.Left ? InputAction.LeftUp : InputAction.RightUp))
            Enqueue(new(InputAction.Release, 0, 0));
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released)
            Picture.ReleaseMouseCapture();
    }

    private void LostPointer(object sender, MouseEventArgs e)
    {
        if (controlling) Enqueue(new(InputAction.Release, 0, 0));
    }

    protected override void OnDeactivated(EventArgs e)
    {
        if (keyboardAllowed) Keyboard.ClearFocus();
        Picture?.ReleaseMouseCapture();
        base.OnDeactivated(e);
    }
}



