const shell = document.getElementById("overlay-shell");
const controlBar = document.getElementById("control-bar");
const buildBadge = document.getElementById("build-badge");
const buildTitle = document.getElementById("build-title");
const loadoutWrap = document.getElementById("loadout-select");
const loadoutBtn = document.getElementById("loadout-btn");
const loadoutLabel = document.getElementById("loadout-label");
const loadoutMenu = document.getElementById("loadout-menu");
const skillWrap = document.getElementById("skill-select");
const skillBtn = document.getElementById("skill-btn");
const skillLabel = document.getElementById("skill-label");
const skillMenu = document.getElementById("skill-menu");
const weaponSetButtons = [...document.querySelectorAll("[data-weapon-set]")];
const weaponSet3Btn = document.getElementById("weapon-set-3");
const qualityButtons = [...document.querySelectorAll("[data-quality]")];
const equippedQualityButtons = [...document.querySelectorAll("[data-equipped-quality]")];
const slotTabs = document.getElementById("slot-tabs");
const closeBtn = document.getElementById("close-btn");
const settingsBtn = document.getElementById("settings-btn");
const uipiBanner = document.getElementById("uipi-banner");
const toastCard = document.getElementById("toast-card");
const toastTitle = document.getElementById("toast-title");
const toastDetail = document.getElementById("toast-detail");
const toastActionBtn = document.getElementById("toast-action-btn");
const panelsGrid = document.getElementById("panels-grid");
const sidebarHeading = document.getElementById("sidebar-heading");
const filterAllBtn = document.getElementById("filter-all-btn");
const filterChangedBtn = document.getElementById("filter-changed-btn");
const noBuildBanner = document.getElementById("no-build-banner");
const noBuildImportBtn = document.getElementById("no-build-import-btn");
const sidebarTable = document.getElementById("sidebar-table");
const itemCardEl = document.getElementById("item-card");
const itemHeaderEl = document.getElementById("item-header");
const itemBannersEl = document.getElementById("item-banners");
const itemSectionsEl = document.getElementById("item-sections");
const itemDiffEl = document.getElementById("item-diff");

const state = {
  payload: null,
  selectedCandidateIdx: 0,
  showChangedOnly: false,
  uipiWarning: false,
  notice: "",
  hotkeyLabel: "Ctrl+D"
};

// PoB2's own positive/negative colors; shown in the colors picked in Settings instead.
const THEME_COLOR_VARS = { "#33FF77": "var(--pos-green)", "#DD0022": "var(--neg-red)" };

function themeColor(color) {
  return THEME_COLOR_VARS[String(color || "").toUpperCase()] || color;
}

function applySettings(msg) {
  const root = document.documentElement.style;
  if (msg.positiveColor) root.setProperty("--pos-green", msg.positiveColor);
  if (msg.negativeColor) root.setProperty("--neg-red", msg.negativeColor);
  if (msg.hotkeyLabel) state.hotkeyLabel = msg.hotkeyLabel;
}

function postToHost(msg) {
  if (window.chrome && window.chrome.webview) {
    window.chrome.webview.postMessage(msg);
  }
}

function closeAllMenus() {
  loadoutMenu.classList.add("hidden");
  skillMenu.classList.add("hidden");
}

function renderSpans(container, spans) {
  for (const sp of spans || []) {
    const span = document.createElement("span");
    span.textContent = sp.text || "";
    if (sp.color) {
      span.style.color = themeColor(sp.color);
    }
    container.appendChild(span);
  }
}

function renderCustomDropdown(wrapEl, labelEl, menuEl, items, activeIdx, onSelect) {
  menuEl.innerHTML = "";
  if (!items || items.length === 0) {
    wrapEl.classList.add("hidden");
    return;
  }

  const active = items.find(x => x.index === activeIdx) || items[0];
  labelEl.textContent = active ? active.name || active.label : "";

  if (wrapEl === loadoutWrap && items.length <= 1) {
    wrapEl.classList.add("hidden");
    return;
  }

  wrapEl.classList.remove("hidden");
  for (const item of items) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "dropdown-item" + (item.index === active.index ? " selected" : "");
    btn.textContent = item.name || item.label;
    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      closeAllMenus();
      if (item.index !== active.index) {
        onSelect(item.index);
      }
    });
    menuEl.appendChild(btn);
  }
}

