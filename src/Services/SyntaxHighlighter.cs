using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;

namespace PicNote.Services
{
    public enum TextFormat
    {
        Plain, Markdown, Json, Xml, Csv, Ini, Log,
        CSharp, JavaScript, Python, Sql, Yaml, Batch, Css, Html
    }

    public class Token
    {
        public string Value { get; set; }
        public string BrushKey { get; set; }
        public Token(string v, string k) { Value = v; BrushKey = k; }
    }

    public static class FormatDetector
    {
        static readonly Dictionary<string, TextFormat> Map = new Dictionary<string, TextFormat>(StringComparer.OrdinalIgnoreCase)
        {
            { ".txt", TextFormat.Plain }, { ".text", TextFormat.Plain }, { ".md", TextFormat.Markdown },
            { ".markdown", TextFormat.Markdown }, { ".json", TextFormat.Json }, { ".jsonc", TextFormat.Json },
            { ".xml", TextFormat.Xml }, { ".xsd", TextFormat.Xml }, { ".xsl", TextFormat.Xml },
            { ".csv", TextFormat.Csv }, { ".tsv", TextFormat.Csv }, { ".ini", TextFormat.Ini },
            { ".cfg", TextFormat.Ini }, { ".conf", TextFormat.Ini }, { ".properties", TextFormat.Ini },
            { ".log", TextFormat.Log }, { ".cs", TextFormat.CSharp }, { ".js", TextFormat.JavaScript },
            { ".ts", TextFormat.JavaScript }, { ".jsx", TextFormat.JavaScript }, { ".tsx", TextFormat.JavaScript },
            { ".py", TextFormat.Python }, { ".sql", TextFormat.Sql }, { ".yml", TextFormat.Yaml },
            { ".yaml", TextFormat.Yaml }, { ".bat", TextFormat.Batch }, { ".cmd", TextFormat.Batch },
            { ".css", TextFormat.Css }, { ".html", TextFormat.Html }, { ".htm", TextFormat.Html },
            { ".svg", TextFormat.Xml }, { ".gitignore", TextFormat.Plain }, { ".env", TextFormat.Ini }
        };

        public static TextFormat FromExtension(string path)
        {
            if (string.IsNullOrEmpty(path)) return TextFormat.Plain;
            string ext = System.IO.Path.GetExtension(path);
            TextFormat f;
            if (!string.IsNullOrEmpty(ext) && Map.TryGetValue(ext, out f)) return f;
            string name = System.IO.Path.GetFileName(path);
            if (Map.TryGetValue(name, out f)) return f;
            return TextFormat.Plain;
        }

        public static string DisplayName(TextFormat f)
        {
            switch (f)
            {
                case TextFormat.Markdown: return "Markdown";
                case TextFormat.Json: return "JSON";
                case TextFormat.Xml: return "XML";
                case TextFormat.Csv: return "CSV";
                case TextFormat.Ini: return "INI";
                case TextFormat.Log: return "Log";
                case TextFormat.CSharp: return "C#";
                case TextFormat.JavaScript: return "JavaScript";
                case TextFormat.Python: return "Python";
                case TextFormat.Sql: return "SQL";
                case TextFormat.Yaml: return "YAML";
                case TextFormat.Batch: return "Batch";
                case TextFormat.Css: return "CSS";
                case TextFormat.Html: return "HTML";
                default: return "Plain text";
            }
        }
    }

