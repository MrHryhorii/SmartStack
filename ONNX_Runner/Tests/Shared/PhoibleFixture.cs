internal static class PhoibleFixture
{
    /// <summary>Resolves the packaged test database independently of the working directory.</summary>
    internal static string RequiredPath
    {
        get
        {
            string path = Path.Combine(AppContext.BaseDirectory, "PHOIBLE", "phoible.csv");
            if (!File.Exists(path))
                throw new FileNotFoundException("Required PHOIBLE test database is missing. Rebuild the test project.", path);
            return path;
        }
    }

    /// <summary>Simulates an absent catalog without depending on files in the working directory.</summary>
    internal static string MissingPath { get; } =
        Path.Combine(Path.GetTempPath(), $"tsubaki-missing-phoible-{Guid.NewGuid():N}.csv");
}
