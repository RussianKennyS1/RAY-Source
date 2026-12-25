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
    public long WindowHandle { get; init; }

    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }

    public bool IsVisible { get; init; }
    public bool IsMinimized { get; init; }
    public bool IsForeground { get; init; }

    public string StateDescription =>
        !IsVisible ? "скрыто" :
        IsMinimized ? "свёрнуто" :
        IsForeground ? "активно" : "открыто, неактивно";

    public List<UIElementInfo> Elements { get; init; } = new();
}

public sealed class UIAutomationService
{
    private const int MaxElementsPerWindow = 3000;
    private const int MaxTreeDepth = 30;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    public List<UIWindowInfo> GetOpenWindows(bool collectElements = true)
    {
        var result = new List<UIWindowInfo>();

        try
        {
            AutomationElement root = AutomationElement.RootElement;
            AutomationElementCollection windows = root.FindAll(
                TreeScope.Children,
                System.Windows.Automation.Condition.TrueCondition);

            IntPtr foregroundWindow = GetForegroundWindow();

            foreach (AutomationElement window in windows)
            {
                try
                {
                    if (!TryGetWindowInfo(window, foregroundWindow, out var windowInfo))
                        continue;

                    // У свёрнутого окна нет надёжных экранных координат.
                    // Его состояние сохраняем, но дерево элементов не сканируем.
                    if (collectElements && windowInfo.IsVisible && !windowInfo.IsMinimized)
                    {
                        CollectElements(window, windowInfo.Elements, 0);
                    }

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
        IntPtr foregroundWindow,
        out UIWindowInfo windowInfo)
    {
        windowInfo = null!;

        try
        {
            var current = window.Current;
            string title = current.Name ?? string.Empty;

            if (string.IsNullOrWhiteSpace(title))
                return false;

            IntPtr handle = new(current.NativeWindowHandle);
            bool isVisible = handle != IntPtr.Zero && IsWindowVisible(handle);
            bool isMinimized = handle != IntPtr.Zero && IsIconic(handle);
            bool isForeground = handle != IntPtr.Zero && handle == foregroundWindow;

            Rect bounds = current.BoundingRectangle;
            if ((bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) &&
                handle != IntPtr.Zero &&
                GetWindowRect(handle, out NativeRect nativeRect))
            {
                bounds = new Rect(
                    nativeRect.Left,
                    nativeRect.Top,
                    Math.Max(0, nativeRect.Right - nativeRect.Left),
                    Math.Max(0, nativeRect.Bottom - nativeRect.Top));
            }

            windowInfo = new UIWindowInfo
            {
                Title = title,
                ProcessId = current.ProcessId,
                WindowHandle = handle.ToInt64(),

                X = bounds.IsEmpty ? 0 : bounds.X,
                Y = bounds.IsEmpty ? 0 : bounds.Y,
                Width = bounds.IsEmpty ? 0 : bounds.Width,
                Height = bounds.IsEmpty ? 0 : bounds.Height,

                IsVisible = isVisible,
                IsMinimized = isMinimized,
                IsForeground = isForeground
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
        if (depth >= MaxTreeDepth || results.Count >= MaxElementsPerWindow)
            return;

        AutomationElementCollection children;

        try
        {
            children = parent.FindAll(
                TreeScope.Children,
                System.Windows.Automation.Condition.TrueCondition);
        }
        catch (ElementNotAvailableException) { return; }
        catch (InvalidOperationException) { return; }
        catch (COMException) { return; }

        foreach (AutomationElement element in children)
        {
            if (results.Count >= MaxElementsPerWindow)
                break;

            try
            {
                if (TryCreateElementInfo(element, out var info))
                    results.Add(info);

                CollectElements(element, results, depth + 1);
            }
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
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
        catch (ElementNotAvailableException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (COMException) { return false; }
    }

    public UIWindowInfo? GetWindowWithElements(long windowHandle)
    {
        if (windowHandle == 0)
            return null;

        try
        {
            AutomationElement window = AutomationElement.FromHandle(
                new IntPtr(windowHandle));

            if (!TryGetWindowInfo(window, GetForegroundWindow(), out var info))
                return null;

            if (info.IsVisible && !info.IsMinimized)
                CollectElements(window, info.Elements, 0);

            return info;
        }
        catch (ElementNotAvailableException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (COMException) { return null; }
        catch (ArgumentException) { return null; }
    }

    public UIWindowInfo? GetWindowWithElements(
        long windowHandle,
        IReadOnlyList<string> controlTypes)
    {
        if (windowHandle == 0)
            return null;

        try
        {
            AutomationElement window = AutomationElement.FromHandle(
                new IntPtr(windowHandle));

            if (!TryGetWindowInfo(window, GetForegroundWindow(), out var info))
                return null;

            if (!info.IsVisible || info.IsMinimized)
                return info;

            var conditions = controlTypes
                .Select(GetControlType)
                .Where(type => type != null)
                .Select(type => (System.Windows.Automation.Condition)new PropertyCondition(
                    AutomationElement.ControlTypeProperty,
                    type!))
                .ToArray();

            if (conditions.Length == 0)
            {
                CollectElements(window, info.Elements, 0);
                return info;
            }

            System.Windows.Automation.Condition filter = conditions.Length == 1
                ? conditions[0]
                : new OrCondition(conditions);

            AutomationElementCollection matches = window.FindAll(
                TreeScope.Descendants,
                filter);

            foreach (AutomationElement element in matches)
            {
                if (info.Elements.Count >= MaxElementsPerWindow)
                    break;

                if (TryCreateElementInfo(element, out var elementInfo))
                    info.Elements.Add(elementInfo);
            }

            return info;
        }
        catch (ElementNotAvailableException) { return null; }
        catch (InvalidOperationException) { return null; }
        catch (COMException) { return null; }
        catch (ArgumentException) { return null; }
    }

    private static System.Windows.Automation.ControlType? GetControlType(string name) =>
        name.ToLowerInvariant() switch
        {
            "button" => System.Windows.Automation.ControlType.Button,
            "edit" => System.Windows.Automation.ControlType.Edit,
            "document" => System.Windows.Automation.ControlType.Document,
            "list" => System.Windows.Automation.ControlType.List,
            "listitem" => System.Windows.Automation.ControlType.ListItem,
            "checkbox" => System.Windows.Automation.ControlType.CheckBox,
            "radiobutton" => System.Windows.Automation.ControlType.RadioButton,
            "togglebutton" => System.Windows.Automation.ControlType.Button,
            "tab" => System.Windows.Automation.ControlType.Tab,
            "tabitem" => System.Windows.Automation.ControlType.TabItem,
            "hyperlink" => System.Windows.Automation.ControlType.Hyperlink,
            "menu" => System.Windows.Automation.ControlType.Menu,
            "menuitem" => System.Windows.Automation.ControlType.MenuItem,
            "text" => System.Windows.Automation.ControlType.Text,
            "combobox" => System.Windows.Automation.ControlType.ComboBox,
            "slider" => System.Windows.Automation.ControlType.Slider,
            "treeitem" => System.Windows.Automation.ControlType.TreeItem,
            _ => null
        };

    public string GetWindowsDescription()
    {
        var windows = GetOpenWindows();
        var description = new StringBuilder();

        foreach (var window in windows)
        {
            description.AppendLine($"ОКНО: {window.Title}");
            description.AppendLine($"PID: {window.ProcessId}");
            description.AppendLine($"HWND: 0x{window.WindowHandle:X}");
            description.AppendLine($"Состояние: {window.StateDescription}");
            description.AppendLine(
                $"Расположение: X={window.X:F0}, Y={window.Y:F0}, " +
                $"W={window.Width:F0}, H={window.Height:F0}");

            foreach (var element in window.Elements)
            {
                description.AppendLine(
                    $"[{element.ControlType}] {element.Name} | " +
                    $"ID: {element.AutomationId} | PID: {element.ProcessId} | " +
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