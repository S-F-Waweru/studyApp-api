using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using StudyApp.Application.Embeddings;

namespace StudyApp.Infrastructure.Embeddings.Readers;

public partial class MarkdownTextExtractor
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UsePipeTables().Build();

    public ExtractionResult Extract(string markdown)
    {
        var blocks = new List<ExtractedBlock>();
        Visit(Markdown.Parse(markdown, Pipeline), blocks, []);
        return new ExtractionResult(blocks);
    }

    private static void Visit(ContainerBlock container, List<ExtractedBlock> blocks, List<(int Level, string Text)> headings)
    {
        void Add(BlockKind kind, string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                blocks.Add(new ExtractedBlock(kind, text, Current(headings), null, blocks.Count));
        }

        foreach (var block in container)
        {
            switch (block)
            {
                case HeadingBlock heading:
                    var title = PlainText(heading);
                    if (string.IsNullOrWhiteSpace(title)) break;
                    headings.RemoveAll(h => h.Level >= heading.Level);
                    headings.Add((heading.Level, title));
                    Add(BlockKind.Heading, title);
                    break;

                case CodeBlock: Add(BlockKind.Code, PlainText(block)); break;
                case Table: Add(BlockKind.Table, PlainText(block)); break;

                // one block per top-level item, so the chunker can divide a long list between items
                case ListBlock list:
                    foreach (var item in list) Add(BlockKind.Text, PlainText(item));
                    break;

                case ContainerBlock nested: Visit(nested, blocks, headings); break; // quotes
                default: Add(BlockKind.Text, PlainText(block)); break;
            }
        }
    }

    private static string PlainText(Block block) => block switch
    {
        HtmlBlock html => WebUtility.HtmlDecode(HtmlTag().Replace(html.Lines.ToString(), " ")).Trim(),
        CodeBlock code => code.Lines.ToString(),
        LeafBlock leaf => PlainText(leaf.Inline).Trim(),
        TableRow row => string.Join(" | ", row.Select(PlainText)),
        ListItemBlock item => Marker(item) + string.Join("\n", item.Select(PlainText)).Replace("\n", "\n  "),
        ContainerBlock container => string.Join("\n", container.Select(PlainText)),
        _ => ""
    };

    private static string Marker(ListItemBlock item) => item.Parent is ListBlock { IsOrdered: true } ? $"{item.Order}. " : "- ";

    private static string PlainText(ContainerInline? inlines)
    {
        var text = new StringBuilder();
        foreach (var inline in inlines ?? Enumerable.Empty<Inline>())
            text.Append(inline switch
            {
                LiteralInline literal => literal.Content.ToString(),
                CodeInline code => code.Content,
                LineBreakInline => " ",
                HtmlEntityInline entity => entity.Transcoded.ToString(),
                AutolinkInline link => link.Url,
                HtmlInline html => html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase) ? " " : "",
                ContainerInline nested => PlainText(nested), // bold, links, image descriptions
                _ => ""
            });
        return text.ToString();
    }

    private static string? Current(List<(int Level, string Text)> stack) =>
        stack.Count == 0 ? null : string.Join(" > ", stack.TakeLast(3).Select(h => h.Text));

    [GeneratedRegex("<!--.*?-->|<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex HtmlTag();
}
