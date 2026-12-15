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
}
