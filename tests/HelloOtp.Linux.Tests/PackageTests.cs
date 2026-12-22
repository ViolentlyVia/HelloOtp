using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using HelloOtp.Linux.Platform;
using MakeDeb;
using Xunit;

namespace HelloOtp.Linux.Tests;

/// <summary>Builds a package from a stand-in publish folder and reads it back the way dpkg would.</summary>
public sealed class PackageTests : IDisposable
{
    private static readonly DateTimeOffset Modified = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hellootp-deb-" + Guid.NewGuid().ToString("N"));

    public PackageTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    internal static string PackagingDirectory
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "HelloOtp.sln")))
                directory = directory.Parent;
            return Path.Combine(directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."), "packaging", "linux");
        }
    }

    private Deb BuildSample()
    {
        var publish = Path.Combine(_root, "publish");
        Directory.CreateDirectory(Path.Combine(publish, "runtimes"));
        File.WriteAllBytes(Path.Combine(publish, "hellootp"), "program"u8.ToArray());
        File.WriteAllBytes(Path.Combine(publish, "hellootp.dll"), "assembly"u8.ToArray());
        File.WriteAllBytes(Path.Combine(publish, "hellootp.pdb"), "symbols"u8.ToArray());
        File.WriteAllBytes(Path.Combine(publish, "createdump"), "dumper"u8.ToArray());
        File.WriteAllBytes(Path.Combine(publish, "runtimes", "libnative.so"), "native"u8.ToArray());

        var output = Path.Combine(_root, "test.deb");
        DebPackage.Build(publish, PackagingDirectory, "9.8.7", output, Modified);
        return Deb.Read(File.ReadAllBytes(output));
    }

    [Fact]
    public void ArchiveHasTheThreeMembersInOrder()
    {
        var deb = BuildSample();
        Assert.Equal(new[] { "debian-binary", "control.tar.gz", "data.tar.gz" }, deb.Members.Select(member => member.Name));
        Assert.Equal("2.0\n", Encoding.ASCII.GetString(deb.Members[0].Content));
        Assert.All(deb.Members, member => Assert.Equal("0", member.Owner));
    }

    [Fact]
    public void EveryEntryIsOwnedByRoot()
    {
        var deb = BuildSample();
        Assert.All(deb.Control.Concat(deb.Data), entry =>
        {
            Assert.Equal(0, entry.Uid);
            Assert.Equal(0, entry.Gid);
            Assert.Equal("root", entry.UserName);
            Assert.Equal("root", entry.GroupName);
        });
    }

    [Fact]
    public void ControlFileIsFilledIn()
    {
        var control = BuildSample().ControlText("control");
        Assert.Contains("Package: hellootp\n", control);
        Assert.Contains("Version: 9.8.7\n", control);
        Assert.Contains("Architecture: amd64\n", control);
        Assert.Matches(@"Installed-Size: \d+\n", control);
        Assert.Contains("polkitd", control);
        Assert.DoesNotContain("{", control);
        Assert.DoesNotContain("\r", control);
    }

    [Fact]
    public void ScriptsAreExecutableWithUnixLineEndings()
    {
        var deb = BuildSample();
        foreach (var name in new[] { "postinst", "prerm", "postrm" })
        {
            var entry = deb.Control.Single(entry => entry.Name == "./" + name);
            Assert.Equal("755", Octal(entry.Mode));
            var text = deb.ControlText(name);
            Assert.StartsWith("#!/bin/sh\n", text);
            Assert.DoesNotContain("\r", text);
        }
    }

    [Fact]
    public void FilesHaveTheirModesAndTheLauncherLinks()
    {
        var data = BuildSample().Data;
        Assert.Equal("755", Octal(data.Single(entry => entry.Name == "./usr/lib/hellootp/hellootp").Mode));
        Assert.Equal("644", Octal(data.Single(entry => entry.Name == "./usr/lib/hellootp/hellootp.dll").Mode));
        Assert.Equal("644", Octal(data.Single(entry => entry.Name == "./usr/lib/hellootp/runtimes/libnative.so").Mode));
        Assert.All(data.Where(entry => entry.EntryType == TarEntryType.Directory), entry => Assert.Equal("755", Octal(entry.Mode)));

        var link = data.Single(entry => entry.Name == "./usr/bin/hellootp");
        Assert.Equal(TarEntryType.SymbolicLink, link.EntryType);
        Assert.Equal("../lib/hellootp/hellootp", link.LinkName);
        Assert.Equal(Paths.Launcher, link.Name[1..]);
        Assert.Equal(Paths.InstalledExecutable, "/usr/lib/hellootp/hellootp");
    }

    [Fact]
    public void EveryFolderComesBeforeWhatItHolds()
    {
        var names = BuildSample().Data.Select(entry => entry.Name).ToList();
        foreach (var (name, index) in names.Select((name, index) => (name, index)))
        {
            var parent = name.TrimEnd('/');
            parent = parent[..(parent.LastIndexOf('/') + 1)];
            if (parent.Length > 0)
                Assert.InRange(names.IndexOf(parent), 0, index - 1);
        }
    }

    [Fact]
    public void DebugSymbolsAndDumperAreLeftOut()
    {
        var names = BuildSample().Data.Select(entry => entry.Name).ToList();
        Assert.DoesNotContain("./usr/lib/hellootp/hellootp.pdb", names);
        Assert.DoesNotContain("./usr/lib/hellootp/createdump", names);
    }

    [Fact]
    public void SystemFilesAreInstalled()
    {
        var names = BuildSample().Data.Select(entry => entry.Name).ToList();
        Assert.Contains("./usr/share/applications/io.github.violentlyvia.hellootp.desktop", names);
        Assert.Contains("./usr/share/icons/hicolor/scalable/apps/hellootp.svg", names);
        Assert.Contains("./usr/share/polkit-1/actions/io.github.violentlyvia.hellootp.policy", names);
        Assert.Contains("./etc/apparmor.d/hellootp", names);
        Assert.Contains("./usr/share/plasma/plasmoids/io.github.violentlyvia.hellootp.codes/metadata.json", names);
        Assert.Contains("./usr/share/plasma/plasmoids/io.github.violentlyvia.hellootp.codes/contents/ui/main.qml", names);
    }

    [Fact]
    public void WidgetMatchesTheAppService()
    {
        var widget = Path.Combine(PackagingDirectory, "plasmoid");
        using var metadata = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(widget, "metadata.json")));
        Assert.Equal("Plasma/Applet", metadata.RootElement.GetProperty("KPackageStructure").GetString());
        Assert.Equal("io.github.violentlyvia.hellootp.codes", metadata.RootElement.GetProperty("KPlugin").GetProperty("Id").GetString());
        Assert.EndsWith(metadata.RootElement.GetProperty("KPlugin").GetProperty("Id").GetString()!, DebPackage.WidgetDirectory);

        var main = File.ReadAllText(Path.Combine(widget, "contents", "ui", "main.qml"));
        Assert.Contains($"\"{WidgetService.BusName}\"", main);
        Assert.Contains($"\"{WidgetService.ObjectPath}\"", main);
        Assert.Contains($"\"{WidgetService.Interface}\"", main);
    }

    [Fact]
    public void Md5sumsMatchEveryFileOutsideEtc()
    {
        var deb = BuildSample();
        var lines = deb.ControlText("md5sums").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var files = deb.Data.Where(entry => entry.EntryType == TarEntryType.RegularFile).ToList();
        Assert.Equal(files.Count(file => !file.Name.StartsWith("./etc/", StringComparison.Ordinal)), lines.Length);
        foreach (var line in lines)
        {
            var hash = line[..32];
            var path = line[34..];
            var file = files.Single(entry => entry.Name == "./" + path);
            Assert.Equal(Convert.ToHexString(MD5.HashData(file.Content)).ToLowerInvariant(), hash);
        }
    }

    [Fact]
    public void ConffilesAreInThePackage()
    {
        var deb = BuildSample();
        foreach (var conffile in deb.ControlText("conffiles").Split('\n', StringSplitOptions.RemoveEmptyEntries))
            Assert.Contains(deb.Data, entry => entry.Name == "." + conffile);
    }

    [Fact]
    public void MissingProgramIsRefused()
    {
        var publish = Path.Combine(_root, "empty");
        Directory.CreateDirectory(publish);
        Assert.Throws<FileNotFoundException>(() => DebPackage.Build(publish, PackagingDirectory, "1.0.0", Path.Combine(_root, "x.deb"), Modified));
    }

    [Fact]
    public void PolkitActionMatchesTheCodeAndIsNeverRemembered()
    {
        var policy = XDocument.Load(Path.Combine(PackagingDirectory, "io.github.violentlyvia.hellootp.policy"));
        var action = Assert.Single(policy.Descendants("action"));
        Assert.Equal(Polkit.ActionId, action.Attribute("id")?.Value);
        var defaults = action.Element("defaults")!;
        Assert.Equal("auth_self", defaults.Element("allow_active")?.Value);
        Assert.Equal("no", defaults.Element("allow_any")?.Value);
        Assert.Equal("no", defaults.Element("allow_inactive")?.Value);
    }

    [Fact]
    public void AppArmorProfileBlocksTheNetworkForTheInstalledProgram()
    {
        var profile = File.ReadAllText(Path.Combine(PackagingDirectory, "apparmor-profile"));
        Assert.Contains($"profile hellootp {Paths.InstalledExecutable} {{", profile);
        Assert.Contains("deny network inet,", profile);
        Assert.Contains("deny network inet6,", profile);
    }

    [Fact]
    public void LaunchersRunTheInstalledProgram()
    {
        var desktop = File.ReadAllText(Path.Combine(PackagingDirectory, "io.github.violentlyvia.hellootp.desktop"));
        Assert.Contains($"Exec={Paths.Launcher}\n", desktop.Replace("\r\n", "\n"));
        Assert.Contains($"Exec={Paths.Launcher}\n", Autostart.Entry.Replace("\r\n", "\n") + "\n");
        Assert.Equal(Paths.DesktopFileName, "io.github.violentlyvia.hellootp.desktop");
    }

    private static string Octal(UnixFileMode mode) => Convert.ToString((int)mode, 8);

    /// <summary>A parsed package: the ar members, then the entries of both tar files.</summary>
    private sealed record Deb(List<Member> Members, List<Entry> Control, List<Entry> Data)
    {
        public string ControlText(string name) =>
            Encoding.UTF8.GetString(Control.Single(entry => entry.Name == "./" + name).Content);

        public static Deb Read(byte[] bytes)
        {
            Assert.Equal("!<arch>\n", Encoding.ASCII.GetString(bytes, 0, 8));
            var members = new List<Member>();
            var position = 8;
            while (position < bytes.Length)
            {
                var header = Encoding.ASCII.GetString(bytes, position, 60);
                Assert.Equal("`\n", header[58..60]);
                var size = int.Parse(header[48..58].Trim());
                members.Add(new Member(header[..16].Trim(), header[28..34].Trim(), bytes.AsSpan(position + 60, size).ToArray()));
                position += 60 + size + (size % 2);
            }
            Assert.Equal(bytes.Length, position);
            return new Deb(members, Untar(members[1].Content), Untar(members[2].Content));
        }

        private static List<Entry> Untar(byte[] gzip)
        {
            var entries = new List<Entry>();
            using var reader = new TarReader(new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress));
            while (reader.GetNextEntry() is { } entry)
            {
                var content = Array.Empty<byte>();
                if (entry.DataStream != null)
                {
                    using var copy = new MemoryStream();
                    entry.DataStream.CopyTo(copy);
                    content = copy.ToArray();
                }
                var posix = (PosixTarEntry)entry;
                entries.Add(new Entry(entry.Name, entry.EntryType, entry.Mode, entry.Uid, entry.Gid, posix.UserName, posix.GroupName, entry.LinkName, content));
            }
            return entries;
        }
    }

    private sealed record Member(string Name, string Owner, byte[] Content);

    private sealed record Entry(string Name, TarEntryType EntryType, UnixFileMode Mode, int Uid, int Gid, string UserName, string GroupName, string LinkName, byte[] Content);
}
