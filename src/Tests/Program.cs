using TaskManager.Core;

// Checks the grouping rules against process lists modeled on a real PC. Exit code 1 if any fail.
if (args is ["--wait"]) { Thread.Sleep(60_000); return 0; } // something harmless to end
int failed = 0, nextTime = 0;
const string MS = "Microsoft Corporation";
ProcessFacts P(int pid, int parent, string path, string description = "", string product = "", string company = "", int session = 1) =>
    new(pid, parent, ++nextTime, session, path.Split('\\')[^1], path, description, product, company);
ProcessFacts explorer = P(1, 0, @"C:\Windows\explorer.exe", "Windows Explorer", "Microsoft® Windows® Operating System", MS);

void Check(string what, List<ProcessFacts> list, int[] windows, params (int Pid, string Name, AppGroup Group)[] expected)
{
    var got = Grouping.Assign(list, windows.ToHashSet());
    foreach (var e in expected)
    {
        bool ok = got[e.Pid] == new AppIdentity(e.Name, e.Group);
        if (!ok) failed++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}: pid {e.Pid} is {got[e.Pid].Name} / {got[e.Pid].Group}{(ok ? "" : $", expected {e.Name} / {e.Group}")}");
    }
}

Check("Helper in a subfolder, window owned by the helper",
    [explorer, P(10, 1, @"C:\Program Files (x86)\Steam\steam.exe", "Steam", "Steam", "Valve Corporation"),
     P(11, 10, @"C:\Program Files (x86)\Steam\bin\cef\cef.win64\steamwebhelper.exe", "Steam Client WebHelper", "Steam Client WebHelper", "Valve Corporation"),
     P(12, 10, @"D:\SteamLibrary\steamapps\common\Balatro\Balatro.exe", "Balatro", "Balatro", "LocalThunk")],
    [11, 12], (10, "Steam", AppGroup.YourApps), (11, "Steam", AppGroup.YourApps), (12, "Balatro", AppGroup.YourApps));

{
    var chrome = P(910, 1, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome", "Google Chrome", "Google LLC");
    var updater = P(911, 1, @"C:\Program Files\Google\Chrome\updater.exe", "Google Updater", "Google Updater", "Google LLC");
    string? icon = Grouping.IconFile(new AppIdentity("Google Chrome", AppGroup.YourApps), [updater, chrome], [911]);
    string? none = Grouping.IconFile(new AppIdentity(Grouping.Services, AppGroup.Windows), [chrome], []);
    bool ok = icon == chrome.Path && none == null;
    if (!ok) failed++;
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} An app's icon comes from the program it is named after: {icon}");
}