function renderControlBar(meta, candidates) {
  if (!meta) return;

  const cls = meta.ascendClassName && meta.ascendClassName !== "None"
    ? meta.ascendClassName
    : (meta.className || "PoB2");
  buildTitle.textContent = meta.hasCustomBuild
    ? `${meta.buildName} · Lv.${meta.level} ${cls}`
    : "No Build Loaded (Import...)";

  renderCustomDropdown(loadoutWrap, loadoutLabel, loadoutMenu, meta.loadouts || [], meta.activeLoadoutIndex, (idx) => {
    postToHost({ type: "set_context", loadoutIndex: idx });
  });

  renderCustomDropdown(skillWrap, skillLabel, skillMenu, meta.skills || [], meta.mainSocketGroup, (idx) => {
    postToHost({ type: "set_context", mainSocketGroup: idx });
  });

  const activeSet = meta.weaponSet || (meta.useSecondWeaponSet ? 2 : 1);
  weaponSet3Btn.classList.toggle("hidden", (meta.weaponSetCount || 2) < 3);
  for (const btn of weaponSetButtons) {
    const ws = Number(btn.dataset.weaponSet);
    btn.classList.toggle("active", ws === activeSet);
  }

  for (const btn of qualityButtons) {
    btn.classList.toggle("active", btn.dataset.quality === (meta.qualityMode || "actual"));
  }

  for (const btn of equippedQualityButtons) {
    btn.classList.toggle("active", btn.dataset.equippedQuality === (meta.equippedQualityMode || "actual"));
  }

  slotTabs.innerHTML = "";
  if (candidates && candidates.length > 0) {
    slotTabs.classList.remove("hidden");
    candidates.forEach((cand, idx) => {
      const btn = document.createElement("button");
      btn.type = "button";
      btn.className = "pill seg-btn" + (idx === state.selectedCandidateIdx ? " active" : "");
      btn.textContent = cand.isBest ? `${cand.slotLabel} ★` : cand.slotLabel;
      btn.title = candidates.length > 1 ? "Click or press Tab to switch slot" : cand.slotLabel;
      btn.addEventListener("click", () => {
        state.selectedCandidateIdx = idx;
        renderPanels();
      });
      slotTabs.appendChild(btn);
    });
  } else {
    slotTabs.classList.add("hidden");
  }
}

function renderSidebar(stats, candidate, hasCustomBuild) {
  noBuildBanner.classList.toggle("hidden", Boolean(hasCustomBuild));
  filterAllBtn.classList.toggle("active", !state.showChangedOnly);
  filterChangedBtn.classList.toggle("active", state.showChangedOnly);

  if (candidate && candidate.replacedItem) {
    sidebarHeading.textContent = `Stats vs ${candidate.replacedItem.name}`;
  } else if (candidate) {
    sidebarHeading.textContent = `Stats (${candidate.slotLabel})`;
  } else {
    sidebarHeading.textContent = "Overall Stats";
  }

  sidebarTable.innerHTML = "";
  let lastGroup = null;
  for (const row of stats || []) {
    const isChanged = row.polarity === "positive" || row.polarity === "negative";
    if (state.showChangedOnly && !isChanged) {
      continue;
    }

    if (lastGroup !== null && row.group !== lastGroup) {
      const sep = document.createElement("div");
      sep.className = "group-sep";
      sidebarTable.appendChild(sep);
    }
    lastGroup = row.group;

    const line = document.createElement("div");
    line.className = "stat-row " + (isChanged ? "changed" : "muted");

    const label = document.createElement("span");
    label.className = "stat-label";
    label.textContent = `${row.label}:`;
    if (row.labelColor) {
      label.style.color = row.labelColor;
    }

    const vals = document.createElement("span");
    vals.className = "stat-vals";

    if (isChanged) {
      const beforeSpan = document.createElement("span");
      beforeSpan.textContent = row.before;
      beforeSpan.style.color = "#A9AEB8";

      const arrow = document.createElement("span");
      arrow.className = "stat-arrow";
      arrow.textContent = "→";

      const afterSpan = document.createElement("span");
      afterSpan.textContent = row.after;
      afterSpan.className = row.polarity === "positive" ? "pos" : "neg";

      const delta = document.createElement("span");
      delta.className = "stat-delta " + (row.polarity === "positive" ? "pos" : "neg");
      delta.textContent = row.deltaText;

      vals.append(beforeSpan, arrow, afterSpan, delta);
    } else {
      const curSpan = document.createElement("span");
      curSpan.textContent = row.after || row.before;
      if (row.valueColor) {
        curSpan.style.color = themeColor(row.valueColor);
      }
      vals.appendChild(curSpan);
    }

    line.append(label, vals);
    sidebarTable.appendChild(line);
  }
}

