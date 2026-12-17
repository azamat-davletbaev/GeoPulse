namespace GeoPulse.Tests.Unit;

/// <summary>
/// Проверяет безопасную деградацию ONNX cross-encoder реранкера: при отключённом флаге или
/// отсутствии файлов model.onnx/vocab.txt <c>IsAvailable</c> = false, скоринг возвращает пустой
/// массив, конструктор не бросает исключений — поиск откатывается на стандартный Qdrant TopK.
/// </summary>
public sealed class OnnxCrossEncoderRerankerTests
{
    [Fact]
    public async Task Constructor_WhenDisabled_IsUnavailableAndScoresEmpty()
    {
        using var reranker = new OnnxCrossEncoderReranker(
            new AiRagOptions { EnableReranker = false },
            NullLogger<OnnxCrossEncoderReranker>.Instance);

        Assert.False(reranker.IsAvailable);
        var scores = await reranker.ScoreAsync("query", new[] { "doc-1", "doc-2" });
        Assert.Empty(scores);
    }

    [Fact]
    public async Task Constructor_WhenModelFilesMissing_IsUnavailableWithoutThrowing()
    {
        var missingPath = Path.Combine(
            Path.GetTempPath(),
            "geopulse-missing-reranker-" + Guid.NewGuid().ToString("N"));
        using var reranker = new OnnxCrossEncoderReranker(
            new AiRagOptions { EnableReranker = true, RerankerModelPath = missingPath },
            NullLogger<OnnxCrossEncoderReranker>.Instance);

        Assert.False(reranker.IsAvailable);
        var scores = await reranker.ScoreAsync("query", new[] { "doc" });
        Assert.Empty(scores);
    }

    [Fact]
    public async Task Constructor_WithDefaultPath_DoesNotThrowAndDegradesGracefully()
    {
        using var reranker = new OnnxCrossEncoderReranker(
            new AiRagOptions { EnableReranker = true },
            NullLogger<OnnxCrossEncoderReranker>.Instance);

        // В тестовом окружении весов модели нет — ожидаем безопасную деградацию без исключения.
        Assert.False(reranker.IsAvailable);
        var scores = await reranker.ScoreAsync("query", Array.Empty<string>());
        Assert.Empty(scores);
    }
}