    /// <summary>
    /// Lightweight tokenizer: splits text into colored tokens. Not a full parser, but fast and offline.
    /// </summary>
    public static class SyntaxHighlighter
    {
        static readonly Regex RxString = new Regex("\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'", RegexOptions.Compiled);
        static readonly Regex RxNumber = new Regex(@"\b\d+(?:\.\d+)?\b", RegexOptions.Compiled);
        static readonly Regex RxComment = new Regex(@"//[^\n]*|/\*[\s\S]*?\*/|#[^\n]*", RegexOptions.Compiled);
        static readonly Regex RxKeyword = new Regex(@"\b(?:class|public|private|protected|static|void|int|string|bool|var|new|return|if|else|for|while|foreach|using|namespace|null|true|false|this|base|try|catch|finally|throw|async|await|def|import|from|function|const|let|in|of|export|default|SELECT|FROM|WHERE|INSERT|UPDATE|DELETE|CREATE|TABLE|JOIN|ON|AND|OR|NOT|NULL|IS|AS)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex RxTag = new Regex(@"</?[A-Za-z][\w:.-]*", RegexOptions.Compiled);
        static readonly Regex RxAttr = new Regex(@"\b[A-Za-z_:][\w:.-]*(?=\s*=)", RegexOptions.Compiled);
        static readonly Regex RxHeading = new Regex(@"^#{1,6}[^\n]*", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex RxSection = new Regex(@"^\[[^\]]+\]", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex RxLogLevel = new Regex(@"\b(?:ERROR|FATAL|CRITICAL|WARN|WARNING|INFO|DEBUG|TRACE)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex RxCsvQuoted = new Regex("\"(?:[^\"]|\"\")*\"", RegexOptions.Compiled);

        public static List<Token> Tokenize(string text, TextFormat format)
        {
            var result = new List<Token>();
            if (string.IsNullOrEmpty(text)) return result;

            // Unified tokenization with priority overlay approach:
            // Build intervals of special spans, then fill gaps as plain.
            var spans = new List<Span>();
            switch (format)
            {
                case TextFormat.Markdown:
                    AddRegex(spans, text, RxHeading, "SynHeading");
                    AddRegex(spans, text, new Regex(@"```[\s\S]*?```", RegexOptions.Compiled), "SynString");
                    AddRegex(spans, text, new Regex(@"\*\*[^\n]+?\*\*", RegexOptions.Compiled), "SynKeyword");
                    AddRegex(spans, text, new Regex(@"\[[^\]]+\]\([^\)]+\)", RegexOptions.Compiled), "SynAttr");
                    break;
                case TextFormat.Json:
                    AddRegex(spans, text, RxString, "SynString");
                    AddRegex(spans, text, RxNumber, "SynNumber");
                    AddRegex(spans, text, new Regex(@"\b(?:true|false|null)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase), "SynKeyword");
                    break;
                case TextFormat.Xml:
                case TextFormat.Html:
                    AddRegex(spans, text, new Regex(@"<!--[\s\S]*?-->", RegexOptions.Compiled), "SynComment");
                    AddRegex(spans, text, RxString, "SynString");
                    AddRegex(spans, text, RxTag, "SynTag");
                    AddRegex(spans, text, RxAttr, "SynAttr");
                    break;
                case TextFormat.Csv:
                    AddRegex(spans, text, RxCsvQuoted, "SynString");
                    break;
                case TextFormat.Ini:
                    AddRegex(spans, text, RxSection, "SynHeading");
                    AddRegex(spans, text, new Regex(@"^[;#][^\n]*", RegexOptions.Compiled | RegexOptions.Multiline), "SynComment");
                    AddRegex(spans, text, new Regex(@"^\s*[\w.-]+(?=\s*=)", RegexOptions.Compiled | RegexOptions.Multiline), "SynAttr");
                    break;
                case TextFormat.Log:
                    AddRegex(spans, text, RxLogLevel, "SynError");
                    AddRegex(spans, text, RxNumber, "SynNumber");
                    AddRegex(spans, text, RxString, "SynString");
                    break;
                case TextFormat.CSharp:
                case TextFormat.JavaScript:
                case TextFormat.Python:
                case TextFormat.Sql:
                case TextFormat.Css:
                    AddRegex(spans, text, RxComment, "SynComment");
                    AddRegex(spans, text, RxString, "SynString");
                    AddRegex(spans, text, RxKeyword, "SynKeyword");
                    AddRegex(spans, text, RxNumber, "SynNumber");
                    break;
                case TextFormat.Yaml:
                    AddRegex(spans, text, new Regex(@"^\s*[\w.-]+(?=\s*:)", RegexOptions.Compiled | RegexOptions.Multiline), "SynAttr");
                    AddRegex(spans, text, RxString, "SynString");
                    AddRegex(spans, text, RxNumber, "SynNumber");
                    break;
                case TextFormat.Batch:
                    AddRegex(spans, text, new Regex(@"(?m)^\s*@?(?:echo|set|if|for|call|exit|goto|rem|cd|dir|copy|move|del|mkdir|pause)\b", RegexOptions.Compiled | RegexOptions.IgnoreCase), "SynKeyword");
                    AddRegex(spans, text, new Regex(@"%[^\s%]+%", RegexOptions.Compiled), "SynAttr");
                    break;
                default:
                    return MakePlain(text);
            }

            return Merge(text, spans);
        }

        class Span
        {
            public int Start, Length;
            public string Key;
        }

        static void AddRegex(List<Span> spans, string text, Regex rx, string key)
        {
            foreach (Match m in rx.Matches(text))
            {
                if (m.Length == 0) continue;
                bool overlaps = false;
                foreach (var s in spans)
                {
                    if (m.Index < s.Start + s.Length && s.Start < m.Index + m.Length) { overlaps = true; break; }
                }
                if (!overlaps) spans.Add(new Span { Start = m.Index, Length = m.Length, Key = key });
            }
        }

        static List<Token> Merge(string text, List<Span> spans)
        {
            var list = new List<Token>();
            spans.Sort((a, b) => a.Start.CompareTo(b.Start));
            int pos = 0;
            foreach (var s in spans)
            {
                if (s.Start > pos) list.Add(new Token(text.Substring(pos, s.Start - pos), null));
                list.Add(new Token(text.Substring(s.Start, s.Length), s.Key));
                pos = s.Start + s.Length;
            }
            if (pos < text.Length) list.Add(new Token(text.Substring(pos), null));
            return list;
        }

        static List<Token> MakePlain(string text)
        {
            return new List<Token> { new Token(text, null) };
        }

        public static Brush ResolveBrush(string key, System.Windows.ResourceDictionary dict)
        {
            if (string.IsNullOrEmpty(key)) return null;
            object o = null;

            // 优先在传入字典中查找
            if (dict != null && dict.Contains(key)) o = dict[key];

            // 回退：在全部合并字典中逐一查找。
            // 主题字典在切换时会被移除并追加到末尾，固定取 MergedDictionaries[0]
            // 会在切换后指向 Icons.xaml，导致语法高亮颜色永远取不到。
            if (o == null)
            {
                var merged = Application.Current?.Resources?.MergedDictionaries;
                if (merged != null)
                {
                    for (int i = 0; i < merged.Count; i++)
                    {
                        try
                        {
                            if (merged[i].Contains(key)) { o = merged[i][key]; break; }
                        }
                        catch { }
                    }
                }
            }

            return o as Brush;
        }
    }
}
