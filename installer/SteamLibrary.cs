using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

internal static class SteamLibrary
{
    private const string ManifestName = "appmanifest_5592220.acf";
    private const string ValueExpression = @"""((?:[^""\\]|\\.)*)""";

    internal sealed class Game
    {
        internal readonly string Directory;
        internal readonly string Build;

        internal Game(string directory, string build)
        {
            Directory = directory;
            Build = build;
        }
    }

    internal static Game Detect()
    {
        var roots = new[]
        {
            ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
            ReadRegistry(Registry.LocalMachine, @"Software\WOW6432Node\Valve\Steam", "InstallPath"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam")
        }.Where(root => !string.IsNullOrWhiteSpace(root)).Distinct(StringComparer.OrdinalIgnoreCase);
        var libraries = new HashSet<string>(roots, StringComparer.OrdinalIgnoreCase);
        foreach (string root in roots)
            foreach (string path in Values(ReadOptional(Path.Combine(root, "steamapps", "libraryfolders.vdf")), "path"))
                if (Path.IsPathRooted(path))
                    libraries.Add(path);

        foreach (string library in libraries)
        {
            string steamApps = Path.Combine(library, "steamapps");
            var manifest = ReadOptional(Path.Combine(steamApps, ManifestName));
            var installDir = Values(manifest, "installdir").FirstOrDefault();
            if (string.IsNullOrWhiteSpace(installDir) || installDir == "." || installDir == ".." ||
                installDir.IndexOfAny(Path.GetInvalidFileNameChars()) != -1)
                continue;
            var directory = Path.Combine(steamApps, "common", installDir);
            try
            {
                return new Game(InstallerCore.ValidateGameDirectory(directory), Values(manifest, "buildid").FirstOrDefault());
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    private static string ReadRegistry(RegistryKey hive, string name, string value)
    {
        try
        {
            using (var key = hive.OpenSubKey(name, false))
                return key == null ? null : key.GetValue(value) as string;
        }
        catch (System.Security.SecurityException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static string ReadOptional(string path)
    {
        try
        {
            if (new FileInfo(path).Length <= 2 * 1024 * 1024)
                return File.ReadAllText(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return "";
    }

    private static IEnumerable<string> Values(string text, string key)
    {
        foreach (Match match in Regex.Matches(text, "\"" + key + "\"\\s+" + ValueExpression, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase))
            yield return match.Groups[1].Value.Replace("\\\\", "\\").Replace("\\\"", "\"");
    }
}
