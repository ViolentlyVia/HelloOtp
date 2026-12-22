using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace MakeDeb;

/// <summary>
/// Writes a Debian package directly, so it can be built on Windows without dpkg-deb. A .deb is an
/// ar archive holding debian-binary, control.tar.gz and data.tar.gz. Every file is owned by root.
/// </summary>
public static class DebPackage
{
    public const string InstallDirectory = "usr/lib/hellootp";
    public const string ExecutableName = "hellootp";
    public const string WidgetDirectory = "usr/share/plasma/plasmoids/io.github.violentlyvia.hellootp.codes";

    private const UnixFileMode Directory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
    private const UnixFileMode Executable = Directory;
    private const UnixFileMode Regular = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private static readonly string[] Scripts = { "postinst", "prerm", "postrm" };

    /// <summary>Builds the package from the app's publish folder and the packaging folder.</summary>
    public static void Build(string publishDirectory, string packagingDirectory, string version, string outputPath, DateTimeOffset modified)
    {
        var files = Collect(publishDirectory, packagingDirectory);
        var installedKilobytes = files.Sum(file => (file.Content.LongLength + 1023) / 1024);

        var control = Text(packagingDirectory, "control")
            .Replace("{version}", version, StringComparison.Ordinal)
            .Replace("{installed-size}", installedKilobytes.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
        if (control.Contains('{'))
            throw new InvalidDataException("The control file has a placeholder that was not filled in.");

        var md5sums = new StringBuilder();
        foreach (var file in files.Where(file => !file.Path.StartsWith("etc/", StringComparison.Ordinal)))
            md5sums.Append(Convert.ToHexString(MD5.HashData(file.Content)).ToLowerInvariant()).Append("  ").Append(file.Path).Append('\n');

        var controlEntries = new List<PackageFile>
        {
            new("control", Encoding.UTF8.GetBytes(control), Regular),
            new("md5sums", Encoding.UTF8.GetBytes(md5sums.ToString()), Regular),
            new("conffiles", Encoding.UTF8.GetBytes(Text(packagingDirectory, "conffiles")), Regular),
        };
        foreach (var script in Scripts)
            controlEntries.Add(new PackageFile(script, Encoding.UTF8.GetBytes(Text(packagingDirectory, script)), Executable));

        var links = new[] { ("usr/bin/hellootp", $"../lib/hellootp/{ExecutableName}") };

        using var output = File.Create(outputPath);
        output.Write("!<arch>\n"u8);
        WriteMember(output, "debian-binary", "2.0\n"u8.ToArray(), modified);
        WriteMember(output, "control.tar.gz", TarGz(controlEntries, Array.Empty<(string, string)>(), modified), modified);
        WriteMember(output, "data.tar.gz", TarGz(files, links, modified), modified);
    }

    /// <summary>Every file the package installs, with the path it gets, its content and its mode.</summary>
    internal static List<PackageFile> Collect(string publishDirectory, string packagingDirectory)
    {
        var files = new List<PackageFile>();
        foreach (var path in System.IO.Directory.EnumerateFiles(publishDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(publishDirectory, path).Replace('\\', '/');
            var name = Path.GetFileName(relative);
            // Debug symbols are not shipped, and without createdump nothing can write a dump of the vault key.
            if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || name == "createdump")
                continue;
            var mode = name == ExecutableName ? Executable : Regular;
            files.Add(new PackageFile($"{InstallDirectory}/{relative}", File.ReadAllBytes(path), mode));
        }
        if (!files.Any(file => file.Path == $"{InstallDirectory}/{ExecutableName}"))
            throw new FileNotFoundException($"The publish folder has no '{ExecutableName}' program. Publish for linux-x64 first.");

        files.Add(new PackageFile("usr/share/applications/io.github.violentlyvia.hellootp.desktop", Bytes(packagingDirectory, "io.github.violentlyvia.hellootp.desktop"), Regular));
        files.Add(new PackageFile("usr/share/icons/hicolor/scalable/apps/hellootp.svg", Bytes(packagingDirectory, "hellootp.svg"), Regular));
        files.Add(new PackageFile("usr/share/polkit-1/actions/io.github.violentlyvia.hellootp.policy", Bytes(packagingDirectory, "io.github.violentlyvia.hellootp.policy"), Regular));
        files.Add(new PackageFile("etc/apparmor.d/hellootp", Bytes(packagingDirectory, "apparmor-profile"), Regular));

        // The desktop widget, as a Plasma package folder named by its id.
        var widget = Path.Combine(packagingDirectory, "plasmoid");
        foreach (var path in System.IO.Directory.EnumerateFiles(widget, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(widget, path).Replace('\\', '/');
            files.Add(new PackageFile($"{WidgetDirectory}/{relative}", Bytes(widget, relative), Regular));
        }
        return files;
    }

    /// <summary>Text files from the packaging folder, with Unix line endings whatever the checkout did.</summary>
    private static string Text(string directory, string name) =>
        File.ReadAllText(Path.Combine(directory, name)).Replace("\r\n", "\n", StringComparison.Ordinal);

    private static byte[] Bytes(string directory, string name) => Encoding.UTF8.GetBytes(Text(directory, name));

    private static byte[] TarGz(IEnumerable<PackageFile> files, IEnumerable<(string Path, string Target)> links, DateTimeOffset modified)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Gnu, leaveOpen: true))
        {
            var written = new HashSet<string>(StringComparer.Ordinal);
            var fileList = files.ToList();
            var all = fileList.Select(file => file.Path).Concat(links.Select(link => link.Path));
            tar.WriteEntry(Entry(TarEntryType.Directory, "./", Directory, modified));
            foreach (var directory in all.SelectMany(Parents).Distinct().Order(StringComparer.Ordinal))
            {
                if (written.Add(directory))
                    tar.WriteEntry(Entry(TarEntryType.Directory, $"./{directory}/", Directory, modified));
            }

            foreach (var file in fileList)
            {
                var entry = Entry(TarEntryType.RegularFile, $"./{file.Path}", file.Mode, modified);
                entry.DataStream = new MemoryStream(file.Content, writable: false);
                tar.WriteEntry(entry);
            }

            foreach (var (path, target) in links)
            {
                var entry = Entry(TarEntryType.SymbolicLink, $"./{path}", Executable, modified);
                entry.LinkName = target;
                tar.WriteEntry(entry);
            }
        }
        return buffer.ToArray();
    }

    /// <summary>Each folder above a path, outermost first: "a/b/c.txt" gives "a" and "a/b".</summary>
    private static IEnumerable<string> Parents(string path)
    {
        var parts = path.Split('/');
        for (var i = 1; i < parts.Length; i++)
            yield return string.Join('/', parts.Take(i));
    }

    private static GnuTarEntry Entry(TarEntryType type, string name, UnixFileMode mode, DateTimeOffset modified) => new(type, name)
    {
        Mode = mode,
        Uid = 0,
        Gid = 0,
        UserName = "root",
        GroupName = "root",
        ModificationTime = modified,
    };

    private static void WriteMember(Stream output, string name, byte[] content, DateTimeOffset modified)
    {
        var header = new StringBuilder()
            .Append(name.PadRight(16))
            .Append(modified.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture).PadRight(12))
            .Append("0".PadRight(6))
            .Append("0".PadRight(6))
            .Append("100644".PadRight(8))
            .Append(content.Length.ToString(CultureInfo.InvariantCulture).PadRight(10))
            .Append("`\n")
            .ToString();
        output.Write(Encoding.ASCII.GetBytes(header));
        output.Write(content);
        if (content.Length % 2 == 1)
            output.WriteByte((byte)'\n');
    }
}

public sealed record PackageFile(string Path, byte[] Content, UnixFileMode Mode);
