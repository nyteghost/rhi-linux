// Vdf.cs -- reader for Valve's text KeyValues format (libraryfolders.vdf, appmanifest_*.acf, localconfig.vdf).

using System.Text;

namespace RhiLinux.Steam;

public sealed class VdfNode
{
    public string? Value { get; }
    public Dictionary<string, VdfNode> Children { get; } = new(StringComparer.OrdinalIgnoreCase);

    // Insertion order, for writers that must keep the file's layout
    public List<string> Keys { get; } = new();

    public VdfNode(string? value = null) => Value = value;

    public bool IsObject => Value == null;

    public VdfNode? this[string key] => Children.TryGetValue(key, out var n) ? n : null;

    public string? GetString(string key) => this[key]?.Value;

    /// <summary>Follows a path of keys ("UserLocalConfigStore", "Software", "Valve"), case-insensitive.</summary>
    public VdfNode? At(params string[] keys)
    {
        VdfNode? n = this;
        foreach (var k in keys)
        {
            n = n?[k];
            if (n == null) return null;
        }
        return n;
    }

    internal void Add(string key, VdfNode child)
    {
        if (!Children.ContainsKey(key)) Keys.Add(key);
        Children[key] = child;
    }
}

public static class Vdf
{
    public static VdfNode Parse(string text)
    {
        var tokens = Tokenize(text);
        int pos = 0;
        var root = new VdfNode();
        ParseObject(tokens, ref pos, root, topLevel: true);
        return root;
    }

    public static VdfNode ParseFile(string path) => Parse(File.ReadAllText(path));

    private enum Kind { Str, Open, Close }

    private readonly record struct Token(Kind Kind, string Text, bool Quoted);

    private static void ParseObject(List<Token> tokens, ref int pos, VdfNode into, bool topLevel)
    {
        while (pos < tokens.Count)
        {
            var t = tokens[pos++];
            if (t.Kind == Kind.Close)
            {
                if (topLevel) continue; // stray brace: ignore
                return;
            }
            if (t.Kind == Kind.Open) continue; // brace without a key: ignore
            if (IsConditional(t)) continue;

            var key = t.Text;
            if (pos >= tokens.Count) { into.Add(key, new VdfNode("")); return; }
            var next = tokens[pos];
            if (next.Kind == Kind.Open)
            {
                pos++;
                var child = new VdfNode();
                ParseObject(tokens, ref pos, child, topLevel: false);
                into.Add(key, child);
            }
            else if (next.Kind == Kind.Str)
            {
                pos++;
                into.Add(key, new VdfNode(next.Text));
            }
            else
            {
                into.Add(key, new VdfNode(""));
            }
            // Platform conditionals after a value ("[$WIN32]")
            if (pos < tokens.Count && IsConditional(tokens[pos])) pos++;
        }
    }

    private static bool IsConditional(Token t) =>
        t.Kind == Kind.Str && !t.Quoted && t.Text.StartsWith('[') && t.Text.EndsWith(']');

    private static List<Token> Tokenize(string s)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c) || c == '﻿') { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c == '{') { list.Add(new Token(Kind.Open, "{", false)); i++; continue; }
            if (c == '}') { list.Add(new Token(Kind.Close, "}", false)); i++; continue; }
            if (c == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < s.Length && s[i] != '"')
                {
                    if (s[i] == '\\' && i + 1 < s.Length)
                    {
                        char e = s[i + 1];
                        sb.Append(e switch { 'n' => '\n', 't' => '\t', '\\' => '\\', '"' => '"', _ => e });
                        i += 2;
                        continue;
                    }
                    sb.Append(s[i++]);
                }
                i++; // closing quote
                list.Add(new Token(Kind.Str, sb.ToString(), true));
                continue;
            }
            int start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '{' && s[i] != '}' && s[i] != '"') i++;
            list.Add(new Token(Kind.Str, s[start..i], false));
        }
        return list;
    }

    /// <summary>Escapes a value for writing inside quotes.</summary>
    public static string Escape(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
