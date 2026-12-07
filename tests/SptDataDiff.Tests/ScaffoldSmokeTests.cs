using SptDataDiff.Cli;
using SptDataDiff.Core;

namespace SptDataDiff.Tests;

public sealed class ScaffoldSmokeTests
{
    [Fact]
    public void Core_Assembly_Has_Zero_ThirdParty_Or_Spt_Dependencies()
    {
        var referenced = typeof(SchemaConstants).Assembly.GetReferencedAssemblies();

        Assert.NotEmpty(referenced);
        Assert.All(referenced, asm =>
        {
            var name = asm.Name ?? string.Empty;
            Assert.False(name.StartsWith("SPTushonka", StringComparison.OrdinalIgnoreCase),
                $"Core must not reference SPT packages, found '{name}'.");
            Assert.True(
                name is "System.Runtime" or "netstandard" or "mscorlib"
                || name.StartsWith("System.", StringComparison.Ordinal),
                $"Core must use pure .NET BCL only, found '{name}'.");
        });
    }

    [Fact]
    public void Cli_Assembly_References_Only_Core_And_Bcl()
    {
        var referenced = typeof(Program).Assembly.GetReferencedAssemblies();

        Assert.Contains(referenced, asm => asm.Name == "SptDataDiff.Core");
        Assert.All(referenced, asm =>
        {
            var name = asm.Name ?? string.Empty;
            Assert.True(
                name is "SptDataDiff.Core" or "System.Runtime" or "netstandard" or "mscorlib"
                || name.StartsWith("System.", StringComparison.Ordinal),
                $"CLI must reference only SptDataDiff.Core and .NET BCL, found '{name}'.");
        });
    }

    [Fact]
    public void Cli_Help_Exits_Zero_And_Prints_Commands_And_Schema_Version()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = Program.Run(["--help"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr.ToString());
        var output = stdout.ToString();
        Assert.Contains("snapshot", output, StringComparison.Ordinal);
        Assert.Contains("diff", output, StringComparison.Ordinal);
        Assert.Contains("hideout,globals,bots", output, StringComparison.Ordinal);
        Assert.Contains("schemaVersion: 2", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_Version_Exits_Zero_And_Reports_Schema_Version()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = Program.Run(["--version"], stdout, stderr);

        Assert.Equal(2, SchemaConstants.CurrentSchemaVersion);
        Assert.Equal(1, SchemaConstants.MinSupportedWatchProfileSchemaVersion);
        Assert.Equal(0, exitCode);
        Assert.Empty(stderr.ToString());
        Assert.Contains("schemaVersion: 2", stdout.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData()]
    [InlineData("not-a-command")]
    public void Cli_Missing_Or_Unknown_Command_Exits_Two(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = Program.Run(args, stdout, stderr);

        Assert.Equal(2, exitCode);
        Assert.Empty(stdout.ToString());
        var errorOutput = stderr.ToString();
        Assert.NotEmpty(errorOutput);
        if (args.Length > 0)
        {
            Assert.Contains(args[0], errorOutput, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains("Usage:", errorOutput, StringComparison.Ordinal);
        }
    }
}
