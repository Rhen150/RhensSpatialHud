namespace SpatialHud;

/// <summary>The mod's log: My Games/Kitten Space Agency/logs/SpatialHud.log, one line per event.</summary>
internal static class Log
{
    private static readonly object Gate = new();
    public static readonly string UserDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", "Kitten Space Agency");
    public static readonly string FilePath = Path.Combine(UserDir, "logs", "SpatialHud.log");
    private static readonly HashSet<string> Once = new();

    public static void Info(string m) => Write("info", m);
    public static void Error(string m) => Write("ERROR", m);

    /// <summary>
    /// An error that would otherwise be written sixty times a second. The HUD draws every frame, so a section
    /// that throws is logged the first time under its key and stays quiet after that.
    /// </summary>
    public static void ErrorOnce(string key, Exception e)
    {
        lock (Gate) { if (!Once.Add(key)) return; }
        Write("ERROR", $"{key}: {e}");
    }

    private static void Write(string level, string m)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, $"{DateTime.Now:HH:mm:ss.fff} {level} {m}{Environment.NewLine}");
            }
        }
        catch
        {
            // A log that cannot write must not take the game down.
        }
    }
}

/// <summary>
/// The switches and the panel layout, in My Games/Kitten Space Agency/SpatialHud/settings.txt as
/// "name = value" lines. A missing file or line means the default. The file is read again whenever it
/// changes on disk, so an edit takes effect while the game runs; what the mod writes itself is not read back.
/// </summary>
internal static class Settings
{
    /// <summary>Draw the HUD at all. The settings button's list flips it in the game.</summary>
    public static bool Enabled { get; set; } = true;
    /// <summary>Switch off the stock gauges this HUD replaces while it is on. They come back when it goes off.</summary>
    public static bool HideStockGauges { get; private set; } = true;
    /// <summary>Show every name all the time, as if the pointer were over every area at once.</summary>
    public static bool NamesShown { get; set; }
    /// <summary>The white outline round every bar (Chrome.Outline): on, or off for the plain black bar.</summary>
    public static bool BarOutline { get; set; } = true;
    /// <summary>Multiplies the size of text and symbols. 1 is sized for a 1080-line screen and scales with height.</summary>
    public static float Scale { get; private set; } = 1f;
    /// <summary>
    /// The second layout. False: the navball is a sphere round the craft and the four groups sit in the screen's
    /// corners. True: the navball and the four groups are five panels the player drags to where they want them.
    /// The settings button's list flips it in the game, and so does pulling the navball's move button.
    /// </summary>
    public static bool Panels { get; set; }
    /// <summary>
    /// How big the sphere round the craft is. False: it is held near a third of the screen's height, so the
    /// instruments on its rim are always the same size. True: it is the vehicle's own size, a little outside
    /// its hull, and so grows and shrinks on screen as the camera moves in and out. The settings
    /// button's list flips it in the game.
    /// </summary>
    public static bool VehicleScale { get; set; }
    /// <summary>The player's own scale for the sphere round the craft, on top of the size the layout gives it. The blue button changes it.</summary>
    public static float CraftScale { get => _craftScale; set => _craftScale = Math.Clamp(value, 0.5f, 2f); }
    private static float _craftScale = 1f;
    /// <summary>
    /// What the sphere is for. False, rocket: the orbit's markers. True, airplane: a pitch ladder, bank, the
    /// flight path, speed and height. The two buttons left of the settings button switch it.
    /// </summary>
    public static bool Plane { get; set; }
    /// <summary>The navball panel's radius in pixels on a 1080-line screen.</summary>
    public static float NavRadius { get; set; } = 160f;
    /// <summary>How dark the disc behind the navball is when it is off the craft: 0 is clear, 1 is solid.</summary>
    public static float NavBacking { get; set; } = 0.55f;
    /// <summary>
    /// How dark the black backing behind the top-centre strip and behind the crew portraits is, 0 (clear) to 1
    /// (solid). Subtle by default (the owner, 2026-11-30: "a subtle black background ... a transparency slider
    /// like the navball UI, same with the kitten UI and the top center UI"). Each has a fade grip like the navball's.
    /// </summary>
    public static float TopBacking { get; set; } = DefaultBacking;
    public static float CrewBacking { get; set; } = DefaultBacking;
    public const float DefaultBacking = 0.35f;
    /// <summary>
    /// How dark the black behind each of the other groups is (top left, top right, bottom right, the orbit panel, the
    /// flight panel), by the group's key, 0 to 1. Absent: <see cref="DefaultPlate"/>. Every group has the black behind
    /// all of its text since 2026-12-04 (Rhen: "a lot of them need black backgrounds fully covering the text"), and a
    /// fade grip beside its move button. The navball's, the top strip's and the bottom-left group's (the crew's) keep
    /// their older names in the file.
    /// </summary>
    private static readonly Dictionary<string, float> Backings = new();
    public const float DefaultPlate = 0.5f;
    public static float BackingOf(string key) => key switch
    {
        "nav" => NavBacking, "top" => TopBacking, "bl" => CrewBacking,
        _ => Backings.TryGetValue(key, out float b) ? b : DefaultPlate,
    };
    public static void SetBacking(string key, float v)
    {
        v = Math.Clamp(v, 0f, 1f);
        switch (key)
        {
            case "nav": NavBacking = v; break;
            case "top": TopBacking = v; break;
            case "bl": CrewBacking = v; break;
            default: Backings[key] = v; break;
        }
    }

