using System.Diagnostics;

namespace FolderWall.Tests;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var integration = args.Any(a => a.Equals("--integration", StringComparison.OrdinalIgnoreCase));

        var tests = new List<(string Name, Func<Task> Run)>();
        if (integration)
        {
            tests.AddRange(IntegrationTests.All());
        }
        else
        {
            tests.AddRange(UnitTests.All());
        }

        Console.WriteLine($"FolderWall — {(integration ? "test di integrazione reali" : "test unitari")}");
        Console.WriteLine($"Ambiente: {Environment.OSVersion.VersionString}; amministratore: {Check.IsAdministrator()}");
        Console.WriteLine(new string('-', 78));

        if (integration && !Check.IsAdministrator())
        {
            Console.Error.WriteLine("SKIP: i test di integrazione richiedono una console con privilegi amministratore.");
            Console.Error.WriteLine("Avviare PowerShell come amministratore e rieseguire: dotnet run --project tests\\FolderWall.Tests -- --integration");
            return 2;
        }

        var passed = 0;
        var failed = 0;
        var skipped = 0;
        var totalClock = Stopwatch.StartNew();

        foreach (var test in tests)
        {
            var clock = Stopwatch.StartNew();
            try
            {
                await test.Run();
                clock.Stop();
                passed++;
                Console.WriteLine($"[PASS] {test.Name} ({clock.ElapsedMilliseconds} ms)");
            }
            catch (TestSkipException ex)
            {
                clock.Stop();
                skipped++;
                Console.WriteLine($"[SKIP] {test.Name}: {ex.Message}");
            }
            catch (Exception ex)
            {
                clock.Stop();
                failed++;
                Console.Error.WriteLine($"[FAIL] {test.Name} ({clock.ElapsedMilliseconds} ms)");
                Console.Error.WriteLine($"       {ex.GetType().Name}: {ex.Message}");
            }
        }

        totalClock.Stop();
        Console.WriteLine(new string('-', 78));
        Console.WriteLine($"Risultato: {passed} superati, {failed} falliti, {skipped} saltati in {totalClock.Elapsed.TotalSeconds:F2}s.");
        return failed > 0 ? 1 : 0;
    }
}
