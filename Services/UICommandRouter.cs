
using System;
using System.Text.RegularExpressions;

namespace RAY.Services;

public enum UIActionType
{
    Find,
    Hover,
    Click,
    Toggle
}

public sealed record UIActionCommand(
    UIActionType Type,
    string Target);

public sealed class UICommandRouter
{
    private static readonly Regex FindAndClickPattern = new(
        @"^\s*найди\s+и\s+нажми\s+(.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HoverPattern = new(
        @"^\s*(?:наведи|перемести)\s+(?:курсор|мышь)\s+на\s+(.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TogglePattern = new(
        @"^\s*(?:переключи|измени\s+состояние)\s+(.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex CloseTabPattern = new(
        @"^\s*(?:закрой|закрыть|close)\s+(вкладк\w*\s+.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ClickPattern = new(
        @"^\s*(?:нажми|кликни|щелкни)\s+(?:на\s+)?(.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex FindPattern = new(
        @"^\s*(?:найди|отыщи|покажи\s+где\s+находится)\s+(.+?)\s*[.!?]*\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public bool TryParse(
        string text,
        out UIActionCommand command)
    {
        command = null!;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();

        // Сначала проверяем наиболее конкретные команды.
        if (TryMatch(FindAndClickPattern, text, out string target))
        {
            command = new UIActionCommand(
                UIActionType.Click,
                target);

            return true;
        }

        if (TryMatch(HoverPattern, text, out target))
        {
            command = new UIActionCommand(
                UIActionType.Hover,
                target);

            return true;
        }

        if (TryMatch(TogglePattern, text, out target))
        {
            command = new UIActionCommand(
                UIActionType.Toggle,
                target);

            return true;
        }

        if (TryMatch(CloseTabPattern, text, out target))
        {
            command = new UIActionCommand(
                UIActionType.Click,
                target);

            return true;
        }

        if (TryMatch(ClickPattern, text, out target))
        {
            command = new UIActionCommand(
                UIActionType.Click,
                target);

            return true;
        }

        if (TryMatch(FindPattern, text, out target))
        {
            command = new UIActionCommand(
                UIActionType.Find,
                target);

            return true;
        }

        return false;
    }

    private static bool TryMatch(
        Regex pattern,
        string text,
        out string target)
    {
        target = string.Empty;

        Match match = pattern.Match(text);

        if (!match.Success)
            return false;

        target = CleanTarget(match.Groups[1].Value);

        return !string.IsNullOrWhiteSpace(target);
    }

    private static string CleanTarget(string target)
    {
        target = target.Trim();

        target = target.Trim(
            '.', '!', '?', ',', ';',
            ' ', '\t', '\r', '\n',
            '"', '\'');

        return target.Trim();
    }
}
