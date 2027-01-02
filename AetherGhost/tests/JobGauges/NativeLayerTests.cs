#if TEST_NATIVE_LAYERS
using FFXIVClientStructs.FFXIV.Component.GUI;
using static LocalToolkit.JobGaugeOrder;
using static LocalToolkit.NativeUiLayers;
using Panel = LocalToolkit.QuickPanelOrder;

// Only managed test storage and stack data. Never call a game method.
internal static unsafe class NativeLayerTests
{
    internal static void Run(Action<bool, string> check)
    {
        var storage = new AtkUnitManager[1];
        var layers = storage[0].DepthLayers;
        check(layers.Length == 13 && layers[^1].Entries.Length == 256, "Native layer bounds match API 15");

        AtkUnitBase quick = default, gauge = default, next = default;
        quick.Id = 12;
        gauge.Id = 13;
        next.Id = 14;
        // Set the depth field only on these zeroed fixtures. DepthLayer's public setter
        // dispatches to a native virtual method that is not present outside the game.
        quick.Flags198 = gauge.Flags198 = next.Flags198 = 3u << 16;
        "QuickPanel\0"u8.CopyTo(quick.Name);
        "JobHudWAR0\0"u8.CopyTo(gauge.Name);
        "QuickPanelSetting\0"u8.CopyTo(next.Name);
        var panel = new Unit((nint)(&quick), quick.Id);
        ref var source = ref layers[3];
        source.Entries[0] = &gauge;
        source.Entries[1] = &quick;
        source.Entries[2] = &next;
        source.Count = 3;
        Span<Unit> buffer = stackalloc Unit[256];
        check(Panel.MatchesName(quick.Name) && !Panel.MatchesName(next.Name), "Client fixed-size native names");
        check(FindLayer(layers, quick.DepthLayer, panel, buffer, out var layer, out var index) &&
            layer == 3 && index == 1, "Panel identified by layer, address and ID");
        var original = Original(quick.DepthLayer, buffer[..source.Count], index);
        check(ReadLayer(ref source, 3, buffer, out var leading) && leading == 1,
            "Only leading job gauges count toward gauge placement");

        // Preserve the gauge restoration test independently of panel layer selection.
        source.Entries[1] = &next;
        source.Count = 2;
        gauge.Id++;
        check(ReadLayer(ref source, 3, buffer, out _) && original.PreviousId(buffer[..2]) == 0 &&
            original.NextId(buffer[..2]) == next.Id, "Only surviving restore neighbor can be referenced");

        next.Flags198 = 4u << 16;
        check(!ReadLayer(ref source, 3, buffer, out _), "Reject a transient depth mismatch");
        source.Entries[1] = default;
        check(!ReadLayer(ref source, 3, buffer, out _), "Reject a transient empty entry");
        source.Count = 257;
        check(!ReadLayer(ref source, 3, buffer, out _), "Reject invalid count before reading any entry");

        CheckPanelLayers(check, 0);
        CheckPanelLayers(check, 1);
        CheckMinimap(check, 0);
        CheckMinimap(check, 1);
        CheckFieldLabels(check, 0);
        CheckFieldLabels(check, 1);
        CheckMinimapTail(check, 0);
        CheckMinimapTail(check, 1);
        CheckMinimapFrame(check);
    }

