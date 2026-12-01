namespace ApexRig.App.Motion;

/// <summary>Easing curves used by the motion helpers (t in 0..1 → progress).</summary>
public static class Easing
{
    public static double CubicOut(double t)
    {
        t = Math.Clamp(t, 0, 1);
        var u = 1 - t;
        return 1 - u * u * u;
    }

    /// <summary>Ease-out with a slight overshoot past 1 before settling (used by the toggle knob).</summary>
    public static double BackOut(double t, double overshoot = 1.2)
    {
        t = Math.Clamp(t, 0, 1) - 1;
        return t * t * ((overshoot + 1) * t + overshoot) + 1;
    }
}
