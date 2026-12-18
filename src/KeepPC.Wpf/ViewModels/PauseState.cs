namespace KeepPC.Wpf.ViewModels;

internal sealed class PauseState
{
    private bool _manual;
    private bool _shift;

    public bool Paused => _manual || _shift;
    public string Label => _manual ? "Продолжить" : _shift ? "Оставить на паузе" : "Пауза (удерживайте Shift для временной паузы)";

    public void Toggle() => _manual = !_manual;
    public void Freeze() => _manual = true;
    public void ClearManualPause() => _manual = false;

    public bool SetShift(bool held)
    {
        if (_shift == held) return false;
        _shift = held;
        return true;
    }
}
