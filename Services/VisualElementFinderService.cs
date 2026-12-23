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
        var results = new List<VisualElementSearchResult>();

        foreach (var monitor in monitors)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relevantWindows = restrictToWindows?.Where(window =>
                    window.IsVisible &&
                    !window.IsMinimized &&
                    Intersects(
                        monitor.X, monitor.Y, monitor.Width, monitor.Height,
                        window.X, window.Y, window.Width, window.Height))
                .ToList();

            if (restrictToWindows != null && (relevantWindows == null || relevantWindows.Count == 0))
                continue;

            byte[] image = await Task.Run(
                () => _capture.CaptureMonitorAsPng(monitor.Index),
                cancellationToken);

            string windowContext = relevantWindows == null
                ? "Ограничение по окну не задано. Ищи на всём изображении."
                : string.Join("\n", relevantWindows.Select(window =>
                    $"- {window.Title}; прямоугольник окна на виртуальном рабочем столе: " +
                    $"X={window.X}, Y={window.Y}, ширина={window.Width}, высота={window.Height}."));

            string prompt = $$"""
                Найди на изображении ОДИН наиболее подходящий видимый элемент интерфейса для команды:
                «{{query}}»

                Это задача визуальной локализации, а не общего описания экрана.
                Ищи в том числе графические иконки без текста: крестик закрытия, шестерёнку,
                лупу, меню из трёх полосок/точек, стрелку, кнопку запуска и другие символы.
                Не считай обычный декоративный рисунок кнопкой.
                {{windowContext}}

                Координаты в ответе должны быть ПИКСЕЛЯМИ относительно ЛЕВОГО ВЕРХНЕГО УГЛА
                данного изображения монитора. Используй НОРМАЛИЗОВАННЫЕ координаты от 0 до 1000:
                x=0 — левый край, x=1000 — правый край; y=0 — верх, y=1000 — низ.
                width и height также задавай в этой шкале. Не возвращай пиксели.
                Размер исходного изображения монитора: {{monitor.Width}} x {{monitor.Height}}.
                Изображение могло быть уменьшено перед отправкой, поэтому используй только шкалу 0..1000.
                Если указан прямоугольник окна, выбранная область обязана находиться внутри него.
                Окно задано в виртуальных координатах рабочего стола. Учитывай начало монитора
                X={{monitor.X}}, Y={{monitor.Y}}, когда определяешь, где окно находится на снимке.

                Верни только один JSON-объект без Markdown и без пояснений:
                {
                  "found": true,
                  "description": "короткое описание найденного элемента",
                  "targetType": "button|icon|tab|menu|other",
                  "x": 0,
                  "y": 0,
                  "width": 10,
                  "height": 10,
                  "confidence": 0.0,
                  "reason": "почему считаешь, что это нужный элемент"
                }

                Если нужного элемента нет или нельзя уверенно определить его:
                {
                  "found": false,
                  "description": "",
                  "targetType": "",
                  "x": 0,
                  "y": 0,
                  "width": 0,
                  "height": 0,
                  "confidence": 0.0,
                  "reason": "почему элемент не найден"
                }

                Не выдумывай элементы и координаты. confidence от 0 до 1.
                """;

            string response = await _aiClient.AnalyzeImageAsync(
                model,
                prompt,
                image,
                cancellationToken,
                maxTokens: 450);

            var parsed = ParseResponse(response);
            if (parsed == null || parsed.Confidence < 0.65)
                continue;

            // AIClient уменьшает большие снимки до 1600 px по длинной стороне.
            // Нормализованные координаты 0..1000 не зависят от этого масштаба.
            int localX = (int)Math.Round(parsed.X / 1000.0 * monitor.Width);
            int localY = (int)Math.Round(parsed.Y / 1000.0 * monitor.Height);
            int localRight = (int)Math.Round((parsed.X + parsed.Width) / 1000.0 * monitor.Width);
            int localBottom = (int)Math.Round((parsed.Y + parsed.Height) / 1000.0 * monitor.Height);
            int localWidth = Math.Max(1, localRight - localX);
            int localHeight = Math.Max(1, localBottom - localY);

            if (relevantWindows != null &&
                !relevantWindows.Any(window =>
                    IsInside(localX, localY, localWidth, localHeight,
                        window.X - monitor.X,
                        window.Y - monitor.Y,
                        window.Width,
                        window.Height)))
            {
                continue;
            }

            results.Add(new VisualElementSearchResult
            {
                Description = parsed.Description,
                TargetType = parsed.TargetType,
                MonitorIndex = monitor.Index,
                X = monitor.X + localX,
                Y = monitor.Y + localY,
                Width = localWidth,
                Height = localHeight,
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