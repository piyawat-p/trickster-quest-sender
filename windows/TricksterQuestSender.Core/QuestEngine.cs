namespace TricksterQuestSender.Core;

public sealed record RunResult(string Message, int Completed);

/// <summary>
/// Runs a preset: same behaviour as the macOS app. Talks to the OS only through
/// <see cref="IInputDriver"/> and <see cref="IScreenReader"/>, so it can be tested with fakes.
/// </summary>
public sealed class QuestEngine
{
    private const int BrowserPollMs = 25;
    private readonly IInputDriver _input;
    private readonly IScreenReader? _screen;
    private IScreenReader Screen => _screen ?? throw new InvalidOperationException("ขั้นตอนนี้ต้องอ่านภาพหน้าจอ");
    private readonly IClock _clock;
    private readonly Random _random;
    private readonly Func<BrowserDialog?>? _readBrowser;
    private readonly bool _useAccessibility;
    private string BrowserSource => _useAccessibility ? "Accessibility" : "HTML";
    private Guid? _browserSession;
    private string? _lastBrowserPage;
    private bool _lastDialogUsedBrowser;
    /// <summary>Where the dialog was last seen; reading just this area is much faster.</summary>
    private ScreenRect? _dialogRegion;
    /// <summary>The last dialog page pressed: where its "[1]" line was and how it looked.</summary>
    private ScreenRect? _lastOptionRect;
    private byte[]? _lastDialogLook;

    /// <summary>Starting snapshots ("ภาพตั้งต้น") for tabs that have no recording of their own.</summary>
    private readonly IReadOnlyList<BaselineSet> _baselines;
    private bool _baselineWarned;

    public QuestEngine(IInputDriver input, IScreenReader? screen, IClock? clock = null, Random? random = null,
                       IReadOnlyList<BaselineSet>? baselines = null, Func<BrowserDialog?>? readBrowser = null,
                       bool useAccessibility = false)
    {
        _baselines = baselines ?? Baselines.BuiltIn;
        _input = input;
        _screen = screen;
        _clock = clock ?? new SystemClock();
        _random = random ?? new Random();
        _readBrowser = readBrowser;
        _useAccessibility = useAccessibility;
    }

    public event Action<string>? StatusChanged;
    public event Action<int>? CompletedChanged;

    public int CompletedCount { get; private set; }
    public int CurrentLoop { get; private set; }

    private void Status(string s) => StatusChanged?.Invoke(s);

    private RunResult Stop(string message) => new(message, CompletedCount);

