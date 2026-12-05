using System.Reflection;
using SptDataDiff.Core;

namespace SptDataDiff.Cli;

public static class Program
{
    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0)
        {
            WriteUsage(stderr);
            return 2;
        }

        if (args[0] is "-h" or "--help")
        {
            WriteUsage(stdout);
            return 0;
        }

        if (args[0] is "-v" or "--version")
        {
            var version = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? "0.1.0";
            stdout.WriteLine($"spt-data-diff {version} (schemaVersion: {SchemaConstants.CurrentSchemaVersion})");
            return 0;
        }

        stderr.WriteLine($"Unknown or unimplemented command: '{args[0]}'. Run 'spt-data-diff --help' for usage.");
        return 2;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine($"spt-data-diff (schemaVersion: {SchemaConstants.CurrentSchemaVersion})");
        writer.WriteLine("Usage:");
        writer.WriteLine("  spt-data-diff snapshot <spt-data-dir> <out.json.gz>");
        writer.WriteLine("  spt-data-diff diff <before> <after> [options]");
        writer.WriteLine("  spt-data-diff --help | --version");
    }
}