    private static void CheckMinimapTail(Action<bool, string> check, int offset)
    {
        var storage = new AtkUnitManager[1];
        var layers = storage[0].DepthLayers;
        ref var third = ref layers[3 - offset];
        ref var normal = ref layers[4 - offset];
        AtkUnitBase map = default, bar = default, menu = default, front = default, next = default, last = default;
        map.Id = 1; bar.Id = 2; menu.Id = 3; front.Id = 4; next.Id = 5; last.Id = 6;
        "_NaviMap\0"u8.CopyTo(map.Name);
        "_ActionBar\0"u8.CopyTo(bar.Name);
        "_MainCommand\0"u8.CopyTo(menu.Name);
        map.Flags198 = bar.Flags198 = menu.Flags198 = 4u << 16;
        front.Flags198 = next.Flags198 = last.Flags198 = 3u << 16;
        normal.Entries[0] = &bar;
        normal.Entries[1] = &map;
        normal.Entries[2] = &menu;
        normal.Count = 3;
        third.Entries[0] = &front;
        third.Entries[1] = &next;
        third.Entries[2] = &last;
        third.Count = 3;
        var target = new Unit((nint)(&map), 1);
        var label = $" (depth base {offset})";
        check(MinimapPlacement(layers, target, 4, false, out var saved, out var place, out var done) && !done &&
            place.Before.Id == last.Id && MinimapTail.AfterSubmission(layers, target, place) == null,
            "a requested move alone cannot suppress placement" + label);

        // Simulate the CN result for an accepted move after the last sibling.
        normal.Entries[1] = &menu;
        normal.Count = 2;
        map.Flags198 = 3u << 16;
        third.Entries[1] = &map;
        third.Entries[2] = &next;
        third.Entries[3] = &last;
        third.Count = 4;
        var tail = MinimapTail.AfterSubmission(layers, target, place);
        check(tail != null && tail.Matches(layers, target, 3) &&
            !AtMinimapEndpoint(layers, target, 3, false) &&
            MinimapPlacement(layers, target, 3, false, out _, out var retry, out done) && !done && retry == place,
            "unchanged slot 1 suppresses an identical write without claiming the last slot" + label);
        check(MinimapTail.AfterSubmission(layers, target, place with { After = place.Before }) == null &&
            MinimapTail.AfterSubmission(layers, target, place with { Before = default }) == null &&
            MinimapTail.AfterSubmission(layers, target, place with { Layer = 4 }) == null &&
            !tail!.Matches(layers, target, 4) && !tail.Matches(layers, target with { Id = 7 }, 3),
            "only a depth-three tail submission for this exact minimap can be held" + label);
        check(MinimapPlacement(layers, target, 3, true, out _, out var top, out done) && !done &&
            top.Layer == layers.Length - 1 + offset &&
            MinimapRestore(layers, saved, out var restore, out var aligned) && !aligned &&
            restore.Before.Id == bar.Id && restore.After.Id == menu.Id,
            "the held layout still permits top and restoration between the original HUD neighbors" + label);
        third.Entries[0] = &next;
        third.Entries[2] = &front;
        check(!tail!.Matches(layers, target, 3), "a sibling reorder invalidates the held position" + label);
        third.Entries[0] = &front;
        third.Entries[2] = &next;
        next.Id++;
        check(!tail.Matches(layers, target, 3), "recycled siblings trigger a fresh placement" + label);
        next.Id--;
        third.Entries[2] = default;
        check(!tail.Matches(layers, target, 3) && MinimapTail.AfterSubmission(layers, target, place) == null,
            "a transitional hole never counts as stable" + label);
        third.Entries[2] = &next;
        "NamePlate\0"u8.CopyTo(next.Name);
        check(!tail.Matches(layers, target, 3) && MinimapTail.AfterSubmission(layers, target, place) == null,
            "even a non-trailing field label prevents holding the layout" + label);
        next.Name.Clear();
        "_PopUpText\0"u8.CopyTo(last.Name);
        check(!tail.Matches(layers, target, 3) && MinimapTail.AfterSubmission(layers, target, place) == null &&
            MinimapPlacement(layers, target, 3, false, out _, out var anchored, out done) && !done &&
            anchored.After.Id == last.Id && anchored.Before.Id == next.Id,
            "a new label anchor resumes placement behind ordinary HUD siblings" + label);
        last.Name.Clear();
        third.Count = 2;
        check(!tail.Matches(layers, target, 3) && MinimapTail.AfterSubmission(layers, target, place) == null &&
            AtMinimapEndpoint(layers, target, 3, false), "a real tail uses the regular fast path" + label);
    }