// Changes the overlay's copy of the build only; nothing is sent to the game.
function createEquipButton(candidate, prominent) {
  const btn = document.createElement("button");
  btn.type = "button";
  btn.className = "pill equip-btn" + (prominent ? " action-btn" : "");
  btn.textContent = `Equip in ${candidate.slotLabel}`;
  btn.title = "Put this item in the build loaded in the overlay. Nothing changes in the game or in your PoB2 files.";
  btn.addEventListener("click", () => {
    btn.disabled = true;
    postToHost({ type: "equip_item", slotName: candidate.slotName });
  });
  return btn;
}

function renderItemCard(card, candidate) {
  const rarity = (card && card.rarity) ? card.rarity.toUpperCase() : "NORMAL";
  itemCardEl.className = `item-card rarity-${rarity}`;
  itemHeaderEl.innerHTML = "";
  itemBannersEl.innerHTML = "";
  itemSectionsEl.innerHTML = "";

  const sections = card && card.sections ? card.sections : [];
  if (sections.length > 0) {
    for (const line of sections[0].lines || []) {
      const div = document.createElement("div");
      div.className = "item-line title-big";
      renderSpans(div, line.spans);
      itemHeaderEl.appendChild(div);
    }
  }

  if (state.notice) {
    const b = document.createElement("div");
    b.className = "banner-green";
    b.textContent = state.notice;
    itemBannersEl.appendChild(b);
  }
  if (card && card.unidentified) {
    const b = document.createElement("div");
    b.className = "banner-amber";
    b.textContent = "Unidentified — comparing base item stats only";
    itemBannersEl.appendChild(b);
  }
  if (card && card.unparsedModCount > 0) {
    const b = document.createElement("div");
    b.className = "banner-red";
    b.textContent = `${card.unparsedModCount} mod(s) not yet supported in PoB2`;
    itemBannersEl.appendChild(b);
  }
  if (candidate && candidate.emptySlotWarning) {
    const b = document.createElement("div");
    b.className = "banner-amber";
    b.textContent = candidate.emptySlotWarning;
    if (candidate.canEquip) {
      b.appendChild(createEquipButton(candidate, true));
    }
    itemBannersEl.appendChild(b);
  }
  if (candidate && candidate.displacedOffhand) {
    const b = document.createElement("div");
    b.className = "banner-amber";
    b.textContent = `Also unequips offhand: ${candidate.displacedOffhand}`;
    itemBannersEl.appendChild(b);
  }

  for (let i = 1; i < sections.length; i++) {
    const secDiv = document.createElement("div");
    secDiv.className = "item-section";
    for (const line of sections[i].lines || []) {
      const lineDiv = document.createElement("div");
      lineDiv.className = "item-line";
      renderSpans(lineDiv, line.spans);
      secDiv.appendChild(lineDiv);
    }
    itemSectionsEl.appendChild(secDiv);
  }
}

