using Dalamud.Interface;
using Dalamud.Interface.Colors;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using GatherChill.ConfigFiles;
using GatherChill.Enums;
using GatherChill.Gui;
using GatherChill.Scheduler;
using GatherChill.Scheduler.Tasks;
using GatherChill.Utilities.GatheringHelpers;
using GatherChill.Utilities.Utility;
using System.Collections.Generic;

namespace GatherChill.Ui.Windows;

/// <summary>
/// Run overlay. Three sizes (C.Overlay_Size), cycled by the size button in the header:<br></br>
/// - Full: header (state, run phase, zone/node), current item + GP, Up Next (4 rows), run footer<br></br>
/// - Minimized: header, current item + GP, one "Next" line<br></br>
/// - Super: one line (item, progress, GP, next timer, buttons)<br></br>
/// All three share the same rounded window. Idle shows the playlist instead of empty boxes.
/// </summary>
internal class GatheringOverlay : Window
{
    private const float FullWidth = 400f;
    private const float Rounding = 6f;
    private const int FullUpcoming = 4;
    private const long RefreshMs = 1000;

    // Colours used across the overlay
    private static readonly Vector4 RunGreen = new(0.35f, 0.85f, 0.45f, 1f);
    private static readonly Vector4 WaitOrange = new(0.94f, 0.63f, 0.29f, 1f);
    private static readonly Vector4 BarTrack = new(0.17f, 0.21f, 0.26f, 1f);
    private static readonly Vector4 BarFill = new(0.31f, 0.64f, 0.87f, 1f);
    private static readonly Vector4 RowStripe = new(1f, 1f, 1f, 0.04f);

    private IDisposable? _theme;
    private IDisposable? _windowChrome;
    private IDisposable? _windowStyle;

    public GatheringOverlay() : base("Gather & Chill: Overlay##GatherChillOverlay")
    {
        Flags = ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
              | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse;

        P.windowSystem.AddWindow(this);
    }

