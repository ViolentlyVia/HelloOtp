using MakeDeb;

// Usage: MakeDeb <publish folder> <packaging folder> <version> <output .deb>
if (args.Length != 4)
{
    Console.Error.WriteLine("Usage: MakeDeb <publish folder> <packaging folder> <version> <output .deb>");
    return 2;
}

// SOURCE_DATE_EPOCH gives every file the same time on each build, as Debian's reproducible builds do.
var modified = long.TryParse(Environment.GetEnvironmentVariable("SOURCE_DATE_EPOCH"), out var epoch)
    ? DateTimeOffset.FromUnixTimeSeconds(epoch)
    : DateTimeOffset.UtcNow;

DebPackage.Build(args[0], args[1], args[2], args[3], modified);
Console.WriteLine($"Built {args[3]}");
return 0;
