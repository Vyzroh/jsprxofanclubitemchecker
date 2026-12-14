-- Path of Building (PoE2) Standalone Overlay Headless Bridge
-- Self-contained script; does not modify any upstream PoB2 source file.

_G.arg = _G.arg or {}

package.path = "./?.lua;../runtime/lua/?.lua;../runtime/lua/?/init.lua;" .. package.path
package.cpath = "../runtime/?.dll;" .. package.cpath

-- Prevent headless startup prompts from blocking on stdin
io.read = function()
	return ""
end

dofile("HeadlessWrapper.lua")

if __mainObject__ then
	__mainObject__.devMode = true
end
if launch then
	launch.devMode = true
end

local dkjson = require("dkjson")
local ffi = require("ffi")

local _startupError = __mainObject__ and __mainObject__.promptMsg or nil

local function resolvePobVersion()
	if launch and launch.versionNumber and launch.versionNumber ~= "?" and launch.versionNumber ~= "" then
		return launch.versionNumber
	end
	for _, relPath in ipairs({ "manifest.xml", "../manifest.xml" }) do
		local f = io.open(relPath, "r")
		if f then
			local content = f:read("*a")
			f:close()
			local ver = content and content:match('<Version[^>]-number="([^"]+)"')
			if ver and ver ~= "" then
				if launch then
					launch.versionNumber = ver
				end
				return ver
			end
		end
	end
	return (launch and launch.versionNumber and launch.versionNumber ~= "?") and launch.versionNumber or "unknown"
end

-- Bind runtime/zlib1.dll so Inflate/Deflate support both zlib (share codes) and gzip (PoB2 internal data)
ffi.cdef[[
typedef struct z_stream_s {
	const uint8_t *next_in;
	uint32_t avail_in;
	uint32_t total_in;
	uint8_t *next_out;
	uint32_t avail_out;
	uint32_t total_out;
	const char *msg;
	void *state;
	void *zalloc;
	void *zfree;
	void *opaque;
	int data_type;
	uint32_t adler;
	uint32_t reserved;
} z_stream;

const char *zlibVersion(void);
int inflateInit2_(z_stream *strm, int windowBits, const char *version, int stream_size);
int inflate(z_stream *strm, int flush);
int inflateEnd(z_stream *strm);
int deflateInit2_(z_stream *strm, int level, int method, int windowBits, int memLevel, int strategy, const char *version, int stream_size);
int deflate(z_stream *strm, int flush);
int deflateEnd(z_stream *strm);
]]

local zlib = ffi.load("../runtime/zlib1.dll")
local Z_OK = 0
local Z_STREAM_END = 1
local Z_NO_FLUSH = 0
local Z_FINISH = 4
local Z_DEFLATED = 8
local Z_DEFAULT_STRATEGY = 0

