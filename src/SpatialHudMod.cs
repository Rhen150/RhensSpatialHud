using Brutal.ImGuiApi;
using KSA;
using StarMap.API;

namespace SpatialHud;

/// <summary>
/// SpatialHud for Kitten Space Agency (KSA 2026.11.16.5901): a flight display drawn in space round the craft,
/// in place of the stock gauge panels. See <see cref="Hud"/> for the display itself.
///
/// <para>There are two layouts. In the first the navball is a sphere round the craft and four groups sit in
/// the screen's corners. In the second the navball and the four groups are five panels the player drags to
/// where they want them. Shift and backslash switches between them, and so does the bottom of the ALL list.</para>
///
/// <para>The backslash key switches it on and off. While it is on, the stock gauges it replaces are switched
/// off (their own "Enabled" flag, the one the game's HUD menu flips), and exactly those are switched back on
/// when it goes off, when the vehicle editor opens, or when the mod unloads. The burn editor, the crew
/// portraits and the spacewalk controls are left alone: this prototype does not replace them.</para>
///
/// <para>Settings are in My Games/Kitten Space Agency/SpatialHud/settings.txt, the log in
/// My Games/Kitten Space Agency/logs/SpatialHud.log.</para>
/// </summary>
[StarMapMod]
public sealed class SpatialHudMod
{
    /// <summary>The stock gauge canvases (Content/Core/Gauges.xml) whose job the HUD does.</summary>
    private static readonly HashSet<string> Replaced = new(StringComparer.Ordinal)
    {
        "Navball", "EngineControl", "Telemetry", "Radiation", "AutopilotSettings", "Altitude", "Resources",
        "GameTime", "PitchYawRoll", "RendezvousControl", "BurnControl", "Sequence", "CrewPortraits",
    };

    private readonly Hud _hud = new();
    private readonly List<GaugeCanvas> _hidden = new();
    /// <summary>Another mod's unattended test owns this launch: the HUD stays off, so its pictures and timings are its own.</summary>
    private bool _suppressed;

    public SpatialHudMod() => LookForOtherTests();

    [StarMapBeforeMain]
    public void OnBeforeMain() => LookForOtherTests();

    /// <summary>
    /// The other mods in this workspace are tested by scripts that leave a request file in the logs folder
    /// ("procaeroparts_scenario.txt", "airships_scenario.txt") and read it once every mod has loaded. Seen
    /// here, before that, it means this launch is somebody's test: a HUD drawn over it, with the stock gauges
    /// switched off, would change what that test photographs.
    /// </summary>
    private void LookForOtherTests()
    {
        try
        {
            string logs = Path.Combine(Log.UserDir, "logs");
            if (!Directory.Exists(logs)) return;
            foreach (string file in Directory.GetFiles(logs, "*_scenario.txt"))
            {
                if (Path.GetFileName(file).Equals("spatialhud_scenario.txt", StringComparison.OrdinalIgnoreCase)) continue;
                // A request that only spawns a craft ("<craft> <location> spawn" on every line, ProcAeroParts'
                // scenario_ksa.sh ... spawn --keep) is the owner being set up to fly: the HUD is their flight UI
                // and stays on (owner, 2026-11-30: "launch the latest concordia with the new spatial UI ... make
                // that the default UI from now on"). Anything else (look, pictures, measured runs) is a test.
                string[] lines = File.ReadAllLines(file).Where(l => l.Trim().Length > 0).ToArray();
                if (lines.Length > 0 && lines.All(l => l.Trim().EndsWith(" spawn", StringComparison.OrdinalIgnoreCase)))
                {
                    Log.Info($"{Path.GetFileName(file)} only spawns a craft to fly; SpatialHud stays on");
                    continue;
                }
                if (!_suppressed) Log.Info($"another mod's test is starting ({Path.GetFileName(file)}); SpatialHud stays off for this launch");
                _suppressed = true;
            }
        }
        catch (Exception e) { Log.Error($"looking for other tests: {e.Message}"); }
    }

