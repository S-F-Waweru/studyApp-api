using StudyApp.Application.Embeddings;
using StudyApp.Infrastructure.Embeddings;
using StudyApp.Infrastructure.Embeddings.Readers;

namespace StudyApp.Tests;

public class MarkdownTextExtractorTests
{
    private static List<(BlockKind Kind, string? Text, string? Heading)> Read(string markdown) =>
        new MarkdownTextExtractor().Extract(markdown.ReplaceLineEndings("\n")).Blocks.Select(b => (b.Kind, b.Text, b.HeadingPath)).ToList();

    [Theory]
    [InlineData("Pods are **ephemeral** and *often* restart.", "Pods are ephemeral and often restart.")]
    [InlineData("See [the **docs**](https://x.example) for `kubectl get` help.", "See the docs for kubectl get help.")]
    [InlineData("first line\nsecond line", "first line second line")]
    [InlineData("salt &amp; water<br>mix", "salt & water mix")]
    [InlineData("![cell diagram](data:image/png;base64,AAAA) shown", "cell diagram shown")]
    [InlineData("<p>Merged <b>cells</b></p>", "Merged  cells")]
    public void Keeps_all_the_text_of_a_paragraph(string markdown, string expected) =>
        Assert.Equal(expected, Assert.Single(Read(markdown)).Text);

    [Fact]
    public void Headings_with_formatting_become_the_path() =>
        Assert.Equal("The Cell > Its energy", Read("# The **Cell**\n\n## Its `energy`\n\nATP").Last().Heading);

    [Fact]
    public void Reads_lists_quotes_tables_and_code()
    {
        var blocks = Read("""
            - Nucleus **holds** DNA
              - Nucleolus
            - Ribosome

            3. Third

            > Quoted *words*

            | Part | Job |
            |---|---|
            | Wall | **Support** |

                indented code
            """);

        Assert.Equal(
        [
            (BlockKind.Text, "- Nucleus holds DNA\n  - Nucleolus", null),
            (BlockKind.Text, "- Ribosome", null),
            (BlockKind.Text, "3. Third", null),
            (BlockKind.Text, "Quoted words", null),
            (BlockKind.Table, "Part | Job\nWall | Support", null),
            (BlockKind.Code, "indented code", null)
        ], blocks);
    }

    [Fact]
    public void A_note_typed_in_the_app_is_indexed_whole()
    {
        const string content = "Pods are **ephemeral** and restart.\n\n- a list item\n\n| a | table |";
        var chunks = new DocumentChunker().Chunk(
        [
            new ExtractedBlock(BlockKind.Heading, "Pods", null, null, 0),
            new ExtractedBlock(BlockKind.Text, content, "Pods", null, 1) // what TextExtractor makes of a note
        ]);
        Assert.Equal(content, Assert.Single(chunks).Text);
    }
}