Check("Same publisher folder, different apps",
    [explorer, P(20, 1, @"C:\Program Files\Google\Chrome\Application\chrome.exe", "Google Chrome", "Google Chrome", "Google LLC"),
     P(21, 1, @"C:\Program Files\Google\Drive File Stream\135.0.1.0\GoogleDriveFS.exe", "Google Drive", "Google Drive", "Google LLC."),
     P(22, 21, @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\159.0\msedgewebview2.exe", "Microsoft Edge WebView2", "Microsoft Edge WebView2", MS)],
    [20], (20, "Google Chrome", AppGroup.YourApps), (21, "Google Drive", AppGroup.Background), (22, "Google Drive", AppGroup.Background));

Check("Shared runtimes follow whatever started them",
    [explorer, P(30, 1, @"C:\Program Files\WindowsApps\Claude_20.3_x64__pzs8\app\claude.exe", "Claude", "Claude", "Anthropic"),
     P(31, 30, @"C:\Windows\System32\cmd.exe", "Windows Command Processor", "", MS),
     P(32, 31, @"C:\Python311\python.exe", "Python", "Python", "Python Software Foundation"),
     P(33, 1, @"C:\Program Files\Elgato\StreamDeck\StreamDeck.exe", "Stream Deck", "Stream Deck", "Corsair"),
     P(34, 33, @"C:\Users\x\AppData\Roaming\Elgato\StreamDeck\Plugins\a.sdPlugin\a.exe", "a", "a"),
     P(35, 33, @"C:\Users\x\AppData\Roaming\Elgato\StreamDeck\NodeJS\24.22.1\node.exe", "Node.js JavaScript Runtime", "Node.js", "Node.js")],
    [30], (31, "Claude", AppGroup.YourApps), (32, "Claude", AppGroup.YourApps),
    (34, "Stream Deck", AppGroup.Background), (35, "Stream Deck", AppGroup.Background));

Check("A program started by a script goes by its own name",
    [explorer, P(36, 9999, @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", "Windows PowerShell", "Microsoft® Windows® Operating System", MS),
     P(37, 36, @"C:\Tools\llama\llama-server.exe"),
     P(38, 1, @"C:\Program Files\WindowsApps\Claude_20.3_x64__pzs8\app\claude.exe", "Claude", "Claude", "Anthropic"),
     P(39, 38, @"C:\Windows\System32\cmd.exe", "Windows Command Processor", "", MS), P(390, 39, @"C:\Tools\rg\rg.exe")],
    [38], (37, "llama-server", AppGroup.Background), (390, "Claude", AppGroup.YourApps));

Check("An app started from another app keeps its own row",
    [explorer, P(40, 1, @"C:\Users\x\AppData\Local\Discord\app-1.0.9\Discord.exe", "Discord", "Discord", "Discord Inc."),
     P(41, 40, @"C:\Program Files\Mozilla Firefox\firefox.exe", "Firefox", "Firefox", "Mozilla Corporation")],
    [40, 41], (40, "Discord", AppGroup.YourApps), (41, "Firefox", AppGroup.YourApps));

Check("Code names, started separately",
    [explorer, P(50, 1, @"C:\Program Files\PowerToys\PowerToys.exe", "PowerToys.Runner", "PowerToys", MS),
     P(51, 2, @"C:\Program Files\PowerToys\WinUI3Apps\Ext.exe", "Ext.dll", "Other name", MS)],
    [], (50, "PowerToys", AppGroup.Background), (51, "PowerToys", AppGroup.Background));

Check("A service that starts first doesn't name the app",
    [P(55, 2, @"C:\Program Files\Acme\Tool\toolsvc.exe", "Tool Service", "Tool", "Acme", 0),
     P(56, 1, @"C:\Program Files\Acme\Tool\tool.exe", "Acme Tool", "Tool", "Acme")],
    [], (55, "Acme Tool", AppGroup.Background), (56, "Acme Tool", AppGroup.Background));

Check("Programs in the Temp folder are unrelated",
    [P(57, 1, @"C:\Users\x\AppData\Local\Temp\one\a.exe", "A"), P(58, 1, @"C:\Users\x\AppData\Local\Temp\one\b.exe", "B")],
    [], (57, "A", AppGroup.Background), (58, "B", AppGroup.Background));

Check("Windows",
    [explorer, new(4, 0, 0, 0, "System", null),
     P(60, 2, @"C:\Windows\System32\svchost.exe", "Host Process for Windows Services", "", MS, 0),
     P(61, 60, @"C:\Windows\System32\DriverStore\FileRepository\u1\atieclxx.exe", "AMD External Events Client Module", "AMD External Events", "AMD"),
     P(62, 1, @"C:\Windows\System32\Taskmgr.exe", "Task Manager", "", MS),
     P(63, 60, @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.1\MsMpEng.exe", "Antimalware Service Executable", "", MS, 0)],
    [1, 62], (1, Grouping.Desktop, AppGroup.Windows), (4, Grouping.Core, AppGroup.Windows), (60, Grouping.Services, AppGroup.Windows),
    (61, "AMD External Events Client Module", AppGroup.Background), (62, "Task Manager", AppGroup.Windows), (63, "Windows Security", AppGroup.Windows));

var reused = new List<ProcessFacts> { P(70, 71, @"C:\Tools\a.exe", "A"), P(71, 1, @"C:\Tools2\b.exe", "B") };
Check("A reused parent number is ignored", reused, [], (70, "A", AppGroup.Background), (71, "B", AppGroup.Background));

var moved = Grouping.Assign([P(80, 0, @"C:\Tools\a.exe", "A")], [], new Dictionary<string, AppGroup> { ["A"] = AppGroup.YourApps });
if (moved[80].Group != AppGroup.YourApps) { failed++; Console.WriteLine("FAIL correction"); } else Console.WriteLine("ok   A correction wins");

void That(string what, bool ok) { if (!ok) failed++; Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); }

// Spikes
{
    var start = new DateTime(2026, 1, 1);
    AppUsage App(string name, double cpu) => new(name, AppGroup.YourApps, 1, cpu, 0, 0, 0);
    Snapshot At(int second, double game, double busy) =>
        new(start.AddSeconds(second), game + busy, 1, 100, 0, null, 0, 0, 0, null, [App("Game", game), App("Busy", busy)]);
    var d = new SpikeDetector();
    var all = new List<(int Second, Spike Spike)>();
    void Feed(int from, int to, double game, double busy)
    {
        for (int t = from; t < to; t++) foreach (var x in d.Add(At(t, game, busy))) all.Add((t, x));
    }
    Feed(0, 30, 45, 2);
    Feed(30, 33, 45, 50);   // three seconds is too short
    Feed(33, 60, 45, 2);
    That("A short burst is not a spike", all.Count == 0);
    Feed(60, 70, 46, 45);
    That("A spike starts after five seconds", all.Count == 1 && all[0].Second == 65 && all[0].Spike.Start == start.AddSeconds(60));
    That("The app that rose most is named, not the biggest", all[0].Spike.App == "Busy");
    That("Its peak is recorded", all[0].Spike.Peak == 91 && d.Active.Count() == 1);
    Feed(70, 80, 45, 30);   // 75%: below the limit, but not clearly over
    That("Dipping just under the limit doesn't end it", d.Active.Count() == 1);
    Feed(80, 90, 45, 2);
    That("It ends when use drops", !d.Active.Any() && !all[^1].Spike.Active);
    d = new SpikeDetector();
    all.Clear();
    Feed(0, 30, 90, 2);
    That("High use from before the monitor started is not a new spike", all.Count == 0);
    Feed(30, 40, 20, 2);
    Feed(40, 50, 90, 2);
    That("After it has dropped once, the next one counts", all.Count(x => x.Spike.Active) == 1);
}

// Video is not part of the main GPU number
That("Video engines are told apart", new[] { "phys_0_eng_7_engtype_Video Codec Engine", "phys_0_eng_5_engtype_VideoDecode", "phys_0_eng_8_engtype_Video JPEG" }.All(GpuCounters.IsVideo)
    && !new[] { "phys_0_eng_0_engtype_3D", "phys_0_eng_2_engtype_Compute 0", "phys_0_eng_1_engtype_Copy" }.Any(GpuCounters.IsVideo));

// Games and other full-screen apps
{
    var start = new DateTime(2026, 1, 1);
    int second = 0;
    var d = new SpikeDetector();
    var all = new List<Spike>();
    void Run(int seconds, double game, double other, string? front = null, long memory = 10, bool open = true)
    {
        for (int i = 0; i < seconds; i++)
        {
            List<AppUsage> apps = [new("Other", AppGroup.Background, 1, other, 0, other, 0)];
            if (open) apps.Add(new("Game", AppGroup.YourApps, 1, game, memory, game, 0));
            double total = Math.Min(100, open ? game + other : other);
            all.AddRange(d.Add(new Snapshot(start.AddSeconds(second++), total, memory, 100, 0, null, total, 0, 0, null, apps) { FullScreen = front }));
        }
    }
    Run(20, 5, 1); Run(30, 97, 1, "Game");
    That("A full-screen game makes no CPU or GPU spike", all.Count == 0);
    Run(30, 97, 1);
    That("Nor after switching away from it", all.Count == 0);
    Run(20, 75, 20);
    That("The total being high doesn't blame a background app", all.Count == 0);
    Run(9, 70, 30, "Game"); Run(10, 97, 1, "Game");
    That("Nor does a background app that is busy for under ten seconds", all.Count == 0);
    Run(20, 70, 30);
    That("Nor one that takes 30% while the game isn't on the screen", all.Count == 0);
    Run(5, 97, 1); Run(14, 70, 30, "Game");
    That("One that takes 30% beside the game for longer counts, with what it competed with",
        all.Any(x => x.Metric == Metric.Gpu) && all.All(x => x is { App: "Other", Peak: 30, FullScreen: "Game", FullScreenUse: 70 }));
    Run(10, 97, 1, "Game");
    That("It ends while the game stays busy, and its end is kept", !d.Active.Any() && all[^1].End > all[^1].Start);
    all.Clear(); Run(20, 12, 85);
    That("Without the game on the screen the normal limit applies to the rest", all.Any(x => x is { App: "Other", FullScreen: null }) && all.All(x => x.Peak <= 85));
    Run(10, 97, 1);
    all.Clear(); Run(700, 97, 1);
    That("Ten minutes after leaving full screen, use that was high all along isn't new", all.Count == 0);
    Run(20, 5, 1); Run(10, 97, 1);
    That("But the next time it gets busy counts", all.Any(x => x.App == "Game" && x.Metric == Metric.Gpu));
    Run(20, 5, 1);
    all.Clear(); Run(10, 97, 1, "Game", 95);
    That("Full memory still counts, games included", all is [{ Metric: Metric.Memory, App: "Game" }, ..]);
    Run(20, 0, 1, open: false); Run(20, 5, 1); all.Clear(); Run(10, 97, 1);
    That("After it has closed it is an ordinary app again", all.Any(x => x.App == "Game" && x.Metric == Metric.Gpu));
}

// Two apps that fill the screen in turn: a game started by a launcher, and one that was switched away from
{
    var time = new DateTime(2026, 1, 1, 9, 0, 0);
    var opened = time.AddSeconds(30);
    var d = new SpikeDetector();
    var all = new List<Spike>();
    void Run(int seconds, double game, double launcher, string? front)
    {
        for (int i = 0; i < seconds; i++, time = time.AddSeconds(1))
        {
            AppUsage App(string name, double use, DateTime since) => new(name, AppGroup.YourApps, 1, use, 0, use, 0) { Pids = [new(1, since.ToFileTime())] };
            List<AppUsage> apps = [App("Launcher", launcher, opened.AddHours(-1))];
            if (time >= opened) apps.Add(App("Game", game, opened));
            double total = Math.Min(100, apps.Sum(a => a.Cpu));
            all.AddRange(d.Add(new Snapshot(time, total, 0, 100, 0, null, total, 0, 0, null, apps) { FullScreen = front }));
        }
    }
    Run(30, 0, 3, "Launcher"); Run(60, 27, 3, "Launcher");
    That("A game starting behind a quiet full-screen launcher is no spike", all.Count == 0);
    Run(50, 40, 30, "Launcher");
    That("Nor behind a busy one, in its first two minutes", all.Count == 0);
    Run(60, 97, 2, "Game"); Run(660, 97, 2, null);
    That("Nor when switched away from for more than ten minutes", all.Count == 0);
    Run(5, 5, 2, null); Run(60, 60, 35, "Launcher");
    That("Nor at 60% after that, behind another full-screen app: it has filled the screen itself", all.Count == 0);
}

// The last 24 hours, and the week behind each line
{
    var now = new DateTime(2026, 1, 8, 12, 0, 0); // a Thursday
    Spike S(double hoursAgo, double minutes = 20, string app = "A", Metric m = Metric.GpuMemory) =>
        new(now.AddHours(-hoursAgo), m, app, AppGroup.Background, 95, false) { End = minutes == 0 ? null : now.AddHours(-hoursAgo).AddMinutes(minutes) };
    var lines = SpikeLines.LastDay([S(1, 22), S(9, 5), S(20, 0), S(3, 5, "B"), S(3.5, 5, m: Metric.Cpu), S(40), S(2) with { Active = true, End = null }], now);
    That("Repeats of an app and reading stack into one line, latest first, without older or current ones",
        lines.Count == 3 && lines[0] is { Key: { App: "A", Metric: Metric.GpuMemory }, Spikes.Count: 3 } && lines[1].Key.App == "B");
    That($"It says how long and when: {SpikeLines.When(lines[0], now)}", SpikeLines.When(lines[0], now) == "Up to 22 min, last at 11:00 AM");
    That("Also yesterday, once, and without a length", SpikeLines.When(new(lines[0].Key, [S(20)]), now) == "20 min, yesterday at 4:00 PM" && SpikeLines.When(new(lines[0].Key, [S(1, 0)]), now) == "11:00 AM"
        && SpikeLines.When(new(lines[0].Key, [S(20, 0), S(21, 0)]), now) == "Last yesterday at 4:00 PM");
    That("Hours are short in the list", SpikeLines.When(new(lines[0].Key, [S(12, 641), S(14)]), now) == "Up to 10.7 hr, last at 12:00 AM");
    That("Fast downloads and the upload that goes with them are left out, other uploads aren't",
        SpikeLines.LastDay([S(1, 5, "", Metric.Download), S(1.01, 5, "", Metric.Upload), S(5, 5, "C", Metric.Upload)], now) is [{ Key.App: "C" }]);
    That("A spike that began before the last 24 hours but ended in them counts", SpikeLines.LastDay([S(30, 600)], now).Count == 1);
    That("Lengths are short to read", SpikeLines.Length(TimeSpan.FromSeconds(52)) == "52 sec" && SpikeLines.Length(TimeSpan.FromMinutes(641)) == "10 hr 41 min" && SpikeLines.Length(TimeSpan.FromMinutes(119.8)) == "2 hr");
    That("A spike past midnight is on both days", SpikeLines.OnDay(now.Date, now.Date.AddHours(-1), now.Date.AddHours(2)) == (0, 2) && SpikeLines.OnDay(now.Date.AddDays(-1), now.Date.AddHours(-1), now.Date.AddHours(2)) == (23, 24)
        && SpikeLines.OnDay(now.Date.AddDays(1), now.Date, now) == null);

    var key = lines[0].Key;
    List<Session> always = [new(now.AddDays(-20), now)];
    (string Main, string More) Say(IEnumerable<Spike> spikes, List<Session>? running = null) => SpikeLines.Summary(SpikeLines.Week(spikes, key, now), running ?? always, now);
    // 2:30 AM is 9.5 hours ago.
    var nightly = new[] { 0, 1, 2, 4, 5, 6 }.Select(d => S(9.5 + d * 24 + (d % 3 - 1) * 0.2, 21 + d % 3)).ToList();
    var said = Say([.. nightly, S(20), S(70)]);
    That($"A nightly spike is noticed: {said.Main} {said.More}", said == ("GPU memory was nearly full on 6 of the last 7 nights, around 2:30 AM.", "8 times in all, usually for 21 to 22 min."));
    said = Say(new[] { 0, 1, 2, 3 }.Select(d => S(12 + d * 24 + (d % 2 == 0 ? 0.1 : -0.1))));
    That($"Also when it falls on both sides of midnight: {said.Main}", said.Main.EndsWith("on 4 of the last 7 nights, around 12:00 AM."));
    said = Say(nightly.Take(3));
    That($"Three nights are not a pattern: {said.Main} {said.More}", said.Main == "GPU memory was nearly full 3 times in the last 7 days." && said.More.EndsWith("No regular time so far."));
    That("Nor is an app that spikes at all hours", Say(Enumerable.Range(0, 60).Select(i => S(i * 2.4))).More.EndsWith("No regular time so far."));
    said = Say(nightly.Take(3), [new(now.AddHours(-60), now)]);
    That($"With little history it says so: {said.Main} {said.More}", said.Main.EndsWith("3 times since Tuesday.") && said.More.EndsWith("A pattern can show after about a week."));
    said = Say(nightly.Where(x => x.Start > now.AddDays(-5)), [new(now.AddDays(-4.9), now)]);
    That($"Nights the monitor didn't run aren't counted: {said.Main}", said.Main.Contains("on 4 of the 5 nights recorded"));

    List<Session> runs = [];
    bool began = Session.Extend(runs, now), again = Session.Extend(runs, now.AddSeconds(2)), slept = Session.Extend(runs, now.AddHours(3));
    That("Sleep splits the time the monitor was running", began && !again && slept && runs.Count == 2 && runs[0].End == now.AddSeconds(2));
}

// Full memory is kept even when an app does it every day, only without a warning
{
    var start = new DateTime(2026, 1, 1);
    var d = new SpikeDetector { IsUsual = (_, _, _) => true };
    var all = new List<Spike>();
    for (int t = 0; t < 60; t++)
    {
        double use = t < 30 ? 5 : 95;
        all.AddRange(d.Add(new Snapshot(start.AddSeconds(t), use, (long)use, 100, 0, null, 0, 0, 0, null, [new("Model", AppGroup.Background, 1, use, (long)use, 0, 0) { Path = "model.exe" }])));
    }
    That("An app's usual CPU use is no spike, but memory it fills every day is kept", all.Count > 0 && all.All(x => x is { Metric: Metric.Memory, Usual: true, Path: "model.exe" }));
}

// What is normal for each app
{
    const double GB = 1024.0 * 1024 * 1024;
    var time = new DateTime(2026, 1, 1, 9, 0, 0);
    var random = new Random(2);
    Snapshot Reading(params AppUsage[] apps) => new(time, 0, 1, (long)(32 * GB), 0, "x", 0, 0, (long)(24 * GB), null, [.. apps]);
    AppUsage Use(string name, double memory, double cpu = 1, double gpu = 0, int processes = 3) => new(name, AppGroup.YourApps, processes, cpu, (long)(memory * GB), gpu, 0);
    void Minutes(Habits h, int count, Func<int, AppUsage[]> apps)
    {
        for (int i = 0; i < count * 3; i++) { h.Add(Reading(apps(i / 3))); time = time.AddSeconds(20.1); }
    }
    double Wobble(double v) => v * (0.9 + random.NextDouble() * 0.2);

    var h = new Habits();
    Minutes(h, 60, _ => [Use("Chrome", Wobble(2)), Use("Game", 5, 40, Wobble(85))]);
    Minutes(h, 10, _ => [Use("Chrome", 8), Use("Game", 5, 40, 85)]);
    That("Nothing is called unusual before an app is known", h.Notices.Count == 0 && h.Normal("Chrome", Metric.Memory) == null);

    h = new Habits();
    for (int day = 0; day < 4; day++) { Minutes(h, 60, _ => [Use("Chrome", Wobble(2)), Use("Game", 5, 40, Wobble(85))]); time = time.AddDays(1); }
    That("It learns an app's normal use", h.Normal("Chrome", Metric.Memory) is { } n && Math.Abs(n.Typical / GB - 2) < 0.3 && h.Notices.Count == 0);
    That("A game that is always busy isn't a spike", h.IsUsual("Game", Metric.Gpu, 88) && !h.IsUsual("Chrome", Metric.Cpu, 60));
    var copy = new Habits();
    copy.Load(h.TakeChanges());
    That("What it learned survives a restart", copy.Normal("Chrome", Metric.Memory) == h.Normal("Chrome", Metric.Memory) && h.TakeChanges().Count == 0);
    Minutes(copy, 2, _ => [Use("Chrome", 6)]);
    That("Two unusual minutes say nothing", copy.Notices.Count == 0);
    Minutes(copy, 3, _ => [Use("Chrome", 6)]);
    That("Three times the normal memory is flagged", copy.Notices is [{ App: "Chrome", Kind: NoticeKind.Unusual, Metric: Metric.Memory } x] && Math.Abs(x.Normal / GB - 2) < 0.3);
    Minutes(copy, 4, _ => [Use("Chrome", 2)]);
    That("It clears when use is back to normal", copy.Notices.Count == 0);
    Minutes(copy, 6, _ => [Use("Chrome", 2, 9)]);
    That("Far above normal but still small is left alone", copy.Notices.Count == 0);

    h = new Habits();
    Minutes(h, 100, m => [Use("Leaky", 0.5 + m * 0.005), Use("Steady", Wobble(1)), Use("Browser", 1 + m * 0.02, 1, 0, 5 + m / 5), Use("Sawtooth", 1 + m % 25 * 0.05)]);
    That("Only the app that keeps climbing is flagged as growing", h.Notices is [{ App: "Leaky", Kind: NoticeKind.Growing }]);
    Minutes(h, 5, _ => [Use("Leaky", 0.5), Use("Steady", 1)]);
    That("It clears when the memory is given back", h.Notices.Count == 0);
    h = new Habits();
    Minutes(h, 100, m => [Use("Leaky", 0.5 + m * 0.005)]);
    Minutes(h, 1, _ => [Use("Steady", 1)]);
    That("A closed app is no longer mentioned", h.Notices.Count == 0);
}

// Drives and network
{
    const double Mbps = 1e6 / 8, MBs = 1048576;
    var time = new DateTime(2026, 1, 1, 9, 0, 0);
    var watch = new ActivityWatch { AirplaneMode = () => false };
    var changed = new List<Spike>();
    Snapshot last = null!;
    NetworkUse Net(double down = 0, double up = 0, string? adapter = "Ethernet", bool limited = false, long got = 5000, long sent = 5000) =>
        new(adapter, down * Mbps, up * Mbps, limited, got, sent);
    void Run(int seconds, NetworkUse? net = null, double busy = 1, double rate = 0, double wait = 1, AppUsage[]? apps = null, bool measured = false)
    {
        for (int i = 0; i < seconds; i++)
        {
            time = time.AddSeconds(1);
            var s = new Snapshot(time, 0, 0, 1, 0, null, 0, 0, 0, null, [.. apps ?? []])
            {
                Drives = [new(3, "C", "SSD", busy, rate * MBs, wait, 0), new(5, "Z", "SSD", 1, 0, 0, 0)], Network = net ?? Net(), AppsMeasured = measured
            };
            (last, var now) = watch.Add(s);
            changed.AddRange(now);
        }
    }
    void Start(Func<string, Metric, double?>? normal = null) { watch = new() { AirplaneMode = () => false, NormalHigh = normal }; changed.Clear(); time = time.AddHours(1); }
    AppUsage Uses(string name, double files, double? down = null, double? c = null) => new(name, AppGroup.YourApps, 1, 0, 0, 0, 0)
        { Files = files * MBs, Down = down * Mbps, Up = down == null ? null : 0, OnDrives = c == null ? null : new() { ["C"] = c.Value * MBs } };
    NetworkState State() => last.Network!.State;

    Run(8, busy: 100); Run(5);
    That("A short burst on a drive says nothing", changed.Count == 0);
    Run(12, busy: 100, rate: 200, wait: 80, apps: [Uses("Steam", 190), Uses("Chrome", 5)]);
    That("A busy drive is named with its likely app", changed is [{ Drive: "Drive C", App: "Steam", Guess: true, Active: true }, ..] && last.Drives[0].Slow);
    Run(8, busy: 5);
    That("It ends when the drive is free again", changed[^1] is { Active: false, Peak: 100 });
    Start(); Run(30, busy: 100);
    That("A drive that was busy before the monitor started isn't a new spike", changed.Count == 0);
    Start(); Run(5); Run(12, busy: 100, rate: 100, apps: [Uses("Steam", 5, 0, 5), Uses("Backup", 900, 0, 95)], measured: true);
    That("With the helper the app is measured, not guessed", changed is [{ App: "Backup", Guess: false }, ..]);
    Start(); Run(5); Run(12, busy: 100, rate: 100, apps: [Uses("Steam", 30), Uses("Chrome", 30), Uses("Backup", 30)]);
    That("With no clear culprit no app is blamed", changed is [{ App: "" }, ..]);

    Start(); Run(300, Net(0, 0, got: 0, sent: 0));
    That("An idle PC with zero traffic raises nothing", changed.Count == 0 && State() == NetworkState.Working);
    Run(4, Net(adapter: null, got: 0, sent: 0));
    bool early = State() != NetworkState.Working;
    Run(3, Net(adapter: null, got: 0, sent: 0));
    That("A pulled cable is noticed after five seconds", !early && State() == NetworkState.Disconnected && (time - last.Network!.Since).TotalSeconds is > 4 and < 8);
    Run(1);
    That("It clears as soon as it is connected again", State() == NetworkState.Working);
    Start(); watch.AirplaneMode = () => true; Run(60, Net(adapter: null, got: 0, sent: 0));
    That("Airplane mode raises nothing", State() == NetworkState.Working);
    Start(); Run(25, Net(limited: true));
    early = State() != NetworkState.Working;
    Run(10, Net(limited: true));
    That("No internet is noticed, but not right after waking up", !early && State() == NetworkState.NoInternet);
    Run(20, Net(down: 3, limited: true));
    That("It isn't claimed while data still arrives", State() == NetworkState.Working);
    Start(); Run(35); Run(15, Net(got: 0, sent: 900));
    early = State() != NetworkState.Working;
    Run(8, Net(got: 0, sent: 900));
    That("Sending without any answer is noticed after twenty seconds", !early && State() == NetworkState.NoAnswer);

    Start(); Run(5); Run(12, Net(down: 100));
    That("Before normal use is known, 100 Mbps is fine", changed.Count == 0);
    Run(12, Net(down: 300));
    That("300 Mbps is a spike", changed is [{ Metric: Metric.Download, App: "" }, ..]);
    Start((app, m) => app == "Steam" ? 400 * Mbps : 5 * Mbps); Run(5); Run(12, Net(down: 300), apps: [Uses("Steam", 0, 300), Uses("Chrome", 0, 1)], measured: true);
    That("An app that often downloads that much is left alone", changed.Count == 0);
    Start((app, m) => 5 * Mbps); Run(5); Run(12, Net(down: 80), apps: [Uses("Discord", 0, 80), Uses("Chrome", 0, 1)], measured: true);
    That("Far more than an app's normal is flagged", changed is [{ Metric: Metric.Download, App: "Discord" }, ..]);
}

// The readings themselves, on this PC
{
    using var reader = new ActivityReader();
    Thread.Sleep(1000);
    var drives = reader.Drives();
    var net = reader.Network();
    That($"Drives are read: {string.Join("; ", drives.Select(d => $"{d.Name} {d.Kind} {d.Busy:0}% {d.Free >> 30} GB free"))}", drives.Count > 0 && drives.All(d => d.Kind != "" && d.Busy is >= 0 and <= 100));
    That($"The network is read: {net}", net is { Adapter: not null, Limited: false });
}

// Order on screen
{
    var start = new DateTime(2026, 1, 1);
    int t = 0;
    var r = new Ranking();
    var random = new Random(1);
    void Feed(int seconds, params (string Name, double Cpu)[] apps)
    {
        for (int i = 0; i < seconds; i++)
            r.Add(new(start.AddSeconds(t++), 0, 1, 100, 0, null, 0, 0, 0, null,
                apps.Select(a => new AppUsage(a.Name, AppGroup.YourApps, 1, a.Cpu, 0, 0, 0)).ToList()));
    }
    string Top() => string.Join(",", r.Top(Metric.Cpu));
    Feed(1, ("A", 5), ("B", 3), ("C", 0), ("D", 0), ("E", 0));
    That("Three apps are listed even when some are at 0%", Top() == "A,B,C");
    bool moved3 = false;
    for (int i = 0; i < 120; i++)
    {
        Feed(1, ("A", 4 + random.NextDouble() * 2), ("B", 2 + random.NextDouble() * 2), ("C", random.NextDouble()), ("D", random.NextDouble()), ("E", random.NextDouble()));
        moved3 |= Top() != "A,B,C";
    }
    That("Two minutes of small wobbles move nothing", !moved3);
    Feed(1, ("A", 5), ("B", 3), ("C", 0), ("D", 60), ("E", 0));
    That("One busy second moves nothing", Top() == "A,B,C");
    Feed(3, ("A", 5), ("B", 3), ("C", 0), ("D", 60), ("E", 0));
    That("A heavy app is on top within four seconds", Top().StartsWith("D"));
    Feed(60, ("A", 0), ("B", 0), ("C", 0), ("D", 0), ("E", 0));
    string calm = Top();
    Feed(60, ("A", 0), ("B", 0), ("C", 0), ("D", 0), ("E", 0));
    That("When everything goes quiet the list stays as it was", calm == Top() && r.Top(Metric.Cpu).Count == 3);
    Feed(2, ("A", 0), ("B", 0), ("C", 0), ("D", 0), ("E", 0), ("Brief", 2));
    That("A helper that lives two seconds is not shown", !r.IsSettled("Brief"));
    Feed(1, ("A", 0), ("B", 0));
    That("Closed apps leave at once", !Top().Contains('D') && r.Top(Metric.Cpu).Count == 2);
}

// Ending apps, on a harmless process of our own
{
    using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, "--wait") { CreateNoWindow = true })!;
    var real = new ProcessRef(p.Id, p.StartTime.ToFileTimeUtc());
    var reusedPid = real with { Created = real.Created - 1 };
    AppEnder.Force([reusedPid]);
    That("A reused process number is left alone", !p.WaitForExit(300) && !AppEnder.IsRunning(reusedPid));
    That("No window means nothing to ask", !AppEnder.AskToClose([real]));
    That("Force ends the right one", AppEnder.IsRunning(real) && AppEnder.Force([real]) == EndResult.Ended && p.WaitForExit(3000) && !AppEnder.IsRunning(real));
    using var ping = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ping", "-n 30 127.0.0.1") { CreateNoWindow = true })!;
    That("Programs that are part of Windows are never ended",
        AppEnder.Force([new(ping.Id, ping.StartTime.ToFileTimeUtc())]) == EndResult.Protected && !ping.HasExited);
    ping.Kill();
    using var reader = new ProcessReader();
    var system = reader.Read().First(x => x.Name == "csrss.exe");
    That("A process we may not open still counts as running", AppEnder.IsRunning(new(system.Pid, system.CreateTime)));
}

// Opened rows: an app's parts
{
    const string Chrome = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
    ProcessRef Id(int pid) => new(pid, 100 + pid);
    PartInfo Info(string command, string path = Chrome) => new(path, AppParts.RoleOf(command), Id(1));
    var known = new Dictionary<ProcessRef, PartInfo>
    {
        [Id(1)] = new(Chrome, AppParts.RoleOf("chrome.exe --flag"), Id(99)), [Id(2)] = Info("chrome.exe --type=renderer --x"), [Id(3)] = Info("chrome.exe --type=renderer --y"),
        [Id(4)] = Info("chrome.exe --type=renderer --extension-process"), [Id(5)] = Info("chrome.exe --type=gpu-process"), [Id(6)] = Info("chrome.exe --type=utility"),
        [Id(7)] = Info("chrome.exe --type=crashpad-handler"), [Id(8)] = Info("conhost.exe", @"C:\Windows\System32\conhost.exe")
    };
    AppUsage Of(long second, long third) => new("Google Chrome", AppGroup.YourApps, 8, 8, 36, 5, 100)
    {
        Path = Chrome, Pids = Enumerable.Range(1, 8).Select(Id).ToList(),
        Parts = Enumerable.Range(1, 8).Select(i => new PartUse(1, i == 2 ? second : i == 3 ? third : i, i == 5 ? 5 : 0, i == 5 ? 100 : 0, 0)).ToList()
    };
    var parts = AppParts.Of(Of(200, 100), known);
    string names = string.Join(", ", parts.Select(p => $"{p.Name} {p.Pids.Count}").Order());
    That("Chrome's parts are named by what they do: " + names, names == "Graphics 1, Heaviest page 1, Helpers 2, Other pages, extensions 2, The browser itself 1, conhost.exe 1");
    That("Parts add up to the app", parts.Sum(p => p.Pids.Count) == 8 && parts.Sum(p => p.Use.Cpu) == 8 && parts.Sum(p => p.Use.GpuMemory) == 100 && parts.Sum(p => p.Use.Memory) == 300 + 1 + 4 + 5 + 6 + 7 + 8);
    That("The heaviest page stays until another is clearly heavier", AppParts.Of(Of(200, 230), known, Id(2)).Any(p => p.Name == "Heaviest page" && p.Pids[0] == Id(2))
        && AppParts.Of(Of(200, 250), known, Id(2)).Any(p => p.Name == "Heaviest page" && p.Pids[0] == Id(3)));
    var unread = AppParts.Of(Of(1, 1) with { Path = null }, new Dictionary<ProcessRef, PartInfo>());
    That("Parts that can't be read are still counted", unread is [{ Name: "Parts without a file", Pids.Count: 8 }]);

    That("A verified maker is named", AboutApp.Describe("Google Chrome", Chrome, "Google Chrome", "Google LLC", "Google LLC") == "Web browser from Google.");
    That("A program only calling itself Chrome is not", AboutApp.Describe("Google Chrome", Chrome, "Google Chrome", "Google LLC", null) == "It says it is from Google, but that isn't verified.");
    That("A program that says nothing", AboutApp.Describe("llama-server", @"Z:\x\llama-server.exe", "", "", null) == "The program has no description or verified maker.");
    DateTime at = new(2026, 12, 31, 2, 27, 0), today = at.AddHours(3);
    That("What started it", AboutApp.Started("llama-server", "Windows PowerShell", true, at, today) == "Started by Windows PowerShell at 2:27 AM."
        && AboutApp.Started("llama-server", null, true, at, today.AddDays(1)) == "Started on Dec 31 at 2:27 AM by a program that has since closed."
        && AboutApp.Started("Discord", Grouping.Desktop, false, at, today) == "" && AboutApp.Started("Discord", null, false, at, today) == "");
    string address = AboutApp.SearchAddress(@"C:\Users\someone\My App & Co\tool+x.exe", "A & B");
    That("The web search has only the file name and maker: " + address, address == "https://www.google.com/search?q=tool%2Bx.exe%20A%20%26%20B");

    string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    That("Windows' own files are verified", Signature.Maker(windows + @"\System32\cmd.exe")?.StartsWith("Microsoft") == true && Signature.Maker(windows + @"\explorer.exe")?.StartsWith("Microsoft") == true);
    That("An unsigned file has no maker", Signature.Maker(Environment.ProcessPath!) == null);
    string changed = Path.Combine(Path.GetTempPath(), "btm-signature-test.exe"), signed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"dotnet\dotnet.exe");
    byte[] bytes = File.ReadAllBytes(signed);
    bytes[bytes.Length / 3] ^= 1;
    File.WriteAllBytes(changed, bytes);
    That("A signature inside a file counts, until the file is changed", Signature.Maker(signed) != null && Signature.Maker(changed) == null);
    File.Delete(changed);

    using var me = System.Diagnostics.Process.GetCurrentProcess();
    var self = new ProcessRef(me.Id, me.StartTime.ToFileTimeUtc());
    var read = AppParts.Read([self, self with { Created = 5 }]);
    That("A running process can be looked up", read[self].Path == Environment.ProcessPath && read[self].Parent != null && read[self with { Created = 5 }].Path == null);
    using var sampler = new Sampler();
    Thread.Sleep(300);
    var live = sampler.Read();
    That("Every process of every app has its own figures", live.Apps.All(a => a.Parts.Count == a.Pids.Count && a.Parts.Sum(p => p.Memory) == a.Memory && Math.Abs(Math.Min(100, a.Parts.Sum(p => p.Gpu)) - a.Gpu) < 0.5));
}

Console.WriteLine(failed == 0 ? "All passed" : failed + " failed");
return failed == 0 ? 0 : 1;
