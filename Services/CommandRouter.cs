
using System.Text.RegularExpressions;

namespace RAY.Services;

public enum RayCommandType
{
    LaunchApplication,
    OpenFolder,
    OpenWebsite,
    SwitchToWindow,
    MinimizeWindow,
    MaximizeWindow,
    CloseWindow,
    ExitApplication
}

public sealed record RayCommand(
    RayCommandType Type,
    string Target);

public sealed class CommandRouter
{
    private static readonly Regex CommandPattern = new(
        @"(?<![\p{L}\p{N}_])" +
        @"(?<verb>полностью\s+закрой|заверши\s+работу|выйди\s+из|переключись\s+на|переключи\s+на|открой|запусти|покажи|сверни|разверни|закрой)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex ApplicationSeparator = new(
        @"\s+(?:и|затем)\s+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingConnector = new(
        @"(?:\s+(?:и|затем)|[,;])\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public bool TryParse(
        string text,
        out RayCommand command)
    {
        command = null!;

        if (!TryParseMany(text, out var commands))
            return false;

        if (commands.Count != 1)
            return false;

        command = commands[0];
        return true;
    }

    public bool TryParseMany(
        string text,
        out IReadOnlyList<RayCommand> commands)
    {
        var result = new List<RayCommand>();

        commands = result;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();

        var matches = CommandPattern.Matches(text);

        if (matches.Count == 0 || matches.Count > 5)
            return false;

        for (int i = 0; i < matches.Count; i++)
        {
            var match = matches[i];

            string verb = Regex.Replace(
                match.Groups["verb"].Value.ToLowerInvariant(),
                @"\s+",
                " ");

            int targetStart = match.Index + match.Length;

            int targetEnd = i + 1 < matches.Count
                ? matches[i + 1].Index
                : text.Length;

            if (targetEnd < targetStart)
                return false;

            string target = text[
                targetStart..targetEnd].Trim();

            target = TrailingConnector.Replace(
                target,
                "");

            target = CleanTarget(target);

            if (string.IsNullOrWhiteSpace(target))
                return false;

            RayCommandType type = GetCommandType(verb);

            if (type == RayCommandType.LaunchApplication)
            {
                if (TryGetSpecialTarget(
                    target,
                    out RayCommand specialCommand))
                {
                    result.Add(specialCommand);
                    continue;
                }

                string[] targets = ApplicationSeparator.Split(target);

                if (targets.Length > 1)
                {
                    foreach (string item in targets)
                    {
                        string application = CleanTarget(item);

                        if (string.IsNullOrWhiteSpace(application))
                            return false;

                        result.Add(new RayCommand(
                            RayCommandType.LaunchApplication,
                            application));
                    }
                }
                else
                {
                    result.Add(new RayCommand(
                        RayCommandType.LaunchApplication,
                        target));
                }
            }
            else
            {
                // Убираем слово "окно":
                // "Сверни окно Steam".
                target = Regex.Replace(
                    target,
                    @"^окно\s+",
                    "",
                    RegexOptions.IgnoreCase |
                    RegexOptions.CultureInvariant).Trim();

                if (string.IsNullOrWhiteSpace(target))
                    return false;

                result.Add(new RayCommand(type, target));
            }
        }

        if (result.Count == 0 || result.Count > 5)
            return false;

        commands = result;
        return true;
    }

    private static RayCommandType GetCommandType(string verb)
    {
        return verb switch
        {
            "открой" => RayCommandType.LaunchApplication,
            "запусти" => RayCommandType.LaunchApplication,

            "переключись на" => RayCommandType.SwitchToWindow,
            "переключи на" => RayCommandType.SwitchToWindow,
            "покажи" => RayCommandType.SwitchToWindow,

            "сверни" => RayCommandType.MinimizeWindow,
            "разверни" => RayCommandType.MaximizeWindow,

            "закрой" => RayCommandType.CloseWindow,

            "полностью закрой" => RayCommandType.ExitApplication,
            "заверши работу" => RayCommandType.ExitApplication,
            "выйди из" => RayCommandType.ExitApplication,

            _ => throw new InvalidOperationException(
                $"Неизвестная команда: {verb}")
        };
    }

    private static bool TryGetSpecialTarget(
        string target,
        out RayCommand command)
    {
        command = null!;

        if (target.StartsWith(
            "папку ",
            StringComparison.OrdinalIgnoreCase))
        {
            string folder = CleanTarget(
                target["папку ".Length..]);

            if (string.IsNullOrWhiteSpace(folder))
                return false;

            command = new RayCommand(
                RayCommandType.OpenFolder,
                folder);

            return true;
        }

        if (target.StartsWith(
            "сайт ",
            StringComparison.OrdinalIgnoreCase))
        {
            string website = CleanTarget(
                target["сайт ".Length..]);

            if (string.IsNullOrWhiteSpace(website))
                return false;

            command = new RayCommand(
                RayCommandType.OpenWebsite,
                website);

            return true;
        }

        return false;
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
