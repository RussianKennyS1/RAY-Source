using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace RAY.Services;

/// <summary>
/// Глобальный ввод текста и клавиш через Win32 SendInput.
/// Вызывающий код обязан предварительно убедиться, что фокус находится в нужном окне/поле.
/// </summary>
public sealed class KeyboardControlService
{
    private const uint InputKeyboard = 1;
    private const uint KeyeventfKeyup = 0x0002;
    private const uint KeyeventfUnicode = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, INPUT[] inputs, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    private static readonly IReadOnlyDictionary<string, ushort> VirtualKeys =
        new Dictionary<string, ushort>(StringComparer.OrdinalIgnoreCase)
        {
            ["ENTER"] = 0x0D, ["RETURN"] = 0x0D,
            ["TAB"] = 0x09, ["ESC"] = 0x1B, ["ESCAPE"] = 0x1B,
            ["SPACE"] = 0x20, ["BACKSPACE"] = 0x08, ["DELETE"] = 0x2E,
            ["DEL"] = 0x2E, ["INSERT"] = 0x2D,
            ["HOME"] = 0x24, ["END"] = 0x23,
            ["PAGEUP"] = 0x21, ["PAGEDOWN"] = 0x22,
            ["UP"] = 0x26, ["DOWN"] = 0x28, ["LEFT"] = 0x25, ["RIGHT"] = 0x27,
            ["CTRL"] = 0x11, ["CONTROL"] = 0x11,
            ["SHIFT"] = 0x10, ["ALT"] = 0x12,
            ["WIN"] = 0x5B, ["WINDOWS"] = 0x5B,
            ["F1"] = 0x70, ["F2"] = 0x71, ["F3"] = 0x72, ["F4"] = 0x73,
            ["F5"] = 0x74, ["F6"] = 0x75, ["F7"] = 0x76, ["F8"] = 0x77,
            ["F9"] = 0x78, ["F10"] = 0x79, ["F11"] = 0x7A, ["F12"] = 0x7B
        };

    public void TypeText(string text)
    {
        if (text is null)
            throw new ArgumentNullException(nameof(text));
        if (text.Length == 0)
            return;

        var inputs = new List<INPUT>(text.Length * 2);
        foreach (char character in text)
        {
            inputs.Add(CreateUnicodeInput(character, keyUp: false));
            inputs.Add(CreateUnicodeInput(character, keyUp: true));
        }
        Send(inputs);
    }

    public async Task TypeTextAsync(string text, int delayBetweenCharactersMs = 0, CancellationToken cancellationToken = default)
    {
        if (delayBetweenCharactersMs < 0 || delayBetweenCharactersMs > 1000)
            throw new ArgumentOutOfRangeException(nameof(delayBetweenCharactersMs));

        if (delayBetweenCharactersMs == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TypeText(text);
            return;
        }

        foreach (char character in text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TypeText(character.ToString());
            await Task.Delay(delayBetweenCharactersMs, cancellationToken);
        }
    }

    /// <summary>Принимает комбинации вида CTRL+S, ALT+F4, ENTER, F5.</summary>
    public void PressKey(string keyCombination)
    {
        if (string.IsNullOrWhiteSpace(keyCombination))
            throw new ArgumentException("Не указана клавиша.", nameof(keyCombination));

        string[] parts = keyCombination.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            throw new ArgumentException("Некорректная комбинация клавиш.", nameof(keyCombination));

        ushort[] keys = parts.Select(ParseVirtualKey).ToArray();
        var inputs = new List<INPUT>(keys.Length * 2);

        foreach (ushort key in keys)
            inputs.Add(CreateVirtualKeyInput(key, keyUp: false));

        for (int i = keys.Length - 1; i >= 0; i--)
            inputs.Add(CreateVirtualKeyInput(keys[i], keyUp: true));

        Send(inputs);
    }

    public Task PressKeyAsync(string keyCombination, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PressKey(keyCombination);
        return Task.CompletedTask;
    }

    private static ushort ParseVirtualKey(string key)
    {
        key = key.Trim().ToUpperInvariant();
        if (key.Length == 1)
        {
            char c = key[0];
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9')
                return c;
        }

        if (VirtualKeys.TryGetValue(key, out ushort value))
            return value;

        throw new ArgumentException($"Неизвестная клавиша: {key}");
    }

    private static INPUT CreateUnicodeInput(char character, bool keyUp) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = 0,
                wScan = character,
                dwFlags = KeyeventfUnicode | (keyUp ? KeyeventfKeyup : 0),
                time = 0,
                dwExtraInfo = UIntPtr.Zero
            }
        }
    };

    private static INPUT CreateVirtualKeyInput(ushort key, bool keyUp) => new()
    {
        type = InputKeyboard,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = key,
                wScan = 0,
                dwFlags = keyUp ? KeyeventfKeyup : 0,
                time = 0,
                dwExtraInfo = UIntPtr.Zero
            }
        }
    };

    private static void Send(List<INPUT> inputs)
    {
        INPUT[] array = inputs.ToArray();
        uint sent = SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
        if (sent != array.Length)
            throw new InvalidOperationException($"Windows приняла только {sent} из {array.Length} событий клавиатуры. Win32: {Marshal.GetLastWin32Error()}");
    }
}
