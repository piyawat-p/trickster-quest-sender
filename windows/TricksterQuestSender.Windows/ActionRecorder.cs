using System.Runtime.InteropServices;
using TricksterQuestSender.Core;

namespace QuestSenderWin;

/// <summary>
/// Watches the user play one round: left clicks and dialog keys anywhere except this app's window.
/// Reads the visible dialog from the paired browser when the user presses 1.
/// Uses low-level hooks, which must be installed from the UI thread (it pumps the messages they need).
/// </summary>
internal sealed class ActionRecorder : IDisposable
{
    private readonly Func<BrowserDialog?> _readBrowser;
    private readonly Guid _session;
    private readonly IntPtr _ownWindow;
    private readonly double _scale;
    private readonly List<RecordedAction> _actions = new();
    private readonly HashSet<uint> _keysDown = new();
    private Native.LowLevelProc? _mouseProc, _keyProc; // fields keep the delegates alive while hooked
    private IntPtr _mouseHook, _keyHook;

    public event Action<int>? Changed;

    public int Count => _actions.Count;

    public ActionRecorder(Func<BrowserDialog?> readBrowser, Guid session, IntPtr ownWindow, double scale)
    {
        _readBrowser = readBrowser;
        _session = session;
        _ownWindow = ownWindow;
        _scale = scale;
    }

    public void Start()
    {
        _mouseProc = MouseProc;
        _keyProc = KeyProc;
        IntPtr module = Native.GetModuleHandle(null);
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
        _keyHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, module, 0);
    }

    public IReadOnlyList<RecordedAction> Finish()
    {
        Dispose();
        return _actions;
    }

    public void Dispose()
    {
        if (_mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
        if (_keyHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_keyHook); _keyHook = IntPtr.Zero; }
    }

    // ------------------------------------------------------------------ hooks (keep them fast)

    private IntPtr MouseProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam.ToInt32() == Native.WM_LBUTTONDOWN)
        {
            var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            bool injected = (info.flags & Native.LLMHF_INJECTED) != 0;
            if (!injected && !IsOwnWindow(Native.WindowFromPoint(info.pt)))
            {
                var p = new ScreenPoint(info.pt.X, info.pt.Y);
                // Ignore the second click of a double-click.
                bool duplicate = _actions.Count > 0 && _actions[^1] is { Kind: RecordedActionKind.Click } last
                                 && last.Point.DistanceTo(p) < 6 * _scale && (DateTime.UtcNow - _lastClickAt).TotalMilliseconds < 350;
                if (!duplicate) Record(RecordedActionKind.Click, p, "");
                _lastClickAt = DateTime.UtcNow;
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private DateTime _lastClickAt = DateTime.MinValue;

    private IntPtr KeyProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (msg is Native.WM_KEYUP or Native.WM_SYSKEYUP)
            {
                _keysDown.Remove(info.vkCode);
            }
            else if (msg is Native.WM_KEYDOWN or Native.WM_SYSKEYDOWN
                     && (info.flags & Native.LLKHF_INJECTED) == 0
                     && _keysDown.Add(info.vkCode) // not an auto-repeat
                     && !IsOwnWindow(Native.GetForegroundWindow())
                     && (info.vkCode is 0x31 or 0x61))
            {
                Record(RecordedActionKind.Key, default, "1");
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private bool IsOwnWindow(IntPtr hwnd) =>
        hwnd != IntPtr.Zero && Native.GetAncestor(hwnd, Native.GA_ROOT) == _ownWindow;

    // ------------------------------------------------------------------ per action

    private void Record(RecordedActionKind kind, ScreenPoint point, string key)
    {
        var page = _readBrowser();
        if (kind == RecordedActionKind.Click && (page is not { Active: true } || page.Session != _session)) return;

        IReadOnlyList<TextHit> hits = Array.Empty<TextHit>();
        if (kind == RecordedActionKind.Key && page is { Active: true, Focused: true, Open: true, Option.Length: > 0 }
            && page.Session == _session)
        {
            hits = page.Lines.Prepend(page.Option).Select(line => new TextHit(line, default)).ToArray();
        }
        _actions.Add(new RecordedAction(kind, point, key, hits, null));
        Changed?.Invoke(_actions.Count);
    }
}
