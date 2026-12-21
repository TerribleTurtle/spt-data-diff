using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace SptDataDiff.Core.Impact;

public static partial class ModDirectoryScanner
{
    private const string SptConfigNamespace = "SPTarkov.Server.Core.Models.Spt.Config";

    private static string ResolveEnclosingScanRoot(string fileDir, List<string> canonicalScanRoots)
    {
        string? bestRoot = null;
        foreach (var root in canonicalScanRoots)
        {
            if (IsSameOrDescendantDirectory(fileDir, root)
                && (bestRoot is null || root.Length < bestRoot.Length))
            {
                bestRoot = root;
            }
        }

        return bestRoot ?? fileDir;
    }

    private static string ResolveOwningProjectScope(
        string fileDir,
        string outerScanRoot,
        Dictionary<string, List<string>> csprojFilesByDir,
        out string? csprojDir)
    {
        var cur = fileDir;
        while (!string.IsNullOrEmpty(cur) && IsSameOrDescendantDirectory(cur, outerScanRoot))
        {
            if (csprojFilesByDir.ContainsKey(cur))
            {
                csprojDir = cur;
                return cur;
            }

            if (PathComparer.Equals(cur, outerScanRoot))
            {
                break;
            }

            var parent = Path.GetDirectoryName(cur);
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            cur = NormalizeDirectoryPath(parent);
        }

        csprojDir = null;
        return outerScanRoot;
    }

    private static bool IsSameOrDescendantDirectory(string candidateDir, string ancestorDir)
    {
        if (PathComparer.Equals(candidateDir, ancestorDir))
        {
            return true;
        }

        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var prefix = ancestorDir.EndsWith(Path.DirectorySeparatorChar)
            ? ancestorDir
            : ancestorDir + Path.DirectorySeparatorChar;
        return candidateDir.StartsWith(prefix, comparison);
    }

    private static bool EvaluateProjectSptConfigUsing(
        string projectScopeKey,
        string? csprojDir,
        string fileDir,
        string outerScanRoot,
        HashSet<string> projectsWithGlobalUsing,
        Dictionary<string, List<string>> csprojFilesByDir,
        Dictionary<string, string> buildPropsByDir)
    {
        if (projectsWithGlobalUsing.Contains(projectScopeKey))
        {
            return true;
        }

        var propsChain = new Stack<string>();
        var probe = csprojDir ?? fileDir;
        while (!string.IsNullOrEmpty(probe) && IsSameOrDescendantDirectory(probe, outerScanRoot))
        {
            if (buildPropsByDir.TryGetValue(probe, out var propsFile))
            {
                propsChain.Push(propsFile);
                if (!FileContainsMsBuildImport(propsFile))
                {
                    break;
                }
            }

            if (PathComparer.Equals(probe, outerScanRoot))
            {
                break;
            }

            var parent = Path.GetDirectoryName(probe);
            if (string.IsNullOrEmpty(parent))
            {
                break;
            }

            probe = NormalizeDirectoryPath(parent);
        }

        var baseIncluded = false;
        while (propsChain.Count > 0)
        {
            ApplyMsBuildSptConfigUsing(propsChain.Pop(), ref baseIncluded);
        }

        if (csprojDir is not null && csprojFilesByDir.TryGetValue(csprojDir, out var csprojPaths))
        {
            foreach (var csprojPath in csprojPaths)
            {
                var projectIncluded = baseIncluded;
                ApplyMsBuildSptConfigUsing(csprojPath, ref projectIncluded);
                if (projectIncluded)
                {
                    return true;
                }
            }

            return false;
        }

        return baseIncluded;
    }

    private static bool FileContainsMsBuildImport(string xmlFilePath)
    {
        try
        {
            var raw = File.ReadAllText(xmlFilePath, Encoding.UTF8);
            return raw.Contains("<Import", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void ApplyMsBuildSptConfigUsing(string xmlFilePath, ref bool isIncluded)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var stream = File.OpenRead(xmlFilePath);
            using var reader = XmlReader.Create(stream, settings);
            var doc = XDocument.Load(reader, LoadOptions.None);

            foreach (var el in doc.Descendants())
            {
                if (!string.Equals(el.Name.LocalName, "Using", StringComparison.Ordinal))
                {
                    continue;
                }

                var alias = (string?)el.Attribute("Alias")
                    ?? el.Elements().FirstOrDefault(static c => string.Equals(c.Name.LocalName, "Alias", StringComparison.Ordinal))?.Value;
                if (!string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                if (ContainsSemicolonItem((string?)el.Attribute("Include"), SptConfigNamespace))
                {
                    isIncluded = true;
                }

                if (ContainsSemicolonItem((string?)el.Attribute("Remove"), SptConfigNamespace))
                {
                    isIncluded = false;
                }
            }
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            // Ignore malformed or unreadable MSBuild project fragments without failing mod directory scans.
        }
    }

    private static bool ContainsSemicolonItem(string? rawList, string expectedItem)
    {
        if (string.IsNullOrWhiteSpace(rawList))
        {
            return false;
        }

        foreach (var segment in rawList.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(segment, expectedItem, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
