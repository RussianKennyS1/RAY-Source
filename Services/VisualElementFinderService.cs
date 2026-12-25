using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace RAY.Services;

public sealed class VisualElementSearchResult
{
    public string Description { get; init; } = string.Empty;
    public string TargetType { get; init; } = string.Empty;
    public int MonitorIndex { get; init; }
    public int X { get; init; }
    public int Y { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public double Confidence { get; init; }
    public string Reason { get; init; } = string.Empty;

    public int CenterX => X + Width / 2;
    public int CenterY => Y + Height / 2;
}

public sealed class VisualElementFinderService
{
    private readonly ScreenCaptureService _capture;
    private readonly AIClient _aiClient;

    public VisualElementFinderService(
        ScreenCaptureService capture,
        AIClient aiClient)
    {
        _capture = capture;
        _aiClient = aiClient;
    }

    public async Task<List<VisualElementSearchResult>> FindAsync(
        string model,
        string query,
        IReadOnlyList<UIWindowInfo>? restrictToWindows = null,
        int maxResults = 5,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(model))
            throw new ArgumentException("Не выбрана модель визуального анализа.", nameof(model));

        if (string.IsNullOrWhiteSpace(query))
            return new List<VisualElementSearchResult>();

        maxResults = Math.Clamp(maxResults, 1, 10);
        var monitors = _capture.GetMonitors();
        var scanRegions = new List<ScanRegion>();

        foreach (var monitor in monitors)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (restrictToWindows == null)
            {
                scanRegions.Add(new ScanRegion(
                    monitor.Index, monitor.X, monitor.Y,
                    monitor.Width, monitor.Height, "весь монитор"));
                continue;
            }

            foreach (var window in restrictToWindows.Where(window =>
                window.IsVisible &&
                !window.IsMinimized &&
                Intersects(
                    monitor.X, monitor.Y, monitor.Width, monitor.Height,
                    window.X, window.Y, window.Width, window.Height)))
            {
                int left = (int)Math.Max(monitor.X, Math.Floor(window.X));
                int top = (int)Math.Max(monitor.Y, Math.Floor(window.Y));
                int right = (int)Math.Min(monitor.X + monitor.Width, Math.Ceiling(window.X + window.Width));
                int bottom = (int)Math.Min(monitor.Y + monitor.Height, Math.Ceiling(window.Y + window.Height));

                if (right <= left || bottom <= top)
                    continue;

                scanRegions.Add(new ScanRegion(
                    monitor.Index, left, top, right - left, bottom - top,
                    $"окно «{window.Title}»"));
            }
        }

        var results = new List<VisualElementSearchResult>();

        foreach (var region in scanRegions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] image = await Task.Run(
                () => _capture.CaptureRegionAsPng(
                    region.X, region.Y, region.Width, region.Height),
                cancellationToken);

            string prompt = $$"""
                Найди на изображении ОДИН наиболее подходящий видимый элемент интерфейса для команды:
                «{{query}}»

                Анализируй только изображение {{region.Description}}.
                Ищи текстовые кнопки, вкладки, поля и графические иконки без текста:
                крестик закрытия, шестерёнку, лупу, меню из трёх точек, стрелки,
                значки запуска, сохранения и другие элементы управления.
                Сопоставляй элемент с назначением команды и окружающим интерфейсом.
                Не выбирай соседнюю вкладку или похожую кнопку только из-за близкого расположения.
                Если подходящего элемента нет или нельзя определить его однозначно,
                верни found=false. Не угадывай координаты.

                Координаты задавай нормализованными числами от 0 до 1000
                относительно этого изображения: (0,0) — левый верхний угол,
                (1000,1000) — правый нижний угол.
                Размер изображения: {{region.Width}} x {{region.Height}} пикселей.

                Верни только один JSON-объект без Markdown:
                {
                  "found": true,
                  "description": "короткое описание найденного элемента",
                  "targetType": "button|icon|tab|menu|other",
                  "x": 0,
                  "y": 0,
                  "width": 10,
                  "height": 10,
                  "confidence": 0.0,
                  "reason": "почему это нужный элемент"
                }

                Если не уверен:
                {
                  "found": false,
                  "description": "",
                  "targetType": "",
                  "x": 0,
                  "y": 0,
                  "width": 0,
                  "height": 0,
                  "confidence": 0.0,
                  "reason": "почему элемент нельзя определить"
                }
                """;

