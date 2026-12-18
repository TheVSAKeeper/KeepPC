using System.Windows;
using System.Windows.Input;

namespace KeepPC.Wpf;

internal sealed class ShiftPause(Action<bool> setHeld)
{
    internal static void Attach(Window window, Action<bool> setHeld)
    {
        var tracker = new ShiftPause(setHeld);
        window.Activated += tracker.Start;
        window.Deactivated += tracker.Stop;
        window.Closed += tracker.Stop;
    }

    private void Start(object? sender, EventArgs e)
    {
        InputManager.Current.PreProcessInput += TrackShift;
        ReadShift();
    }

    private void Stop(object? sender, EventArgs e)
    {
        InputManager.Current.PreProcessInput -= TrackShift;
        setHeld(false);
    }

    private void ReadShift() => setHeld(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));

    private void TrackShift(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is KeyEventArgs key && !key.IsRepeat &&
            (key.RoutedEvent == Keyboard.PreviewKeyDownEvent || key.RoutedEvent == Keyboard.PreviewKeyUpEvent) &&
            (key.Key == Key.System ? key.SystemKey : key.Key) is Key.LeftShift or Key.RightShift)
            ReadShift();
    }
}
