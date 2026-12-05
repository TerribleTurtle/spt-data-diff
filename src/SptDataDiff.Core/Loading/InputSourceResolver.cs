using SptDataDiff.Core.Models;
using SptDataDiff.Core.Serialization;

namespace SptDataDiff.Core.Loading;

public static class InputSourceResolver
{
    public static SptSnapshot Resolve(string inputPath)
    {
        ArgumentNullException.ThrowIfNull(inputPath);
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            throw new ArgumentException("Input path must not be empty.", nameof(inputPath));
        }

        var fullPath = Path.GetFullPath(inputPath);
        if (Directory.Exists(fullPath))
        {
            return SptDataLoader.LoadFromDirectory(fullPath);
        }

        if (File.Exists(fullPath))
        {
            return SnapshotCodec.Load(fullPath);
        }

        throw new FileNotFoundException(
            $"Input path '{fullPath}' does not exist as an SPT_Data directory or '.json.gz' snapshot file.",
            fullPath);
    }
}
