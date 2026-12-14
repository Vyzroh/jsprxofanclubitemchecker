using PoB2Overlay.Engine;
using PoB2Overlay.Models;

namespace PoB2Overlay.Tests;

internal sealed class FakeLuaWorker : ILuaEngineWorker
{
    private int _loadCount;

    public int LoadCount => Volatile.Read(ref _loadCount);
    public string? LastXml { get; private set; }
    public string? LastBuildName { get; private set; }
    public int? LastSavedLoadoutIndex { get; private set; }
    public string? LastCharacterJson { get; private set; }

    private static BuildMetaDto Meta(string buildName, int? loadout)
        => new(buildName, true, 88, "Monk", "Invoker", 1, 2, false, 1,
            Array.Empty<SkillOptionDto>(), Array.Empty<LoadoutDto>(), loadout ?? 1, "actual");

    public Task<PingResponse> PingAsync(CancellationToken ct = default)
        => Task.FromResult(new PingResponse(true, "0.1", "0_1", true));

    public Task<LoadBuildResponse> LoadBuildXmlAsync(string xml, string buildName, int? savedLoadoutIndex = null, CancellationToken ct = default)
    {
        Interlocked.Increment(ref _loadCount);
        LastXml = xml;
        LastBuildName = buildName;
        LastSavedLoadoutIndex = savedLoadoutIndex;
        return Task.FromResult(new LoadBuildResponse(true, Meta(buildName, savedLoadoutIndex), Array.Empty<SidebarStatDto>()));
    }

    public Task<ImportCharacterResponse> ImportCharacterJsonAsync(string characterJson, string buildName, CancellationToken ct = default)
    {
        LastCharacterJson = characterJson;
        LastBuildName = buildName;
        string xml = $"<PathOfBuilding2><Build level=\"88\" className=\"Monk\"/><!-- {buildName} --></PathOfBuilding2>";
        return Task.FromResult(new ImportCharacterResponse(true, xml, Meta(buildName, null), Array.Empty<SidebarStatDto>()));
    }

    public Task<EvaluateItemResponse> EvaluateItemAsync(string rawItemText, string qualityMode = "actual", CancellationToken ct = default, string equippedQualityMode = "actual")
        => throw new NotSupportedException();

    public Task<SetContextResponse> SetContextAsync(SetContextRequest request, CancellationToken ct = default)
        => throw new NotSupportedException();

    public const string EquippedXml = "<PathOfBuilding2><Build level=\"88\" className=\"Monk\"/><!-- equipped --></PathOfBuilding2>";

    public bool FailEquip { get; set; }

    public Task<EquipItemResponse> EquipItemAsync(string rawItemText, string slotName, CancellationToken ct = default)
        => Task.FromResult(FailEquip
            ? new EquipItemResponse(false, null, null, null, null, null, null, "no fit")
            : new EquipItemResponse(true, EquippedXml, slotName, slotName, "Test Bow", null, null));

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
