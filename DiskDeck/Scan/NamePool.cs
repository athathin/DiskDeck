namespace DiskDeck.Scan;

/// <summary>
/// Shares repeated names during a scan ("lib", "x64", "en-US", "index.js"… come up thousands of times on a drive): one string per
/// distinct name, looked up straight from the span, so a repeat costs no allocation. One pool per thread (not thread-safe).
/// </summary>
internal sealed class NamePool
{
    private const int MaxLength = 48;   // longer names are rarely repeated
    private readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    public NamePool() => _lookup = _names.GetAlternateLookup<ReadOnlySpan<char>>();

    public string Get(ReadOnlySpan<char> name)
    {
        if (name.Length > MaxLength) return name.ToString();
        if (_lookup.TryGetValue(name, out var known)) return known;
        var s = name.ToString();
        _names[s] = s;
        return s;
    }
}
