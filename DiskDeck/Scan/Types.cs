namespace DiskDeck.Scan;

internal enum Kind : byte { Other, Video, Audio, Image, Document, Archive, Code, Program, GameData, System, DiskImage }

/// <summary>
/// File types: every extension seen gets a number (kept in <see cref="Node.Type"/>), and every extension belongs to a kind that
/// picks its color. Shared by all scans (thread-safe).
/// </summary>
internal static class Types
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, short> Ids = new(StringComparer.OrdinalIgnoreCase);
    private static readonly List<string> Names = [""];
    private static readonly List<Kind> Kinds = [Kind.Other];

    private static readonly Dictionary<string, Kind> Known = Build();

    private static Dictionary<string, Kind> Build()
    {
        var d = new Dictionary<string, Kind>(StringComparer.OrdinalIgnoreCase);
        void Add(Kind k, string list) { foreach (var e in list.Split(' ', StringSplitOptions.RemoveEmptyEntries)) d[e] = k; }
        Add(Kind.Video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg ts m2ts mts 3gp vob ogv");
        Add(Kind.Audio, "mp3 flac wav ogg opus m4a aac wma aiff alac ape mid midi");
        Add(Kind.Image, "jpg jpeg png gif bmp webp tif tiff heic heif raw cr2 cr3 nef arw dng psd svg ico avif jxl tga dds exr hdr");
        Add(Kind.Document, "pdf doc docx xls xlsx ppt pptx odt ods odp txt rtf md csv epub mobi one pst ost msg eml");
        Add(Kind.Archive, "zip rar 7z tar gz tgz bz2 xz zst cab lz lzma arj z");
        Add(Kind.Code, "cs c cpp h hpp java js ts tsx jsx py rb go rs php html htm css scss json xml yml yaml toml sln csproj slnx kt swift sh ps1 bat cmd lua sql ipynb pdb obj o lib a class jar pyc");
        Add(Kind.Program, "exe dll msi msix appx sys drv ocx cpl scr com efi winmd mui node so");
        Add(Kind.GameData, "pak vpk bsa ba2 big wad forge sga uasset umap ucas utoc bundle assets resource resources unity3d gcf ncf esm esp rpf bank pck arc cpk xnb");
        Add(Kind.System, "log tmp etl dmp evtx cache db sqlite sqlite3 dat bin ldb lock bak old swp blf regtrans-ms ini cfg etl idx edb jrs chk");
        Add(Kind.DiskImage, "iso img vhd vhdx vmdk vdi qcow2 wim esd ova hiberfil");
        return d;
    }

    /// <summary>The number of the extension of <paramref name="fileName"/> (0 = none).</summary>
    public static short Of(string fileName)
    {
        var dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot == fileName.Length - 1 || fileName.Length - dot > 16) return 0;
        var ext = fileName.AsSpan(dot + 1);
        lock (Gate)
        {
            var lookup = Ids.GetAlternateLookup<ReadOnlySpan<char>>();
            if (lookup.TryGetValue(ext, out var id)) return id;
            if (Names.Count >= short.MaxValue) return 0;
            var name = ext.ToString().ToLowerInvariant();
            id = (short)Names.Count;
            Ids[name] = id;
            Names.Add(name);
            Kinds.Add(Known.TryGetValue(name, out var k) ? k : Kind.Other);
            return id;
        }
    }

    public static string Name(short id)
    {
        lock (Gate) return id > 0 && id < Names.Count ? Names[id] : "";
    }

    public static Kind KindOf(short id)
    {
        lock (Gate) return id > 0 && id < Kinds.Count ? Kinds[id] : Kind.Other;
    }

    /// <summary>A snapshot of every type's kind (for drawing without taking the lock per tile).</summary>
    public static Kind[] KindTable()
    {
        lock (Gate) return [.. Kinds];
    }

    public static string KindName(Kind k) => k switch
    {
        Kind.Video => "Videos",
        Kind.Audio => "Music & audio",
        Kind.Image => "Pictures",
        Kind.Document => "Documents",
        Kind.Archive => "Archives",
        Kind.Code => "Code & dev",
        Kind.Program => "Programs",
        Kind.GameData => "Game data",
        Kind.System => "Logs, caches & data",
        Kind.DiskImage => "Disk images",
        _ => "Other"
    };
}
