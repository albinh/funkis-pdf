namespace FunkisPdf.Tests;

/// <summary>Minimal assertions: print each check, count failures, exit code 1 if any failed.</summary>
public static class Check
{
    public static int Failures { get; private set; }
    public static int Passed { get; private set; }

    public static void That(bool ok, string what, string? detail = null)
    {
        if (ok) Passed++; else Failures++;
        Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what + (detail != null && !ok ? "   (" + detail + ")" : ""));
    }

    public static void Equal<T>(T expected, T actual, string what) =>
        That(EqualityComparer<T>.Default.Equals(expected, actual), what, $"expected {expected}, got {actual}");

    public static void Section(string name) => Console.WriteLine("== " + name);

    public static int Finish()
    {
        Console.WriteLine();
        Console.WriteLine(Failures == 0 ? $"All {Passed} checks passed." : $"{Failures} of {Passed + Failures} checks FAILED.");
        return Failures == 0 ? 0 : 1;
    }
}