function renderDiffBlocks(candidates) {
  itemDiffEl.innerHTML = "";
  if (!candidates || candidates.length === 0) {
    const empty = document.createElement("div");
    empty.className = "diff-header";
    empty.textContent = "No valid equipment slot in active weapon set.";
    itemDiffEl.appendChild(empty);
    return;
  }

  const ordered = [
    candidates[state.selectedCandidateIdx],
    ...candidates.filter((_, idx) => idx !== state.selectedCandidateIdx)
  ].filter(Boolean);

  ordered.forEach((cand, idx) => {
    const block = document.createElement("div");
    block.className = "diff-block" + (idx > 0 ? " secondary" : "");
    if (!cand.tooltipDiffLines || cand.tooltipDiffLines.length === 0) {
      const hdr = document.createElement("div");
      hdr.className = "diff-header";
      hdr.textContent = `${cand.tooltipHeader}\n(No stat changes)`;
      block.appendChild(hdr);
    } else {
      let headerGroup = null;
      let inHeader = true;
      for (const line of cand.tooltipDiffLines) {
        const plainText = (line.spans || []).map(s => s.text || "").join("").trim();
        const isHeaderLine = inHeader && /^(Equipping |Removing |Activating |Deactivating |\(replacing )/i.test(plainText);
        if (isHeaderLine) {
          if (!headerGroup) {
            headerGroup = document.createElement("div");
            headerGroup.className = "diff-header-group";
            block.appendChild(headerGroup);
          }
          const hdrLine = document.createElement("div");
          hdrLine.className = "diff-header-line";
          renderSpans(hdrLine, line.spans);
          headerGroup.appendChild(hdrLine);
        } else {
          inHeader = false;
          const div = document.createElement("div");
          div.className = "diff-line";
          renderSpans(div, line.spans);
          block.appendChild(div);
        }
      }
    }
    // The selected empty slot already has the button in its warning banner.
    if (cand.canEquip && !(idx === 0 && cand.emptySlotWarning)) {
      block.appendChild(createEquipButton(cand, false));
    }
    itemDiffEl.appendChild(block);
  });
}

function renderPanels() {
  const payload = state.payload;
  if (!payload) return;

  controlBar.classList.remove("hidden");
  uipiBanner.classList.toggle("hidden", !state.uipiWarning);
  toastCard.classList.add("hidden");
  panelsGrid.classList.remove("hidden");

  const candidates = payload.candidates || [];
  if (state.selectedCandidateIdx >= candidates.length) {
    state.selectedCandidateIdx = 0;
  }
  const activeCand = candidates[state.selectedCandidateIdx] || null;

  renderControlBar(payload.buildMeta, candidates);
  renderSidebar(
    activeCand ? activeCand.sidebarStats : (payload.baseStats || []),
    activeCand,
    payload.buildMeta ? payload.buildMeta.hasCustomBuild : false
  );
  renderItemCard(payload.itemCard, activeCand);
  renderDiffBlocks(candidates);
  shell.classList.remove("hidden");
  notifyResize(true);
}

function showToast(title, detail, showImportAction, titleColor = "") {
  closeAllMenus();
  controlBar.classList.add("hidden");
  uipiBanner.classList.toggle("hidden", !state.uipiWarning);
  panelsGrid.classList.add("hidden");
  toastCard.classList.remove("hidden");
  toastTitle.textContent = title || "";
  toastTitle.style.color = titleColor || "";
  toastDetail.textContent = detail || "";
  toastActionBtn.classList.toggle("hidden", !showImportAction);
  shell.classList.remove("hidden");
  notifyResize(true);
}

function notifyResize(reveal = false) {
  const rect = shell.getBoundingClientRect();
  if (rect.width > 0 && rect.height > 0) {
    postToHost({
      type: "resize",
      widthDip: Math.ceil(rect.width),
      heightDip: Math.ceil(rect.height),
      reveal: Boolean(reveal)
    });
  }
}

loadoutBtn.addEventListener("click", (e) => {
  e.stopPropagation();
  const wasHidden = loadoutMenu.classList.contains("hidden");
  closeAllMenus();
  if (wasHidden) loadoutMenu.classList.remove("hidden");
});

skillBtn.addEventListener("click", (e) => {
  e.stopPropagation();
  const wasHidden = skillMenu.classList.contains("hidden");
  closeAllMenus();
  if (wasHidden) skillMenu.classList.remove("hidden");
});

document.addEventListener("click", () => closeAllMenus());

for (const btn of weaponSetButtons) {
  btn.addEventListener("click", () => {
    const ws = Number(btn.dataset.weaponSet);
    postToHost({ type: "set_context", weaponSet: ws });
  });
}

for (const btn of qualityButtons) {
  btn.addEventListener("click", () => {
    postToHost({ type: "set_context", qualityMode: btn.dataset.quality });
  });
}

for (const btn of equippedQualityButtons) {
  btn.addEventListener("click", () => {
    postToHost({ type: "set_context", equippedQualityMode: btn.dataset.equippedQuality });
  });
}

filterAllBtn.addEventListener("click", () => {
  state.showChangedOnly = false;
  postToHost({ type: "toggle_changed_only", value: false });
  renderPanels();
});

filterChangedBtn.addEventListener("click", () => {
  state.showChangedOnly = true;
  postToHost({ type: "toggle_changed_only", value: true });
  renderPanels();
});

buildBadge.addEventListener("click", () => postToHost({ type: "open_import_dialog" }));
noBuildImportBtn.addEventListener("click", () => postToHost({ type: "open_import_dialog" }));
toastActionBtn.addEventListener("click", () => postToHost({ type: "open_import_dialog" }));
closeBtn.addEventListener("click", () => postToHost({ type: "close" }));
settingsBtn.addEventListener("click", () => postToHost({ type: "open_settings" }));

if (window.chrome && window.chrome.webview) {
  window.chrome.webview.addEventListener("message", (event) => {
    const msg = event.data;
    if (!msg || !msg.type) return;

    if (msg.type === "settings") {
      applySettings(msg);
      return;
    }

    if (msg.type === "evaluation") {
      state.uipiWarning = Boolean(msg.uipiWarning);
      state.showChangedOnly = Boolean(msg.showChangedOnly);
      const evalPayload = msg.payload;
      if (!evalPayload) return;

      if (evalPayload.kind === "non_equippable") {
        const name = evalPayload.itemCard ? evalPayload.itemCard.name : "Item";
        const cls = evalPayload.itemCard ? evalPayload.itemCard.itemClass : "Non-equippable";
        const spanColor = evalPayload.itemCard?.sections?.[0]?.lines?.[0]?.spans?.[0]?.color || "";
        state.payload = null;
        renderControlBar(evalPayload.buildMeta, []);
        showToast(name, `${cls} — not an equippable character item`, false, spanColor);
        return;
      }

      if (evalPayload.kind === "invalid") {
        showToast("Invalid Item Text", evalPayload.reason || `Hover a PoE2 item and press ${state.hotkeyLabel}.`, false);
        return;
      }

      state.payload = evalPayload;
      state.notice = msg.notice || "";
      state.selectedCandidateIdx = Math.max(0, (evalPayload.candidates || []).findIndex(c => c.slotName === msg.selectedSlot));
      renderPanels();
    } else if (msg.type === "toast") {
      state.uipiWarning = Boolean(msg.uipiWarning);
      showToast(msg.title, msg.detail, msg.level === "warn" && (msg.detail || "").includes("Import"));
    } else if (msg.type === "cycle_slot") {
      const candidates = state.payload && state.payload.candidates ? state.payload.candidates : [];
      if (candidates.length > 1) {
        state.selectedCandidateIdx = (state.selectedCandidateIdx + 1) % candidates.length;
        renderPanels();
      }
    } else if (msg.type === "build_updated") {
      if (state.payload && msg.buildMeta) {
        state.payload.buildMeta = msg.buildMeta;
        renderControlBar(msg.buildMeta, state.payload.candidates || []);
      }
    }
  });
}

const ro = new ResizeObserver(() => notifyResize(false));
ro.observe(shell);

postToHost({ type: "ready" });