    private static void CheckFieldLabels(Action<bool, string> check, int offset)
    {
        var storage = new AtkUnitManager[1];
        var layers = storage[0].DepthLayers;
        ref var third = ref layers[3 - offset];
        ref var normal = ref layers[4 - offset];
        AtkUnitBase map = default, bar = default, menu = default, name = default, cursor = default, text = default;
        map.Id = 1; bar.Id = 2; menu.Id = 3; name.Id = 4; cursor.Id = 5; text.Id = 6;
        map.Flags198 = bar.Flags198 = menu.Flags198 = 4u << 16;
        name.Flags198 = cursor.Flags198 = text.Flags198 = 3u << 16;
        "_NaviMap\0"u8.CopyTo(map.Name);
        "_ActionBar\0"u8.CopyTo(bar.Name);
        "_MainCommand\0"u8.CopyTo(menu.Name);
        "NamePlate\0"u8.CopyTo(name.Name);
        "_TargetCursor\0"u8.CopyTo(cursor.Name);
        "_PopUpText\0"u8.CopyTo(text.Name);
        normal.Entries[0] = &bar;
        normal.Entries[1] = &map;
        normal.Entries[2] = &menu;
        normal.Count = 3;
        third.Entries[0] = &name;
        third.Entries[1] = &cursor;
        third.Entries[2] = &text;
        third.Count = 3;
        var target = new Unit((nint)(&map), 1);
        var label = $" (depth base {offset})";
        check(MinimapPlacement(layers, target, 4, false, out var saved, out var place, out var done) && !done &&
            place.Layer == 3 && place.Before == default && place.After.Id == name.Id &&
            saved.OriginalPlace.Before.Id == bar.Id && saved.OriginalPlace.After.Id == menu.Id,
            "place the map ahead of field labels without changing the hotbar or main menu" + label);
        normal.Entries[1] = &menu;
        normal.Count = 2;
        map.Flags198 = 3u << 16;
        third.Entries[3] = &map;
        third.Count = 4;
        check(!AtMinimapEndpoint(layers, target, 3, false) &&
            MinimapPlacement(layers, target, 3, false, out _, out place, out done) && !done && place.After.Id == name.Id,
            "the former last slot beneath names is no longer accepted" + label);
        third.Entries[0] = &map;
        third.Entries[1] = &name;
        third.Entries[2] = &cursor;
        third.Entries[3] = &text;
        check(AtMinimapEndpoint(layers, target, 3, false) &&
            MinimapPlacement(layers, target, 3, false, out _, out _, out done) && done,
            "the adjusted map is stable above all three label types even when they fade" + label);
        var sample = MinimapLayerSample(layers);
        check(sample.Contains($"NamePlate=3/{3-offset}/1") && sample.Contains($"_NaviMap=3/{3-offset}/0") &&
            sample.Contains($"_MainCommand=4/{4-offset}/1"), "diagnostics report the physical order" + label);

        // A reconstructed plate may have moved to the back of the ordinary list.
        third.Entries[1] = default;
        normal.Entries[2] = &name;
        normal.Count = 3;
        name.Flags198 = 4u << 16;
        "_NamePlate\0"u8.CopyTo(name.Name);
        check(!AtMinimapEndpoint(layers, target, 3, false) &&
            MinimapPlacement(layers, target, 3, false, out _, out place, out done) && !done &&
            place.Layer == 4 && place.Before.Id == menu.Id && place.After.Id == name.Id,
            "follow the live plate to depth four but stay behind both HUD siblings" + label);
        third.Entries[0] = default;
        normal.Entries[2] = &map;
        normal.Entries[3] = &name;
        normal.Count = 4;
        map.Flags198 = 4u << 16;
        var owned = saved with { DestinationDepth = 4 };
        var resumed = ResumeMinimap(layers, target, 4, 0, PackMinimap(owned, 0), false);
        check(AtMinimapEndpoint(layers, target, 4, false) && resumed == owned &&
            MinimapRestore(layers, resumed!, out var prior, out var aligned) && !aligned && prior == saved.OriginalPlace,
            "a same-layer reorder retains both original neighbors across reload" + label);
        normal.Entries[1] = &map;
        normal.Entries[2] = &menu;
        check(MinimapRestore(layers, owned, out _, out aligned) && aligned &&
            MinimapPlacement(layers, target, 4, false, out _, out place, out done) && !done &&
            place.Before.Id == menu.Id && place.After.Id == name.Id,
            "same-layer restoration stops at the original slot, independent of forced bottom" + label);
        normal.Entries[2] = &name;
        normal.Entries[3] = &menu;
        check(MinimapPlacement(layers, target, 4, false, out _, out place, out done) && !done &&
            place.Layer == 3 && place.After.Id == cursor.Id,
            "a name above the main menu must not force the map above ordinary controls" + label);
        "_TargetCursorExtra\0"u8.CopyTo(cursor.Name);
        check(MinimapPlacement(layers, target, 4, false, out _, out place, out _) &&
            place.Layer == 3 && place.Before.Id == cursor.Id && place.After.Id == text.Id,
            "similar names are ordinary HUDs, and the map still covers floating text" + label);
    }

