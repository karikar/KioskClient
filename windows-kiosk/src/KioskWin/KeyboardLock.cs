using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace KioskWin;

/// <summary>
/// Alacsony szintű billentyűzet-horog: kiosk módban elnyeli a Windows-gombot,
/// az Alt+Tab, Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc és Alt+F4 kombinációkat.
/// A Ctrl+Alt+Del-t a Windows nem engedi elkapni; arra a Hozzárendelt hozzáférés
/// (Assigned Access) vagy csoportházirend való – lásd README.
/// </summary>
internal sealed class KeyboardLock : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int LLKHF_ALTDOWN = 0x20;

    private readonly LowLevelKeyboardProc _proc;
    private IntPtr _hook;

    public KeyboardLock()
    {
        _proc = HookCallback;
        using var module = Process.GetCurrentProcess().MainModule!;
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(module.ModuleName), 0);
        if (_hook == IntPtr.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "A billentyűzet-horog nem telepíthető");
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
            if (ShouldBlock((Keys)info.vkCode, (info.flags & LLKHF_ALTDOWN) != 0))
            {
                return 1;
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private static bool ShouldBlock(Keys key, bool alt)
    {
        var ctrl = (GetAsyncKeyState((int)Keys.ControlKey) & 0x8000) != 0;
        return key switch
        {
            Keys.LWin or Keys.RWin or Keys.Apps => true,
            Keys.Tab when alt => true,
            Keys.Escape when alt || ctrl => true,      // Alt+Esc, Ctrl+Esc, Ctrl+Shift+Esc
            Keys.F4 when alt => true,
            Keys.BrowserBack or Keys.BrowserForward or Keys.BrowserHome or Keys.BrowserSearch
                or Keys.LaunchMail or Keys.LaunchApplication1 or Keys.LaunchApplication2 => true,
            _ => false,
        };
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string lpModuleName);
}
