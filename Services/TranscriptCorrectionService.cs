using System.Linq;

namespace RAY.Services;

public sealed record TranscriptCorrectionResult(
    string OriginalText,
    string CandidateText,
    string CorrectedText,
    bool WasCorrectionAccepted,
    string? RejectionReason);

public sealed class TranscriptCorrectionService
{
    private readonly AIClient _aiClient;

    public TranscriptCorrectionService(AIClient aiClient)
    {
        _aiClient = aiClient;
    }

    // Совместимость с существующими вызовами корректора.
    public async Task<string> CorrectAsync(
        string model,
        string transcript,
        CancellationToken cancellationToken = default)
    {
        var result = await CorrectWithDiagnosticsAsync(
            model,
            transcript,
            cancellationToken);

        return result.CorrectedText;
    }

    public async Task<TranscriptCorrectionResult> CorrectWithDiagnosticsAsync(
        string model,
        string transcript,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(transcript))
        {
            return new TranscriptCorrectionResult(
                transcript,
                transcript,
                transcript,
                false,
                "Исходный текст пуст.");
        }

        string corrected = await _aiClient.CorrectTranscriptAsync(
            model,
            transcript,
            cancellationToken);

        corrected = corrected?.Trim() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(corrected))
        {
            return new TranscriptCorrectionResult(
                transcript,
                corrected,
                transcript,
                false,
                "Qwen вернула пустой результат.");
        }

        string? rejectionReason = GetLanguageFlipReason(
            transcript,
            corrected);

        rejectionReason ??= GetStructuralDriftReason(
            transcript,
            corrected);

        if (rejectionReason is not null)
        {
            return new TranscriptCorrectionResult(
                transcript,
                corrected,
                transcript,
                false,
                rejectionReason);
        }

        return new TranscriptCorrectionResult(
            transcript,
            corrected,
            corrected,
            true,
            null);
    }

    private static string? GetLanguageFlipReason(
        string original,
        string corrected)
    {
        var originalProfile = GetScriptProfile(original);
        var correctedProfile = GetScriptProfile(corrected);

        // Русская исходная фраза не должна целиком превращаться в английскую.
        if (originalProfile.Cyrillic >= 3 &&
            originalProfile.CyrillicRatio >= 0.20 &&
            correctedProfile.LetterCount >= 3 &&
            correctedProfile.CyrillicRatio < 0.05 &&
            correctedProfile.LatinRatio >= 0.50)
        {
            return "Qwen сменила язык исходной русской фразы на английский.";
        }

        // И обратная ситуация: английскую фразу нельзя целиком переводить на русский.
        if (originalProfile.Latin >= 3 &&
            originalProfile.LatinRatio >= 0.50 &&
            correctedProfile.LetterCount >= 3 &&
            correctedProfile.LatinRatio < 0.05 &&
            correctedProfile.CyrillicRatio >= 0.50)
        {
            return "Qwen сменила язык исходной английской фразы на русский.";
        }

        return null;
    }

    private static string? GetStructuralDriftReason(
        string original,
        string corrected)
    {
        string[] originalWords = original.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);

        string[] correctedWords = corrected.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries);

        // A correction may change spelling and punctuation, but it should not
        // silently turn a short utterance into a long invented sentence.
        if (originalWords.Length >= 5)
        {
            int maximumWords = Math.Max(
                originalWords.Length + 4,
                (int)Math.Ceiling(originalWords.Length * 1.6));

            int minimumWords = Math.Max(
                1,
                (int)Math.Floor(originalWords.Length * 0.5));

            if (correctedWords.Length > maximumWords ||
                correctedWords.Length < minimumWords)
            {
                return "Qwen слишком сильно изменила количество слов. Оставлен исходный текст Whisper.";
            }
        }

        if (original.Length >= 20)
        {
            double lengthRatio =
                (double)corrected.Length / original.Length;

            if (lengthRatio > 2.0 || lengthRatio < 0.45)
            {
                return "Qwen слишком сильно изменила длину фразы. Оставлен исходный текст Whisper.";
            }
        }

        return null;
    }

    private static ScriptProfile GetScriptProfile(string value)
    {
        int cyrillic = 0;
        int latin = 0;

        foreach (char character in value)
        {
            if (!char.IsLetter(character))
                continue;

            if ((character >= '\u0400' && character <= '\u04FF') ||
                (character >= '\u0500' && character <= '\u052F'))
            {
                cyrillic++;
            }
            else if ((character >= 'A' && character <= 'Z') ||
                     (character >= 'a' && character <= 'z') ||
                     (character >= '\u00C0' && character <= '\u024F'))
            {
                latin++;
            }
        }

        int total = cyrillic + latin;

        return new ScriptProfile(
            cyrillic,
            latin,
            total,
            total == 0 ? 0 : (double)cyrillic / total,
            total == 0 ? 0 : (double)latin / total);
    }

    private sealed record ScriptProfile(
        int Cyrillic,
        int Latin,
        int LetterCount,
        double CyrillicRatio,
        double LatinRatio);
}
