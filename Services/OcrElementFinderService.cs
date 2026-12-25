using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace RAY.Services;

public sealed class OcrElementSearchResult
{
    public string Text { get; init; } = string.Empty;
    public int MonitorIndex { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public float Confidence { get; init; }
    public int Score { get; init; }

    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;
}

public sealed class OcrElementFinderService
{
    private static readonly HashSet<string> IgnoredWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "найди", "найти", "отыщи", "покажи", "где", "находится",
        "наведи", "перемести", "курсор", "мышь", "нажми", "кликни",
        "щелкни", "и", "на", "в", "во", "для", "мне", "пожалуйста",
        "кнопка", "кнопку", "кнопки", "элемент", "интерфейса",
        "приложении", "приложение", "окне", "окно", "the", "find",
        "show", "click", "button", "please", "in", "on",
        "окна", "окно", "окне", "браузер", "браузера", "яндекс",
        "visual", "studio", "steam", "discord", "chrome", "edge",
        "opera", "nox", "gmail", "notepad", "блокнот", "explorer"
    };

    private static readonly Dictionary<string, string[]> SearchSynonyms =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["сохранить"] = new[] { "сохранить", "сохранение", "save" },
            ["сохранения"] = new[] { "сохранить", "сохранение", "save" },
            ["закрыть"] = new[] { "закрыть", "закрытия", "close", "крестик" },
            ["закрытия"] = new[] { "закрыть", "закрытия", "close", "крестик" },
            ["настройки"] = new[] { "настройки", "settings", "options" },
            ["запустить"] = new[] { "запустить", "запуск", "run", "start" },
            ["запуска"] = new[] { "запустить", "запуск", "run", "start" },
            ["поиск"] = new[] { "поиск", "search", "find" },
            ["отправить"] = new[] { "отправить", "send", "submit" }
        };

    private readonly ScreenCaptureService _capture;
    private readonly ScreenOcrService _ocr;

    public OcrElementFinderService(
        ScreenCaptureService capture,
        ScreenOcrService ocr)
    {
        _capture = capture;
        _ocr = ocr;
    }

    public async Task<List<OcrElementSearchResult>> FindAsync(
        string query,
        int maxResults = 10,
        CancellationToken cancellationToken = default,
        IReadOnlyList<UIWindowInfo>? restrictToWindows = null)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new List<OcrElementSearchResult>();

        maxResults = Math.Clamp(maxResults, 1, 30);

        string[][] termGroups = Normalize(query)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !IgnoredWords.Contains(word))
            .Where(word => word.Length > 1)
            .Select(word => SearchSynonyms.TryGetValue(word, out var synonyms)
                ? synonyms
                : new[] { word })
            .ToArray();

        if (termGroups.Length == 0)
            return new List<OcrElementSearchResult>();

        var monitors = _capture.GetMonitors();
        var scanRegions = new List<OcrScanRegion>();

        foreach (var monitor in monitors)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (restrictToWindows == null)
            {
                scanRegions.Add(new OcrScanRegion(
                    monitor.Index, monitor.X, monitor.Y,
                    monitor.Width, monitor.Height));
                continue;
            }

            foreach (var window in restrictToWindows.Where(window =>
                window.IsVisible &&
                !window.IsMinimized &&
                window.X < monitor.X + monitor.Width &&
                window.X + window.Width > monitor.X &&
                window.Y < monitor.Y + monitor.Height &&
                window.Y + window.Height > monitor.Y))
            {
                int left = (int)Math.Max(monitor.X, Math.Floor(window.X));
                int top = (int)Math.Max(monitor.Y, Math.Floor(window.Y));
                int right = (int)Math.Min(monitor.X + monitor.Width, Math.Ceiling(window.X + window.Width));
                int bottom = (int)Math.Min(monitor.Y + monitor.Height, Math.Ceiling(window.Y + window.Height));

                if (right > left && bottom > top)
                {
                    scanRegions.Add(new OcrScanRegion(
                        monitor.Index, left, top, right - left, bottom - top));
                }
            }
        }

        var results = new List<OcrElementSearchResult>();

        foreach (var region in scanRegions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] image = await Task.Run(
                () => _capture.CaptureRegionAsPng(
                    region.X, region.Y, region.Width, region.Height),
                cancellationToken);

            OcrResult recognized = await _ocr.RecognizeAsync(
                image,
                cancellationToken);

            var words = recognized.Words
                .Where(word => NormalizeConfidence(word.Confidence) >= 25)
                .OrderBy(word => word.Y)
                .ThenBy(word => word.X)
                .ToList();

            var lines = new List<List<OcrWord>>();
            foreach (var word in words)
            {
                var line = lines.FirstOrDefault(existing =>
                    Math.Abs(existing.Average(item => item.Y + item.Height / 2.0) -
                             (word.Y + word.Height / 2.0)) <=
                    Math.Max(10, word.Height * 0.65));

                if (line == null)
                {
                    line = new List<OcrWord>();
                    lines.Add(line);
                }

                line.Add(word);
            }

            foreach (var line in lines)
            {
                line.Sort((a, b) => a.X.CompareTo(b.X));
                string lineText = Normalize(string.Join(" ", line.Select(w => w.Text)));

                int matched = termGroups.Count(group =>
                    group.Any(term =>
                        lineText.Contains(term, StringComparison.OrdinalIgnoreCase)));

                if (matched == 0)
                    continue;

                int required = termGroups.Length == 1
                    ? 1
                    : Math.Max(1, (int)Math.Ceiling(termGroups.Length * 0.6));

                if (matched < required)
                    continue;

                var matchedWords = line.Where(word =>
                    termGroups.Any(group => group.Any(term =>
                        Normalize(word.Text).Contains(term, StringComparison.OrdinalIgnoreCase))))
                    .ToList();

                if (matchedWords.Count == 0)
                    continue;

                int left = matchedWords.Min(w => w.X);
                int top = matchedWords.Min(w => w.Y);
                int right = matchedWords.Max(w => w.X + w.Width);
                int bottom = matchedWords.Max(w => w.Y + w.Height);

                float confidence = matchedWords.Average(w => NormalizeConfidence(w.Confidence));
                int score = matched * 100 + (int)confidence;

                results.Add(new OcrElementSearchResult
                {
                    Text = string.Join(" ", matchedWords.OrderBy(w => w.X).Select(w => w.Text)),
                    MonitorIndex = region.MonitorIndex,
                    X = region.X + left,
                    Y = region.Y + top,
                    Width = Math.Max(1, right - left),
                    Height = Math.Max(1, bottom - top),
                    Confidence = confidence,
                    Score = score
                });
            }
        }

        return results
            .OrderByDescending(result => result.Score)
            .Take(maxResults)
            .ToList();
    }

    private sealed record OcrScanRegion(int MonitorIndex, int X, int Y, int Width, int Height);

    public static string FormatResults(
        string query,
        IReadOnlyList<OcrElementSearchResult> results)
    {
        var output = new StringBuilder();
        output.AppendLine("РЕЗУЛЬТАТЫ ПОИСКА OCR");
        output.AppendLine($"Запрос: {query}");

        if (results.Count == 0)
        {
            output.AppendLine("Подходящий текст на экранах не распознан.");
            return output.ToString();
        }

        for (int i = 0; i < results.Count; i++)
        {
            var result = results[i];
            output.AppendLine(
                $"{i + 1}. «{result.Text}» | монитор {result.MonitorIndex + 1} | " +
                $"X={result.X}, Y={result.Y}, {result.Width}x{result.Height} | " +
                $"уверенность {result.Confidence:F0}%");
        }

        return output.ToString();
    }

    private static float NormalizeConfidence(float confidence) =>
        confidence <= 1f ? confidence * 100f : confidence;

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var builder = new StringBuilder();
        foreach (char character in value.ToLowerInvariant())
            builder.Append(char.IsLetterOrDigit(character) ? character : ' ');

        return string.Join(" ", builder.ToString().Split(
            ' ', StringSplitOptions.RemoveEmptyEntries));
    }
}