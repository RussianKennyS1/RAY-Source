
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;

namespace RAY.Services;

public sealed class UIElementInfo
{
    public string Name { get; init; } = string.Empty;
    public string ControlType { get; init; } = string.Empty;
    public string AutomationId { get; init; } = string.Empty;
    public string ClassName { get; init; } = string.Empty;

    public int ProcessId { get; init; }

    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    public bool IsEnabled { get; init; }
    public bool IsOffscreen { get; init; }

    public bool SupportsInvoke { get; init; }
    public bool SupportsValue { get; init; }
    public bool SupportsToggle { get; init; }
    public bool SupportsSelection { get; init; }
    public bool SupportsExpandCollapse { get; init; }
}

public sealed class UIWindowInfo
{
    public string Title { get; init; } = string.Empty;
    public int ProcessId { get; init; }

    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    public List<UIElementInfo> Elements { get; init; } = new();
}

public sealed class UIAutomationService
{
    private const int MaxElementsPerWindow = 3000;
    private const int MaxTreeDepth = 30;

    public List<UIWindowInfo> GetOpenWindows()
    {
        var result = new List<UIWindowInfo>();

        try
        {
            AutomationElement root = AutomationElement.RootElement;

            AutomationElementCollection windows = root.FindAll(
                TreeScope.Children,
                System.Windows.Automation.Condition.TrueCondition);

            foreach (AutomationElement window in windows)
            {
                try
                {
                    if (!TryGetWindowInfo(window, out var windowInfo))
                        continue;

                    CollectElements(
                        window,
                        windowInfo.Elements,
                        0);

                    result.Add(windowInfo);
                }
                catch (ElementNotAvailableException)
                {
                    // Окно исчезло во время сканирования.
                }
                catch (InvalidOperationException)
                {
                    // UI Automation временно не может получить состояние окна.
                }
                catch (COMException)
                {
                    // Ошибка взаимодействия с UI Automation.
                }
            }
        }
        catch (ElementNotAvailableException)
        {
            // Корневой элемент стал недоступен.
        }
        catch (InvalidOperationException)
        {
            // Ошибка состояния UI Automation.
        }
        catch (COMException)
        {
            // Ошибка получения списка окон.
        }

        return result;
    }

    private static bool TryGetWindowInfo(
        AutomationElement window,
        out UIWindowInfo windowInfo)
    {
        windowInfo = null!;

        try
        {
            var current = window.Current;
            string title = current.Name;

            if (string.IsNullOrWhiteSpace(title))
                return false;

            if (current.IsOffscreen)
                return false;

            Rect bounds = current.BoundingRectangle;

            if (bounds.IsEmpty ||
                bounds.Width <= 0 ||
                bounds.Height <= 0)
            {
                return false;
            }

            windowInfo = new UIWindowInfo
            {
                Title = title,
                ProcessId = current.ProcessId,

                X = bounds.X,
                Y = bounds.Y,
                Width = bounds.Width,
                Height = bounds.Height
            };

            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (COMException)
        {
            return false;
        }
    }

    private static void CollectElements(
        AutomationElement parent,
        List<UIElementInfo> results,
        int depth)
    {
        if (depth >= MaxTreeDepth ||
            results.Count >= MaxElementsPerWindow)
        {
            return;
        }

        AutomationElementCollection children;

        try
        {
            children = parent.FindAll(
                TreeScope.Children,
                System.Windows.Automation.Condition.TrueCondition);
        }
        catch (ElementNotAvailableException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            return;
        }
        catch (COMException)
        {
            return;
        }

        foreach (AutomationElement element in children)
        {
            if (results.Count >= MaxElementsPerWindow)
                break;

            try
            {
                if (TryCreateElementInfo(element, out var info))
                {
                    results.Add(info);
                }

                // Даже если свойства элемента недоступны,
                // пытаемся исследовать его дочерние элементы.
                CollectElements(
                    element,
                    results,
                    depth + 1);
            }
            catch (ElementNotAvailableException)
            {
                // Пропускаем исчезнувший элемент.
            }
            catch (InvalidOperationException)
            {
                // Пропускаем элемент с недоступным состоянием.
            }
            catch (COMException)
            {
                // Пропускаем элемент с ошибкой UI Automation.
            }
        }
    }

    private static bool TryCreateElementInfo(
        AutomationElement element,
        out UIElementInfo info)
    {
        info = null!;

        try
        {
            var current = element.Current;

            Rect bounds = current.BoundingRectangle;

            bool hasBounds =
                !bounds.IsEmpty &&
                bounds.Width > 0 &&
                bounds.Height > 0;

            var patterns = element.GetSupportedPatterns();

            bool supportsInvoke = patterns.Contains(InvokePattern.Pattern);
            bool supportsValue = patterns.Contains(ValuePattern.Pattern);
            bool supportsToggle = patterns.Contains(TogglePattern.Pattern);
            bool supportsSelection = patterns.Contains(SelectionItemPattern.Pattern);
            bool supportsExpandCollapse = patterns.Contains(ExpandCollapsePattern.Pattern);

            string name = current.Name ?? string.Empty;

            bool usefulElement =
                !string.IsNullOrWhiteSpace(name) ||
                supportsInvoke ||
                supportsValue ||
                supportsToggle ||
                supportsSelection ||
                supportsExpandCollapse;

            if (!usefulElement)
                return false;

            info = new UIElementInfo
            {
                Name = name,
                ControlType = current.ControlType?.ProgrammaticName ?? "Unknown",
                AutomationId = current.AutomationId ?? string.Empty,
                ClassName = current.ClassName ?? string.Empty,

                ProcessId = current.ProcessId,

                X = hasBounds ? bounds.X : 0,
                Y = hasBounds ? bounds.Y : 0,
                Width = hasBounds ? bounds.Width : 0,
                Height = hasBounds ? bounds.Height : 0,

                IsEnabled = current.IsEnabled,
                IsOffscreen = current.IsOffscreen,

                SupportsInvoke = supportsInvoke,
                SupportsValue = supportsValue,
                SupportsToggle = supportsToggle,
                SupportsSelection = supportsSelection,
                SupportsExpandCollapse = supportsExpandCollapse
            };

            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (COMException)
        {
            return false;
        }
    }

    public string GetWindowsDescription()
    {
        var windows = GetOpenWindows();

        var description = new StringBuilder();

        foreach (var window in windows)
        {
            description.AppendLine($"ОКНО: {window.Title}");
            description.AppendLine($"PID: {window.ProcessId}");

            description.AppendLine(
                $"Расположение: X={window.X:F0}, " +
                $"Y={window.Y:F0}, " +
                $"W={window.Width:F0}, " +
                $"H={window.Height:F0}");

            foreach (var element in window.Elements)
            {
                description.AppendLine(
                    $"[{element.ControlType}] " +
                    $"{element.Name} | " +
                    $"ID: {element.AutomationId} | " +
                    $"PID: {element.ProcessId} | " +
                    $"Координаты: {element.X:F0}, {element.Y:F0} | " +
                    $"Размер: {element.Width:F0}x{element.Height:F0} | " +
                    $"Активен: {element.IsEnabled} | " +
                    $"Invoke: {element.SupportsInvoke} | " +
                    $"Value: {element.SupportsValue} | " +
                    $"Toggle: {element.SupportsToggle}");
            }

            description.AppendLine();
        }

        return description.ToString();
    }
}