    public async Task<RunResult> RunAsync(QuestConfig config, ScreenPoint startMouse, CancellationToken ct)
    {
        var steps = config.Steps.Where(s => s.Enabled).ToList();
        _dialogRegion = null;
        _lastOptionRect = null;
        _lastDialogLook = null;
        _browserSession = _readBrowser?.Invoke() is { Active: true } browser ? browser.Session : null;
        _lastBrowserPage = null;
        _lastDialogUsedBrowser = false;
        CompletedCount = 0;
        CurrentLoop = 0;
        double scale = _screen?.PointScale ?? 1;
        bool htmlOnly = _screen is null;
        bool needsHtml = htmlOnly && steps.Any(StepKinds.UsesScreenReading);

        if (htmlOnly)
        {
            if (steps.Any(step => step.Kind is StepKind.ClickNPC or StepKind.ClickText))
                return Stop("เปลี่ยนขั้นหา NPC หรือคลิกข้อความเป็น “คลิกตำแหน่งที่จับไว้” แล้วจับจุดที่จะคลิก");
            if (steps.Any(step => step.Kind == StepKind.DialogUntilEnd && step.Key != "1"))
                return Stop($"โหมด {BrowserSource} ใช้ปุ่ม 1 ในขั้นกดจนจบบทสนทนา");
            if (!needsHtml) _browserSession = null;
        }

        try
        {
            Status(needsHtml ? $"กำลังค้นหาหน้าเกมผ่าน {BrowserSource}..." : "กำลังจะเริ่ม...");
            await _clock.Delay(config.StartDelayMs, ct);
            if (needsHtml)
            {
                _browserSession = await WaitForInitialBrowserAsync(ct);
                if (_browserSession is null)
                    return Stop(_useAccessibility
                        ? "อ่านหน้าเกมผ่าน Accessibility ไม่ได้ — เปิดหน้า Trickster ใน Chrome หรือ Edge แล้วกด F8"
                        : "ยังไม่เชื่อม HTML — เปิดแท็บเกมแล้วกดไอคอนส่วนขยายให้ขึ้น HTML จากนั้นกด F8");
            }

            ScreenPoint? lastClick = null, lastNpc = null;
            Guid? lastNpcStep = null;
            var anchor = startMouse; // which display to read
            int loop = 0, noDialogStreak = 0;
            bool afterDialog = false; // the previous step finished a dialog → a click now should close it

            while (config.Unlimited || loop < Math.Max(config.Loops, 1))
            {
                loop++;
                CurrentLoop = loop;
                string label = $"รอบ {loop}/{(config.Unlimited ? "∞" : config.Loops.ToString())}";
                bool restartRound = false;

                foreach (var step in steps)
                {
                    ct.ThrowIfCancellationRequested();
                    if (htmlOnly && _browserSession is not null) ReadBrowserDialog();

                    // If the mouse is no longer where we left it, the user took over: stop.
                    if (config.StopIfMouseMoved && lastClick is { } lc && _input.CursorPosition.DistanceTo(lc) > 30 * scale)
                        return Stop($"หยุดเพราะมีการขยับเมาส์ (รอบที่ {loop})");

                    Status($"{label}: {step.Name}");

                    switch (step.Kind)
                    {
                        case StepKind.ClickNPC:
                        {
                            var names = step.NpcNames;
                            // Once found, don't wait long: NPCs stand still.
                            int timeout = lastNpc is null ? step.TimeoutMs : Math.Min(step.TimeoutMs, 800);
                            var hit = _browserSession is not null && lastNpcStep == step.Id && noDialogStreak == 0
                                ? null : await WaitForNpcAsync(names, timeout, lastNpc, ct);
                            // If the label is hidden (e.g. behind the dialog), reuse the last spot.
                            ScreenPoint? labelCenter = hit?.Center ?? lastNpc;
                            if (labelCenter is not { } c)
                                return Stop($"หยุด: หา {string.Join(" / ", names)} ไม่เจอในรอบที่ {loop} (ส่งสำเร็จ {CompletedCount} รอบ)");
                            // Dialog didn't open last time → try a little lower / higher on the NPC.
                            double nudge = (noDialogStreak % 3) switch { 1 => 12, 2 => -12, _ => 0 };
                            var p = new ScreenPoint(c.X, c.Y + (step.NpcOffsetY + nudge) * scale);
                            await _input.ClickAsync(p, ct);
                            lastClick = p;
                            lastNpc = c;
                            lastNpcStep = step.Id;
                            anchor = p;
                            break;
                        }

                        case StepKind.DialogUntilEnd:
                        {
                            _lastDialogUsedBrowser = _browserSession is not null && step.Key == "1";
                            if (_lastDialogUsedBrowser) Status($"{label}: รอปุ่ม [1] จาก {BrowserSource}");
                            var r = _lastDialogUsedBrowser
                                ? await RunBrowserDialogAsync(step, label, ct)
                                : await RunDialogAsync(step, label, anchor, ct);
                            string done = $"ส่งสำเร็จ {CompletedCount} รอบ";
                            switch (r.Kind)
                            {
                                case DialogOutcomeKind.Finished:
                                    CompletedCount++;
                                    CompletedChanged?.Invoke(CompletedCount);
                                    noDialogStreak = 0;
                                    break;
                                case DialogOutcomeKind.NeverOpened:
                                    noDialogStreak++;
                                    if (noDialogStreak >= 3)
                                        return Stop($"หยุด: คลิก NPC แล้วบทสนทนาไม่ขึ้น 3 ครั้งติด ({done})");
                                    Status($"บทสนทนาไม่ขึ้น ลองคลิก NPC ใหม่ ({noDialogStreak}/3)");
                                    restartRound = true;
                                    break;
                                case DialogOutcomeKind.MissingRequired:
                                    return Stop(step.Floor > 0
                                        ? $"หยุด: บทสนทนาจบโดยไม่เจอ Chaos Integer.{step.Floor}Byte — ชั้นหอคอยตรงไหม? ({done})"
                                        : $"หยุด: บทสนทนาจบโดยไม่เจอ “{step.Text}” ({done})");
                                case DialogOutcomeKind.StopTextSeen:
                                    return Stop($"หยุด: เจอข้อความ “{step.StopText}” ({done})");
                                case DialogOutcomeKind.TooManyPresses:
                                    return Stop($"หยุด: กดเกิน {step.MaxPresses} ครั้งแล้วบทสนทนายังไม่จบ ({done})");
                                case DialogOutcomeKind.UnknownPage:
                                    return Stop($"หยุด: ข้อความเปลี่ยนเป็น “{r.Text}” ซึ่งไม่เคยเจอตอนบันทึก ({done})");
                                case DialogOutcomeKind.ClosedBeforeEnd:
                                    return Stop($"หยุด: บทสนทนาปิดก่อนถึงหน้าสุดท้าย ({done})");
                                case DialogOutcomeKind.BrowserStuck:
                                    return Stop($"หยุด: หน้า {BrowserSource} ยังไม่เปลี่ยนหรือปุ่ม [1] ยังไม่พร้อม ({done})");
                            }
                            break;
                        }

                        case StepKind.ClickStartMouse:
                            await _input.ClickAsync(startMouse, ct);
                            lastClick = startMouse;
                            anchor = startMouse;
                            break;

                        case StepKind.ClickPoint:
                            if (step.Point is { } pt)
                            {
                                await _input.ClickAsync(pt, ct);
                                lastClick = pt;
                                if (!afterDialog) anchor = pt;
                                // Closing the quest window: make sure it really closed, click again if not.
                                for (int attempt = 1; afterDialog; attempt++)
                                {
                                    if (_lastDialogUsedBrowser)
                                    {
                                        if (await WaitForBrowserPageAsync(page => !page.Open, 400, ct))
                                        {
                                            _lastBrowserPage = null;
                                            break;
                                        }
                                    }
                                    else
                                    {
                                        await _clock.Delay(400, ct);
                                        if (!await DialogStillOpenAsync(anchor, ct)) break;
                                    }
                                    if (attempt >= 3)
                                        return Stop($"หยุด: คลิกปิดเควส 3 ครั้งแล้วหน้าต่างยังไม่ปิด — ลอง “จับตำแหน่ง” จุดว่างใหม่ (ส่งสำเร็จ {CompletedCount} รอบ)");
                                    Status($"{label}: หน้าต่างเควสยังไม่ปิด คลิกอีกครั้ง ({attempt + 1}/3)");
                                    await _input.ClickAsync(pt, ct);
                                }
                            }
                            break;

                        case StepKind.Key:
                        {
                            string expect = step.Text.Trim();
                            if (expect.Length == 0)
                            {
                                await _input.PressKeyAsync(step.Key, ct);
                                break;
                            }
                            var result = htmlOnly
                                ? await PressWhenVisibleInBrowserAsync(expect, step, label, ct)
                                : await PressWhenVisibleAsync(expect, step, label, anchor, ct);
                            if (result == PressResult.NotFound)
                                return Stop($"หยุด: ไม่เจอหน้า “{expect}” ในรอบที่ {loop}");
                            if (result == PressResult.Stuck)
                                return Stop($"หยุด: กดแล้วหน้า “{expect}” ไม่เปลี่ยน (รอบที่ {loop})");
                            break;
                        }

                        case StepKind.WaitText:
                        case StepKind.ClickText:
                        {
                            if (htmlOnly)
                            {
                                if (!await WaitForBrowserPageAsync(page => BrowserContains(page, step.Text), step.TimeoutMs, ct))
                                    return Stop($"หยุด: ไม่เจอข้อความ “{step.Text}” ผ่าน {BrowserSource} (รอบที่ {loop})");
                                break;
                            }
                            var hit = await WaitForTextAsync(step.Text, step.TimeoutMs, anchor, ct);
                            if (hit is null)
                                return Stop($"หยุด: ไม่เจอข้อความ “{step.Text}” ในรอบที่ {loop} (ส่งสำเร็จ {CompletedCount} รอบ)");
                            if (step.Kind == StepKind.ClickText)
                            {
                                await _input.ClickAsync(hit.Center, ct);
                                lastClick = hit.Center;
                            }
                            break;
                        }
                    }

                    afterDialog = !restartRound && step.Kind == StepKind.DialogUntilEnd;
                    if (restartRound) break;
                    int jitter = config.JitterMs > 0 ? _random.Next(0, config.JitterMs + 1) : 0;
                    await _clock.Delay(step.DelayAfterMs + jitter, ct);
                }
            }

            return Stop(CompletedCount > 0 ? $"ครบ {loop} รอบแล้ว (ส่งสำเร็จ {CompletedCount})" : $"ครบ {loop} รอบแล้ว");
        }
        catch (OperationCanceledException)
        {
            return Stop("หยุดแล้ว");
        }
        catch (BrowserDisconnectedException)
        {
            return Stop($"หยุด: ขาดการเชื่อมต่อกับแท็บเกม (ส่งสำเร็จ {CompletedCount} รอบ)");
        }
    }

