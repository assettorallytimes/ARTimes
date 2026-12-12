namespace ARTimes.UI;

/// <summary>
/// How far the wheel scrolls: as much as it turned. A mouse turns by whole notches of 120;
/// a touchpad sends many small turns. What one leaves over (less than a pixel, less than a
/// notch) counts with the next, so that a slow gesture is not lost.
/// </summary>
internal sealed class WheelAmount
{
    /// <summary>One notch, as Windows counts it (WHEEL_DELTA).</summary>
    public const int Notch = 120;

    private const double PerNotch = 48;   // three 16 px lines, as WPF's ScrollViewer

    private double _rest;

    /// <summary>The offset after a turn of <paramref name="delta"/> (up when positive), from 0
    /// to <paramref name="end"/>, on a whole pixel of the screen, where the text stays sharp.
    /// <paramref name="scale"/> is the screen's: 1.5 at 150 %.</summary>
    public double Offset(double offset, double end, int delta, double scale)
    {
        double wanted = offset + _rest - delta / (double)Notch * PerNotch;
        _rest = 0;
        if (wanted <= 0) return 0;
        if (wanted >= end) return end;
        double shown = Math.Round(wanted * scale) / scale;
        _rest = wanted - shown;
        return Math.Min(shown, end);
    }

    /// <summary>For a list that scrolls by whole items: true when the turns add up to a notch.</summary>
    public bool WholeNotch(int delta)
    {
        // back the other way: what was left over no longer counts
        if (_rest * delta < 0) _rest = 0;
        _rest += delta;
        if (Math.Abs(_rest) < Notch) return false;
        _rest %= Notch;
        return true;
    }
}
