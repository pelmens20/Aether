using System.Globalization;
using System.Text;

namespace Aether.Launcher;

/// <summary>
/// A small, bounded parser for the Valve KeyValues/VDF subset used by Steam library
/// configuration and app manifests. It preserves duplicate keys and nested objects,
/// ignores // comments, and decodes quoted-string escapes.
/// </summary>
public sealed class SteamVdfDocument
{
    private readonly IReadOnlyList<SteamVdfEntry> _entries;

    internal SteamVdfDocument(IReadOnlyList<SteamVdfEntry> entries) => _entries = entries;

    /// <summary>Reads the first matching value at the document root.</summary>
    public string? GetValue(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        return _entries.FirstOrDefault(entry =>
            entry.Value is not null && string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))?.Value;
    }

    /// <summary>
    /// Reads Steam library roots from both legacy string entries and the modern nested
    /// object format. Duplicate roots are retained here and de-duplicated by the scanner.
    /// </summary>
    public IReadOnlyList<string> GetLibraryFolderPaths()
    {
        var section = _entries.FirstOrDefault(entry =>
            entry.Children is not null
            && string.Equals(entry.Key, "libraryfolders", StringComparison.OrdinalIgnoreCase));
        if (section?.Children is null) return Array.Empty<string>();

        var paths = new List<string>();
        foreach (var entry in section.Children)
        {
            if (!int.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                continue;

            if (!string.IsNullOrWhiteSpace(entry.Value))
            {
                // Older Steam format: "0" "D:\\SteamLibrary".
                paths.Add(entry.Value);
                continue;
            }

            var nestedPath = entry.Children?.FirstOrDefault(child =>
                child.Value is not null
                && string.Equals(child.Key, "path", StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(nestedPath)) paths.Add(nestedPath);
        }

        return paths;
    }
}

internal sealed record SteamVdfEntry(string Key, string? Value, IReadOnlyList<SteamVdfEntry>? Children);

public static class SteamVdfParser
{
    public const int MaxDocumentCharacters = 4 * 1024 * 1024;
    public const int MaxNestingDepth = 32;
    public const int MaxEntries = 100_000;

    public static SteamVdfDocument Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > MaxDocumentCharacters)
            throw new FormatException($"VDF document exceeds the {MaxDocumentCharacters} character limit.");

        var parser = new Parser(content);
        return new SteamVdfDocument(parser.ParseRoot());
    }

    private sealed class Parser
    {
        private readonly string _content;
        private int _position;
        private int _entriesRead;

        public Parser(string content) => _content = content;

        public IReadOnlyList<SteamVdfEntry> ParseRoot() => ParseEntries(expectClosingBrace: false, depth: 0);

        private IReadOnlyList<SteamVdfEntry> ParseEntries(bool expectClosingBrace, int depth)
        {
            if (depth > MaxNestingDepth)
                throw new FormatException($"VDF nesting exceeds the {MaxNestingDepth} level limit.");

            var entries = new List<SteamVdfEntry>();
            while (true)
            {
                var key = ReadToken();
                if (key.Kind == TokenKind.End)
                {
                    if (expectClosingBrace) throw new FormatException("VDF object is missing a closing brace.");
                    return entries;
                }

                if (key.Kind == TokenKind.CloseBrace)
                {
                    if (!expectClosingBrace) throw new FormatException("VDF contains an unexpected closing brace.");
                    return entries;
                }

                if (key.Kind != TokenKind.Value || string.IsNullOrEmpty(key.Text))
                    throw new FormatException("VDF object contains an invalid key.");

                var value = ReadToken();
                if (value.Kind == TokenKind.End || value.Kind == TokenKind.CloseBrace)
                    throw new FormatException($"VDF key '{key.Text}' has no value.");

                IReadOnlyList<SteamVdfEntry>? children = null;
                string? scalar = null;
                if (value.Kind == TokenKind.OpenBrace)
                    children = ParseEntries(expectClosingBrace: true, depth + 1);
                else if (value.Kind == TokenKind.Value)
                    scalar = value.Text;
                else
                    throw new FormatException($"VDF key '{key.Text}' has an invalid value.");

                _entriesRead++;
                if (_entriesRead > MaxEntries)
                    throw new FormatException($"VDF document exceeds the {MaxEntries} entry limit.");
                entries.Add(new SteamVdfEntry(key.Text, scalar, children));
            }
        }

        private Token ReadToken()
        {
            SkipTrivia();
            if (_position >= _content.Length) return new Token(TokenKind.End, string.Empty);

            var current = _content[_position];
            if (current == '{')
            {
                _position++;
                return new Token(TokenKind.OpenBrace, "{");
            }
            if (current == '}')
            {
                _position++;
                return new Token(TokenKind.CloseBrace, "}");
            }
            if (current == '"') return ReadQuotedToken();
            return ReadBareToken();
        }

        private Token ReadQuotedToken()
        {
            _position++; // opening quote
            var builder = new StringBuilder();
            while (_position < _content.Length)
            {
                var current = _content[_position++];
                if (current == '"') return new Token(TokenKind.Value, builder.ToString());
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }

                if (_position >= _content.Length)
                    throw new FormatException("VDF quoted value ends with an incomplete escape sequence.");

                var escaped = _content[_position++];
                switch (escaped)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    default:
                        // Preserve unknown escapes rather than silently deleting a character.
                        builder.Append('\\').Append(escaped);
                        break;
                }
            }

            throw new FormatException("VDF contains an unterminated quoted value.");
        }

        private Token ReadBareToken()
        {
            var start = _position;
            while (_position < _content.Length)
            {
                var current = _content[_position];
                if (char.IsWhiteSpace(current) || current is '{' or '}') break;
                _position++;
            }

            if (_position == start)
                throw new FormatException($"VDF contains an invalid token at character {_position}.");
            return new Token(TokenKind.Value, _content[start.._position]);
        }

        private void SkipTrivia()
        {
            while (_position < _content.Length)
            {
                if (char.IsWhiteSpace(_content[_position]))
                {
                    _position++;
                    continue;
                }

                if (_content[_position] == '/' && _position + 1 < _content.Length
                    && _content[_position + 1] == '/')
                {
                    _position += 2;
                    while (_position < _content.Length && _content[_position] is not '\r' and not '\n')
                        _position++;
                    continue;
                }

                break;
            }
        }
    }

    private enum TokenKind { End, Value, OpenBrace, CloseBrace }
    private readonly record struct Token(TokenKind Kind, string Text);
}