    // ---------------------------------------------------------------- dialog

    public enum DialogOutcomeKind
    {
        Finished, NeverOpened, MissingRequired, StopTextSeen, TooManyPresses, UnknownPage, ClosedBeforeEnd, BrowserStuck,
    }

    private readonly record struct DialogOutcome(DialogOutcomeKind Kind, string Text = "");

    private sealed class BrowserDisconnectedException : Exception { }

    private BrowserDialog ReadBrowserDialog() =>
        _readBrowser?.Invoke() is { Active: true } snapshot && snapshot.Session == _browserSession
            ? snapshot : throw new BrowserDisconnectedException();

    private async Task<Guid?> WaitForInitialBrowserAsync(CancellationToken ct)
    {
        var deadline = _clock.Now.AddMilliseconds(_useAccessibility ? 4000 : 1500);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_readBrowser?.Invoke() is { Active: true } snapshot
                && (_browserSession is null || _browserSession == snapshot.Session))
                return snapshot.Session;
            if (_clock.Now >= deadline) return null;
            await _clock.Delay(50, ct);
        }
    }

    private static bool BrowserContains(BrowserDialog page, string text) =>
        page.Open && TextMatching.FindFuzzy(text, page.Lines.Select(line => new TextHit(line, default))) is not null;

    private async Task<PressResult> PressWhenVisibleInBrowserAsync(string text, QuestStep step, string label, CancellationToken ct)
    {
        if (!await WaitForBrowserPageAsync(page => page.Focused && BrowserContains(page, text), step.TimeoutMs, ct))
            return PressResult.NotFound;
        var before = ReadBrowserDialog();
        if (!before.Focused || !BrowserContains(before, text)) return PressResult.NotFound;
        Status($"{label}: กด {step.Key} — {text} ({BrowserSource})");
        await _input.PressKeyAsync(step.Key, ct);
        return await WaitForBrowserPageAsync(
            page => !page.Open || page.Signature != before.Signature || !BrowserContains(page, text),
            step.RetryMs, ct) ? PressResult.Pressed : PressResult.Stuck;
    }

    private async Task<bool> WaitForBrowserPageAsync(Func<BrowserDialog, bool> matches, int timeoutMs, CancellationToken ct)
    {
        var deadline = _clock.Now.AddMilliseconds(timeoutMs);
        bool previousMatch = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool match = matches(ReadBrowserDialog());
            if (match && previousMatch) return true;
            previousMatch = match;
            var remaining = (int)Math.Ceiling((deadline - _clock.Now).TotalMilliseconds);
            if (remaining <= 0) return false;
            await _clock.Delay(Math.Min(BrowserPollMs, remaining), ct);
        }
    }

    private async Task<DialogOutcome> RunBrowserDialogAsync(QuestStep step, string label, CancellationToken ct)
    {
        var required = TextMatching.Alternatives(step.Text);
        var stops = TextMatching.Alternatives(step.StopText);
        var ends = TextMatching.Alternatives(step.EndText);
        var known = step.KnownPages;
        bool hasEnd = ends.Count > 0 || known.Count > 0 || step.Floor > 0;
        bool sawRequired = required.Count == 0;
        bool sawFloor = step.Floor <= 0;
        int presses = 0;
        string? candidate = null;
        string? baselineEnd = null;
        DateTime? closedSince = null;
        var deadline = _clock.Now.AddMilliseconds(step.TimeoutMs);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = ReadBrowserDialog();
            var hits = page.Lines.Select(text => new TextHit(text, default)).ToArray();
            if (required.Any(text => TextMatching.FindFuzzy(text, hits) is not null)) sawRequired = true;
            if (TextMatching.HasFloorItem(hits, step.Floor, bracketed: false)) sawFloor = true;
            if (stops.Any(text => TextMatching.FindFuzzy(text, hits) is not null))
                return new(DialogOutcomeKind.StopTextSeen);

            var success = sawRequired && sawFloor ? DialogOutcomeKind.Finished : DialogOutcomeKind.MissingRequired;
            if (!page.Open && presses > 0)
            {
                closedSince ??= _clock.Now;
                if ((_clock.Now - closedSince.Value).TotalMilliseconds >= 300)
                {
                    _lastBrowserPage = null;
                    return new(hasEnd ? DialogOutcomeKind.ClosedBeforeEnd : success);
                }
            }
            else
            {
                closedSince = null;
            }

            if (page.Focused && page.Open && page.Option.Length > 0 && page.Signature != _lastBrowserPage)
            {
                if (candidate == page.Signature)
                {
                    int index = known.ToList().FindIndex(text => TextMatching.SameLine(text, page.Option));
                    bool endByText = ends.Any(text => TextMatching.SameLine(text, page.Option));
                    string optionText = TextMatching.Normalize(page.Option);
                    if (presses == 0 && !hasEnd && page.Lines.FirstOrDefault() is { } npc)
                    {
                        var rookieNames = QuestStep.DefaultNpcNames.Split(", ");
                        var baseline = Baselines.BuiltIn.FirstOrDefault(set => set.Pages.Count > 1
                            && ((_useAccessibility && npc.Length == 0)
                                || string.Equals(set.Npc, npc, StringComparison.OrdinalIgnoreCase)
                                || (rookieNames.Contains(set.Npc, StringComparer.OrdinalIgnoreCase)
                                    && rookieNames.Contains(npc, StringComparer.OrdinalIgnoreCase)))
                            && TextMatching.Normalize(set.Pages[0].Text) == optionText);
                        if (baseline is not null) baselineEnd = TextMatching.Normalize(baseline.Pages[^1].Text);
                    }
                    if (known.Count > 0 && index < 0 && step.Floor <= 0 && !endByText)
                        return new(DialogOutcomeKind.UnknownPage, page.Option);
                    if (presses >= step.MaxPresses) return new(DialogOutcomeKind.TooManyPresses);
                    bool isEnd = endByText || (index >= 0 && index == known.Count - 1)
                        || baselineEnd == optionText
                        || TextMatching.HasFloorItem(hits, step.Floor, bracketed: true);
                    Status($"{label}: กด 1 — {page.Option} ({BrowserSource})");
                    await _input.PressKeyAsync("1", ct);
                    _lastBrowserPage = page.Signature;
                    presses++;
                    candidate = null;
                    if (isEnd)
                    {
                        // Some last pages stay visible until the saved close position is clicked.
                        await WaitForBrowserPageAsync(
                            next => !next.Open || (next.Option.Length > 0 && next.Signature != page.Signature),
                            Math.Clamp(step.RetryMs, 250, 450), ct);
                        return new(success);
                    }
                    deadline = _clock.Now.AddMilliseconds(Math.Max(step.RetryMs, 1000));
                    continue;
                }
                else candidate = page.Signature;
            }
            else candidate = null;

            if (closedSince is null && _clock.Now >= deadline)
                return new(presses == 0 && !page.Open ? DialogOutcomeKind.NeverOpened : DialogOutcomeKind.BrowserStuck);
            await _clock.Delay(BrowserPollMs, ct);
        }
    }

    /// <summary>
    /// Press the option key once per new dialog page until the round ends.
    /// <list type="bullet">
    /// <item>Which page: recorded page images first, OCR text as fallback; with recorded pages, a page
    /// matching none of them = wording changed → stop.</item>
    /// <item>Page changed: by page index, else by how the page looks (works even when OCR can't read
    /// Thai), else by text. A new page must be seen on 2 reads in a row before it's pressed.</item>
    /// <item>Same page for RetryMs → the press was lost → press again.</item>
    /// <item>Last page (any of): the last recorded page · an end text ("a | b") · "[Chaos Integer.{Floor}Byte]".
    /// It is pressed once and ends the round.</item>
    /// <item>Must appear during the dialog: the required text (any alternative) and, if Floor is set,
    /// "Chaos Integer.{Floor}Byte" — otherwise the round counts as failed and the run stops.</item>
    /// </list>
    /// </summary>
    private async Task<DialogOutcome> RunDialogAsync(QuestStep step, string label, ScreenPoint near, CancellationToken ct)
    {
        var requiredAlts = TextMatching.Alternatives(step.Text);
        var stopAlts = TextMatching.Alternatives(step.StopText);
        var endAlts = TextMatching.Alternatives(step.EndText);
        int floor = step.Floor;
        IReadOnlyList<string> known = step.KnownPages;
        // Images for this run: start as recorded; a page recognised only by text gets its current
        // look here (this run only; the tab's recording is never changed).
        var images = step.KnownPageHashes.ToArray();
        bool useRecordedImages = images.Any(h => h is not null);
        // No recording in this tab → pick a matching starting snapshot when the first page shows up.
        bool baselinePending = !useRecordedImages && known.Count == 0 && _baselines.Count > 0;
        bool fromBaseline = false;
        bool hasEndRule = endAlts.Count > 0 || known.Count > 0 || floor > 0;
        double scale = Screen.PointScale;

        bool sawRequired = requiredAlts.Count == 0;
        bool floorSeen = floor <= 0;
        int presses = 0, missing = 0, unknownReads = 0, repressesHere = 0;
        string? lastKey = null, candidateKey = null;
        byte[]? lastLook = null, candidateLook = null;
        DateTime lastPressAt = DateTime.MinValue;
        DateTime? missingSince = null;
        ScreenRect? lastOptionRect = null;
        DateTime openDeadline = _clock.Now.AddMilliseconds(step.TimeoutMs);

        Task WaitForNextRead(DateTime nextRead) =>
            _clock.Delay(Math.Clamp((int)Math.Ceiling((nextRead - _clock.Now).TotalMilliseconds), 0, 60), ct);

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var nextRead = _clock.Now.AddMilliseconds(60);
            ScreenFrame? frame = _dialogRegion is { } region ? await Screen.ReadRegionFrameAsync(region, ct) : null;
            bool readRegion = frame is not null;
            frame ??= await Screen.ReadScreenFrameAsync(near, ct);
            var option = TextMatching.FindDialogOption(step.Key, frame.Hits);

            // Not in the usual spot: check the whole screen before deciding the dialog is gone.
            if (option is null && readRegion && (missing >= 1 || presses == 0))
            {
                frame = await Screen.ReadScreenFrameAsync(near, ct);
                option = TextMatching.FindDialogOption(step.Key, frame.Hits);
            }
            var hits = frame.Hits;

            // OCR missed the "[1]" line, but the dialog may still be on screen. Check the picture where
            // the dialog was: if it still looks like the page we were on (or like a recorded page),
            // the dialog is open — carry on as if "[1]" had been read at its last position.
            bool readByLook = false;
            if (option is null && lastOptionRect is { } lastRect && frame.Image is { } img)
            {
                var lookHere = img.Fingerprint(ImageFingerprint.PageRect(lastRect, scale));
                if (lookHere is not null && LooksLikeDialog(lookHere, lastLook, images))
                {
                    option = new TextHit("", lastRect);
                    readByLook = true;
                }
            }

            if (!sawRequired && requiredAlts.Any(r => TextMatching.FindFuzzy(r, hits) is not null)) sawRequired = true;
            if (!floorSeen && TextMatching.HasFloorItem(hits, floor, bracketed: false)) floorSeen = true;
            if (stopAlts.Any(w => TextMatching.FindFuzzy(w, hits) is not null))
                return new(DialogOutcomeKind.StopTextSeen);
            var success = sawRequired && floorSeen ? DialogOutcomeKind.Finished : DialogOutcomeKind.MissingRequired;

            if (option is null)
            {
                candidateKey = null;
                candidateLook = null;
                unknownReads = 0;
                if (presses == 0)
                {
                    if (_clock.Now > openDeadline) return new(DialogOutcomeKind.NeverOpened);
                    Status($"{label}: รอบทสนทนาขึ้น...");
                }
                else
                {
                    // Only call it closed after it has been gone for a while (several reads, ≥ 1.5 s):
                    // Windows OCR often misses "[1]" for a read or two while a page redraws.
                    missing++;
                    missingSince ??= _clock.Now;
                    double goneMs = (_clock.Now - missingSince.Value).TotalMilliseconds;
                    if (missing >= 3 && goneMs >= Math.Max(1500, step.RetryMs))
                        return new(hasEndRule ? DialogOutcomeKind.ClosedBeforeEnd : success);
                    Status($"{label}: อ่าน [{step.Key}] ไม่เจอ รอดูอีกครั้ง...");
                }
                await WaitForNextRead(nextRead);
                continue;
            }

            missing = 0;
            missingSince = null;
            lastOptionRect = option.Rect;
            if (!readByLook) _dialogRegion = RegionAroundOption(option.Rect);
            byte[]? look = frame.Image?.Fingerprint(ImageFingerprint.PageRect(option.Rect, scale));

            if (baselinePending && look is not null && presses == 0)
            {
                baselinePending = false;
                if (Baselines.MatchFirstPage(_baselines, look) is { } set)
                {
                    images = set.Pages.Select(p => p.HashBytes).ToArray();
                    known = set.Pages.Select(p => p.Text).ToList();
                    useRecordedImages = true;
                    fromBaseline = true;
                    hasEndRule = true;
                }
                else if (!_baselineWarned)
                {
                    _baselineWarned = true;
                    Status($"{label}: หน้าตาไม่ตรงภาพตั้งต้น (ซูมเบราว์เซอร์ 100% หรือยัง?) — ใช้เช็กชั้น/ข้อความแทน");
                }
            }

            // ---- Which recorded page is this?
            int? pageIndex = null;
            string how = "";
            if (useRecordedImages && look is not null)
            {
                var scored = images
                    .Select((h, i) => (Index: i, Distance: h is null ? double.MaxValue : ImageFingerprint.Distance(look, h)))
                    .Where(x => x.Distance <= 1)
                    .OrderBy(x => x.Distance)
                    .ToList();
                if (scored.Count > 0 && scored[0].Distance <= ImageFingerprint.MatchThreshold
                    && (scored.Count < 2 || scored[1].Distance - scored[0].Distance >= ImageFingerprint.RequiredMargin))
                {
                    pageIndex = scored[0].Index;
                    how = $"ภาพตรง {Math.Round((1 - scored[0].Distance) * 100)}%";
                }
            }
            if (pageIndex is null && known.Count > 0 && !readByLook && !fromBaseline)
            {
                int byText = known.ToList().FindIndex(k => TextMatching.SameLine(k, option.Text));
                if (byText >= 0)
                {
                    pageIndex = byText;
                    how = "ข้อความ";
                }
            }
            // Not one of the recorded pages. Without a floor, that means the wording changed → stop.
            // With a floor set, the system check takes over ("recorded OR system check"): keep
            // pressing, judge page changes by look, and end on "[Chaos Integer.{Floor}Byte]".
            if (pageIndex is null && known.Count > 0 && floor <= 0 && !readByLook && !fromBaseline)
            {
                candidateKey = null;
                candidateLook = null;
                if (++unknownReads >= 2) return new(DialogOutcomeKind.UnknownPage, option.Text);
                await WaitForNextRead(nextRead);
                continue;
            }
            unknownReads = 0;
            if (pageIndex is null && known.Count > 0) how = fromBaseline ? "ไม่ตรงภาพตั้งต้น · ใช้เช็กชั้น" : "ไม่ตรงกับที่บันทึก · ใช้เช็กชั้น";
            else if (fromBaseline && pageIndex is not null) how += " · ภาพตั้งต้น";

            // ---- Is it a new page? (by index, else by look, else by text)
            string? key = null;
            bool isNewPage, sameAsCandidate;
            if (pageIndex is { } pi)
            {
                key = $"#{pi}";
                isNewPage = key != lastKey;
                sameAsCandidate = candidateKey == key;
            }
            else if (look is not null)
            {
                isNewPage = lastLook is null || ImageFingerprint.Distance(look, lastLook) > ImageFingerprint.PageChangeThreshold;
                sameAsCandidate = candidateLook is not null
                                  && ImageFingerprint.Distance(look, candidateLook) <= ImageFingerprint.PageChangeThreshold;
            }
            else
            {
                key = option.Text;
                isNewPage = readByLook ? false : lastKey is null || !TextMatching.SameLine(lastKey, option.Text);
                sameAsCandidate = candidateKey is not null && TextMatching.SameLine(candidateKey, option.Text);
            }

            // ---- New page: confirm on two reads in a row first (no acting on a half-drawn page).
            if (isNewPage && !sameAsCandidate)
            {
                candidateKey = key;
                candidateLook = look;
                await WaitForNextRead(nextRead);
                continue;
            }
            candidateKey = null;
            candidateLook = null;

            // Same page too long → the press was lost. Wait longer before each extra re-press of the same
            // page (RetryMs, 2×, 3×): a slow server must not turn one page into two presses.
            bool stuck = (_clock.Now - lastPressAt).TotalMilliseconds > step.RetryMs * (1 + Math.Min(repressesHere, 2));
            if (isNewPage || stuck)
            {
                if (presses >= step.MaxPresses) return new(DialogOutcomeKind.TooManyPresses);
                bool isEnd = (pageIndex is not null && known.Count > 0 && pageIndex == known.Count - 1)
                             || (!readByLook && endAlts.Any(e => TextMatching.SameLine(e, option.Text)))
                             || TextMatching.HasFloorItem(hits, floor, bracketed: true);
                string pageLabel = pageIndex is { } p
                    ? $"หน้า {p + 1}/{known.Count} ({how})"
                    : $"หน้าที่ {presses + 1}{(how.Length > 0 ? $" ({how})" : "")}";
                if (readByLook) pageLabel += " · อ่านจากภาพ";
                Status($"{label}: กด {step.Key} — {pageLabel}{(isNewPage ? "" : " (กดซ้ำ)")}{(isEnd ? " · หน้าสุดท้าย" : "")}");
                await _input.PressKeyAsync(step.Key, ct);
                if (isNewPage && useRecordedImages && look is not null && how == "ข้อความ" && pageIndex is { } byText)
                    images[byText] = look;
                presses++;
                repressesHere = isNewPage ? 0 : repressesHere + 1;
                _lastOptionRect = option.Rect;
                _lastDialogLook = look;
                lastKey = key;
                lastLook = look;
                lastPressAt = _clock.Now;

                if (isEnd)
                {
                    // Give the game a moment to take the press, but never press the last page twice.
                    await _clock.Delay(Math.Min(step.RetryMs, 1000), ct);
                    return new(success);
                }
            }
            await WaitForNextRead(nextRead);
        }
    }

    /// <summary>After the close click: is the quest window still there ("[1]" readable, or same picture)?</summary>
    private async Task<bool> DialogStillOpenAsync(ScreenPoint near, CancellationToken ct)
    {
        if (_lastOptionRect is not { } rect) return false;
        var frame = await Screen.ReadRegionFrameAsync(RegionAroundOption(rect), ct)
                    ?? await Screen.ReadScreenFrameAsync(near, ct);
        if (TextMatching.FindDialogOption("1", frame.Hits) is not null) return true;
        if (_lastDialogLook is null || frame.Image is null) return false;
        var look = frame.Image.Fingerprint(ImageFingerprint.PageRect(rect, Screen.PointScale));
        return look is not null && ImageFingerprint.Distance(look, _lastDialogLook) <= ImageFingerprint.PageChangeThreshold;
    }

    /// <summary>Does this picture still look like the dialog: the page we were on, or a recorded page?</summary>
    private static bool LooksLikeDialog(byte[] look, byte[]? lastLook, byte[]?[] recorded)
    {
        if (lastLook is not null && ImageFingerprint.Distance(look, lastLook) <= ImageFingerprint.PageChangeThreshold)
            return true;
        return recorded.Any(h => h is not null && ImageFingerprint.Distance(look, h) <= ImageFingerprint.MatchThreshold);
    }

    private ScreenRect RegionAroundOption(ScreenRect r)
    {
        double s = Screen.PointScale;
        return new ScreenRect(r.X - 80 * s, r.Y - 170 * s, 520 * s, 340 * s);
    }

    // ---------------------------------------------------------------- key with expected text

    private enum PressResult { Pressed, NotFound, Stuck }

    /// <summary>Wait for the line, press, wait for the line to go away; press again if it doesn't (max 3).</summary>
    private async Task<PressResult> PressWhenVisibleAsync(string text, QuestStep step, string label,
                                                          ScreenPoint near, CancellationToken ct)
    {
        var deadline = _clock.Now.AddMilliseconds(step.TimeoutMs);
        Status($"{label}: รอหน้า “{text}”");
        while (await LocateAsync(text, near, regionOnly: false, ct) is null)
        {
            if (_clock.Now > deadline) return PressResult.NotFound;
            await _clock.Delay(120, ct);
        }
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            Status($"{label}: กด {step.Key} — {text}{(attempt > 1 ? " (กดซ้ำ)" : "")}");
            await _input.PressKeyAsync(step.Key, ct);
            var changeDeadline = _clock.Now.AddMilliseconds(step.RetryMs);
            while (_clock.Now < changeDeadline)
            {
                await _clock.Delay(120, ct);
                if (await LocateAsync(text, near, regionOnly: true, ct) is null) return PressResult.Pressed;
            }
        }
        return PressResult.Stuck;
    }

    private async Task<TextHit?> LocateAsync(string text, ScreenPoint near, bool regionOnly, CancellationToken ct)
    {
        if (_dialogRegion is { } region)
        {
            var inRegion = TextMatching.FindFuzzy(text, await Screen.ReadRegionAsync(region, ct));
            if (inRegion is not null || regionOnly) return inRegion;
        }
        var hit = TextMatching.FindFuzzy(text, await Screen.ReadScreenAsync(near, ct));
        if (hit is not null) _dialogRegion = RegionAroundOption(hit.Rect);
        return hit;
    }

    // ---------------------------------------------------------------- waiting helpers

    private async Task<TextHit?> WaitForTextAsync(string text, int timeoutMs, ScreenPoint near, CancellationToken ct)
    {
        var deadline = _clock.Now.AddMilliseconds(timeoutMs);
        do
        {
            var hit = TextMatching.FindFuzzy(text, await Screen.ReadScreenAsync(near, ct));
            if (hit is not null) return hit;
            await _clock.Delay(250, ct);
        } while (_clock.Now < deadline);
        return null;
    }

    private async Task<TextHit?> WaitForNpcAsync(IReadOnlyList<string> names, int timeoutMs, ScreenPoint? prefer,
                                                 CancellationToken ct)
    {
        var deadline = _clock.Now.AddMilliseconds(timeoutMs);
        do
        {
            var screens = await Screen.ReadAllDisplaysAsync(ct);
            var hit = TextMatching.FindNpc(names, screens, prefer, 150 * Screen.PointScale);
            if (hit is not null) return hit;
            await _clock.Delay(250, ct);
        } while (_clock.Now < deadline);
        return null;
    }
}
