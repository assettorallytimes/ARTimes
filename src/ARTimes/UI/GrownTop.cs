namespace ARTimes.UI;

/// <summary>Where a window that grows or shrinks goes (see <see cref="GrowOnScreen"/>).</summary>
internal static class GrownTop
{
    /// <summary>
    /// The new top of a window whose height goes from <paramref name="before"/> to
    /// <paramref name="after"/>: centred where it was, then moved as little as it takes to
    /// be between <paramref name="areaTop"/> and <paramref name="areaBottom"/>. One too
    /// tall for them has its top, and its title bar, on the screen.
    /// </summary>
    public static int Of(int top, int before, int after, int areaTop, int areaBottom)
        => Math.Max(areaTop, Math.Min(top - (after - before) / 2, areaBottom - after));
}
