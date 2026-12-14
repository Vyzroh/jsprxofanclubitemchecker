using System.Text.Json.Serialization;

namespace PoB2Overlay.Models;

public sealed record TextSpan(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("color")] string Color
);

public sealed record CardLine(
    [property: JsonPropertyName("size")] int Size,
    [property: JsonPropertyName("center")] bool Center,
    [property: JsonPropertyName("spans")] IReadOnlyList<TextSpan> Spans,
    [property: JsonPropertyName("block")] int? Block = null
);

public sealed record CardSection(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("lines")] IReadOnlyList<CardLine> Lines
);

public sealed record ItemCardDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("baseName")] string BaseName,
    [property: JsonPropertyName("itemClass")] string ItemClass,
    [property: JsonPropertyName("rarity")] string Rarity,
    [property: JsonPropertyName("unidentified")] bool Unidentified,
    [property: JsonPropertyName("corrupted")] bool Corrupted,
    [property: JsonPropertyName("quality")] int Quality,
    [property: JsonPropertyName("unparsedModCount")] int UnparsedModCount,
    [property: JsonPropertyName("sections")] IReadOnlyList<CardSection> Sections
);

public sealed record ReplacedItemDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("rarity")] string Rarity
);

public sealed record SidebarStatDto(
    [property: JsonPropertyName("group")] string Group,
    [property: JsonPropertyName("key")] string Key,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("before")] string Before,
    [property: JsonPropertyName("after")] string After,
    [property: JsonPropertyName("deltaText")] string DeltaText,
    [property: JsonPropertyName("polarity")] string Polarity,
    [property: JsonPropertyName("labelColor")] string LabelColor,
    [property: JsonPropertyName("valueColor")] string ValueColor
);

public sealed record SlotCandidateDto(
    [property: JsonPropertyName("slotName")] string SlotName,
    [property: JsonPropertyName("slotLabel")] string SlotLabel,
    [property: JsonPropertyName("isBest")] bool IsBest,
    [property: JsonPropertyName("replacedItem")] ReplacedItemDto? ReplacedItem,
    [property: JsonPropertyName("displacedOffhand")] string? DisplacedOffhand,
    [property: JsonPropertyName("tooltipHeader")] string TooltipHeader,
    [property: JsonPropertyName("tooltipDiffLines")] IReadOnlyList<CardLine> TooltipDiffLines,
    [property: JsonPropertyName("sidebarStats")] IReadOnlyList<SidebarStatDto> SidebarStats,
    [property: JsonPropertyName("emptySlotWarning")] string? EmptySlotWarning = null,
    [property: JsonPropertyName("canEquip")] bool CanEquip = false
);

public sealed record LoadoutDto(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("treeSpecIndex")] int TreeSpecIndex,
    [property: JsonPropertyName("skillSetId")] int SkillSetId,
    [property: JsonPropertyName("itemSetId")] int ItemSetId,
    [property: JsonPropertyName("configSetId")] int ConfigSetId
);

public sealed record SkillOptionDto(
    [property: JsonPropertyName("index")] int Index,
    [property: JsonPropertyName("label")] string Label
);

public sealed record BuildMetaDto(
    [property: JsonPropertyName("buildName")] string BuildName,
    [property: JsonPropertyName("hasCustomBuild")] bool HasCustomBuild,
    [property: JsonPropertyName("level")] int Level,
    [property: JsonPropertyName("className")] string ClassName,
    [property: JsonPropertyName("ascendClassName")] string AscendClassName,
    [property: JsonPropertyName("weaponSet")] int WeaponSet,
    [property: JsonPropertyName("weaponSetCount")] int WeaponSetCount,
    [property: JsonPropertyName("useSecondWeaponSet")] bool UseSecondWeaponSet,
    [property: JsonPropertyName("mainSocketGroup")] int MainSocketGroup,
    [property: JsonPropertyName("skills")] IReadOnlyList<SkillOptionDto> Skills,
    [property: JsonPropertyName("loadouts")] IReadOnlyList<LoadoutDto> Loadouts,
    [property: JsonPropertyName("activeLoadoutIndex")] int ActiveLoadoutIndex,
    [property: JsonPropertyName("qualityMode")] string QualityMode,
    [property: JsonPropertyName("equippedQualityMode")] string EquippedQualityMode = "actual"
);