    /// <summary>The eight panels: the navball, the top-left (time), top-right (events), bottom-left (crew) and bottom-right (stages) groups, the orbit panel, the flight panel and the top strip.</summary>
    public static readonly string[] PanelKeys = { "nav", "tl", "tr", "bl", "br", "orb", "fly", "top" };
    /// <summary>Where each panel was dragged to, as fractions of the game view's width and height. Absent: its default place. The four groups keep theirs in both styles; the navball's counts only off the craft.</summary>
    private static readonly Dictionary<string, System.Numerics.Vector2> Places = new();

    public static System.Numerics.Vector2? Place(string key) => Places.TryGetValue(key, out var v) ? v : null;
    public static void SetPlace(string key, System.Numerics.Vector2 v) => Places[key] = System.Numerics.Vector2.Clamp(v, System.Numerics.Vector2.Zero, System.Numerics.Vector2.One);
    public static void ResetPanels() { Places.Clear(); Sizes.Clear(); Backings.Clear(); States.Clear(); MenuBar = true; NavRadius = 160f; NavBacking = 0.55f; TopBacking = CrewBacking = DefaultBacking; CraftScale = 1f; }

    /// <summary>
    /// Whether each panel is open (0), minimized to its icon (1) or closed (2), by the panel's key. Absent: open.
    /// The two buttons at the right of a panel's bar set it, and the panel menu at the top right of the view puts a
    /// panel back (Rhen, 2026-12-06: "each one should get its own icon to collapse and have a menu on the top right
    /// to open and close them").
    /// </summary>
    private static readonly Dictionary<string, int> States = new();
    public static int StateOf(string key) => States.TryGetValue(key, out int s) ? s : 0;
    public static void SetState(string key, int state) { if (state <= 0) States.Remove(key); else States[key] = Math.Min(state, 2); }
    /// <summary>The stages panel shows its details (true) or only the strip of symbols (false). The triangle after its title flips it.</summary>
    public static bool StagesOpen { get; set; }
    /// <summary>The crew panel shows the kitten's details (true) or only the portraits and the two meters (false). The triangle after its title flips it (Rhen, 2026-12-06: "the crew UI needs a dropdown").</summary>
    public static bool CrewOpen { get; set; }
    /// <summary>The panel bar at the top right shows every panel's icon (true) or is folded to its one mark (false). A click on the mark flips it.</summary>
    public static bool MenuBar { get; set; } = true;

    /// <summary>How big each of the four groups is drawn, in either style, as a multiple of the common size. Absent: 1.</summary>
    private static readonly Dictionary<string, float> Sizes = new();
    public static float PanelScale(string key) => Sizes.TryGetValue(key, out float s) ? s : 1f;
    public static void SetPanelScale(string key, float s) => Sizes[key] = Math.Clamp(s, 0.6f, 2.2f);

