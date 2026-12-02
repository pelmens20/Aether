using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Aether.Services;

/// <summary>
/// Global hotkeys for the shell (FR polish).
/// Ctrl+Alt+T — next theme, Ctrl+Alt+Q — exit prompt handled by host.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkT = 0x54;
    private const uint VkQ = 0x51;
    private const uint VkF = 0x46;

    private const int IdTheme = 0xA001;
    private const int IdQuit = 0xA002;
    private const int IdSearch = 0xA003;

    private HwndSource? _source;
    private IntPtr _hwnd;

    public event Action? ThemeHotkey;
    public event Action? QuitHotkey;
    public event Action? SearchHotkey;

    public string Status { get; private set; } = "Горячие клавиши не зарегистрированы";

    public void Register(Window window)
    {
        try
        {
            _hwnd = new WindowInteropHelper(window).Handle;
            if (_hwnd == IntPtr.Zero)
            {
                window.SourceInitialized += (_, _) => Register(window);
                return;
            }

            _source = HwndSource.FromHwnd(_hwnd);
            _source?.AddHook(WndProc);

            UnregisterHotKey(_hwnd, IdTheme);
            UnregisterHotKey(_hwnd, IdQuit);
            UnregisterHotKey(_hwnd, IdSearch);

            var ok1 = RegisterHotKey(_hwnd, IdTheme, ModControl | ModAlt, VkT);
            var ok2 = RegisterHotKey(_hwnd, IdQuit, ModControl | ModAlt, VkQ);
            var ok3 = RegisterHotKey(_hwnd, IdSearch, ModControl | ModAlt, VkF);

            Status = (ok1 && ok2 && ok3)
                ? "Ctrl+Alt+T тема · Ctrl+Alt+F поиск · Ctrl+Alt+Q выход"
                : "Часть горячих клавиш занята";
            LogService.Info("Hotkeys: " + Status);
        }
        catch (Exception ex)
        {
            Status = "Ошибка горячих клавиш";
            LogService.Error("Hotkey register failed", ex);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            var id = wParam.ToInt32();
            if (id == IdTheme) { ThemeHotkey?.Invoke(); handled = true; }
            else if (id == IdQuit) { QuitHotkey?.Invoke(); handled = true; }
            else if (id == IdSearch) { SearchHotkey?.Invoke(); handled = true; }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        try
        {
            if (_hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(_hwnd, IdTheme);
                UnregisterHotKey(_hwnd, IdQuit);
                UnregisterHotKey(_hwnd, IdSearch);
            }
            _source?.RemoveHook(WndProc);
        }
        catch { /* ignore */ }
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
