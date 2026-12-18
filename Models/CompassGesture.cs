namespace AhsAnnotate.Models;

/// <summary>What releasing the mouse does at the end of a compass press.</summary>
public enum CompassReleaseAction
{
    /// <summary>A plain click placed the centre; compass stays armed and
    /// the next press-drag sweeps the arc (precise two-step placement).</summary>
    ArmForSweep,

    /// <summary>Draw the circle/arc ink and put the compass away
    /// (one-shot: back to the previous tool, no menu revisit).</summary>
    CompleteInk,

    /// <summary>Nothing drawn; compass is put away.</summary>
    Cancel
}

/// <summary>
/// Pure compass gesture maths (no WPF), so the one-shot flow AhsAn asked
/// for is unit-testable: press the centre, drag around, release — the
/// circle/arc is ink and the compass deselects itself. A plain click on
/// the centre instead arms the classic two-step sweep.
/// </summary>
public static class CompassGesture
{
    /// <summary>Below this radius (page points) there is no circle to draw.</summary>
    public const double MinRadiusPt = 4;

    /// <summary>A press that moved less than this (screen DIP) is a click,
    /// not a drag.</summary>
    public const double ClickSlopDip = 8;

    /// <summary>Once the sweep passes this angle the radius locks, so the
    /// hand wobbling in/out while going around cannot change the circle.</summary>
    public const double RadiusLockSweepRad = 0.26; // ~15 degrees

    /// <summary>
    /// Decides a mouse release. <paramref name="sweepPress"/> is the
    /// second press of the two-step flow (centre already armed); it
    /// always completes. A centre press completes only when it was a
    /// real drag with a usable radius; a plain click arms the sweep.
    /// </summary>
    public static CompassReleaseAction DecideRelease(
        bool sweepPress, double radiusPt, double dragScreenDip)
    {
        if (sweepPress)
            return radiusPt >= MinRadiusPt
                ? CompassReleaseAction.CompleteInk
                : CompassReleaseAction.Cancel;
        if (radiusPt < MinRadiusPt || dragScreenDip < ClickSlopDip)
            return CompassReleaseAction.ArmForSweep;
        return CompassReleaseAction.CompleteInk;
    }

    /// <summary>
    /// Radius while dragging from the centre: follows the cursor distance
    /// until the sweep is clearly under way, then locks. Returns the
    /// radius to use and whether it is now locked.
    /// </summary>
    public static (double RadiusPt, bool Locked) RadiusAfterMove(
        double currentRadiusPt, double cursorDistancePt, double sweepRad, bool locked)
    {
        if (locked) return (currentRadiusPt, true);
        bool lockNow = Math.Abs(sweepRad) >= RadiusLockSweepRad &&
                       cursorDistancePt >= MinRadiusPt;
        return (cursorDistancePt, lockNow);
    }
}
