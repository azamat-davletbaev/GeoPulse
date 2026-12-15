using System.Text;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты извлечения текста из отчётов Volve: определение кодировки плоских
/// survey-файлов (Windows-1252) и корректное чтение UTF-8.
/// </summary>
public sealed class ReportDocumentParserTests
{
    [Fact]
    public void ReadText_DecodesWindows1252DegreeSign()
    {
        var path = Path.Combine(Path.GetTempPath(), $"report-{Guid.NewGuid():N}.txt");
        // 0xB0 — символ «°» в Windows-1252, невалиден как UTF-8 → должен сработать откат на 1252.
        var bytes = new byte[] { (byte)'5', (byte)'8', 0xB0, (byte)' ', (byte)'N' };
        File.WriteAllBytes(path, bytes);
        try
        {
            var text = ReportDocumentParser.ReadText(path);

            Assert.Contains("°", text);
            Assert.StartsWith("58", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ReadText_ReadsUtf8Text()
    {
        var path = Path.Combine(Path.GetTempPath(), $"report-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "BLODØKS FM, 1597 m", new UTF8Encoding(false));
        try
        {
            Assert.Contains("BLODØKS FM", ReportDocumentParser.ReadText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ParseMarkdownSections_SplitsByHeadings_AndStripsMarkup()
    {
        var markdown =
            "# GeoPulse\n\nВводный абзац о проекте.\n\n" +
            "## Возможности\n\n- Карта **SODIR**\n- [Сайт](https://example.com)\n\n" +
            "## Архитектура\n\n`Qdrant` и Kafka.\n";

        var sections = ReportDocumentParser.ParseMarkdownSections(markdown, "overview");

        Assert.Equal(3, sections.Count);

        Assert.Equal("GeoPulse", sections[0].Heading);
        Assert.Contains("Вводный абзац", sections[0].Body);

        Assert.Equal("Возможности", sections[1].Heading);
        Assert.Contains("Карта SODIR", sections[1].Body);
        Assert.Contains("Сайт", sections[1].Body);
        Assert.DoesNotContain("**", sections[1].Body);
        Assert.DoesNotContain("https://example.com", sections[1].Body);
        Assert.DoesNotContain("- ", sections[1].Body);

        Assert.Equal("Архитектура", sections[2].Heading);
        Assert.Contains("Qdrant и Kafka", sections[2].Body);
        Assert.DoesNotContain("`", sections[2].Body);
    }

    [Fact]
    public void ParseMarkdownSections_WithoutHeadings_UsesFallbackHeading()
    {
        var sections = ReportDocumentParser.ParseMarkdownSections(
            "Просто текст без заголовков.",
            "geopulse-overview");

        var section = Assert.Single(sections);
        Assert.Equal("geopulse-overview", section.Heading);
        Assert.Contains("Просто текст", section.Body);
    }

    [Fact]
    public void ParseMarkdownSections_EmptyInput_ReturnsEmpty()
    {
        Assert.Empty(ReportDocumentParser.ParseMarkdownSections("   \n  "));
    }

    [Fact]
    public void ReadMarkdownSections_ReadsUtf8File()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overview-{Guid.NewGuid():N}.md");
        File.WriteAllText(path, "# Обзор\n\nВведение.\n\n## Раздел\n\nТекст раздела.", new UTF8Encoding(false));
        try
        {
            var sections = ReportDocumentParser.ReadMarkdownSections(path);

            Assert.Equal(2, sections.Count);
            Assert.Equal("Обзор", sections[0].Heading);
            Assert.Equal("Раздел", sections[1].Heading);
            Assert.Contains("Текст раздела", sections[1].Body);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
