using System.Diagnostics;
using System.Security.Principal;

namespace FolderWall.Tests;

internal sealed class TestFailureException : Exception
{
    public TestFailureException(string message) : base(message)
    {
    }
}

internal sealed class TestSkipException : Exception
{
    public TestSkipException(string message) : base(message)
    {
    }
}

internal static class Check
{
    public static void True(bool condition, string message)
    {
        if (!condition)
        {
            throw new TestFailureException(message);
        }
    }

    public static void False(bool condition, string message) => True(!condition, message);

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new TestFailureException($"{message}. Atteso: {expected}. Trovato: {actual}.");
        }
    }

    public static void Contains(string expectedSubstring, string actual, string message)
    {
        if (!actual.Contains(expectedSubstring, StringComparison.OrdinalIgnoreCase))
        {
            throw new TestFailureException($"{message}. '{expectedSubstring}' non trovato in '{actual}'.");
        }
    }

    public static TException Throws<TException>(Action action, string message) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new TestFailureException($"{message}. Attesa {typeof(TException).Name}, ottenuta {ex.GetType().Name}: {ex.Message}");
        }
        throw new TestFailureException($"{message}. Nessuna eccezione {typeof(TException).Name} generata.");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string message) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new TestFailureException($"{message}. Attesa {typeof(TException).Name}, ottenuta {ex.GetType().Name}: {ex.Message}");
        }
        throw new TestFailureException($"{message}. Nessuna eccezione {typeof(TException).Name} generata.");
    }

    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; }

    public TempDirectory(string name = "case")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FolderWall.Tests", $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
            {
                ResetAttributes(Path);
                Directory.Delete(Path, recursive: true);
            }
        }
        catch
        {
            // Pulizia best-effort: i test non devono fallire solo per il cleanup.
        }
    }

    private static void ResetAttributes(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         IgnoreInaccessible = true,
                         AttributesToSkip = 0
                     }))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
        }
        catch
        {
            // Ignora.
        }
    }
}

internal static class ProcessHelper
{
    public static (int ExitCode, string StdOut, string StdErr) Run(string fileName, IEnumerable<string> arguments, int timeoutMs = 60_000)
    {
        var info = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }
        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Impossibile avviare {fileName}.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(timeoutMs))
        {
            try { process.Kill(entireProcessTree: true); } catch { }
            throw new TimeoutException($"{fileName} non terminato entro {timeoutMs} ms.");
        }
        Task.WaitAll(stdout, stderr);
        return (process.ExitCode, stdout.Result, stderr.Result);
    }
}