    public override void PreDraw()
    {
        var scale = ImGuiHelpers.GlobalScale;

        // Full + Minimized: fixed width so right-aligned bits don't make AlwaysAutoResize "breathe".
        // Super: as wide as its one line. (Dalamud scales these by the global scale for us.)
        SizeConstraints = C.Overlay_Size == OverlaySize.Super
            ? new WindowSizeConstraints { MinimumSize = Vector2.Zero, MaximumSize = new Vector2(float.MaxValue) }
            : new WindowSizeConstraints { MinimumSize = new Vector2(FullWidth, 0f), MaximumSize = new Vector2(FullWidth, float.MaxValue) };

        _windowChrome = Theme_Colors.PushIceWindowChrome();
        _theme = Theme_Colors.PushIceTheme();

        // Same rounded box in every size; the one-liner just has tighter padding
        var padding = C.Overlay_Size == OverlaySize.Super ? new Vector2(6f, 5f) * scale : new Vector2(8f, 8f) * scale;
        _windowStyle = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, Rounding * scale)
            .Push(ImGuiStyleVar.WindowPadding, padding)
            .Push(ImGuiStyleVar.WindowBorderSize, 1f);
    }

    public override void PostDraw()
    {
        _windowStyle?.Dispose();
        _windowStyle = null;
        _theme?.Dispose();
        _theme = null;
        _windowChrome?.Dispose();
        _windowChrome = null;
    }

    public override void Draw()
    {
        var running = Gather_Helper.State is not IceState.Idle;

        switch (C.Overlay_Size)
        {
            case OverlaySize.Super:
                if (running)
                    DrawSuperRunning();
                else
                    DrawSuperIdle();
                break;

            case OverlaySize.Minimized:
                if (running)
                {
                    DrawRunHeader();
                    DrawRule();
                    DrawCurrentItem();
                    DrawRule();
                    DrawNextLine();
                }
                else
                {
                    DrawIdleHeader(compact: true);
                }
                break;

            default:
                if (running)
                {
                    DrawRunHeader();
                    DrawRule();
                    DrawCurrentItem();
                    DrawRule();
                    DrawUpNext("Up next", running: true);
                    DrawRule();
                    DrawRunFooter();
                }
                else
                {
                    DrawIdleHeader(compact: false);
                    DrawRule();
                    DrawUpNext("First up when you start", running: false);
                    DrawRule();
                    DrawIdleFooter();
                }
                break;
        }
    }

    #region Headers

    private static void DrawRunHeader()
    {
        ImGui_Ice.StatusDot(color: RunGreen);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Bold("Run");
        ImGui.SameLine();
        DrawPhaseChips();

        HeaderButtons(running: true, startLabel: false);

        // Zone · node x of y
        var where = RouteWhere();
        if (where.Length > 0)
        {
            var indent = ImGui.GetFrameHeight() * 0.5f;
            ImGui.Indent(indent);
            ImGui.TextDisabled(where);
            ImGui.Unindent(indent);
        }
    }

    private static void DrawIdleHeader(bool compact)
    {
        var (left, total) = IdleCounts();

        ImGui_Ice.StatusDot(color: ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Bold("Idle");

        if (compact)
        {
            // One line: "6 left · Rarefied up 12:40"
            ImGui.SameLine();
            var summary = $"{left} left";
            if (FirstTimerText() is { } timer)
                summary += $" · {timer}";
            var room = ImGui.GetContentRegionAvail().X - HeaderButtonsWidth(startLabel: false) - ImGui.GetStyle().ItemSpacing.X;
            ImGui.TextDisabled(Truncate(summary, room));
        }

        HeaderButtons(running: false, startLabel: !compact);

        if (!compact)
        {
            var indent = ImGui.GetFrameHeight() * 0.5f;
            ImGui.Indent(indent);
            ImGui.TextDisabled(total == 0 ? "Playlist is empty" : $"Playlist: {left} of {total} items left");
            ImGui.Unindent(indent);
        }
    }

    /// <summary>Right-aligned on the current line: [size] [settings] [start/stop] [close].</summary>
    private static void HeaderButtons(bool running, bool startLabel)
    {
        var withLabel = startLabel && !running;
        var width = HeaderButtonsWidth(withLabel);
        ImGui.SameLine();
        var x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - width;
        if (x > ImGui.GetCursorPosX())
            ImGui.SetCursorPosX(x);

        SizeButton();
        ImGui.SameLine();
        SettingsButton();
        ImGui.SameLine();
        StartStopButton(running, withLabel);
        ImGui.SameLine();
        CloseButton();
    }

    private static float HeaderButtonsWidth(bool startLabel)
    {
        var size = ImGui.GetFrameHeight();
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var start = startLabel ? StartLabelWidth() : size;
        return size * 3 + start + spacing * 3;
    }

    private static float StartLabelWidth()
    {
        float iconWidth;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            iconWidth = ImGui.CalcTextSize(FontAwesomeIcon.Play.ToIconString()).X;
        return iconWidth + ImGui.CalcTextSize(" Start").X + ImGui.GetStyle().FramePadding.X * 2;
    }

    #endregion

    #region Buttons

    private static void SizeButton()
    {
        // Icon + tooltip say where a click takes you
        var (icon, tip) = C.Overlay_Size switch
        {
            OverlaySize.Full => (FontAwesomeIcon.WindowMinimize, "Minimize"),
            OverlaySize.Minimized => (FontAwesomeIcon.CompressAlt, "Shrink to one line"),
            _ => (FontAwesomeIcon.ExpandAlt, "Full size"),
        };

        if (IconButton(icon, "size", tip))
        {
            C.Overlay_Size = C.Overlay_Size switch
            {
                OverlaySize.Full => OverlaySize.Minimized,
                OverlaySize.Minimized => OverlaySize.Super,
                _ => OverlaySize.Full,
            };
            C.Save();
        }
    }

    private static void SettingsButton()
    {
        if (IconButton(FontAwesomeIcon.Home, "settings", "Open Gather & Chill"))
        {
            P.mainWindow.IsOpen = true;
            P.mainWindow.BringToFront();
        }
    }

    private static void StartStopButton(bool running, bool withLabel)
    {
        if (running)
        {
            if (IconButton(FontAwesomeIcon.Stop, "stop", "Stop gathering"))
                SchedulerMain.DisablePlugin();
            return;
        }

        bool clicked;
        if (withLabel)
        {
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(StartLabelWidth(), ImGui.GetFrameHeight());
            clicked = ImGui.Button("##overlay_start", size);

            // Icon + text drawn on top of a blank button, so the icon font and the normal font can share it
            var drawList = ImGui.GetWindowDrawList();
            var color = ImGui.GetColorU32(ImGuiCol.Text);
            var x = pos.X + ImGui.GetStyle().FramePadding.X;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                var icon = FontAwesomeIcon.Play.ToIconString();
                var iconSize = ImGui.CalcTextSize(icon);
                drawList.AddText(new Vector2(x, pos.Y + (size.Y - iconSize.Y) * 0.5f), color, icon);
                x += iconSize.X;
            }
            drawList.AddText(new Vector2(x, pos.Y + (size.Y - ImGui.GetTextLineHeight()) * 0.5f), color, " Start");

            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Start gathering");
        }
        else
        {
            clicked = IconButton(FontAwesomeIcon.Play, "start", "Start gathering");
        }

        if (clicked)
            Gather_Helper.State = IceState.Start;
    }

    private static void CloseButton()
    {
        using var color = ImRaii.PushColor(ImGuiCol.Button, ImGui.GetStyle().Colors[(int)ImGuiCol.FrameBg]);
        if (IconButton(FontAwesomeIcon.Times, "close", "Close overlay"))
            P.gatherOverlay.IsOpen = false;
    }

    private static bool IconButton(FontAwesomeIcon icon, string id, string tooltip)
    {
        var size = new Vector2(ImGui.GetFrameHeight());

        bool clicked;
        using (ImRaii.PushFont(UiBuilder.IconFont))
            clicked = ImGui.Button($"{icon.ToIconString()}##overlay_{id}", size);

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(tooltip);

        return clicked;
    }

    #endregion

    #region Run phase

    private enum Phase { Starting = -1, Teleport = 0, Move = 1, Gather = 2 }

    private static readonly string[] PhaseLabels = ["Teleport", "Move", "Gather"];

    private static Phase CurrentPhase()
    {
        if (Gather_Helper.State == IceState.Teleport || Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51])
            return Phase.Teleport;

        if (Gather_Helper.State == IceState.Gather)
            return Svc.Condition[ConditionFlag.Gathering] ? Phase.Gather : Phase.Move;

        return Phase.Starting;
    }

    /// <summary>Teleport · Move · Gather on one rounded track: current step lit, the ones before it in ice blue.</summary>
    private static void DrawPhaseChips()
    {
        var phase = CurrentPhase();
        if (phase == Phase.Starting)
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled("Starting...");
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var drawList = ImGui.GetWindowDrawList();
        var padX = 6f * scale;
        var height = ImGui.GetTextLineHeight() + 2f * scale;
        var frame = ImGui.GetFrameHeight();
        var start = ImGui.GetCursorScreenPos();
        var y = start.Y + (frame - height) * 0.5f;
        var x = start.X;

        var widths = PhaseLabels.Select(l => ImGui.CalcTextSize(l).X + padX * 2).ToArray();
        var total = widths.Sum();

        drawList.AddRectFilled(new Vector2(x, y), new Vector2(x + total, y + height), ImGui.GetColorU32(BarTrack), height * 0.5f);

        for (var i = 0; i < PhaseLabels.Length; i++)
        {
            Vector4 textColor;
            if (i == (int)phase)
            {
                drawList.AddRectFilled(new Vector2(x, y), new Vector2(x + widths[i], y + height), ImGui.GetColorU32(Theme_Colors.DarkIceBlue), height * 0.5f);
                textColor = Theme_Colors.FrostWhite;
            }
            else if (i < (int)phase)
            {
                textColor = Theme_Colors.IceBlue;
            }
            else
            {
                textColor = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];
            }

            drawList.AddText(new Vector2(x + padX, y + (height - ImGui.GetTextLineHeight()) * 0.5f), ImGui.GetColorU32(textColor), PhaseLabels[i]);
            x += widths[i];
        }

        ImGui.Dummy(new Vector2(total, frame));
    }

    /// <summary>"Ruby Sea · node 3 of 5", or just one of the two, or empty.</summary>
    private static string RouteWhere()
    {
        var routeId = Gather_Helper.GatherRoute.routeId;
        if (routeId == 0)
            return string.Empty;

        // Custom routes (99000+) aren't in the sheet, but the route file knows its zone
        var zone = Gather_Util.Sheet_RouteInfo.TryGetValue(routeId, out var info) && !string.IsNullOrEmpty(info.ZoneName)
            ? info.ZoneName
            : P.routeEditor.GetRoute(routeId)?.ZoneName ?? string.Empty;

        var (node, count) = Task_GatherRoute.RouteProgress();
        var nodeText = count > 0 ? $"node {node} of {count}" : string.Empty;

        if (zone.Length > 0 && nodeText.Length > 0)
            return $"{zone} · {nodeText}";
        return zone.Length > 0 ? zone : nodeText;
    }

    #endregion

    #region Current item + GP

    private static void DrawCurrentItem()
    {
        var itemId = Gather_Helper.GatherRoute.itemId;
        if (itemId == 0 || !Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var item))
        {
            ImGui.TextDisabled("Picking the next item...");
            DrawGpBar();
            return;
        }

        var progress = Gather_Helper.ItemProgress.FirstOrDefault(x => x.ItemId == itemId);
        var style = ImGui.GetStyle();
        var barHeight = 8f * ImGuiHelpers.GlobalScale;
        var iconSize = ImGui.GetTextLineHeight() * 2 + barHeight + style.ItemSpacing.Y * 2;

        DrawIcon(item.IconId, iconSize);
        ImGui.SameLine();

        using (ImRaii.Group())
        {
            var width = ImGui.GetContentRegionAvail().X;

            // Name ................. 120 / 300
            var count = progress is { Target: > 0 } ? $"{progress.Progress} / {progress.Target}" : string.Empty;
            Bold(Truncate(item.Name, width - ImGui.CalcTextSize(count).X - style.ItemSpacing.X));
            if (count.Length > 0)
            {
                ImGui.SameLine();
                RightAlignedText(count, ImGui.GetContentRegionAvail().X, disabled: false);
            }

            DrawBar(width, barHeight, progress?.Fraction ?? 0f, BarFill, null);

            // Gather mode · 180 to go ......... GP 742/950 needs 400
            var modeText = progress == null ? string.Empty
                : progress.IsComplete ? "Done"
                : $"{(progress.Mode == GatherMode.Keep ? "Keep" : "Gather")} mode · {progress.Remaining} to go";
            ImGui.TextDisabled(modeText);
            ImGui.SameLine();
            DrawGpText();
        }

        DrawGpBar();
    }

    /// <summary>"GP 742/950" against the right edge, plus "needs 400" in orange while a GP wait applies.</summary>
    private static void DrawGpText()
    {
        var gp = Utils.GetGp();
        var max = Utils.MaxGp();
        var requirement = Gather_Helper.GetGpRequirement();

        var gpText = $"GP {gp}/{max}";
        var needText = requirement is { } r && !r.IsMet(gp) ? $" needs {(int)r.Threshold}" : string.Empty;
        var total = ImGui.CalcTextSize(gpText + needText).X;

        var x = ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - total;
        if (x > ImGui.GetCursorPosX())
            ImGui.SetCursorPosX(x);

        ImGui.TextDisabled(gpText);
        if (needText.Length > 0)
        {
            ImGui.SameLine(0, 0);
            ImGui.TextColored(WaitOrange, needText);
            if (ImGui.IsItemHovered() && requirement is { } req)
                ImGui.SetTooltip(req.Reason);
        }
    }

    /// <summary>Thin full-width GP line. Orange tick = the GP we're waiting for; the fill turns orange until we have it.</summary>
    private static void DrawGpBar()
    {
        var max = Utils.MaxGp();
        var gp = Utils.GetGp();
        var fraction = max > 0 ? Math.Clamp((float)gp / max, 0f, 1f) : 0f;

        float? marker = null;
        if (Gather_Helper.GetGpRequirement() is { } req && max > 0)
            marker = Math.Clamp(req.Threshold / max, 0f, 1f);

        var waiting = marker is { } m && fraction < m;
        ImGui.Dummy(new Vector2(0f, 1f));
        DrawBar(ImGui.GetContentRegionAvail().X, 3f * ImGuiHelpers.GlobalScale, fraction, waiting ? WaitOrange : BarFill, marker);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"GP {gp} / {max}");
    }

    #endregion

    #region Up next

    private static void DrawUpNext(string title, bool running)
    {
        ImGui.TextDisabled(title.ToUpperInvariant());

        var ids = GetUpcomingIds(running);
        if (ids.Count == 0)
        {
            ImGui.TextDisabled(running ? "Nothing else on the list" : "Nothing to gather");
            return;
        }

        var drawList = ImGui.GetWindowDrawList();
        var rowHeight = ImGui.GetFrameHeight();
        var width = ImGui.GetContentRegionAvail().X;
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        var pad = 4f * ImGuiHelpers.GlobalScale;

        for (var i = 0; i < ids.Count; i++)
        {
            var id = ids[i];
            if (!Gather_Util.Sheet_ItemInfo.TryGetValue(id, out var item))
                continue;

            var rowStart = ImGui.GetCursorPos();
            var screen = ImGui.GetCursorScreenPos();
            if (i % 2 == 0)
                drawList.AddRectFilled(screen, screen + new Vector2(width, rowHeight), ImGui.GetColorU32(RowStripe), 3f);

            var (rightText, rightColor, timed) = RowStatus(id, running);
            var rightWidth = ImGui.CalcTextSize(rightText).X + (timed ? ClockWidth() + spacing : 0f);

            ImGui.SetCursorPosX(rowStart.X + pad);
            DrawIcon(item.IconId, rowHeight - 4f, rowHeight);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Truncate(item.Name, width - pad * 2 - (rowHeight - 4f) - rightWidth - spacing * 2));

            ImGui.SameLine(rowStart.X + width - pad - rightWidth);
            if (timed)
            {
                ClockIcon(rightColor);
                ImGui.SameLine();
            }
            ImGui.TextColored(rightColor, rightText);
        }
    }

    /// <summary>Minimized: "Next: [icon] Rarefied Gold  up 12:40 ........ 3/9 · 18:22"</summary>
    private static void DrawNextLine()
    {
        var ids = GetUpcomingIds(running: true);
        var spacing = ImGui.GetStyle().ItemSpacing.X;

        ImGui.AlignTextToFramePadding();
        ImGui.TextDisabled("Next:");
        ImGui.SameLine();

        var footer = RunFooterShort();
        var footerWidth = ImGui.CalcTextSize(footer).X;

        if (ids.Count > 0 && Gather_Util.Sheet_ItemInfo.TryGetValue(ids[0], out var item))
        {
            var iconSize = ImGui.GetFrameHeight() - 4f;
            DrawIcon(item.IconId, iconSize, ImGui.GetFrameHeight());
            ImGui.SameLine();
            var (rightText, rightColor, _) = RowStatus(ids[0], running: true);
            var room = ImGui.GetContentRegionAvail().X - footerWidth - ImGui.CalcTextSize(rightText).X - spacing * 3;
            ImGui.TextUnformatted(Truncate(item.Name, room));
            if (rightText.Length > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(rightColor, rightText);
            }
        }
        else
        {
            ImGui.TextDisabled("None");
        }

        ImGui.SameLine();
        RightAlignedText(footer, ImGui.GetContentRegionAvail().X, disabled: true);
    }

    /// <summary>What goes on the right of a queue row: a timer for timed items, otherwise progress.</summary>
    private static (string Text, Vector4 Color, bool Timed) RowStatus(uint itemId, bool running)
    {
        var disabled = ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];

        var (hasTimed, isUp, timer) = GetTimerInfo(itemId);
        if (hasTimed)
            return isUp
                ? ($"up {FormatTimer(timer)}", ImGuiColors.ParsedGreen, true)
                : ($"in {FormatTimer(timer)}", disabled, true);

        if (Utils.IsMapOnCooldown(itemId))
        {
            Utils.CanGatherMap(out var mapLeft);
            return ($"map {FormatTimer(mapLeft)}", WaitOrange, false);
        }

        if (running)
        {
            var progress = Gather_Helper.ItemProgress.FirstOrDefault(p => p.ItemId == itemId);
            if (progress is { Target: > 0 })
                return ($"{progress.Progress} / {progress.Target}", disabled, false);
        }
        else
        {
            var info = GatherJobs.ActiveList.FirstOrDefault(x => x.ItemId == itemId);
            if (info != null)
            {
                return info.Mode == GatherMode.Keep
                    ? ($"{Utils.GetItemCount(itemId)} / {info.KeepAmount}", disabled, false)
                    : ($"+{info.GatherAmount}", disabled, false);
            }
        }

        return (string.Empty, disabled, false);
    }

    // The order only needs rebuilding about once a second (or when the current item / running state changes).
    // Timers on screen are still read live every frame.
    private static List<uint> _upcomingIds = new();
    private static uint _cachedCurrent;
    private static bool _cachedRunning;
    private static long _nextRefresh;

    private static List<uint> GetUpcomingIds(bool running)
    {
        var current = running ? Gather_Helper.GatherRoute.itemId : 0u;
        var now = Environment.TickCount64;

        if (current == _cachedCurrent && running == _cachedRunning && now < _nextRefresh)
            return _upcomingIds;

        _cachedCurrent = current;
        _cachedRunning = running;
        _nextRefresh = now + RefreshMs;
        _upcomingIds = BuildUpcomingIds(current, running);
        return _upcomingIds;
    }

    // Order: timed items that are up (playlist order), then timed items by soonest opening, then the rest.
    private static List<uint> BuildUpcomingIds(uint current, bool running)
    {
        var up = new List<uint>();
        var waiting = new List<(uint Id, TimeSpan Timer)>();
        var normal = new List<uint>();

        foreach (var info in GatherJobs.ActiveList)
        {
            if (info.ItemId == current)
                continue;

            if (running)
            {
                // Only items that still need gathering
                if (!Gather_Helper.ItemProgress.Any(p => p.ItemId == info.ItemId && !p.IsComplete))
                    continue;
            }
            else if (!NeedsGathering(info))
            {
                continue;
            }

            var (hasTimed, isUp, timer) = GetTimerInfo(info.ItemId);

            if (!hasTimed)
                normal.Add(info.ItemId);
            else if (isUp)
                up.Add(info.ItemId);
            else
                waiting.Add((info.ItemId, timer));
        }

        // OrderBy is stable, so ties keep playlist order
        var result = new List<uint>(up);
        result.AddRange(waiting.OrderBy(x => x.Timer).Select(x => x.Id));
        result.AddRange(normal);

        return result.Distinct().Take(FullUpcoming).ToList();
    }

    // Idle has no locked-in progress, so judge the playlist entry by itself
    private static bool NeedsGathering(Config.ItemInfo info)
        => info.Mode == GatherMode.Keep
            ? Utils.GetItemCount(info.ItemId) < info.KeepAmount
            : info.GatherAmount > 0;

    // Timer info for one item across the routes that will actually be used.
    // IsUp: true  -> Timer is how long it stays up
    //       false -> Timer is how long until it opens
    private static (bool HasTimed, bool IsUp, TimeSpan Timer) GetTimerInfo(uint itemId)
    {
        var hasTimed = false;
        TimeSpan? upFor = null;
        TimeSpan? startsIn = null;

        foreach (var routeId in Gather_Helper.GetRoutes(itemId))
        {
            if (!Gather_Util.Sheet_RouteInfo.TryGetValue(routeId, out var route))
                continue;

            foreach (var window in route.TimedInfo)
            {
                hasTimed = true;

                if (window.IsUp())
                {
                    // Keep the LONGEST time remaining
                    var left = window.TimeUntilEnd();
                    if (upFor is null || left > upFor)
                        upFor = left;
                }
                else
                {
                    // Keep the SOONEST opening
                    var wait = window.TimeUntilStart();
                    if (startsIn is null || wait < startsIn)
                        startsIn = wait;
                }
            }
        }

        if (!hasTimed)
            return default;

        return upFor is { } remaining
            ? (true, true, remaining)
            : (true, false, startsIn ?? TimeSpan.Zero);
    }

    /// <summary>First timed item in the queue: short text, colour (green = up) and a tooltip with the full name. null if none.</summary>
    private static (string Short, string Named, Vector4 Color, string Tooltip)? FirstTimer()
    {
        foreach (var id in GetUpcomingIds(Gather_Helper.State is not IceState.Idle))
        {
            var (hasTimed, isUp, timer) = GetTimerInfo(id);
            if (!hasTimed)
                continue;

            var name = Gather_Util.Sheet_ItemInfo.TryGetValue(id, out var item) ? item.Name : "Timed node";
            var time = FormatTimer(timer);
            return isUp
                ? (time, $"{FirstWord(name)} up {time}", ImGuiColors.ParsedGreen, $"{name} is up for {time}")
                : ($"in {time}", $"{FirstWord(name)} in {time}", ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled], $"{name} opens in {time}");
        }

        return null;
    }

    private static string? FirstTimerText() => FirstTimer()?.Named;

    #endregion

    #region Footers

    private static void DrawRunFooter()
    {
        var done = Gather_Helper.ItemProgress.Count(p => p.IsComplete);
        var total = Gather_Helper.ItemProgress.Count;

        ImGui.TextDisabled("Playlist");
        ImGui.SameLine();
        ImGui.TextUnformatted($"{done} / {total}");
        ImGui.SameLine();
        ImGui.TextDisabled("done");

        ImGui.SameLine();
        RightAlignedText($"Run {RunTime()} · {GatheredThisRun()} items", ImGui.GetContentRegionAvail().X, disabled: true);
    }

    private static string RunFooterShort()
    {
        var done = Gather_Helper.ItemProgress.Count(p => p.IsComplete);
        return $"{done}/{Gather_Helper.ItemProgress.Count} · {RunTime()}";
    }

    private static void DrawIdleFooter()
    {
        var canGather = Utils.CanGatherMap(out var remaining, out var known);
        var mapText = !known ? "Map timer unknown" : canGather ? "Map ready" : $"Map in {FormatTimer(remaining)}";
        var mapColor = known && !canGather ? WaitOrange : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled];

        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(mapColor, FontAwesomeIcon.Map.ToIconString());
        ImGui.SameLine();
        ImGui.TextColored(mapColor, mapText);

        ImGui.SameLine();
        RightAlignedText($"GP {Utils.GetGp()}/{Utils.MaxGp()}", ImGui.GetContentRegionAvail().X, disabled: true);
    }

    private static string RunTime()
    {
        if (Gather_Helper.RunStartedAt is not { } started)
            return "0:00";

        var span = DateTime.Now - started;
        return span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"m\:ss");
    }

    // Summing inventory counts every frame isn't needed; once a second is plenty
    private static int _gatheredCache;
    private static long _gatheredRefresh;

    private static int GatheredThisRun()
    {
        var now = Environment.TickCount64;
        if (now >= _gatheredRefresh)
        {
            _gatheredCache = Gather_Helper.ItemProgress.Sum(p => p.Gathered);
            _gatheredRefresh = now + RefreshMs;
        }

        return _gatheredCache;
    }

    // Same once-a-second rule for the idle "x left" count
    private static (int Left, int Total) _idleCache;
    private static long _idleRefresh;

    private static (int Left, int Total) IdleCounts()
    {
        var now = Environment.TickCount64;
        if (now >= _idleRefresh)
        {
            var list = GatherJobs.ActiveList;
            _idleCache = (list.Count(NeedsGathering), list.Count);
            _idleRefresh = now + RefreshMs;
        }

        return _idleCache;
    }

    #endregion

    #region Super minimized (one line)

    private static void DrawSuperRunning()
    {
        var frame = ImGui.GetFrameHeight();
        var scale = ImGuiHelpers.GlobalScale;

        ImGui_Ice.StatusDot(color: RunGreen);
        ImGui.SameLine();

        var itemId = Gather_Helper.GatherRoute.itemId;
        if (itemId != 0 && Gather_Util.Sheet_ItemInfo.TryGetValue(itemId, out var item))
        {
            DrawIcon(item.IconId, frame - 2f, frame);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Bold(Truncate(item.Name, 140f * scale));
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(item.Name);

            var progress = Gather_Helper.ItemProgress.FirstOrDefault(x => x.ItemId == itemId);
            if (progress is { Target: > 0 })
            {
                ImGui.SameLine();
                DrawBar(60f * scale, 6f * scale, progress.Fraction, BarFill, null, frame);
                ImGui.SameLine();
                ImGui.TextUnformatted($"{progress.Progress}/{progress.Target}");
            }
        }
        else
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(CurrentPhase() == Phase.Starting ? "Starting..." : "Running");
        }

        // GP, orange while we're waiting on it
        ImGui.SameLine();
        ImGui.TextDisabled("GP");
        ImGui.SameLine();
        var gp = Utils.GetGp();
        var requirement = Gather_Helper.GetGpRequirement();
        if (requirement is { } req && !req.IsMet(gp))
        {
            ImGui.TextColored(WaitOrange, gp.ToString());
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip($"{req.Reason} ({(int)req.Threshold})");
        }
        else
        {
            ImGui.TextUnformatted(gp.ToString());
        }

        DrawSuperTimer();

        ImGui.SameLine();
        SizeButton();
        ImGui.SameLine();
        StartStopButton(running: true, withLabel: false);
    }

    private static void DrawSuperIdle()
    {
        ImGui_Ice.StatusDot(color: ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"Idle · {IdleCounts().Left} left");

        DrawSuperTimer();

        ImGui.SameLine();
        StartStopButton(running: false, withLabel: false);
        ImGui.SameLine();
        SizeButton();
    }

    private static void DrawSuperTimer()
    {
        if (FirstTimer() is not { } timer)
            return;

        ImGui.SameLine();
        ClockIcon(timer.Color);
        ImGui.SameLine();
        ImGui.TextColored(timer.Color, timer.Short);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(timer.Tooltip);
    }

    #endregion

    #region Drawing helpers

    private static void DrawRule()
    {
        ImGui.Spacing();
        var color = C.UseIceTheme ? new Vector4(0.3f, 0.5f, 0.7f, 0.6f) : ImGui.GetStyle().Colors[(int)ImGuiCol.Separator];
        using (ImRaii.PushColor(ImGuiCol.Separator, color))
            ImGui.Separator();
        ImGui.Spacing();
    }

    // No bold font is loaded, so drawing the text again 1px to the right stands in for it
    private static void Bold(string text)
    {
        var pos = ImGui.GetCursorScreenPos();
        ImGui.TextUnformatted(text);
        var textPos = new Vector2(pos.X + 1f, ImGui.GetItemRectMin().Y);
        ImGui.GetWindowDrawList().AddText(textPos, ImGui.GetColorU32(ImGuiCol.Text), text);
    }

    /// <summary>Item icon. With rowHeight, reserves a box that tall and centres the icon in it, so text on the line stays aligned.</summary>
    private static void DrawIcon(uint iconId, float size, float? rowHeight = null)
    {
        var box = new Vector2(size, MathF.Max(size, rowHeight ?? size));
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(box);

        if (!GameIcons.TryGetScaledIcon(iconId, (int)MathF.Round(size), out var texture) || texture == null)
            return;

        var min = new Vector2(pos.X, pos.Y + (box.Y - size) * 0.5f);
        ImGui.GetWindowDrawList().AddImage(texture.Handle, min, min + new Vector2(size));
    }

    /// <summary>Flat rounded bar. marker (0..1) draws an orange tick. With rowHeight it's centred in a box that tall.</summary>
    private static void DrawBar(float width, float height, float fraction, Vector4 fill, float? marker, float? rowHeight = null)
    {
        var box = new Vector2(width, MathF.Max(height, rowHeight ?? height));
        var origin = ImGui.GetCursorScreenPos();
        ImGui.Dummy(box);

        var pos = new Vector2(origin.X, origin.Y + (box.Y - height) * 0.5f);
        var drawList = ImGui.GetWindowDrawList();
        var rounding = height * 0.5f;

        drawList.AddRectFilled(pos, pos + new Vector2(width, height), ImGui.GetColorU32(BarTrack), rounding);
        if (fraction > 0f)
            drawList.AddRectFilled(pos, pos + new Vector2(MathF.Max(width * fraction, height), height), ImGui.GetColorU32(fill), rounding);

        if (marker is { } m)
        {
            var x = pos.X + width * m;
            drawList.AddRectFilled(new Vector2(x - 1f, pos.Y - 2f), new Vector2(x + 1f, pos.Y + height + 2f), ImGui.GetColorU32(WaitOrange));
        }
    }

    private static void ClockIcon(Vector4 color)
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            ImGui.TextColored(color, FontAwesomeIcon.Clock.ToIconString());
    }

    private static float ClockWidth()
    {
        using (ImRaii.PushFont(UiBuilder.IconFont))
            return ImGui.CalcTextSize(FontAwesomeIcon.Clock.ToIconString()).X;
    }

    /// <summary>Puts text against the right edge of the space left on this line (call after SameLine).</summary>
    private static void RightAlignedText(string text, float avail, bool disabled)
    {
        var x = ImGui.GetCursorPosX() + avail - ImGui.CalcTextSize(text).X;
        if (x > ImGui.GetCursorPosX())
            ImGui.SetCursorPosX(x);

        if (disabled)
            ImGui.TextDisabled(text);
        else
            ImGui.TextUnformatted(text);
    }

    // Shortens text with "..." until it fits maxWidth
    private static string Truncate(string text, float maxWidth)
    {
        if (maxWidth <= 0 || ImGui.CalcTextSize(text).X <= maxWidth)
            return text;

        const string ellipsis = "...";
        var end = text.Length;
        while (end > 0 && ImGui.CalcTextSize(text[..end] + ellipsis).X > maxWidth)
            end--;

        return text[..end] + ellipsis;
    }

    private static string FirstWord(string text)
    {
        var space = text.IndexOf(' ');
        return space > 0 ? text[..space] : text;
    }

    private static string FormatTimer(TimeSpan span) => span.TotalHours >= 1 ? span.ToString(@"h\:mm\:ss") : span.ToString(@"mm\:ss");

    #endregion
}
