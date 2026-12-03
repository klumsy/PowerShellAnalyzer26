namespace PowerShellAnalyzer.Application.Models;

public static class ConsoleOutputWidth
{
    public const int Minimum = 24;
    public const int Maximum = 512;
    public const int Default = 200;

    public static int Clamp(int columns) => Math.Clamp(columns, Minimum, Maximum);
}
