// Minimal Markdown subset -> FlowDocument renderer (headings, bold, italic, code, lists, quotes, rules, links).
using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace SelectionHelper
{
    internal static class Markdown
    {
        private static readonly Regex FenceRegex = new Regex(@"^\s{0,3}(`{3,}|~{3,})\s*(\S*)\s*$");
        private static readonly Regex RuleRegex = new Regex(@"^\s{0,3}(-\s*-\s*-[-\s]*|\*\s*\*\s*\*[\*\s]*|_\s*_\s*_[_\s]*)$");
        private static readonly Regex HeadingRegex = new Regex(@"^\s{0,3}(#{1,6})\s+(.*)$");
        private static readonly Regex QuoteRegex = new Regex(@"^\s{0,3}>\s?(.*)$");
        private static readonly Regex UnorderedRegex = new Regex(@"^(\s*)[-*+]\s+(.*)$");
        private static readonly Regex OrderedRegex = new Regex(@"^(\s*)(\d{1,9})[.)]\s+(.*)$");

        public static void Render(FlowDocument document, string text, Palette palette, double fontSize, Action<string> onNavigate)
        {
            document.Blocks.Clear();
            if (string.IsNullOrEmpty(text)) return;

            string[] lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
            int i = 0;
            while (i < lines.Length)
            {
                string line = lines[i];
                if (line.Trim().Length == 0) { i++; continue; }

                if (FenceRegex.IsMatch(line)) { i = AddCodeBlock(document, lines, i, palette, fontSize); continue; }
                if (RuleRegex.IsMatch(line)) { document.Blocks.Add(MakeRule(palette)); i++; continue; }

                Match heading = HeadingRegex.Match(line);
                if (heading.Success)
                {
                    document.Blocks.Add(MakeHeading(heading, palette, fontSize, onNavigate));
                    i++;
                    continue;
                }

                if (QuoteRegex.IsMatch(line)) { i = AddQuote(document, lines, i, palette, fontSize, onNavigate); continue; }

                int indent;
                bool ordered;
                string content;
                if (TryListLine(line, out indent, out ordered, out content))
                {
                    List list = ParseList(lines, ref i, indent, palette, fontSize, onNavigate);
                    if (list.ListItems.Count > 0) document.Blocks.Add(list);
                    continue;
                }

                var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
                bool first = true;
                while (i < lines.Length)
                {
                    string current = lines[i];
                    if (current.Trim().Length == 0) break;
                    if (FenceRegex.IsMatch(current) || RuleRegex.IsMatch(current) || HeadingRegex.IsMatch(current) || QuoteRegex.IsMatch(current)) break;
                    int ci;
                    bool co;
                    string cc;
                    if (TryListLine(current, out ci, out co, out cc)) break;
                    if (!first) paragraph.Inlines.Add(new LineBreak());
                    AppendInlines(paragraph.Inlines, current, palette, fontSize, onNavigate);
                    first = false;
                    i++;
                }
                if (first) i++;
                else document.Blocks.Add(paragraph);
            }
        }

        private static int AddCodeBlock(FlowDocument document, string[] lines, int start, Palette palette, double fontSize)
        {
            int i = start + 1;
            var buffer = new StringBuilder();
            while (i < lines.Length)
            {
                if (FenceRegex.IsMatch(lines[i])) { i++; break; }
                buffer.Append(lines[i]);
                buffer.Append('\n');
                i++;
            }
            string code = buffer.ToString();
            while (code.EndsWith("\n", StringComparison.Ordinal)) code = code.Substring(0, code.Length - 1);

            var paragraph = new Paragraph
            {
                FontFamily = palette.CodeFont,
                FontSize = Math.Max(10.0, fontSize - 1.0),
                Background = palette.Brush(palette.CodeBackground),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 4, 0, 10)
            };
            paragraph.Inlines.Add(new Run(code));
            document.Blocks.Add(paragraph);
            return i;
        }

        private static Block MakeRule(Palette palette)
        {
            var line = new Border
            {
                Height = 1,
                Background = palette.Brush(palette.RuleColor),
                Margin = new Thickness(0, 8, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var container = new BlockUIContainer(line);
            container.Margin = new Thickness(0);
            return container;
        }

        private static Block MakeHeading(Match match, Palette palette, double fontSize, Action<string> onNavigate)
        {
            int level = match.Groups[1].Value.Length;
            double scale = level == 1 ? 1.5 : level == 2 ? 1.35 : level == 3 ? 1.2 : level == 4 ? 1.1 : level == 5 ? 1.0 : 0.95;
            double size = fontSize * scale;
            var paragraph = new Paragraph
            {
                FontSize = size,
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, level == 1 ? 2 : 8, 0, 6)
            };
            AppendInlines(paragraph.Inlines, match.Groups[2].Value.Trim(), palette, size, onNavigate);
            return paragraph;
        }

        private static int AddQuote(FlowDocument document, string[] lines, int start, Palette palette, double fontSize, Action<string> onNavigate)
        {
            var paragraph = new Paragraph
            {
                BorderBrush = palette.Brush(palette.QuoteBorder),
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(10, 2, 0, 2),
                Margin = new Thickness(0, 4, 0, 10),
                Foreground = palette.Brush(palette.MutedColor)
            };
            int i = start;
            bool first = true;
            while (i < lines.Length)
            {
                Match match = QuoteRegex.Match(lines[i]);
                if (!match.Success) break;
                if (!first) paragraph.Inlines.Add(new LineBreak());
                AppendInlines(paragraph.Inlines, match.Groups[1].Value, palette, fontSize, onNavigate);
                first = false;
                i++;
            }
            document.Blocks.Add(paragraph);
            return i;
        }

        private static bool TryListLine(string line, out int indent, out bool ordered, out string content)
        {
            indent = 0;
            ordered = false;
            content = null;
            Match match = UnorderedRegex.Match(line);
            if (match.Success)
            {
                indent = match.Groups[1].Value.Length;
                content = match.Groups[2].Value;
                return true;
            }
            match = OrderedRegex.Match(line);
            if (match.Success)
            {
                indent = match.Groups[1].Value.Length;
                ordered = true;
                content = match.Groups[3].Value;
                return true;
            }
            return false;
        }

        private static List ParseList(string[] lines, ref int index, int baseIndent, Palette palette, double fontSize, Action<string> onNavigate)
        {
            var list = new List { Margin = new Thickness(0, 2, 0, 10) };
            bool styleSet = false;
            while (index < lines.Length)
            {
                string line = lines[index];
                if (line.Trim().Length == 0) break;
                int indent;
                bool ordered;
                string content;
                if (!TryListLine(line, out indent, out ordered, out content)) break;
                if (indent < baseIndent) break;

                if (indent - baseIndent >= 2)
                {
                    List nested = ParseList(lines, ref index, indent, palette, fontSize, onNavigate);
                    ListItem last = list.ListItems.LastListItem;
                    if (last != null) last.Blocks.Add(nested);
                    continue;
                }

                if (!styleSet)
                {
                    list.MarkerStyle = ordered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc;
                    styleSet = true;
                }

                var item = new ListItem();
                var paragraph = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                AppendInlines(paragraph.Inlines, content, palette, fontSize, onNavigate);

                int next = index + 1;
                while (next < lines.Length)
                {
                    string continuation = lines[next];
                    if (continuation.Trim().Length == 0) break;
                    int ci;
                    bool co;
                    string cc;
                    if (TryListLine(continuation, out ci, out co, out cc)) break;
                    int leading = continuation.Length - continuation.TrimStart().Length;
                    if (leading < baseIndent + 2) break;
                    paragraph.Inlines.Add(new LineBreak());
                    AppendInlines(paragraph.Inlines, continuation.Trim(), palette, fontSize, onNavigate);
                    next++;
                }

                item.Blocks.Add(paragraph);
                list.ListItems.Add(item);
                index = next;
            }
            return list;
        }

        private static void AppendInlines(InlineCollection inlines, string text, Palette palette, double fontSize, Action<string> onNavigate)
        {
            if (string.IsNullOrEmpty(text)) return;
            var buffer = new StringBuilder();
            int position = 0;
            while (position < text.Length)
            {
                char c = text[position];

                if (c == '`')
                {
                    int end = text.IndexOf('`', position + 1);
                    if (end > position)
                    {
                        Flush(inlines, buffer);
                        inlines.Add(MakeCodeRun(text.Substring(position + 1, end - position - 1), palette, fontSize));
                        position = end + 1;
                        continue;
                    }
                }
                else if (c == '*' && position + 1 < text.Length && text[position + 1] == '*')
                {
                    int end = text.IndexOf("**", position + 2, StringComparison.Ordinal);
                    if (end > position)
                    {
                        Flush(inlines, buffer);
                        var span = new Span { FontWeight = FontWeights.Bold };
                        AppendInlines(span.Inlines, text.Substring(position + 2, end - position - 2), palette, fontSize, onNavigate);
                        inlines.Add(span);
                        position = end + 2;
                        continue;
                    }
                }
                else if (c == '*' || c == '_')
                {
                    int end = text.IndexOf(c, position + 1);
                    bool wordBoundaries = c == '*'
                        || (position == 0 || !IsWordChar(text[position - 1]))
                           && (end < 0 || end + 1 >= text.Length || !IsWordChar(text[end + 1]));
                    if (end > position + 1 && wordBoundaries)
                    {
                        Flush(inlines, buffer);
                        var span = new Span { FontStyle = FontStyles.Italic };
                        AppendInlines(span.Inlines, text.Substring(position + 1, end - position - 1), palette, fontSize, onNavigate);
                        inlines.Add(span);
                        position = end + 1;
                        continue;
                    }
                }
                else if (c == '[')
                {
                    int close = text.IndexOf(']', position + 1);
                    if (close > position && close + 1 < text.Length && text[close + 1] == '(')
                    {
                        int paren = text.IndexOf(')', close + 2);
                        if (paren > close)
                        {
                            string label = text.Substring(position + 1, close - position - 1);
                            string url = text.Substring(close + 2, paren - close - 2).Trim();
                            Uri uri = SafeUri(url);
                            Flush(inlines, buffer);
                            if (uri != null)
                            {
                                var link = new Hyperlink { NavigateUri = uri, Foreground = palette.PrimaryBrush(), TextDecorations = TextDecorations.Underline };
                                AppendInlines(link.Inlines, label, palette, fontSize, onNavigate);
                                string target = url;
                                link.RequestNavigate += delegate(object sender, System.Windows.Navigation.RequestNavigateEventArgs args)
                                {
                                    if (onNavigate != null) onNavigate(target);
                                };
                                inlines.Add(link);
                            }
                            else
                            {
                                inlines.Add(new Run(label));
                            }
                            position = paren + 1;
                            continue;
                        }
                    }
                }

                buffer.Append(c);
                position++;
            }
            Flush(inlines, buffer);
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c);
        }

        private static void Flush(InlineCollection inlines, StringBuilder buffer)
        {
            if (buffer.Length == 0) return;
            inlines.Add(new Run(buffer.ToString()));
            buffer.Length = 0;
        }

        private static Run MakeCodeRun(string code, Palette palette, double fontSize)
        {
            return new Run(code)
            {
                FontFamily = palette.CodeFont,
                FontSize = Math.Max(10.0, fontSize - 1.0),
                Background = palette.Brush(palette.CodeBackground)
            };
        }

        private static Uri SafeUri(string url)
        {
            Uri uri;
            if (string.IsNullOrEmpty(url)) return null;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return null;
            string scheme = uri.Scheme.ToLowerInvariant();
            if (scheme == "http" || scheme == "https" || scheme == "mailto" || scheme == "file") return uri;
            return null;
        }
    }
}
