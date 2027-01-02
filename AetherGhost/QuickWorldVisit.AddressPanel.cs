using Dalamud.Bindings.ImGui;

namespace LocalToolkit;

internal sealed partial class QuickWorldVisit
{
    // Keep the address in this panel only. A saved server is never inferred
    // from a previous visit after changing characters.
    private ulong addressOwner;
    private uint addressWorld;
    private int addressCity, addressWard = 1, addressPlot = 1;
    private string worldSearch = "";

    private void DrawAddressPanel()
    {
        var em = ImGui.GetFontSize();
        if (addressOwner != player.ContentId)
        {
            addressOwner = player.ContentId;
            addressWorld = 0;
            addressWard = addressPlot = 1;
            addressCity = Math.Max(0, Array.FindIndex(HousingDistrict.All,
                d => d.CityZone == client.TerritoryType || d.Zone == client.TerritoryType));
            worldSearch = "";
        }
        var here = player.CurrentWorld.RowId;
        var world = worlds.FirstOrDefault(w => w.Id == (addressWorld == 0 ? here : addressWorld));
        var width = Math.Min(em * 24, Math.Max(9 * em, ImGui.GetContentRegionAvail().X - 7 * em));
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("服务器", addressWorld == 0 ? $"当前服 · {world.Name}" : world.Label))
        {
            try
            {
                if (ImGui.IsWindowAppearing()) worldSearch = "";
                ImGui.SetNextItemWidth(-1);
                ImGui.InputTextWithHint("##houseWorldSearch", "搜索服名、大区或编号", ref worldSearch, 32);
                if (ImGui.Selectable($"当前服 · {Name(here)}", addressWorld == 0)) addressWorld = 0;
                foreach (var server in worlds)
                {
                    if (!server.Label.Contains(worldSearch.Trim(), StringComparison.Ordinal) &&
                        CrystalKey(server.Id) != worldSearch.Trim()) continue;
                    if (ImGui.Selectable(server.Label, addressWorld == server.Id)) addressWorld = server.Id;
                }
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.SetNextItemWidth(width);
        if (ImGui.BeginCombo("主城与住宅区", HousingDistrict.All[addressCity].Label))
        {
            try
            {
                for (var i = 0; i < HousingDistrict.All.Length; i++)
                    if (ImGui.Selectable(HousingDistrict.All[i].Label, i == addressCity)) addressCity = i;
            }
            finally { ImGui.EndCombo(); }
        }
        ImGui.SetNextItemWidth(em * 7);
        ImGui.InputInt("区号", ref addressWard, 1, 5);
        if (ImGui.GetContentRegionAvail().X > 22 * em) ImGui.SameLine();
        ImGui.SetNextItemWidth(em * 7);
        ImGui.InputInt("房号", ref addressPlot, 1, 5);
        var address = new HousingAddress(world, HousingDistrict.All[addressCity], addressWard, addressPlot);
        ImGui.Separator();
        if (address.Valid)
        {
            ImGui.TextColored(ToolboxUi.Accent, $"{address.Label} · {(address.Division == 1 ? "普通区" : "扩建区")}");
            ImGui.TextWrapped(world.Id == here ? "已在目标服务器。" : "将先跨服，到达后再前往指定住宅区。");
        }
        else ImGui.TextWrapped("请选择有效服务器，区号为 1–30，房号为 1–60。");
        ImGui.BeginDisabled(!address.Valid);
        try { if (ImGui.Button("前往房屋门外")) RequestHouse(address); }
        finally { ImGui.EndDisabled(); }
        ImGui.TextWrapped("优先使用探路者，费用上限由探路者设置。组队、不许付款或探路者不可用时，改用 SPARROW 和游戏内交通。31–60 号位于扩建区。只到门外，不进屋。");
    }
}
