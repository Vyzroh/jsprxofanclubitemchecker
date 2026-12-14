using System.Diagnostics;
using PoB2Overlay.Engine;
using PoB2Overlay.Models;
using Xunit;

namespace PoB2Overlay.Tests;

[CollectionDefinition("LuaWorker", DisableParallelization = true)]
public sealed class LuaWorkerCollection : ICollectionFixture<LuaWorkerFixture> { }

public sealed class LuaWorkerFixture : IAsyncLifetime
{
    public LuaEngineWorker Worker { get; private set; } = null!;

    public Task InitializeAsync()
    {
        var paths = PathResolver.Resolve(null, AppContext.BaseDirectory);
        Worker = new LuaEngineWorker(paths);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (Worker is not null)
        {
            await Worker.DisposeAsync();
        }
    }
}

[Collection("LuaWorker")]
public sealed class LuaEngineWorkerTests
{
    private readonly LuaWorkerFixture _fixture;

    private const string SampleBuildXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <PathOfBuilding2>
          <Build level="85" targetVersion="0_1" className="Monk" ascendClassName="Invoker" mainSocketGroup="1"/>
          <Tree activeSpec="1">
            <Spec title="Default" treeVersion="0_1" classId="0" ascendClassId="1" nodes=""/>
          </Tree>
          <Skills activeSkillSet="1">
            <SkillSet id="1" title="Default">
              <Skill enabled="true" mainActiveSkill="1">
                <Gem nameSpec="Ice Strike" level="20" quality="0" enabled="true"/>
              </Skill>
            </SkillSet>
          </Skills>
          <Items activeItemSet="1">
            <Item id="1">Rarity: RARE
        Bramble Finger
        Gold Ring
        Item Level: 75
        Implicits: 1
        10% increased Rarity of Items found
        +40 to maximum Life
        +15% to Fire Resistance</Item>
            <ItemSet id="1" title="Default" weaponSet="1">
              <Slot name="Ring 1" itemId="1"/>
            </ItemSet>
          </Items>
          <Config activeConfigSet="1">
            <ConfigSet id="1" title="Default"/>
          </Config>
        </PathOfBuilding2>
        """;

    private const string SampleRingRaw = """
        Item Class: Rings
        Rarity: RARE
        Doom Band
        Ruby Ring
        Item Level: 75
        +25% to Fire Resistance
        +75 to maximum Life
        +35% to Cold Resistance
        """;

    public LuaEngineWorkerTests(LuaWorkerFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task BootsHeadlessPob2_AndRespondsToPing()
    {
        var ping = await _fixture.Worker.PingAsync();
        Assert.True(ping.Ok, ping.Error);
        Assert.False(string.IsNullOrWhiteSpace(ping.Version));
        Assert.False(string.IsNullOrWhiteSpace(ping.TreeVersion));
    }

    [Fact]
    public async Task EvaluatesEquippableAndNonEquippablePoE2Items()
    {
        var loaded = await _fixture.Worker.LoadBuildXmlAsync(SampleBuildXml, "MonkSample");
        Assert.True(loaded.Ok, loaded.Error);

        var ringRes = await _fixture.Worker.EvaluateItemAsync(SampleRingRaw, "actual");
        Assert.True(ringRes.Ok, ringRes.Error);
        Assert.Equal("equippable", ringRes.Kind);
        Assert.NotNull(ringRes.Candidates);
        Assert.True(ringRes.Candidates!.Count >= 2);
        var keys = ringRes.Candidates[0].SidebarStats.Select(s => s.Key).ToHashSet();
        Assert.Contains("Spirit", keys);
        Assert.Contains("Life", keys);

        var currRes = await _fixture.Worker.EvaluateItemAsync(
            "Item Class: Stackable Currency\nRarity: CURRENCY\nExalted Orb\nStack Size: 1/20",
            "actual");
        Assert.True(currRes.Ok, currRes.Error);
        Assert.Equal("non_equippable", currRes.Kind);
    }

    [Fact]
    public async Task ReturnsSortedMultiSlotCandidates_AndSwitchesContext()
    {
        await _fixture.Worker.LoadBuildXmlAsync(SampleBuildXml, "MonkSort");
        var res = await _fixture.Worker.EvaluateItemAsync(SampleRingRaw, "actual");
        Assert.True(res.Ok, res.Error);
        Assert.NotNull(res.Candidates);
        Assert.Equal("Ring 2", res.Candidates![0].SlotName);
        Assert.True(res.Candidates[0].IsBest);

        var ctx = await _fixture.Worker.SetContextAsync(new SetContextRequest(WeaponSet: 2, QualityMode: "normalise20"));
        Assert.True(ctx.Ok, ctx.Error);
        Assert.NotNull(ctx.BuildMeta);
        Assert.Equal(2, ctx.BuildMeta!.WeaponSet);
        Assert.True(ctx.BuildMeta.UseSecondWeaponSet);
        Assert.Equal("normalise20", ctx.BuildMeta.QualityMode);
    }

    [Fact]
    public async Task WarmItemEvaluation_CompletesUnder100Milliseconds()
    {
        await _fixture.Worker.LoadBuildXmlAsync(SampleBuildXml, "MonkPerf");
        await _fixture.Worker.EvaluateItemAsync(SampleRingRaw, "actual");

        var timingsMs = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            var res = await _fixture.Worker.EvaluateItemAsync(SampleRingRaw, "actual");
            sw.Stop();
            Assert.True(res.Ok, res.Error);
            timingsMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        timingsMs.Sort();
        double medianMs = timingsMs[timingsMs.Count / 2];
        Assert.True(medianMs < 100.0, $"Median warm evaluation took {medianMs:F2} ms");
    }
}
