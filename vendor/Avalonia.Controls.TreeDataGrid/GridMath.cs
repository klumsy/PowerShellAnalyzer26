namespace Avalonia.Controls;

// Match the grid's layout comparisons from Avalonia 11.
internal static class GridMath
{
    private const double MachineEpsilon = 2.2204460492503131e-16;

    public static bool AreClose(double first, double second) =>
        first == second ||
        Math.Abs(first - second) < (Math.Abs(first) + Math.Abs(second) + 10) * MachineEpsilon;

    public static bool IsZero(double value) => Math.Abs(value) < 10 * MachineEpsilon;
}
