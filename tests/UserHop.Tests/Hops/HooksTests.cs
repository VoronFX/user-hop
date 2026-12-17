using System.Diagnostics;

namespace UserHop.Tests;

public sealed class HooksTests
{
    [Fact]
    public void RunsCommandsWithQuotedPaths()
    {
        var folder = Directory.CreateTempSubdirectory("UserHop hooks ");
        try
        {
            var file = Path.Combine(folder.FullName, "out put.txt");

            using (var process = Process.Start(Hooks.StartInfo($"echo hooked> \"{file}\""))!)
            {
                process.WaitForExit();
            }

            Assert.Equal("hooked", File.ReadAllText(file).Trim());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