            string response = await _aiClient.AnalyzeImageAsync(
                model,
                prompt,
                image,
                cancellationToken,
                maxTokens: 320);

            var parsed = ParseResponse(response);
            if (parsed == null || parsed.Confidence < 0.65)
                continue;

            int localX = (int)Math.Round(parsed.X / 1000.0 * region.Width);
            int localY = (int)Math.Round(parsed.Y / 1000.0 * region.Height);
            int localRight = (int)Math.Round((parsed.X + parsed.Width) / 1000.0 * region.Width);
            int localBottom = (int)Math.Round((parsed.Y + parsed.Height) / 1000.0 * region.Height);

            results.Add(new VisualElementSearchResult
            {
                Description = parsed.Description,
                TargetType = parsed.TargetType,
                MonitorIndex = region.MonitorIndex,
                X = region.X + localX,
                Y = region.Y + localY,
                Width = Math.Max(1, localRight - localX),
                Height = Math.Max(1, localBottom - localY),
                Confidence = parsed.Confidence,
                Reason = parsed.Reason
            });
        }

        return results
            .OrderByDescending(result => result.Confidence)
            .Take(maxResults)
            .ToList();
    }

    private static ParsedVisualTarget? ParseResponse(string response)
    {
        if (string.IsNullOrWhiteSpace(response))
            return null;

        string json = response.Trim();
        int start = json.IndexOf('{');
        int end = json.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;

        json = json[start..(end + 1)];

        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (!TryGetBool(root, "found", out bool found) || !found)
                return null;

            string description = GetString(root, "description");
            string targetType = GetString(root, "targetType");
            string reason = GetString(root, "reason");

            int x = GetInt(root, "x");
            int y = GetInt(root, "y");
            int width = GetInt(root, "width");
            int height = GetInt(root, "height");
            double confidence = GetDouble(root, "confidence");

            if (confidence > 1)
                confidence /= 100.0;

            if (string.IsNullOrWhiteSpace(description) ||
                width <= 0 || height <= 0 ||
                x < 0 || y < 0 ||
                x > 1000 || y > 1000 ||
                x + width > 1000 ||
                y + height > 1000 ||
                confidence < 0 || confidence > 1)
                return null;

            return new ParsedVisualTarget(
                description, targetType, x, y, width, height,
                confidence, reason);
        }
        catch (JsonException)
        {
            // Модель могла вернуть текст вокруг JSON. Выше уже извлечён
            // наиболее внешний JSON-фрагмент; если он всё равно некорректен,
            // не используем сомнительные координаты.
            return null;
        }
    }

    private static bool TryGetBool(JsonElement root, string name, out bool value)
    {
        value = false;

        if (!root.TryGetProperty(name, out var property) ||
            (property.ValueKind != JsonValueKind.True &&
             property.ValueKind != JsonValueKind.False))
        {
            return false;
        }

        value = property.GetBoolean();
        return true;
    }

    private static string GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) &&
        property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;

    private static int GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) &&
        property.TryGetInt32(out int value) ? value : -1;

    private static double GetDouble(JsonElement root, string name) =>
        root.TryGetProperty(name, out var property) &&
        property.TryGetDouble(out double value) ? value : -1;

    private static bool Intersects(
        double ax, double ay, double aw, double ah,
        double bx, double by, double bw, double bh) =>
        aw > 0 && ah > 0 && bw > 0 && bh > 0 &&
        ax < bx + bw && ax + aw > bx &&
        ay < by + bh && ay + ah > by;

    private static bool IsInside(
        double x, double y, double width, double height,
        double boundsX, double boundsY, double boundsWidth, double boundsHeight) =>
        x >= boundsX && y >= boundsY &&
        x + width <= boundsX + boundsWidth &&
        y + height <= boundsY + boundsHeight;

    private sealed record ScanRegion(int MonitorIndex, int X, int Y, int Width, int Height, string Description);

    private sealed record ParsedVisualTarget(
        string Description,
        string TargetType,
        int X,
        int Y,
        int Width,
        int Height,
        double Confidence,
        string Reason);
}