using System.Text.Json;
using PoB2Overlay.Models;
using Xunit;

namespace PoB2Overlay.Tests;

[Collection("LuaWorker")]
public sealed class WebAssetsContractTests
{
    private readonly LuaWorkerFixture _fixture;

    private const string LinkedLoadoutsXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <PathOfBuilding2>
          <Build level="85" targetVersion="0_1" className="Monk" ascendClassName="Invoker" mainSocketGroup="1"/>
          <Tree activeSpec="1">
            <Spec title="Act 1-3 {1}" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
            <Spec title="Endgame {2}" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
          </Tree>
          <Skills activeSkillSet="1">
            <SkillSet id="1" title="Act Skills {1}">
              <Skill enabled="true" mainActiveSkill="1"><Gem nameSpec="Ice Strike" level="5" quality="0" enabled="true"/></Skill>
            </SkillSet>
            <SkillSet id="2" title="Endgame Skills {2}">
              <Skill enabled="true" mainActiveSkill="1"><Gem nameSpec="Tempest Flurry" level="20" quality="20" enabled="true"/></Skill>
            </SkillSet>
          </Skills>
          <Items activeItemSet="1">
            <ItemSet id="1" title="Act Items {1}" weaponSet="1"/>
            <ItemSet id="2" title="Endgame Items {2}" weaponSet="1"/>
          </Items>
          <Config activeConfigSet="1">
            <ConfigSet id="1" title="Act Config {1}"/>
            <ConfigSet id="2" title="Endgame Config {2}"/>
          </Config>
        </PathOfBuilding2>
        """;

    public WebAssetsContractTests(LuaWorkerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public void WwwrootAssets_CopiedToOutput_AndContainRequiredIdsAndMessageHandlers()
    {
        string wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        string htmlPath = Path.Combine(wwwroot, "index.html");
        string cssPath = Path.Combine(wwwroot, "styles.css");
        string jsPath = Path.Combine(wwwroot, "app.js");

        Assert.True(File.Exists(htmlPath), $"Missing {htmlPath}");
        Assert.True(File.Exists(cssPath), $"Missing {cssPath}");
        Assert.True(File.Exists(jsPath), $"Missing {jsPath}");

        string html = File.ReadAllText(htmlPath);
        string js = File.ReadAllText(jsPath);

        Assert.Contains("id=\"panel-sidebar\"", html);
        Assert.Contains("id=\"panel-item\"", html);
        Assert.Contains("id=\"loadout-select\"", html);
        Assert.Contains("id=\"skill-select\"", html);
        Assert.Contains("id=\"slot-tabs\"", html);
        Assert.DoesNotContain("<select", html, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("evaluation", js);
        Assert.Contains("cycle_slot", js);
        Assert.Contains("set_context", js);
        Assert.Contains("equip_item", js);
        Assert.Contains("emptySlotWarning", js);
        Assert.Contains("canEquip", js);
        Assert.Contains("id=\"settings-btn\"", html);
        Assert.Contains("open_settings", js);
        Assert.Contains("--pos-green", js);
        Assert.Contains("--neg-red", js);
    }

    [Fact]
    public async Task HostToWebViewEnvelope_SerializesRealPoB2Evaluation_WithLoadoutsAndColorSpans()
    {
        await _fixture.Worker.LoadBuildXmlAsync(LinkedLoadoutsXml, "InvokerGuide");
        var eval = await _fixture.Worker.EvaluateItemAsync(
            "Item Class: Boots\nRarity: RARE\nEmpyrean March\nPious Leggings\nQuality: +20%\nArmour: 182\nEnergy Shield: 50\n+14 to maximum Mana\n+25% to Fire Resistance",
            "actual");

        var envelope = new HostEnvelope("evaluation", Payload: eval, ShowChangedOnly: false, UipiWarning: false);
        string json = JsonSerializer.Serialize(envelope);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("evaluation", root.GetProperty("type").GetString());
        var payload = root.GetProperty("payload");
        Assert.Equal("equippable", payload.GetProperty("kind").GetString());
        Assert.Equal(2, payload.GetProperty("buildMeta").GetProperty("loadouts").GetArrayLength());
        Assert.True(payload.GetProperty("itemCard").GetProperty("sections").GetArrayLength() > 0);
        Assert.True(payload.GetProperty("candidates").GetArrayLength() > 0);
        Assert.Contains("is empty in the loaded build", payload.GetProperty("candidates")[0].GetProperty("emptySlotWarning").GetString());
    }
}
