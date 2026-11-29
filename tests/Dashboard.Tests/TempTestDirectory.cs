namespace Dashboard.Tests;

internal sealed class TempTestDirectory : IDisposable
{
    private static readonly Lazy<string> RepositoryRoot = new(FindRepositoryRoot);

    public TempTestDirectory(string name)
    {
        var runRoot = System.IO.Path.Combine(RepositoryRoot.Value, ".tmp", "tests", "dotnet");
        Path = System.IO.Path.Combine(runRoot, $"{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public static string RepoRoot => RepositoryRoot.Value;

    public void Dispose()
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (!Directory.Exists(Path)) return;
            try
            {
                Directory.Delete(Path, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 9)
            {
                Thread.Sleep(50);
            }
            catch (UnauthorizedAccessException) when (attempt < 9)
            {
                Thread.Sleep(50);
            }
            catch
            {
                return;
            }
        }
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "Dashboard.csproj")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate Dashboard.csproj above test base directory.");
    }
}
