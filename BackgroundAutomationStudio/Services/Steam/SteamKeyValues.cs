using System.IO;
using System.Text;

namespace BackgroundAutomationStudio.Services.Steam;

/// <summary>Bounded reader for Steam's text KeyValues files. No includes or file references are evaluated.</summary>
internal sealed class SteamKeyValues
{
    private const int MaxBytes = 4 * 1024 * 1024;
    private readonly Dictionary<string, object> _items = new(StringComparer.OrdinalIgnoreCase);

    public IEnumerable<string> Keys => _items.Keys;
    public string? Text(string key) => _items.GetValueOrDefault(key) as string;
    public SteamKeyValues? Section(string key) => _items.GetValueOrDefault(key) as SteamKeyValues;

    public static SteamKeyValues? Read(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = file.Length;
            if (length is <= 0 or > MaxBytes) return null;
            var bytes = new byte[(int)length];
            file.ReadExactly(bytes);
            if (file.Length != length) return null;
            return new Reader(new UTF8Encoding(false, true).GetString(bytes)).Parse();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            // Steam replaces these files during installs. A torn file is unavailable until the next refresh.
            return null;
        }
    }

    private sealed class Reader(string text)
    {
        private int _index;
        private int _entries;

        public SteamKeyValues Parse(int depth = 0)
        {
            if (depth > 32) throw new FormatException();
            var values = new SteamKeyValues();
            while (true)
            {
                SkipTrivia();
                if (_index == text.Length)
                {
                    if (depth != 0) throw new FormatException();
                    return values;
                }
                if (text[_index] == '}')
                {
                    if (depth == 0) throw new FormatException();
                    _index++;
                    return values;
                }
                if (++_entries > 100_000) throw new FormatException();
                var key = ReadToken();
                SkipTrivia();
                if (_index == text.Length) throw new FormatException();
                object value;
                if (text[_index] == '{')
                {
                    _index++;
                    value = Parse(depth + 1);
                }
                else value = ReadToken();
                if (!values._items.TryAdd(key, value)) throw new FormatException();
            }
        }

        private string ReadToken()
        {
            if (text[_index] != '"')
            {
                var start = _index;
                while (_index < text.Length && !char.IsWhiteSpace(text[_index]) && text[_index] is not ('{' or '}' or '"')) _index++;
                if (_index == start) throw new FormatException();
                return text[start.._index];
            }
            _index++;
            var result = new StringBuilder();
            while (_index < text.Length)
            {
                var c = text[_index++];
                if (c == '"') return result.ToString();
                if (c == '\\' && _index < text.Length && text[_index] is '\\' or '"') c = text[_index++];
                result.Append(c);
            }
            throw new FormatException();
        }

        private void SkipTrivia()
        {
            while (_index < text.Length)
            {
                if (char.IsWhiteSpace(text[_index]) || text[_index] == '\uFEFF') _index++;
                else if (text[_index] == '/' && _index + 1 < text.Length && text[_index + 1] == '/')
                {
                    while (_index < text.Length && text[_index] != '\n') _index++;
                }
                else return;
            }
        }
    }
}