public sealed record PingResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("treeVersion")] string? TreeVersion,
    [property: JsonPropertyName("hasCustomBuild")] bool HasCustomBuild,
    [property: JsonPropertyName("error")] string? Error = null
);

public sealed record LoadBuildResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("buildMeta")] BuildMetaDto? BuildMeta,
    [property: JsonPropertyName("baseStats")] IReadOnlyList<SidebarStatDto>? BaseStats,
    [property: JsonPropertyName("error")] string? Error = null
);

public sealed record ImportCharacterResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("xml")] string? Xml,
    [property: JsonPropertyName("buildMeta")] BuildMetaDto? BuildMeta,
    [property: JsonPropertyName("baseStats")] IReadOnlyList<SidebarStatDto>? BaseStats,
    [property: JsonPropertyName("error")] string? Error = null
);

public sealed record EvaluateItemResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("kind")] string? Kind,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("buildMeta")] BuildMetaDto? BuildMeta,
    [property: JsonPropertyName("itemCard")] ItemCardDto? ItemCard,
    [property: JsonPropertyName("baseStats")] IReadOnlyList<SidebarStatDto>? BaseStats,
    [property: JsonPropertyName("candidates")] IReadOnlyList<SlotCandidateDto>? Candidates,
    [property: JsonPropertyName("error")] string? Error = null
);

public sealed record SetContextRequest(
    [property: JsonPropertyName("loadoutIndex")] int? LoadoutIndex = null,
    [property: JsonPropertyName("weaponSet")] int? WeaponSet = null,
    [property: JsonPropertyName("useSecondWeaponSet")] bool? UseSecondWeaponSet = null,
    [property: JsonPropertyName("mainSocketGroup")] int? MainSocketGroup = null,
    [property: JsonPropertyName("qualityMode")] string? QualityMode = null,
    [property: JsonPropertyName("equippedQualityMode")] string? EquippedQualityMode = null
);

public sealed record SetContextResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("buildMeta")] BuildMetaDto? BuildMeta,
    [property: JsonPropertyName("baseStats")] IReadOnlyList<SidebarStatDto>? BaseStats,
    [property: JsonPropertyName("evaluation")] EvaluateItemResponse? Evaluation,
    [property: JsonPropertyName("error")] string? Error = null
);

public sealed record EquipItemResponse(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("xml")] string? Xml,
    [property: JsonPropertyName("slotName")] string? SlotName,
    [property: JsonPropertyName("slotLabel")] string? SlotLabel,
    [property: JsonPropertyName("itemName")] string? ItemName,
    [property: JsonPropertyName("alsoEquipped")] string? AlsoEquipped,
    [property: JsonPropertyName("evaluation")] EvaluateItemResponse? Evaluation,
    [property: JsonPropertyName("error")] string? Error = null
);

public sealed record HostEnvelope(
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("payload")] EvaluateItemResponse? Payload = null,
    [property: JsonPropertyName("buildMeta")] BuildMetaDto? BuildMeta = null,
    [property: JsonPropertyName("showChangedOnly")] bool ShowChangedOnly = false,
    [property: JsonPropertyName("uipiWarning")] bool UipiWarning = false,
    [property: JsonPropertyName("level")] string? Level = null,
    [property: JsonPropertyName("title")] string? Title = null,
    [property: JsonPropertyName("detail")] string? Detail = null,
    [property: JsonPropertyName("autoHideMs")] int AutoHideMs = 0,
    [property: JsonPropertyName("notice")] string? Notice = null,
    [property: JsonPropertyName("selectedSlot")] string? SelectedSlot = null,
    [property: JsonPropertyName("positiveColor")] string? PositiveColor = null,
    [property: JsonPropertyName("negativeColor")] string? NegativeColor = null,
    [property: JsonPropertyName("hotkeyLabel")] string? HotkeyLabel = null
);