    private static void CheckMinimapFrame(Action<bool, string> check)
    {
        check(DepthThree == 3 && Panel.Normal == 4, "depth three is independent of the ordinary layer");
        var map = new Unit(54, 54);
        var hud = new Unit(28, 28);
        MinimapFrame frame = default;
        frame.Record(hud, 4, 164, false);
        frame.Record(map, 0, 377, true);
        check(frame.AfterHud(map, 0) == true, "layer zero received a later callback");
        frame = default;
        frame.Record(hud, 4, 194, false);
        frame.Record(map, 3, 275, true);
        check(frame.AfterHud(map, 3) == true && frame.ReferenceDraw == 194,
            "depth three has a later callback without implying visual order");
        check(frame.AfterHud(map, 5) == null && frame.AfterHud(new Unit(52, 54), 3) == null,
            "a layer change or recycled ID invalidates a frame");
        frame.Record(new Unit(3, 3), 4, 199, false);
        check(frame.AfterHud(map, 3) == null, "disagreeing ordinary references cannot confirm order");
        frame = default;
        frame.Record(map, 5, 70, true);
        frame.Record(hud, 5, 78, false);
        check(frame.AfterHud(map, 5) == false && frame.ReferenceDepth == 5,
            "visible action bars can share layer 5 with the minimap");
        frame.Record(hud, 4, 194, false);
        check(frame.AfterHud(map, 5) == false, "layer 5 received an earlier callback than the ordinary HUD");
        MinimapFrame sample = default;
        sample.Consider(frame);
        frame = default;
        frame.Record(hud, 4, 194, false);
        frame.Record(map, 3, ushort.MaxValue, true);
        sample.Consider(frame);
        check(sample.AfterHud(map, 5) == false && sample.AfterHud(map, 3) == null,
            "an incomplete tick cannot overwrite a complete frame or borrow a draw for another layer");
        check(frame.AfterHud(map, 3) == null, "missing or invalid native map draws are not success");
        frame = default;
        frame.Record(hud, 5, 73, false);
        frame.Record(map, 5, 79, true);
        frame.Record(new Unit(2, 2), 4, 131, false);
        check(frame.HasReference && frame.HasMap(map, 5) && frame.AfterHud(map, 5) == null,
            "a layer 4 HUD drawn later cannot hide a layer 5 conflict");
        frame = default;
        frame.Record(map, 6, 41, true);
        frame.Record(hud, 5, 73, false);
        frame.Record(new Unit(2, 2), 4, 131, false);
        check(frame.AfterHud(map, 6) == false && !frame.EarlierHud(map, 6),
            "depth six received the first callback");
        frame = default;
        frame.Record(map, 12, 0, true);
        check(frame.HasMap(map, 12) && !frame.HasReference, "a first draw needs no other HUD present");
        frame = default;
        frame.Record(hud, 4, 201, false);
        frame.Record(map, 12, 10, true);
        frame.Record(new Unit(32, 32), 5, 204, false);
        check(frame.EarlierHud(map, 12) && !frame.EarlierHud(map, 5) &&
            !frame.EarlierHud(new Unit(53, 54), 12), "actual callback order can differ from cached indices");

        AtkUnitBase native = default;
        native.Flags1A1 = 1;
        native.Alpha = 255;
        native.AppliedVisibilityState = native.VisibilityState =
            AtkUnitBaseVisibilityState.Show | AtkUnitBaseVisibilityState.TransitionComplete;
        check(MinimapShown(&native) && !MinimapShown(null), "only a live visible minimap can be checked");
        native.NumBlockingAddons = 1;
        check(!MinimapShown(&native), "a blocked HUD must not trigger a rewrite");
        native.NumBlockingAddons = 0;
        native.UiFlagsHideCount = 1;
        check(!MinimapShown(&native), "HUD suppression cannot count as a failure");
        native.UiFlagsHideCount = 0;
        native.Alpha = 0;
        check(!MinimapShown(&native), "fully transparent map is hidden");
        native.Alpha = 255;
        native.VisibilityState = AtkUnitBaseVisibilityState.Show;
        check(!MinimapShown(&native), "the map is still fading in");
        native.VisibilityState |= AtkUnitBaseVisibilityState.TransitionComplete;
        native.AppliedVisibilityState = AtkUnitBaseVisibilityState.Hide;
        check(!MinimapShown(&native), "a map hidden by the game cannot trigger fallback");
    }

