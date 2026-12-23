
namespace RAY.Services;

public sealed class TranscriptCorrectionService
{
    private readonly AIClient _aiClient;

    public TranscriptCorrectionService(AIClient aiClient)
    {
        _aiClient = aiClient;
    }

    public async Task<string> CorrectAsync(
        string model,
        string transcript,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return transcript;

        string corrected = await _aiClient.CorrectTranscriptAsync(
            model,
            transcript,
            cancellationToken);

        return string.IsNullOrWhiteSpace(corrected)
            ? transcript
            : corrected.Trim();
    }
}