function Inflate(data)
	if not data or #data == 0 then
		return ""
	end
	local strm = ffi.new("z_stream")
	strm.next_in = ffi.cast("const uint8_t *", data)
	strm.avail_in = #data

	-- 15 + 32 enables automatic Zlib and Gzip header detection
	local rc = zlib.inflateInit2_(strm, 15 + 32, zlib.zlibVersion(), ffi.sizeof("z_stream"))
	if rc ~= Z_OK then
		return nil, "inflateInit2_ failed: " .. tostring(rc)
	end

	local chunks = {}
	local outSize = 65536
	local outBuf = ffi.new("uint8_t[?]", outSize)
	while true do
		strm.next_out = outBuf
		strm.avail_out = outSize
		rc = zlib.inflate(strm, Z_NO_FLUSH)
		local produced = outSize - strm.avail_out
		if produced > 0 then
			chunks[#chunks + 1] = ffi.string(outBuf, produced)
		end
		if rc == Z_STREAM_END then
			break
		elseif rc ~= Z_OK then
			zlib.inflateEnd(strm)
			return nil, "inflate failed: " .. tostring(rc)
		end
	end
	zlib.inflateEnd(strm)
	return table.concat(chunks)
end

function Deflate(data, isGzip)
	data = data or ""
	local strm = ffi.new("z_stream")
	strm.next_in = ffi.cast("const uint8_t *", data)
	strm.avail_in = #data

	local windowBits = isGzip and (15 + 16) or 15
	local rc = zlib.deflateInit2_(strm, 6, Z_DEFLATED, windowBits, 8, Z_DEFAULT_STRATEGY, zlib.zlibVersion(), ffi.sizeof("z_stream"))
	if rc ~= Z_OK then
		return nil, "deflateInit2_ failed: " .. tostring(rc)
	end

	local chunks = {}
	local outSize = math.max(1024, #data + 128)
	local outBuf = ffi.new("uint8_t[?]", outSize)
	while true do
		strm.next_out = outBuf
		strm.avail_out = outSize
		rc = zlib.deflate(strm, Z_FINISH)
		local produced = outSize - strm.avail_out
		if produced > 0 then
			chunks[#chunks + 1] = ffi.string(outBuf, produced)
		end
		if rc == Z_STREAM_END then
			break
		elseif rc ~= Z_OK then
			zlib.deflateEnd(strm)
			return nil, "deflate failed: " .. tostring(rc)
		end
	end
	zlib.deflateEnd(strm)
	return table.concat(chunks)
end

-- Initialize fallback empty build on startup
newBuild()

local state = {
	hasCustomBuild = false,
	buildName = "New Build",
	qualityMode = "actual",
	equippedQualityMode = "actual",
	lastItemRaw = nil,
}

local function isValidQualityMode(mode)
	return mode == "actual" or mode == "normalise20"
end

-- Returns a copy of an equipped item raised to 20% quality, or nil when that changes nothing.
-- Item:NormaliseQuality() is not used here because it skips any item with a Unique ID,
-- which is every item in a build imported from the game.
local function normalisedEquippedCopy(selItem)
	if not selItem or not selItem.base or not selItem.base.quality or selItem.corrupted or selItem.mirrored
		or selItem.base.type == "Charm" then
		return nil
	end
	local target = math.min(selItem.base.quality, (main and main.defaultItemQuality) or 20)
	if (selItem.quality or 0) >= target then
		return nil
	end
	local ok, copy = pcall(function()
		local c = new("Item"):Item(selItem:BuildRaw())
		c.quality = target
		c:BuildModList()
		return c
	end)
	if not ok or not copy or not copy.base or (copy.quality or 0) == (selItem.quality or 0) then
		return nil
	end
	return copy
end

local SHORT_COLORS = {
	["0"] = "#000000",
	["1"] = "#FF0000",
	["2"] = "#00FF00",
	["3"] = "#0000FF",
	["4"] = "#FFFF00",
	["5"] = "#FF00FF",
	["6"] = "#00FFFF",
	["7"] = "#FFFFFF",
	["8"] = "#B2B2B2",
	["9"] = "#666666",
}

local function parseColorSpans(text)
	local spans = {}
	if not text or text == "" then
		return spans
	end
	local currentColor = "#FFFFFF"
	local i = 1
	local len = #text
	local bufStart = 1

	local function flush(stopIdx)
		if stopIdx >= bufStart then
			spans[#spans + 1] = {
				text = text:sub(bufStart, stopIdx),
				color = currentColor,
			}
		end
	end

	while i <= len do
		if text:sub(i, i) == "^" and i < len then
			local nextChar = text:sub(i + 1, i + 1)
			if nextChar == "x" and i + 7 <= len then
				local hex = text:sub(i + 2, i + 7)
				if hex:match("^%x%x%x%x%x%x$") then
					flush(i - 1)
					currentColor = "#" .. hex:upper()
					i = i + 8
					bufStart = i
				else
					i = i + 1
				end
			elseif SHORT_COLORS[nextChar] then
				flush(i - 1)
				currentColor = SHORT_COLORS[nextChar]
				i = i + 2
				bufStart = i
			else
				i = i + 1
			end
		else
			i = i + 1
		end
	end
	flush(len)
	return spans
end

local function normalizeLineBreaks(text)
	if not text then
		return ""
	end
	return text:gsub("\r\n", "\n"):gsub("\r", "\n")
end

local function getLoadouts()
	local result = {}
	local activeIndex = 1
	if not build then
		return result, activeIndex
	end

	if build.SyncLoadouts then
		build:SyncLoadouts(true)
	end

	local ddList = build.controls and build.controls.buildLoadouts and build.controls.buildLoadouts.list or {}
	if ddList[1] == "^7^7Loadouts:" and #ddList >= 6 then
		for i = 2, #ddList - 4 do
			local rawName = ddList[i]
			local lo = build:GetLoadoutByName(rawName)
			if lo then
				result[#result + 1] = {
					index = #result + 1,
					name = StripEscapes(rawName),
					rawName = rawName,
					mode = "synced",
					treeSpecIndex = lo.specId or 1,
					skillSetId = lo.skillSetId or 1,
					itemSetId = lo.itemSetId or 1,
					configSetId = lo.configSetId or 1,
				}
			end
		end
		if #result >= 1 then
			local curSpec = build.treeTab and build.treeTab.activeSpec or 1
			local curSkill = build.skillsTab and build.skillsTab.activeSkillSetId or 1
			local curItem = build.itemsTab and build.itemsTab.activeItemSetId or 1
			local curConfig = build.configTab and build.configTab.activeConfigSetId or 1
			local matched = nil
			for idx, entry in ipairs(result) do
				if entry.treeSpecIndex == curSpec and entry.skillSetId == curSkill and entry.itemSetId == curItem and entry.configSetId == curConfig then
					matched = idx
					break
				end
			end
			if not matched then
				local sel = tonumber(build.activeLoadout) or 1
				if sel >= 1 and sel <= #result then
					matched = sel
				else
					matched = 1
				end
			end
			activeIndex = matched
			return result, activeIndex
		end
	end

	-- Fallback for unsynced multi-tree builds
	if build.treeTab and build.treeTab.specList and #build.treeTab.specList > 1 then
		for i, spec in ipairs(build.treeTab.specList) do
			result[#result + 1] = {
				index = i,
				name = StripEscapes(spec.title or ("Spec " .. i)),
				rawName = spec.title or ("Spec " .. i),
				mode = "tree_only",
				treeSpecIndex = i,
				skillSetId = build.skillsTab and build.skillsTab.activeSkillSetId or 1,
				itemSetId = build.itemsTab and build.itemsTab.activeItemSetId or 1,
				configSetId = build.configTab and build.configTab.activeConfigSetId or 1,
			}
		end
		activeIndex = build.treeTab.activeSpec or 1
	end
	return result, activeIndex
end

local function applyLoadout(index)
	local loadouts = getLoadouts()
	local target = loadouts[index]
	if not target then
		return false
	end
	if target.mode == "synced" then
		local lo = build:GetLoadoutByName(target.rawName)
		if lo then
			build:SetActiveLoadout(lo)
			return true
		end
	elseif target.mode == "tree_only" then
		build.treeTab:SetActiveSpec(target.treeSpecIndex, true)
		return true
	end
	return false
end

local function getBuildMeta()
	local loadouts, activeLoadoutIndex = getLoadouts()
	local loadoutPayload = {}
	for _, entry in ipairs(loadouts) do
		loadoutPayload[#loadoutPayload + 1] = {
			index = entry.index,
			name = entry.name,
			treeSpecIndex = entry.treeSpecIndex,
			skillSetId = entry.skillSetId,
			itemSetId = entry.itemSetId,
			configSetId = entry.configSetId,
		}
	end

	local skills = {}
	if build and build.skillsTab and build.skillsTab.socketGroupList then
		for i, sg in ipairs(build.skillsTab.socketGroupList) do
			local label = sg.displayLabel or sg.label
			if (not label or label == "") and sg.gemList and sg.gemList[1] then
				label = sg.gemList[1].nameSpec
			end
			skills[#skills + 1] = {
				index = i,
				label = StripEscapes(label or ("Skill Group " .. i)),
			}
		end
	end

	local weaponSet = 1
	local weaponSetCount = 2
	if build and build.itemsTab and build.itemsTab.activeItemSet then
		weaponSet = build.itemsTab.activeItemSet.weaponSet or 1
		if build.itemsTab.GetWeaponSetCount then
			weaponSetCount = build.itemsTab:GetWeaponSetCount() or 2
		end
	end

	return {
		buildName = state.buildName,
		hasCustomBuild = state.hasCustomBuild,
		level = build and build.characterLevel or 1,
		className = build and build.spec and build.spec.curClassName or "",
		ascendClassName = build and build.spec and build.spec.curAscendClassName or "None",
		weaponSet = weaponSet,
		weaponSetCount = weaponSetCount,
		useSecondWeaponSet = weaponSet == 2,
		mainSocketGroup = build and build.mainSocketGroup or 1,
		skills = skills,
		loadouts = loadoutPayload,
		activeLoadoutIndex = activeLoadoutIndex,
		qualityMode = state.qualityMode,
		equippedQualityMode = state.equippedQualityMode,
	}
end

local function classifyStatGroup(statKey)
	if not statKey then
		return "other"
	end
	if statKey == "Str" or statKey == "ReqStr" or statKey == "Dex" or statKey == "ReqDex" or statKey == "Int" or statKey == "ReqInt" then
		return "attributes"
	elseif statKey == "TotalEHP" or statKey:match("MaximumHitTaken$") or statKey == "PvPTotalTakenHit" then
		return "ehp"
	elseif statKey:match("Spirit") or statKey:match("Life") or statKey:match("Mana") or statKey:match("EnergyShield") or statKey:match("Ward") or statKey:match("Rage") or statKey:match("Regen") or statKey == "sharedGuardAbsorb" then
		if statKey:match("Cost") then
			return "offence"
		end
		return "pools"
	elseif statKey:match("Evasion") or statKey:match("Evade") or statKey:match("Deflect") or statKey:match("Armour") or statKey == "PhysicalDamageReduction" or statKey:match("Block") or statKey:match("Dodge") or statKey:match("Suppression") or statKey:match("Resist") then
		return "defences"
	elseif statKey:match("MovementSpeed") or statKey:match("PresenceRadius") then
		return "utility"
	end
	return "offence"
end

local function getStatRawValue(output, statData)
	if not output or not statData.stat then
		return nil
	end
	local val = output[statData.stat]
	if val and statData.childStat and type(val) == "table" then
		val = val[statData.childStat]
	end
	return val
end

local function formatDeltaValue(statData, valBefore, valAfter)
	if type(valBefore) ~= "number" and type(valAfter) ~= "number" then
		return "", "neutral"
	end
	local b = type(valBefore) == "number" and valBefore or 0
	local a = type(valAfter) == "number" and valAfter or 0
	local diff = a - b
	if math.abs(diff) <= 0.001 then
		return "", "neutral"
	end

	local scaledDiff = diff * ((statData.pc or statData.mod) and 100 or 1)
	local fmtSpec = "%+" .. (statData.fmt or ".1f")
	local okFmt, valStr = pcall(string.format, fmtSpec, scaledDiff)
	if not okFmt then
		valStr = string.format("%+.1f", scaledDiff)
	end
	if formatNumSep then
		valStr = formatNumSep(valStr)
	end
	if statData.compPercent and b ~= 0 and a ~= 0 then
		local pc = a / b * 100 - 100
		valStr = valStr .. string.format(" (%+.1f%%)", pc)
	end

	local isPositive = ((statData.lowerIsBetter and diff < 0) or (not statData.lowerIsBetter and diff > 0))
	return valStr, isPositive and "positive" or "negative"
end

local function firstHexColor(formattedStr)
	if not formattedStr or formattedStr == "" then
		return "#FFFFFF"
	end
	local leadHex = formattedStr:match("^%^x(%x%x%x%x%x%x)")
	if leadHex then
		return "#" .. leadHex:upper()
	end
	local leadShort = formattedStr:match("^%^(%d)")
	if leadShort and SHORT_COLORS[leadShort] then
		return SHORT_COLORS[leadShort]
	end
	local spans = parseColorSpans(formattedStr)
	if spans[1] and spans[1].color then
		return spans[1].color
	end
	local anyHex = formattedStr:match("%^x(%x%x%x%x%x%x)")
	if anyHex then
		return "#" .. anyHex:upper()
	end
	local anyShort = formattedStr:match("%^(%d)")
	if anyShort and SHORT_COLORS[anyShort] then
		return SHORT_COLORS[anyShort]
	end
	return "#FFFFFF"
end

local function appendDisplayStatRows(rows, statList, actor, baseOut, compareOut, fixedGroup, keyPrefix, labelPrefix)
	if not statList or not baseOut then
		return
	end
	local skillFlags = actor and actor.mainSkill and actor.mainSkill.activeEffect and actor.mainSkill.activeEffect.statSet and actor.mainSkill.activeEffect.statSet.skillFlags or {}
	local groupIdx = 1

	for _, statData in ipairs(statList) do
		local groupName = fixedGroup or ("g" .. tostring(groupIdx))
		if not statData.stat and not statData.label then
			groupIdx = groupIdx + 1
		elseif statData.stat and statData.stat ~= "SkillDPS" then
			local flagOk = (not statData.hideStat) and (not statData.flag or skillFlags[statData.flag]) and (not statData.notFlag or not skillFlags[statData.notFlag])
			if flagOk then
				local bVal = getStatRawValue(baseOut, statData)
				local aVal = compareOut and getStatRawValue(compareOut, statData) or bVal
				local showBefore = bVal ~= nil and ((statData.condFunc and statData.condFunc(bVal, baseOut)) or (not statData.condFunc and bVal ~= 0))
				local showAfter = compareOut and aVal ~= nil and ((statData.condFunc and statData.condFunc(aVal, compareOut)) or (not statData.condFunc and aVal ~= 0))
				if showBefore or showAfter then
					local bNum = type(bVal) == "number" and bVal or 0
					local aNum = type(aVal) == "number" and aVal or 0
					local bOver = statData.overCapStat and baseOut[statData.overCapStat] or nil
					local aOver = statData.overCapStat and (compareOut or baseOut)[statData.overCapStat] or nil

					local bFormatted = build:FormatStat(statData, bNum, bOver)
					local aFormatted = build:FormatStat(statData, aNum, aOver)
					local deltaText, polarity = "", "neutral"
					if compareOut then
						deltaText, polarity = formatDeltaValue(statData, bVal or 0, aVal or 0)
					end

					local labelColor = firstHexColor(statData.color or "^7")
					local valueColor = polarity == "positive" and "#33FF77" or (polarity == "negative" and "#DD0022" or firstHexColor(aFormatted))
					local rawKey = statData.childStat and (statData.stat .. "." .. statData.childStat) or statData.stat
					local rawLabel = (statData.label == "Evasion rating") and "Evasion Rating" or (statData.label or statData.stat)

					rows[#rows + 1] = {
						group = groupName,
						key = keyPrefix and (keyPrefix .. rawKey) or rawKey,
						label = labelPrefix and (labelPrefix .. rawLabel) or rawLabel,
						before = StripEscapes(bFormatted),
						after = StripEscapes(aFormatted),
						deltaText = deltaText,
						polarity = polarity,
						labelColor = labelColor,
						valueColor = valueColor,
					}
				end
			end
		elseif not statData.stat and statData.label and statData.condFunc and statData.condFunc(baseOut) then
			local rawKey = statData.labelStat or statData.label
			rows[#rows + 1] = {
				group = groupName,
				key = keyPrefix and (keyPrefix .. rawKey) or rawKey,
				label = labelPrefix and (labelPrefix .. statData.label) or statData.label,
				before = (tostring(baseOut[statData.labelStat] or "") .. "% (" .. tostring(statData.val or "") .. ")"),
				after = (tostring((compareOut or baseOut)[statData.labelStat] or "") .. "% (" .. tostring(statData.val or "") .. ")"),
				deltaText = "",
				polarity = "neutral",
				labelColor = firstHexColor(statData.color or "^7"),
				valueColor = "#FFFFFF",
			}
		end
	end
end

local function buildSidebarStats(baseOutput, compareOutput)
	local rows = {}
	if not build or not build.displayStats or not build.calcsTab or not build.calcsTab.mainEnv then
		return rows
	end
	local mainEnv = build.calcsTab.mainEnv
	local player = mainEnv.player
	if player and player.mainSkill and player.mainSkill.minion and mainEnv.minion and build.minionDisplayStats and baseOutput and baseOutput.Minion then
		appendDisplayStatRows(
			rows,
			build.minionDisplayStats,
			mainEnv.minion,
			baseOutput.Minion,
			compareOutput and compareOutput.Minion or nil,
			"minion",
			"Minion.",
			"Minion "
		)
	end
	appendDisplayStatRows(rows, build.displayStats, player, baseOutput, compareOutput, nil, nil, nil)
	return rows
end

local function buildTooltipLines(tooltip)
	local outLines = {}
	if not tooltip or not tooltip.lines then
		return outLines
	end
	for _, line in ipairs(tooltip.lines) do
		if line.text then
			local splitLines = {}
			for part in (line.text .. "\n"):gmatch("([^\n]*)\n") do
				splitLines[#splitLines + 1] = part
			end
			for _, part in ipairs(splitLines) do
				if part ~= "" then
					outLines[#outLines + 1] = {
						block = line.block or 1,
						size = line.size or 14,
						center = not not line.center,
						spans = parseColorSpans(part),
					}
				end
			end
		end
	end
	return outLines
end

local function buildItemCardSections(item, cleanRaw)
	local cardTooltip = new("Tooltip"):Tooltip()
	local prevDiff = build.itemsTab.showStatDifferences
	build.itemsTab.showStatDifferences = false
	local okTip, errTip = pcall(function()
		build.itemsTab:AddItemTooltip(cardTooltip, item)
	end)
	build.itemsTab.showStatDifferences = prevDiff
	if not okTip then
		error("AddItemTooltip failed: " .. tostring(errTip))
	end

	local unparsedCount = 0
	local sections = {}
	local currentSection = nil
	local pendingSplit = true
	local unsupportedEsc = colorCodes and colorCodes.UNSUPPORTED or "^xF05050"

	for _, line in ipairs(cardTooltip.lines or {}) do
		if not line.text or line.text == "" or line.separatorImage ~= nil then
			pendingSplit = true
		else
			local partsToEmit = {}
			for part in (line.text .. "\n"):gmatch("([^\n]*)\n") do
				if part ~= "" then
					local plain = StripEscapes(part)
					if not plain:match("^Tip:%s*") then
						partsToEmit[#partsToEmit + 1] = part
					end
				end
			end
			if #partsToEmit > 0 then
				if line.text:find(unsupportedEsc, 1, true) then
					unparsedCount = unparsedCount + 1
				end
				if pendingSplit or not currentSection then
					currentSection = {
						type = (#sections == 0) and "header" or ("section_" .. tostring(#sections + 1)),
						lines = {},
					}
					sections[#sections + 1] = currentSection
					pendingSplit = false
				end
				for _, part in ipairs(partsToEmit) do
					currentSection.lines[#currentSection.lines + 1] = {
						size = line.size or 14,
						center = not not line.center,
						spans = parseColorSpans(part),
					}
				end
			end
		end
	end

	local isUnidentified = (item.name == "Unidentified item")
		or (cleanRaw and (cleanRaw:match("\nUnidentified%s*\n") ~= nil or cleanRaw:match("\nUnidentified%s*$") ~= nil))
		or false

	return {
		name = item.title or item.name or StripEscapes(item.baseName or "Item"),
		baseName = item.baseName and item.baseName:gsub(" %(.+%)", "") or "",
		itemClass = item.type or "",
		rarity = item.rarity or "NORMAL",
		unidentified = isUnidentified,
		corrupted = not not item.corrupted,
		quality = item.quality or 0,
		unparsedModCount = unparsedCount,
		sections = sections,
	}
end

local function detectDisplacedOffhand(item, slotName)
	if not slotName or not slotName:match("^Weapon 1") or not item.base or not item.base.type then
		return nil
	end
	local weaponTypeInfo = data and data.weaponTypeInfo or {}
	local isOneHand = (weaponTypeInfo[item.base.type] or {}).oneHand
	if isOneHand then
		return nil
	end

	local weapon2SlotName = slotName:gsub("^Weapon 1", "Weapon 2")
	local slot2 = build.itemsTab.slots[weapon2SlotName]
	if not slot2 or not slot2.selItemId or slot2.selItemId == 0 then
		return nil
	end
	local selItem2 = build.itemsTab.items[slot2.selItemId]
	if not selItem2 or not selItem2.base then
		return nil
	end

	local modDB = build.calcsTab and build.calcsTab.mainEnv and build.calcsTab.mainEnv.modDB
	local giantsBlood = modDB and modDB:Flag(nil, "GiantsBlood")
	local instrumentsOfPower = modDB and modDB:Flag(nil, "InstrumentsOfPower")
	local lordOfTheWilds = modDB and modDB:Flag(nil, "LordOfTheWilds")
	local arcaneArchery = modDB and modDB:Flag(nil, "ArcaneArchery")

	local mainType = item.base.type
	local offType = selItem2.base.type
	local allowLordOfTheWilds = lordOfTheWilds and mainType == "Talisman" and offType == "Sceptre" and selItem2.rarity ~= "UNIQUE" and selItem2.rarity ~= "RELIC"
	local allowInstrumentsOfPower = instrumentsOfPower and mainType == "Staff" and offType == "Focus"
	local allowGiantsBlood = giantsBlood and offType ~= "Quiver" and (mainType == "Two Hand Sword" or mainType == "Two Hand Axe" or mainType == "Two Hand Mace")
	local allowArcaneArchery = arcaneArchery and mainType == "Bow" and offType == "Wand"
	local allowQuiver = mainType == "Bow" and offType == "Quiver"

	if allowLordOfTheWilds or allowInstrumentsOfPower or allowGiantsBlood or allowArcaneArchery or allowQuiver then
		return nil
	end
	return StripEscapes(selItem2.name or selItem2.baseName or "Offhand")
end

-- Slots a finished character always fills. Weapon 2, Ring 3, flasks etc. are often empty on purpose.
local CORE_SLOTS = {
	["Weapon 1"] = true,
	["Helmet"] = true,
	["Body Armour"] = true,
	["Gloves"] = true,
	["Boots"] = true,
	["Amulet"] = true,
	["Belt"] = true,
	["Ring 1"] = true,
	["Ring 2"] = true,
}

-- PoB2's character import silently skips items whose base it does not know, so share codes made with
-- a PoB2 release older than the item's base arrive with that slot empty.
local function detectEmptySlotWarning(slot, selItem)
	if selItem or not state.hasCustomBuild or not CORE_SLOTS[baseWeaponSlotName(slot.slotName)] then
		return nil
	end
	return (slot.label or slot.slotName) .. " is empty in the loaded build, so this is compared against nothing. "
		.. "PoB2 0.25.0 and older leave out items added in 1.0. "
		.. "If this is the item you are wearing, equip it here. "
		.. "If not, press Ctrl+D on the one you are wearing and equip that first."
end

local function extractBasicNonEquippableCard(cleanRaw)
	local lines = {}
	for line in cleanRaw:gmatch("[^\n]+") do
		lines[#lines + 1] = line
	end
	local itemClass = ""
	local rarity = "NORMAL"
	local titleLines = {}
	for _, l in ipairs(lines) do
		local c = l:match("^Item Class:%s*(.+)$")
		local r = l:match("^Rarity:%s*(%a+)$")
		if c then
			itemClass = c
		elseif r then
			rarity = r:upper()
		elseif l == "--------" then
			if #titleLines > 0 then
				break
			end
		else
			titleLines[#titleLines + 1] = l
		end
	end
	local name = titleLines[1] or "Item"
	local rarityColor = firstHexColor((colorCodes and colorCodes[rarity]) or "^7")
	return {
		name = name,
		baseName = titleLines[2] or name,
		itemClass = itemClass,
		rarity = rarity,
		unidentified = false,
		corrupted = false,
		quality = 0,
		unparsedModCount = 0,
		sections = {
			{
				type = "header",
				lines = {
					{ size = 18, center = true, spans = { { text = name, color = rarityColor } } },
				},
			},
		},
	}
end

local function sortCandidateEntries(a, b)
	if a == b then
		return false
	end
	local function similar(item, compareItem, sameUnique)
		if not compareItem then
			return 0
		end
		local isUnique = item.rarity == "UNIQUE" or item.rarity == "RELIC"
		local sameBaseType = not isUnique
			and compareItem.rarity ~= "UNIQUE" and compareItem.rarity ~= "RELIC"
			and item.base.type == compareItem.base.type
			and item.base.subType == compareItem.base.subType
		return (sameBaseType or sameUnique) and 1 or 0
	end

	local aParams = {
		a.selItemId == 0 and 1 or 0,
		similar(a.item, a.selItem, a.isSameUnique),
		a.output.FullDPS,
		a.output.CombinedDPS,
		a.output.TotalEHP,
		a.slotLabel,
		a.slotName,
	}
	local bParams = {
		b.selItemId == 0 and 1 or 0,
		similar(b.item, b.selItem, b.isSameUnique),
		b.output.FullDPS,
		b.output.CombinedDPS,
		b.output.TotalEHP,
		b.slotLabel,
		b.slotName,
	}
	for i = 1, #aParams do
		if aParams[i] ~= nil and bParams[i] ~= nil then
			if aParams[i] > bParams[i] then
				return true
			elseif aParams[i] < bParams[i] then
				return false
			end
		end
	end
	return false
end

local function isBoilerplateNoiseModLine(item, modLine)
	if not modLine or not modLine.line then
		return false
	end
	local plain = StripEscapes(modLine.line):match("^%s*(.-)%s*$") or ""
	if plain == "Unidentified" then
		return true
	end
	if item.base and item.base.charm and (not modLine.modList or #modLine.modList == 0) then
		if plain:match("^Lasts .+ Seconds?$")
			or plain:match("^Consumes %d+.- of %d+.- Charges on use$")
			or plain:match("^Currently has %d+ Charges$")
			or plain:match("^Used when ") then
			return true
		end
	end
	return false
end

local function sanitizeParsedItemModLines(item)
	for _, list in ipairs({ item.implicitModLines, item.explicitModLines }) do
		if type(list) == "table" then
			local writeIdx = 1
			for readIdx = 1, #list do
				local ml = list[readIdx]
				if not isBoilerplateNoiseModLine(item, ml) then
					list[writeIdx] = ml
					writeIdx = writeIdx + 1
				end
			end
			for clearIdx = writeIdx, #list do
				list[clearIdx] = nil
			end
		end
	end
end

-- Parses copied item text exactly as it is in game (no quality normalisation), or nil when it is not equippable.
local function parseWornItem(rawText)
	local item = new("Item"):Item(normalizeLineBreaks(rawText))
	if not item or not item.base then
		return nil
	end
	sanitizeParsedItemModLines(item)
	item:BuildModList()
	return item
end

-- PoB2 unequips the quiver when the bow is missing from the build. Returns the build's only unequipped
-- quiver, so it can go back on with the bow; nil when there is none or the choice is ambiguous.
local function findSpareQuiver()
	local itemsTab = build.itemsTab
	local equipped = {}
	for _, itemSet in pairs(itemsTab.itemSets) do
		for _, slot in pairs(itemSet) do
			if type(slot) == "table" and slot.selItemId then
				equipped[slot.selItemId] = true
			end
		end
	end
	local found = nil
	for id, item in pairs(itemsTab.items) do
		if item.type == "Quiver" and not equipped[id] then
			if found then
				return nil
			end
			found = item
		end
	end
	return found
end

local function evaluateItem(rawText, qualityMode)
	local cleanRaw = normalizeLineBreaks(rawText)
	if not cleanRaw:match("Rarity:%s*%a+") and not cleanRaw:match("Item Class:%s*[^\n]+") then
		return {
			ok = true,
			kind = "invalid",
			reason = "Clipboard text does not look like a Path of Exile 2 item.",
			buildMeta = getBuildMeta(),
		}
	end

	local item = new("Item"):Item(cleanRaw)
	if not item or not item.base then
		state.lastItemRaw = nil
		return {
			ok = true,
			kind = "non_equippable",
			buildMeta = getBuildMeta(),
			itemCard = extractBasicNonEquippableCard(cleanRaw),
			baseStats = buildSidebarStats(build.calcsTab and build.calcsTab.mainOutput or {}, nil),
			candidates = {},
		}
	end

	state.lastItemRaw = rawText
	sanitizeParsedItemModLines(item)
	local qMode = qualityMode or state.qualityMode or "actual"
	if qMode == "normalise20" and not item.corrupted then
		item:NormaliseQuality()
	end
	item:BuildModList()

	local itemCard = buildItemCardSections(item, cleanRaw)
	local calcFunc, calcBase = build.calcsTab:GetMiscCalculator()
	local baseStats = buildSidebarStats(calcBase, nil)

	build.itemsTab:UpdateSockets()
	local weaponSet = (build.calcsTab.mainEnv and build.calcsTab.mainEnv.weaponSet)
		or (build.itemsTab.activeItemSet and build.itemsTab.activeItemSet.weaponSet)
		or 1

	local wornItem = state.hasCustomBuild and parseWornItem(rawText) or nil
	local wornRaw = wornItem and wornItem:BuildRaw()

	local candidatesRaw = {}
	local isUnique = item.rarity == "UNIQUE" or item.rarity == "RELIC"
	local currentSameUniqueCount = 0

	if item.base.flask then
		local out = calcFunc({ toggleFlask = item })
		local active = build.calcsTab.mainEnv and build.calcsTab.mainEnv.flasks and build.calcsTab.mainEnv.flasks[item]
		local header = active and "^7Deactivating this flask will give you:" or "^7Activating this flask will give you:"
		candidatesRaw[#candidatesRaw + 1] = {
			item = item,
			slotName = "Flask",
			slotLabel = "Flask",
			selItemId = 0,
			selItem = nil,
			isSameUnique = false,
			output = out,
			header = header,
			displacedOffhand = nil,
		}
	elseif item.base.charm then
		local out = calcFunc({ toggleCharm = item })
		local active = build.calcsTab.mainEnv and build.calcsTab.mainEnv.charms and build.calcsTab.mainEnv.charms[item]
		local header = active and "^7Deactivating this charm will give you:" or "^7Activating this charm will give you:"
		candidatesRaw[#candidatesRaw + 1] = {
			item = item,
			slotName = "Charm",
			slotLabel = "Charm",
			selItemId = 0,
			selItem = nil,
			isSameUnique = false,
			output = out,
			header = header,
			displacedOffhand = nil,
		}
	else
		for slotName, slot in pairs(build.itemsTab.slots) do
			local slotShown = slot.weaponSet or (slot.shown and slot.shown())
			if build.itemsTab:IsItemValidForSlot(item, slotName)
				and not slot.inactive
				and (not slot.weaponSet or slot.weaponSet == weaponSet)
				and slotShown then
				local selItem = build.itemsTab.items[slot.selItemId]
				local out = calcFunc({ repSlotName = slot.slotName, repItem = (item ~= selItem) and item or nil })
				local compareBase = nil
				if state.equippedQualityMode == "normalise20" and item ~= selItem then
					local selCopy = normalisedEquippedCopy(selItem)
					if selCopy then
						compareBase = calcFunc({ repSlotName = slot.slotName, repItem = selCopy })
					end
				end
				local isSameUnique = isUnique and selItem and item.name == selItem.name
				if isUnique and isSameUnique and item.limit then
					currentSameUniqueCount = currentSameUniqueCount + 1
				end
				local slotLabel = slot.label or slot.slotName
				local header
				if item == selItem then
					header = "^7Removing this item from " .. slotLabel .. " will give you:"
				else
					header = string.format(
						"^7Equipping this item in %s will give you:%s",
						slotLabel,
						selItem and ("\n(replacing " .. (colorCodes[selItem.rarity] or "^7") .. selItem.name .. "^7)") or ""
					)
				end
				if compareBase then
					header = header .. "\n^8(equipped item shown at 20% quality)"
				end
				candidatesRaw[#candidatesRaw + 1] = {
					item = item,
					slotName = slot.slotName,
					slotLabel = slotLabel,
					selItemId = slot.selItemId or 0,
					selItem = selItem,
					isSameUnique = isSameUnique,
					output = out,
					compareBase = compareBase,
					header = header,
					displacedOffhand = detectDisplacedOffhand(item, slot.slotName),
					emptySlotWarning = detectEmptySlotWarning(slot, selItem),
					canEquip = wornRaw ~= nil and not (selItem and selItem:BuildRaw() == wornRaw),
				}
			end
		end
	end

	if item.limit and currentSameUniqueCount == item.limit then
		local filtered = {}
		for _, c in ipairs(candidatesRaw) do
			if c.isSameUnique then
				filtered[#filtered + 1] = c
			end
		end
		candidatesRaw = filtered
	end

	table.sort(candidatesRaw, sortCandidateEntries)

	local candidates = {}
	for idx, c in ipairs(candidatesRaw) do
		local tip = new("Tooltip"):Tooltip()
		local candBase = c.compareBase or calcBase
		build:AddStatComparesToTooltip(tip, candBase, c.output, c.header)
		local diffLines = buildTooltipLines(tip)
		local replacedDto = nil
		if c.selItem then
			replacedDto = {
				name = StripEscapes(c.selItem.name or c.selItem.baseName or ""),
				rarity = c.selItem.rarity or "NORMAL",
			}
		end
		candidates[#candidates + 1] = {
			slotName = c.slotName,
			slotLabel = c.slotLabel,
			isBest = (idx == 1),
			replacedItem = replacedDto,
			displacedOffhand = c.displacedOffhand,
			emptySlotWarning = c.emptySlotWarning,
			canEquip = c.canEquip or false,
			tooltipHeader = StripEscapes(c.header),
			tooltipDiffLines = diffLines,
			sidebarStats = buildSidebarStats(candBase, c.output),
		}
	end

	return {
		ok = true,
		kind = "equippable",
		buildMeta = getBuildMeta(),
		itemCard = itemCard,
		baseStats = baseStats,
		candidates = candidates,
	}
end

local function handleRequest(req)
	if _startupError then
		return { ok = false, error = "PoB2 startup failed: " .. tostring(_startupError) }
	end
	local action = req.action
	if action == "ping" then
		return {
			ok = true,
			version = resolvePobVersion(),
			treeVersion = latestTreeVersion or "unknown",
			hasCustomBuild = state.hasCustomBuild,
		}
	elseif action == "load_build_xml" then
		local xmlText = req.xml
		if not xmlText or xmlText == "" then
			return { ok = false, error = "Empty build XML" }
		end
		state.buildName = req.buildName or "Imported Build"
		state.lastItemRaw = nil
		if GlobalCache and GlobalCache.cachedData and wipeGlobalCache then
			wipeGlobalCache()
		end
		__mainObject__.main:SetMode("BUILD", false, state.buildName, xmlText, true)
		runCallback("OnFrame")
		state.hasCustomBuild = true
		if req.savedLoadoutIndex and tonumber(req.savedLoadoutIndex) then
			applyLoadout(tonumber(req.savedLoadoutIndex))
		end
		build.buildFlag = true
		runCallback("OnFrame")
		local baseOutput = build.calcsTab and build.calcsTab.mainOutput or {}
		return {
			ok = true,
			buildMeta = getBuildMeta(),
			baseStats = buildSidebarStats(baseOutput, nil),
		}
	elseif action == "import_character_json" then
		-- Builds a PoB2 build from a character returned by the official PoE API
		-- (GET /character/poe2/<name>), using PoB2's own character importer.
		local decoded, _, decodeErr = dkjson.decode(req.characterJson or "")
		if type(decoded) ~= "table" then
			return { ok = false, error = "Character data is not valid JSON: " .. tostring(decodeErr) }
		end
		local charData = decoded.character or decoded
		if type(charData) ~= "table" or not charData.name then
			return { ok = false, error = "Character data is missing or the character no longer exists." }
		end
		charData.equipment = charData.equipment or {}
		charData.jewels = charData.jewels or {}
		charData.passives = charData.passives or {}
		charData.passives.hashes = charData.passives.hashes or {}
		charData.passives.specialisations = charData.passives.specialisations or {}
		charData.passives.skill_overrides = charData.passives.skill_overrides or {}

		state.buildName = req.buildName or charData.name
		state.lastItemRaw = nil
		if GlobalCache and GlobalCache.cachedData and wipeGlobalCache then
			wipeGlobalCache()
		end
		__mainObject__.main:SetMode("BUILD", false, state.buildName)
		runCallback("OnFrame")
		build.importTab:ImportItemsAndSkills(charData)
		build.importTab:ImportPassiveTreeAndJewels(charData)
		build.buildFlag = true
		runCallback("OnFrame")
		state.hasCustomBuild = true

		local xmlText = build:SaveDB(state.buildName)
		if not xmlText then
			return { ok = false, error = "PoB2 could not serialise the imported character." }
		end
		local baseOutput = build.calcsTab and build.calcsTab.mainOutput or {}
		return {
			ok = true,
			xml = xmlText,
			buildMeta = getBuildMeta(),
			baseStats = buildSidebarStats(baseOutput, nil),
		}
	elseif action == "evaluate_item" then
		if isValidQualityMode(req.qualityMode) then
			state.qualityMode = req.qualityMode
		end
		if isValidQualityMode(req.equippedQualityMode) then
			state.equippedQualityMode = req.equippedQualityMode
		end
		return evaluateItem(req.rawItemText or "", state.qualityMode)
	elseif action == "equip_item" then
		-- Puts the checked item into the loaded build. Only changes the overlay's copy of the build.
		if not state.hasCustomBuild then
			return { ok = false, error = "Load a PoB2 build first." }
		end
		local rawText = req.rawItemText or ""
		local item = parseWornItem(rawText)
		if not item then
			return { ok = false, error = "This item cannot be equipped." }
		end
		local itemsTab = build.itemsTab
		itemsTab:UpdateSockets()
		local slot = itemsTab.slots[req.slotName or ""]
		if not slot or slot.inactive or not itemsTab:IsItemValidForSlot(item, slot.slotName) then
			return { ok = false, error = "This item does not fit in " .. tostring(req.slotName) .. "." }
		end

		itemsTab:AddItem(item, true)
		slot:SetSelItemId(item.id)
		local alsoEquipped = nil
		if item.type == "Bow" and baseWeaponSlotName(slot.slotName) == "Weapon 1" then
			local offhand = itemsTab.slots[weaponSetSlotName("Weapon 2", slot.weaponSet or 1)]
			local quiver = offhand and (offhand.selItemId or 0) == 0 and findSpareQuiver()
			if quiver then
				offhand:SetSelItemId(quiver.id)
				alsoEquipped = StripEscapes(quiver.name)
			end
		end
		itemsTab:PopulateSlots()
		itemsTab:AddUndoState()
		build.buildFlag = true
		runCallback("OnFrame")

		local xmlText = build:SaveDB(state.buildName)
		if not xmlText then
			return { ok = false, error = "PoB2 could not save the updated build." }
		end
		return {
			ok = true,
			xml = xmlText,
			slotName = slot.slotName,
			slotLabel = slot.label or slot.slotName,
			itemName = StripEscapes(item.name),
			alsoEquipped = alsoEquipped,
			evaluation = evaluateItem(rawText, state.qualityMode),
		}
	elseif action == "set_context" then
		if req.loadoutIndex ~= nil then
			applyLoadout(tonumber(req.loadoutIndex))
		end
		if req.weaponSet ~= nil and build.itemsTab and build.itemsTab.activeItemSet then
			local ws = tonumber(req.weaponSet) or 1
			if build.itemsTab.controls and build.itemsTab.controls["weaponSwap" .. ws] and build.itemsTab.controls["weaponSwap" .. ws].onClick then
				build.itemsTab.controls["weaponSwap" .. ws].onClick()
			else
				build.itemsTab.activeItemSet.weaponSet = ws
			end
		elseif req.useSecondWeaponSet ~= nil and build.itemsTab and build.itemsTab.activeItemSet then
			local ws = req.useSecondWeaponSet and 2 or 1
			if build.itemsTab.controls and build.itemsTab.controls["weaponSwap" .. ws] and build.itemsTab.controls["weaponSwap" .. ws].onClick then
				build.itemsTab.controls["weaponSwap" .. ws].onClick()
			else
				build.itemsTab.activeItemSet.weaponSet = ws
			end
		end
		if req.mainSocketGroup ~= nil and build.skillsTab and #build.skillsTab.socketGroupList > 0 then
			local idx = math.max(1, math.min(#build.skillsTab.socketGroupList, tonumber(req.mainSocketGroup) or 1))
			build.mainSocketGroup = idx
		end
		if isValidQualityMode(req.qualityMode) then
			state.qualityMode = req.qualityMode
		end
		if isValidQualityMode(req.equippedQualityMode) then
			state.equippedQualityMode = req.equippedQualityMode
		end
		build.buildFlag = true
		runCallback("OnFrame")

		local baseOutput = build.calcsTab and build.calcsTab.mainOutput or {}
		local evaluation = nil
		if state.lastItemRaw then
			evaluation = evaluateItem(state.lastItemRaw, state.qualityMode)
		end
		return {
			ok = true,
			buildMeta = getBuildMeta(),
			baseStats = buildSidebarStats(baseOutput, nil),
			evaluation = evaluation,
		}
	end
	return { ok = false, error = "Unknown action: " .. tostring(action) }
end

function OverlayBridge_Dispatch(requestJson)
	local ok, result = xpcall(function()
		local req, _, err = dkjson.decode(requestJson or "{}")
		if not req then
			return { ok = false, error = "Invalid JSON: " .. tostring(err) }
		end
		return handleRequest(req)
	end, debug.traceback)

	if not ok then
		return dkjson.encode({ ok = false, error = tostring(result) })
	end
	return dkjson.encode(result)
end