    private static readonly string FilePath = Path.Combine(Log.UserDir, "SpatialHud", "settings.txt");
    private static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
    private static double _sinceRead = 99.0;
    private static DateTime _stamp;

    public static void Refresh(double dt)
    {
        _sinceRead += Math.Clamp(dt, 0.0, 1.0);
        if (_sinceRead < 2.0) return;
        _sinceRead = 0.0;
        try
        {
            if (!File.Exists(FilePath)) { Save(); return; }
            DateTime stamp = File.GetLastWriteTimeUtc(FilePath);
            if (stamp == _stamp) return;          // nothing new on disk: what is in memory stands (a drag in progress, say)
            _stamp = stamp;
            foreach (string line in File.ReadAllLines(FilePath))
            {
                string[] kv = line.Split('=', 2);
                if (kv.Length != 2) continue;
                string key = kv[0].Trim(), val = kv[1].Trim();
                switch (key)
                {
                    case "enabled": if (bool.TryParse(val, out bool e)) Enabled = e; break;
                    case "hide_stock_gauges": if (bool.TryParse(val, out bool h)) HideStockGauges = h; break;
                    case "names_shown": if (bool.TryParse(val, out bool n)) NamesShown = n; break;
                    case "bar_outline": if (bool.TryParse(val, out bool bo)) BarOutline = bo; break;
                    case "scale": if (float.TryParse(val, Inv, out float s)) Scale = Math.Clamp(s, 0.5f, 3f); break;
                    case "layout": Panels = val.Equals("panels", StringComparison.OrdinalIgnoreCase); break;
                    case "sphere": VehicleScale = val.Equals("vehicle", StringComparison.OrdinalIgnoreCase); break;
                    case "mode": Plane = val.Equals("airplane", StringComparison.OrdinalIgnoreCase); break;
                    case "craft_scale": if (float.TryParse(val, Inv, out float cs)) CraftScale = cs; break;
                    case "nav_radius": if (float.TryParse(val, Inv, out float r)) NavRadius = Math.Clamp(r, 60f, 360f); break;
                    case "nav_backing": if (float.TryParse(val, Inv, out float nb)) NavBacking = Math.Clamp(nb, 0f, 1f); break;
                    case "top_backing": if (float.TryParse(val, Inv, out float tb)) TopBacking = Math.Clamp(tb, 0f, 1f); break;
                    case "crew_backing": if (float.TryParse(val, Inv, out float cb)) CrewBacking = Math.Clamp(cb, 0f, 1f); break;
                    case "stages_details": if (bool.TryParse(val, out bool sd)) StagesOpen = sd; break;
                    case "crew_details": if (bool.TryParse(val, out bool cd)) CrewOpen = cd; break;
                    case "panel_bar": MenuBar = !val.Equals("folded", StringComparison.OrdinalIgnoreCase); break;
                    default:
                        if (key.StartsWith("place_", StringComparison.Ordinal))
                        {
                            string[] xy = val.Split(',');
                            if (xy.Length == 2 && float.TryParse(xy[0], Inv, out float x) && float.TryParse(xy[1], Inv, out float y))
                                SetPlace(key[6..], new System.Numerics.Vector2(x, y));
                        }
                        else if (key.StartsWith("size_", StringComparison.Ordinal) && float.TryParse(val, Inv, out float sz)) SetPanelScale(key[5..], sz);
                        else if (key.StartsWith("backing_", StringComparison.Ordinal) && float.TryParse(val, Inv, out float bk)) SetBacking(key[8..], bk);
                        else if (key.StartsWith("panel_", StringComparison.Ordinal)) SetState(key[6..], val.Equals("closed", StringComparison.OrdinalIgnoreCase) ? 2 : val.Equals("minimized", StringComparison.OrdinalIgnoreCase) ? 1 : 0);
                        break;
                }
            }
        }
        catch (Exception e)
        {
            Log.Error($"settings: {e.Message}");
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var lines = new List<string>
            {
                "# SpatialHud. Read again whenever this file changes, while the game runs.",
                "# enabled: draw the HUD. The settings button (magenta) flips this in the game.",
                $"enabled = {(Enabled ? "true" : "false")}",
                "# hide_stock_gauges: switch off the stock gauges the HUD replaces while it is on.",
                $"hide_stock_gauges = {(HideStockGauges ? "true" : "false")}",
                "# names_shown: show every name all the time, not only under the pointer.",
                $"names_shown = {(NamesShown ? "true" : "false")}",
                $"bar_outline = {(BarOutline ? "true" : "false")}",
                "# scale: size of text and symbols. 1 fits a 1080-line screen and grows with the screen's height.",
                $"scale = {Scale.ToString(Inv)}",
                "# layout: craft (the navball is a sphere round the craft) or panels (the navball is a panel you drag about).",
                $"layout = {(Panels ? "panels" : "craft")}",
                "# sphere: screen (held near a third of the screen's height) or vehicle (the vehicle's own size, so it",
                "# grows and shrinks with the camera's distance).",
                $"sphere = {(VehicleScale ? "vehicle" : "screen")}",
                "# mode: rocket (the orbit's markers on the sphere) or airplane (pitch ladder, bank, flight path, speed and height).",
                $"mode = {(Plane ? "airplane" : "rocket")}",
                "# craft_scale: the sphere round the craft, as a multiple of its usual size, 0.5 to 2. The blue button changes it.",
                $"craft_scale = {CraftScale.ToString("F2", Inv)}",
                "# nav_radius: the navball panel's radius, in pixels on a 1080-line screen.",
                $"nav_radius = {NavRadius.ToString("F0", Inv)}",
                "# nav_backing: how dark the disc behind the navball panel is, 0 (clear) to 1 (solid).",
                $"nav_backing = {NavBacking.ToString("F2", Inv)}",
                "# top_backing, crew_backing: how dark the black behind the top-centre strip and the crew portraits is, 0 (clear) to 1 (solid).",
                $"top_backing = {TopBacking.ToString("F2", Inv)}",
                $"crew_backing = {CrewBacking.ToString("F2", Inv)}",
                "# place_*: where each panel was dragged to, as fractions of the view's width and height. Delete a line to put that panel back.",
            };
            foreach (string key in PanelKeys)
                if (Places.TryGetValue(key, out var v)) lines.Add($"place_{key} = {v.X.ToString("F4", Inv)},{v.Y.ToString("F4", Inv)}");
            // the panel bar's top right corner, once it has been pulled away from the view's own
            if (Places.TryGetValue("menu", out var mv)) lines.Add($"place_menu = {mv.X.ToString("F4", Inv)},{mv.Y.ToString("F4", Inv)}");
            lines.Add("# size_*: how big each group is drawn, 0.6 to 2.2. Delete a line for the common size.");
            foreach (string key in PanelKeys)
                if (Sizes.TryGetValue(key, out float sc)) lines.Add($"size_{key} = {sc.ToString("F2", Inv)}");
            lines.Add("# backing_*: how dark the black behind each other group is, 0 (clear) to 1 (solid). Delete a line for the usual 0.50.");
            foreach (string key in PanelKeys)
                if (Backings.TryGetValue(key, out float bk)) lines.Add($"backing_{key} = {bk.ToString("F2", Inv)}");
            lines.Add("# panel_*: open, minimized (only its icon shows, where the panel was) or closed (the menu at the top right brings it back).");
            foreach (string key in PanelKeys)
                lines.Add($"panel_{key} = {(StateOf(key) switch { 1 => "minimized", 2 => "closed", _ => "open" })}");
            lines.Add("# stages_details: the stages panel shows each stage's figures (true) or only the strip of symbols (false).");
            lines.Add($"stages_details = {(StagesOpen ? "true" : "false")}");
            lines.Add("# crew_details: the crew panel shows the kitten's doses, life support, EVA and MOVE (true) or only the portraits and the two meters (false).");
            lines.Add($"crew_details = {(CrewOpen ? "true" : "false")}");
            lines.Add("# panel_bar: the bar of panel icons at the top right is shown, or folded to its one mark.");
            lines.Add($"panel_bar = {(MenuBar ? "shown" : "folded")}");
            File.WriteAllLines(FilePath, lines);
            _stamp = File.GetLastWriteTimeUtc(FilePath);
        }
        catch (Exception e)
        {
            Log.Error($"settings: {e.Message}");
        }
    }
}
