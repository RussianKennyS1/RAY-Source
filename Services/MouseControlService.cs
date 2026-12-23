using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace RAY.Services;

/// <summary>
/// Управление указателем мыши и базовыми действиями ввода Windows.
/// Координаты задаются в физических координатах виртуального рабочего стола.
/// </summary>
public sealed class MouseControlService
{
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventWheel = 0x0800;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern void mouse_event(uint flags, uint dx, uint dy, int data, UIntPtr extraInfo);

    public void MoveTo(int x, int y)
    {
        if (!SetCursorPos(x, y))
            throw new InvalidOperationException($"Не удалось переместить курсор в ({x}, {y}). Win32: {Marshal.GetLastWin32Error()}");
    }

    public async Task MoveToAsync(int x, int y, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        MoveTo(x, y);
        await Task.CompletedTask;
    }

    public void Click(MouseButton button = MouseButton.Left, int clickCount = 1)
    {
        if (clickCount is < 1 or > 3)
            throw new ArgumentOutOfRangeException(nameof(clickCount), "Допустимо от 1 до 3 нажатий.");

        (uint down, uint up) = button switch
        {
            MouseButton.Left => (MouseEventLeftDown, MouseEventLeftUp),
            MouseButton.Right => (MouseEventRightDown, MouseEventRightUp),
            MouseButton.Middle => (MouseEventMiddleDown, MouseEventMiddleUp),
            _ => throw new ArgumentOutOfRangeException(nameof(button))
        };

        for (int i = 0; i < clickCount; i++)
        {
            mouse_event(down, 0, 0, 0, UIntPtr.Zero);
            mouse_event(up, 0, 0, 0, UIntPtr.Zero);
            if (i + 1 < clickCount)
                Thread.Sleep(70);
        }
    }

    public void Scroll(int delta, bool horizontal = false)
    {
        // delta: положительное значение прокручивает вверх/влево.
        const uint mouseEventHWheel = 0x01000;
        mouse_event(horizontal ? mouseEventHWheel : MouseEventWheel, 0, 0, delta, UIntPtr.Zero);
    }

    public async Task DragAsync(
        int startX,
        int startY,
        int endX,
        int endY,
        int holdMilliseconds = 150,
        CancellationToken cancellationToken = default)
    {
        if (holdMilliseconds < 0 || holdMilliseconds > 5000)
            throw new ArgumentOutOfRangeException(nameof(holdMilliseconds));

        cancellationToken.ThrowIfCancellationRequested();
        MoveTo(startX, startY);
        mouse_event(MouseEventLeftDown, 0, 0, 0, UIntPtr.Zero);

        try
        {
            await Task.Delay(holdMilliseconds, cancellationToken);
            const int steps = 12;
            for (int i = 1; i <= steps; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int x = startX + (endX - startX) * i / steps;
                int y = startY + (endY - startY) * i / steps;
                MoveTo(x, y);
                await Task.Delay(12, cancellationToken);
            }
        }
        finally
        {
            mouse_event(MouseEventLeftUp, 0, 0, 0, UIntPtr.Zero);
        }
    }
}

public enum MouseButton
{
    Left,
    Right,
    Middle
}