    private static void CheckMinimap(Action<bool, string> check, int offset)
    {
        var storage = new AtkUnitManager[1];
        var layers = storage[0].DepthLayers;
        AtkUnitBase map = default, hud = default, gauge = default, peer = default;
        map.Id = 1; hud.Id = 2; gauge.Id = 3; peer.Id = 4;
        map.ParentId = 31;
        map.Flags198 = hud.Flags198 = 4u << 16;
        gauge.Flags198 = 5u << 16;
        peer.Flags198 = 3u << 16;
        "JobHudBLM0\0"u8.CopyTo(gauge.Name);
        ref var normal = ref layers[4 - offset];
        ref var third = ref layers[3 - offset];
        ref var lastList = ref layers[^1];
        var lastDepth = (uint)(layers.Length - 1 + offset);
        gauge.Flags198 = lastDepth << 16;
        normal.Entries[0] = &hud;
        normal.Entries[1] = &map;
        normal.Count = 2;
        lastList.Entries[0] = &gauge;
        lastList.Count = 1;
        third.Entries[0] = &peer;
        third.Count = 1;
        var target = new Unit((nint)(&map), map.Id);
        check(MinimapPlacement(layers, target, 4, top: false, out var saved, out var bottom, out var done) &&
            !done && saved.OriginalPlace.Before.Id == hud.Id && bottom.Layer == 3 && bottom.Before.Id == peer.Id,
            "bottom always uses depth three after its last sibling, preserving its prior neighbor");
        check(MinimapPlacement(layers, target, 4, top: true, out _, out var top, out _) &&
            top.Layer == lastDepth && top.Before == default && top.After.Id == gauge.Id,
            "top always precedes the first gauge regardless of its visibility");
        third.Count = 0;
        check(MinimapPlacement(layers, target, 4, top: false, out _, out bottom, out done) && !done &&
            bottom.Layer == 3 && bottom.Before == default && bottom.After == default,
            "bottom does not depend on another HUD being present");
        third.Count = 1;
        lastList.Count = 0;
        check(MinimapPlacement(layers, target, 4, top: true, out _, out top, out done) && !done &&
            top.Layer == lastDepth && top.After == default && top.Before == default,
            "top goes straight to the final list when the list is empty");
        lastList.Count = 1;
        normal.Count = 1;
        map.Flags198 = 3u << 16;
        third.Entries[1] = &map;
        third.Count = 2;
        check(AtMinimapEndpoint(layers, target, 3, top: false) &&
            !AtMinimapEndpoint(layers, target, 3, top: true) &&
            MinimapPlacement(layers, target, 3, top: false, out _, out _, out done) && done,
            "bottom at the end of depth three needs no additional move");
        check(!MinimapPlacement(layers, target with { Id = 9 }, 3, top: true, out _, out _, out _),
            "never restore recycled minimap identity");

        var label = $" (depth base {offset})";
        AtkUnitBase after = default, other = default, edge = default, gauge2 = default, replacement = default;
        after.Id = 5; other.Id = 6; edge.Id = 7; gauge2.Id = 8;
        after.Flags198 = 4u << 16;
        other.Flags198 = 8u << 16;
        edge.Flags198 = gauge2.Flags198 = lastDepth << 16;
        "JobHudWAR0\0"u8.CopyTo(gauge2.Name);
        // Empty slots and units in transition must never become positioning anchors.
        map.Flags198 = 4u << 16;
        normal.Entries[1] = default;
        normal.Entries[2] = &other;
        normal.Entries[3] = &map;
        normal.Entries[4] = default;
        normal.Entries[5] = &after;
        normal.Count = 6;
        third.Entries[1] = default;
        third.Entries[2] = &other;
        third.Count = 3;
        lastList.Entries[1] = default;
        lastList.Entries[2] = &other;
        lastList.Entries[3] = &gauge2;
        lastList.Entries[4] = default;
        lastList.Entries[5] = &edge;
        lastList.Count = 6;
        check(MinimapPlacement(layers, target, 4, top: false, out saved, out bottom, out done) &&
            !done && bottom.Before.Id == peer.Id && bottom.After == default &&
            saved.Target == target && saved.OriginalLayerIndex == 4 - offset &&
            saved.OriginalPlace.Layer == 4 && saved.OriginalPlace.Before.Id == hud.Id &&
            saved.OriginalPlace.After.Id == after.Id, "sparse lists preserve both valid minimap neighbors" + label);
        check(MinimapPlacement(layers, target, 4, top: true, out _, out top, out done) &&
            !done && top.Before == default && top.After.Id == gauge.Id,
            "always precede all gauges despite holes in the final list" + label);
        check(!MinimapPlacement(layers, target with { Address = (nint)(&after) }, 4, top: false, out _, out _, out _),
            "same minimap ID with a different address is not sufficient" + label);
        map.Flags198 = 2u << 16;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "reject a minimap whose own depth is stale" + label);
        map.Flags198 = 4u << 16;
        normal.Entries[4] = &map;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "reject duplicate minimap in source" + label);
        normal.Entries[4] = default;
        third.Entries[1] = &map;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "a second minimap reference in destination is not an unrelated stale entry" + label);
        replacement.Id = map.Id;
        replacement.Flags198 = 3u << 16;
        third.Entries[1] = &replacement;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "a recycled minimap ID in destination cannot be used as a neighbor" + label);
        third.Entries[1] = default;
        third.Count = 256;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "physical capacity, not the number of valid neighbors, limits cross-layer moves" + label);
        third.Count = 257;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "invalid minimap destination count" + label);
        third.Count = 3;
        normal.Count = 257;
        check(!MinimapPlacement(layers, target, 4, top: false, out _, out _, out _),
            "invalid minimap source count" + label);
        normal.Count = 6;

        // Simulate a bottom → top → original round trip without invoking the client.
        normal.Entries[3] = default;
        third.Entries[0] = &map;
        third.Entries[1] = &peer;
        map.Flags198 = 3u << 16;
        check(!AtMinimapEndpoint(layers, target, 3, top: false) &&
            MinimapPlacement(layers, target, 3, top: false, out _, out var sibling, out done) && !done &&
            sibling.Before.Id == peer.Id && sibling.After == default, "bottom must follow even a hidden sibling" + label);
        map.DrawOrderIndex = 270;
        peer.DrawOrderIndex = 300;
        peer.Alpha = 255;
        peer.Flags1A1 = 1;
        peer.AppliedVisibilityState = peer.VisibilityState =
            AtkUnitBaseVisibilityState.Show | AtkUnitBaseVisibilityState.TransitionComplete;
        "_PartyList\0"u8.CopyTo(peer.Name);
        check(MinimapPlacement(layers, target, 3, top: false, out _, out var reorder, out done) && !done &&
            reorder.Before.Id == peer.Id && reorder.After == default, "bottom stays at the list end regardless of the diagnostic index" + label);
        peer.DrawOrderIndex = 260;
        third.Entries[0] = &peer;
        third.Entries[1] = &map;
        check(MinimapPlacement(layers, target, 3, top: false, out _, out _, out done) && done,
            "a trailing placeholder does not displace a bottom minimap" + label);
        check(MinimapPlacement(layers, target, 3, top: true, out var moved, out top, out done) &&
            !done && moved.OriginalPlace.Layer == 3 && moved.DestinationDepth == lastDepth &&
            top.Before == default && top.After.Id == gauge.Id,
            "move to the final list from depth three" + label);
        var owned = saved with { DestinationDepth = moved.DestinationDepth };
        third.Entries[1] = default;
        lastList.Entries[4] = &map;
        map.Flags198 = lastDepth << 16;
        check(!AtMinimapEndpoint(layers, target, lastDepth, top: true), "displaced minimap triggers a full check" + label);
        check(MinimapPlacement(layers, target, lastDepth, top: true, out _, out top, out done) && !done &&
            top.After.Id == gauge.Id && top.Before == default, "last layer alone is not first position" + label);
        lastList.Entries[4] = &gauge;
        lastList.Entries[0] = &map;
        check(AtMinimapEndpoint(layers, target, lastDepth, top: true) && !AtMinimapEndpoint(layers, target, 4, top: true) &&
            !AtMinimapEndpoint(layers, target with { Id = 2 }, lastDepth, top: true) &&
            !AtMinimapEndpoint(layers, target with { Address = (nint)(&peer) }, lastDepth, top: true),
            "fast path validates depth, address and live minimap ID" + label);
        lastList.Count = 257;
        check(!AtMinimapEndpoint(layers, target, lastDepth, top: true), "an invalid list cannot confirm the final position" + label);
        lastList.Count = 6;
        lastList.Entries[0] = default;
        lastList.Entries[1] = &map;
        check(!AtMinimapEndpoint(layers, target, lastDepth, top: true) &&
            MinimapPlacement(layers, target, lastDepth, top: true, out _, out _, out done) && done,
            "a transient head slot falls back to validation without moving the minimap" + label);
        lastList.Entries[1] = default;
        lastList.Entries[0] = &map;
        check(MinimapPlacement(layers, target, lastDepth, top: true, out _, out _, out done) && done,
            "already in the first slot of the final list" + label);
        check(!AtMinimapEndpoint(layers, target, lastDepth, top: false) &&
            MinimapPlacement(layers, target, lastDepth, top: false, out _, out bottom, out done) && !done &&
            bottom.Layer == 3 && bottom.Before.Id == peer.Id && bottom.After == default,
            "switch from top to bottom physically leaves the final list" + label);
        map.DrawOrderIndex = 0;
        gauge.Alpha = 255;
        gauge.Flags1A1 = 1;
        gauge.AppliedVisibilityState = gauge.VisibilityState =
            AtkUnitBaseVisibilityState.Show | AtkUnitBaseVisibilityState.TransitionComplete;
        gauge.DrawOrderIndex = 1;
        check(InspectIndices(layers, &map).Later == 2, "visibility audit includes a gauge and the foreground" + label);
        map.DrawOrderIndex = 7;
        check(InspectIndices(layers, &map).Earlier == 1, "audit reports an earlier gauge without raising the map" + label);
        gauge.DrawOrderIndex = ushort.MaxValue;
        check(InspectIndices(layers, &map).Unknown == 1, "invalid draw order is reported separately" + label);
        map.DrawOrderIndex = 0;
        // At a zone transition the old plugin may be unable to restore before
        // unload. A new load must recover only the same live minimap.
        var packed = PackMinimap(owned, 31);
        var resumed = ResumeMinimap(layers, target, lastDepth, 31, packed, false);
        check(resumed == owned && MinimapRestore(layers, resumed!, out var restored) && restored == saved.OriginalPlace,
            "hot reload while fading preserves the original ordinary layer and neighbors" + label);
        check(ResumeMinimap(layers, target, lastDepth, 33, packed, false) == null &&
            ResumeMinimap(layers, target with { Id = 11 }, lastDepth, 31, packed, true) == null &&
            ResumeMinimap(layers, target, lastDepth, 31, [], true) == null &&
            ResumeMinimap(layers, target, lastDepth, 31, null, false) == null,
            "never adopt a stale parent, another addon, invalid hand-off or unowned original" + label);
        var legacy = ResumeMinimap(layers, target, lastDepth, 31, null, true);
        check(legacy != null && MinimapRestore(layers, legacy, out var fallback) &&
            fallback == new Place(4, default, default), "pre-upgrade depth restored without guessing sibling IDs" + label);

        for (int k = 5; k < lastDepth; k++)
        {
            ref var intermediate = ref layers[k - offset];
            lastList.Entries[0] = default;
            intermediate.Entries[0] = &map;
            intermediate.Count = 1;
            map.Flags198 = (uint)k << 16;
            check(MinimapPlacement(layers, target, (uint)k, top: true, out _, out var last, out done) && !done &&
                last.Layer == lastDepth && last.After.Id == gauge2.Id, "no intermediate depth counts as top " + k + label);
            if (k is 5 or 6)
            {
                var old = saved with { DestinationDepth = (uint)k };
                check(ResumeMinimap(layers, target, (uint)k, 31, PackMinimap(old, 31), false) == old,
                    "recover prior minimap release across hot reload" + label);
            }
            intermediate.Entries[0] = default;
            intermediate.Count = 0;
        }
        lastList.Entries[0] = &map;
        map.Flags198 = lastDepth << 16;
        check(MinimapRestore(layers, owned, out var restore) && restore == saved.OriginalPlace &&
            restore.Layer == 4 && restore.Before.Id == hud.Id && restore.After.Id == after.Id,
            "restoring the minimap after two moves uses its initial native neighbors" + label);
        replacement.Id = hud.Id;
        replacement.Flags198 = 4u << 16;
        normal.Entries[0] = &replacement;
        check(MinimapRestore(layers, owned, out restore) && restore.Before == default && restore.After.Id == after.Id,
            "ignore a recycled original minimap neighbor and retain its surviving sibling" + label);
        normal.Count = 256;
        check(!MinimapRestore(layers, owned, out _), "reject a full original layer during restore" + label);
        normal.Count = 6;
        check(!MinimapRestore(layers, saved, out _), "reject a stale saved destination depth" + label);
        map.Id++;
        check(!MinimapRestore(layers, owned, out _), "refuse to restore a replaced minimap" + label);
    }

    private static void CheckPanelLayers(Action<bool, string> check, int firstDepth)
    {
        var storage = new AtkUnitManager[1];
        var layers = storage[0].DepthLayers;
        ref var normal = ref layers[4 - firstDepth];
        ref var raised = ref layers[5 - firstDepth];
        AtkUnitBase quick = default, chat = default, sibling = default;
        quick.Id = 21;
        chat.Id = 22;
        sibling.Id = 23;
        quick.Flags198 = chat.Flags198 = 4u << 16;
        sibling.Flags198 = 5u << 16;
        "QuickPanel\0"u8.CopyTo(quick.Name);
        "ChatLog\0"u8.CopyTo(chat.Name);
        var panel = new Unit((nint)(&quick), quick.Id);
        normal.Entries[0] = &chat;
        normal.Entries[1] = &quick;
        normal.Count = 2;

        var label = $" (base {firstDepth})";
        check(CanChangeLayer(layers, panel, 4, 5), "Panel can enter vacant layer 5" + label);
        check(!CanChangeLayer(layers, new Unit(0, panel.Id), 4, 5) &&
            !CanChangeLayer(layers, new Unit(panel.Address, 0), 4, 5), "Reject null addresses or missing IDs" + label);
        check(!CanChangeLayer(layers, panel, 4, 4) && !CanChangeLayer(layers, panel, 4, 12) &&
            !CanChangeLayer(layers, panel, 4, 3), "No same-layer, system-layer or lower-layer requests" + label);
        check(!CanChangeLayer(layers, panel, 5, 4), "No restore before a successful raise" + label);
        check(!CanChangeLayer(layers[..(5 - firstDepth)], panel, 4, 5), "Destination index unavailable" + label);
        check(!CanChangeLayer(layers, new Unit(panel.Address, chat.Id), 4, 5),
            "Matching address with another ID is insufficient" + label);
        check(!CanChangeLayer(layers, new Unit((nint)(&chat), panel.Id), 4, 5),
            "Matching ID with another address is insufficient" + label);
        quick.Flags198 = 3u << 16;
        check(!CanChangeLayer(layers, panel, 4, 5), "Panel depth does not match the source list" + label);
        quick.Flags198 = 4u << 16;
        normal.Count = 1;
        check(!CanChangeLayer(layers, panel, 4, 5), "Stale source entry outside count is ignored" + label);
        normal.Count = 257;
        check(!CanChangeLayer(layers, panel, 4, 5), "Invalid source count" + label);
        normal.Count = 2;
        normal.Entries[0] = &quick;
        check(!CanChangeLayer(layers, panel, 4, 5), "Ambiguous duplicate in source" + label);
        normal.Entries[0] = &chat;
        raised.Count = 1;
        check(!CanChangeLayer(layers, panel, 4, 5), "Incomplete destination entry" + label);
        raised.Entries[0] = &quick;
        check(!CanChangeLayer(layers, panel, 4, 5), "Panel present in both lists" + label);
        raised.Entries[0] = &sibling;
        check(CanChangeLayer(layers, panel, 4, 5), "Destination may contain another unit" + label);
        raised.Count = 256;
        check(!CanChangeLayer(layers, panel, 4, 5), "Destination at capacity" + label);
        raised.Count = 257;
        check(!CanChangeLayer(layers, panel, 4, 5), "Invalid destination count" + label);

        normal.Count = 1;
        raised.Entries[1] = &quick;
        raised.Count = 2;
        quick.Flags198 = 5u << 16;
        check(CanChangeLayer(layers, panel, 5, 4), "A verified panel may return to layer 4" + label);
        check(!CanChangeLayer(layers, panel, 5, 6) && !CanChangeLayer(layers, panel, 4, 5),
            "No second layer raise" + label);
        normal.Count = 2;
        check(!CanChangeLayer(layers, panel, 5, 4), "Skip restore if panel also appears at depth 4" + label);
        normal.Count = 256;
        check(!CanChangeLayer(layers, panel, 5, 4), "No space for a restore" + label);
    }
}
#endif