    [StarMapAllModsLoaded]
    public void OnAllModsLoaded()
    {
        Log.Info($"SpatialHud {typeof(SpatialHudMod).Assembly.GetName().Version} loaded");
        if (!_suppressed) Alerts.Patch(new HarmonyLib.Harmony("spatialhud"));
        Scenario.Load();
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt)
    {
        try
        {
            Settings.Refresh(dt);
            // No keys: the game uses them already (Control and backslash opens its console). Everything is on the HUD's buttons.
            bool flying = Program.ControlledVehicle is { IsDisposed: false } && Program.Editor is null;
            bool on = Settings.Enabled && flying && !_suppressed;
            HideStockGauges(on && Settings.HideStockGauges);
            Alerts.Active = on;
            if (on) _hud.Draw(dt);
            else if (flying && !_suppressed && !Settings.Enabled) _hud.DrawOff();   // only the button that switches it back on
            Alerts.Floor = on ? _hud.GlanceBottom : 0f;
            Scenario.Tick(_hud, dt);
        }
        catch (Exception e)
        {
            Log.ErrorOnce("frame", e);
        }
    }

    [StarMapUnload]
    public void OnUnload()
    {
        try { HideStockGauges(false); }
        catch (Exception e) { Log.Error($"unload: {e.Message}"); }
    }

    /// <summary>
    /// Switches the replaced stock gauges off, or puts back exactly the ones this mod switched off. Run every
    /// frame while hiding, because the game makes its canvases lazily and a layout loaded later re-enables them.
    /// </summary>
    private void HideStockGauges(bool hide)
    {
        if (hide)
        {
            foreach (GaugeCanvas canvas in GaugeCanvas.AllCanvases)
            {
                if (canvas.AlwaysEnabled || !Replaced.Contains(canvas.Id)) continue;
                // The stock staging list, opened from the HUD's EDIT chip for what only it can do (dragging stages
                // into a new order, the air or vacuum switch of every stage at once), stays open while it is wanted.
                if (_hud.StockStaging && canvas.Id == "Sequence")
                {
                    if (!canvas.Enabled) canvas.SetEnabled(true);
                    continue;
                }
                if (!canvas.Enabled) continue;
                canvas.SetEnabled(false);
                if (!_hidden.Contains(canvas)) _hidden.Add(canvas);
            }
            StandInForEngineControl(true);
        }
        else
        {
            StandInForEngineControl(false);
            if (_hidden.Count > 0)
            {
                foreach (GaugeCanvas canvas in _hidden) canvas.SetEnabled(true);
                _hidden.Clear();
            }
        }
    }

    /// <summary>The game's own Engine Control canvas, put aside while <see cref="StandInForEngineControl"/> holds its place.</summary>
    private GaugeCanvas? _engineCanvas;
    private bool _standingIn;

    /// <summary>
    /// Keeps the delta-v live with the stock gauges switched off. The game refreshes every stage's performance
    /// (and so the delta-v the navball data carries, NavBallData.DeltaV) on each physics step only while its
    /// Sequence or Engine Control canvas is enabled (PhysicsBubble, "ResourceGroups.IsOpen ||
    /// Program.EngineControlGaugeOpen"). Both are among the canvases this mod switches off, so during a burn the
    /// number froze. Program.EngineControlGaugeOpen only asks whether Program.EngineControlCanvas is enabled, and
    /// nothing else in the game reads that field, so while the HUD is on it points at the burn editor's canvas,
    /// which is always enabled. The game's own canvas is put back when the HUD goes off. The game sets the field
    /// again whenever it loads its canvases, so this is checked every frame.
    /// </summary>
    private void StandInForEngineControl(bool on)
    {
        if (on)
        {
            if (Program.BurnCanvas is not { } always || ReferenceEquals(Program.EngineControlCanvas, always)) return;
            _engineCanvas = Program.EngineControlCanvas;
            Program.EngineControlCanvas = always;
            _standingIn = true;
        }
        else if (_standingIn)
        {
            if (ReferenceEquals(Program.EngineControlCanvas, Program.BurnCanvas)) Program.EngineControlCanvas = _engineCanvas;
            _engineCanvas = null;
            _standingIn = false;
        }
    }
}
