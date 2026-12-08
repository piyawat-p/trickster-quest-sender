using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using TricksterQuestSender.Core;

namespace QuestSenderWin;

/// <summary>Reads the game document in Chrome or Edge on a background thread using Windows UI Automation.</summary>
internal sealed class BrowserAccessibilityReader : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private IntPtr _lastForegroundBrowser;
    private IntPtr _window;
    private int _generation;
    private (BrowserDialog Page, long Received)? _latest;

    public BrowserAccessibilityReader()
    {
        var token = _stop.Token;
        _ = Task.Run(() => PollAsync(token));
    }

    public bool Begin(ScreenPoint? point = null)
    {
        var window = point is { } p
            ? BrowserWindow(Native.WindowFromPoint(new Native.POINT { X = (int)Math.Round(p.X), Y = (int)Math.Round(p.Y) }))
            : BrowserWindow(Native.GetForegroundWindow());
        lock (_gate)
        {
            if (window == IntPtr.Zero && point is null) window = _lastForegroundBrowser;
            if (window == IntPtr.Zero || !Native.IsWindow(window) || Native.IsIconic(window)) return false;
            _window = window;
            _latest = null;
            _generation++;
            return true;
        }
    }

    public void End()
    {
        lock (_gate)
        {
            _window = IntPtr.Zero;
            _latest = null;
            _generation++;
        }
    }

    public BrowserDialog? Current()
    {
        lock (_gate)
        {
            if (_latest is not { } latest || Environment.TickCount64 - latest.Received >= 1000
                || !Native.IsWindow(_window) || Native.IsIconic(_window))
                return null;
            return latest.Page with
            {
                Focused = Native.GetAncestor(Native.GetForegroundWindow(), Native.GA_ROOT) == _window,
            };
        }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        IntPtr previousForeground = IntPtr.Zero;
        int previousGeneration = -1;
        int[]? documentId = null;
        Guid session = Guid.Empty;
        while (!ct.IsCancellationRequested)
        {
            var foreground = Native.GetForegroundWindow();
            if (foreground != previousForeground)
            {
                previousForeground = foreground;
                var browser = BrowserWindow(foreground);
                if (browser != IntPtr.Zero)
                    lock (_gate) _lastForegroundBrowser = browser;
            }

            IntPtr window;
            int generation;
            lock (_gate) (window, generation) = (_window, _generation);
            if (generation != previousGeneration)
            {
                documentId = null;
                previousGeneration = generation;
            }

            if (window != IntPtr.Zero)
            {
                BrowserDialog? page = null;
                try
                {
                    if (Native.IsWindow(window) && !Native.IsIconic(window) && FindGameDocument(window, documentId) is { } document)
                    {
                        var id = document.GetRuntimeId();
                        if (documentId is null || !documentId.SequenceEqual(id))
                        {
                            documentId = id;
                            session = Guid.NewGuid();
                        }
                        page = ReadDialog(document, session);
                    }
                }
                catch (Exception ex) when (ex is ElementNotAvailableException or COMException or InvalidOperationException
                                             or System.ComponentModel.Win32Exception or ArgumentException)
                {
                    // A tab may disappear or reload in the middle of a UI Automation query.
                }

                lock (_gate)
                {
                    if (_generation == generation)
                        _latest = page is null ? null : (page, Environment.TickCount64);
                }
            }
            try { await Task.Delay(window == IntPtr.Zero ? 150 : 35, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static IntPtr BrowserWindow(IntPtr handle)
    {
        var root = Native.GetAncestor(handle, Native.GA_ROOT);
        if (root == IntPtr.Zero || Native.GetWindowThreadProcessId(root, out uint processId) == 0) return IntPtr.Zero;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName is "chrome" or "msedge" ? root : IntPtr.Zero;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return IntPtr.Zero;
        }
    }

    private static readonly Condition Visible = new PropertyCondition(AutomationElement.IsOffscreenProperty, false);
    private static Condition Type(ControlType type) => new PropertyCondition(AutomationElement.ControlTypeProperty, type);
    private static Condition Id(string id) => new PropertyCondition(AutomationElement.AutomationIdProperty, id);
    private static Condition Name(string name) => new PropertyCondition(AutomationElement.NameProperty, name);

    private static AutomationElement? FindGameDocument(IntPtr window, int[]? previousId)
    {
        var root = AutomationElement.FromHandle(window);
        var visibleDocuments = new AndCondition(Visible, Type(ControlType.Document));
        var webArea = root.FindFirst(TreeScope.Descendants, new AndCondition(visibleDocuments, Id("RootWebArea")));
        if (webArea is not null)
            return IsGameDocument(webArea, previousId) ? webArea : null;

        foreach (AutomationElement document in root.FindAll(TreeScope.Descendants, visibleDocuments))
        {
            if (IsGameDocument(document, previousId)) return document;
        }
        return null;
    }

    private static bool IsGameDocument(AutomationElement document, int[]? previousId) =>
        (previousId is not null && previousId.SequenceEqual(document.GetRuntimeId()))
        || document.FindFirst(TreeScope.Descendants, new AndCondition(Visible, new OrCondition(
            Name("Trickster game gateway"), Id("npc-dialogue"),
            new AndCondition(Id("world"), Type(ControlType.Image))))) is not null;

    private static BrowserDialog ReadDialog(AutomationElement document, Guid session)
    {
        var byId = document.FindFirst(TreeScope.Descendants, new AndCondition(Visible, Id("npc-dialogue")));
        if (byId is not null)
            return AccessibleQuestDialog.Read(session, focused: false, dialogOpen: true, ReadControls(byId));

        // Chromium may flatten the wrapper, but keeps role=dialog as UIA ControlType.Window.
        var windows = document.FindAll(TreeScope.Descendants, new AndCondition(Visible, Type(ControlType.Window)));
        AccessibleQuestDialog.Control[]? match = null;
        foreach (AutomationElement window in windows)
        {
            var controls = ReadControls(window);
            if (window.Current.Name.Trim() != "บทสนทนา"
                && !controls.Any(control => control.IsButton && AccessibleQuestDialog.IsOptionOne(control.Name)))
                continue;
            if (match is not null)
                return AccessibleQuestDialog.Read(session, focused: false, dialogOpen: true, []);
            match = controls;
        }
        return AccessibleQuestDialog.Read(session, focused: false, dialogOpen: match is not null, match ?? []);
    }

    private static AccessibleQuestDialog.Control[] ReadControls(AutomationElement dialog)
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsEnabledProperty);

        using (cache.Activate())
        {
            var controls = dialog.FindAll(TreeScope.Descendants, new AndCondition(Visible, new OrCondition(
                Type(ControlType.Button), Type(ControlType.Text), Type(ControlType.Header), Type(ControlType.Group))));
            var result = new AccessibleQuestDialog.Control[controls.Count];
            for (int i = 0; i < controls.Count; i++)
            {
                var properties = controls[i].Cached;
                result[i] = new(properties.Name, properties.ControlType == ControlType.Button, properties.IsEnabled, true);
            }
            return result;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
