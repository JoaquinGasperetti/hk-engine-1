// ============================================================================
// HK Engine 1 Studio — Editor Visual (Map Editor, Script Editor, Live 3D Play)
// ============================================================================
const state = {
  projects: [],
  activeProjPath: "",
  project: null,
  projectMode: "native",
  maps: [],
  scripts: [],
  modelAssets: [],
  contentAssets: [],
  selectedAssetPath: "",
  activeMapName: "",
  mapData: null,
  activeScriptName: "",
  selectedEntityIdx: -1,
  tool: { mode: "tile", val: 1 },
  painting: false,
  playActive: false,
  activeTab: "map",
  playPlayer: null,
  playKeys: {},
  targetPlatform: "pc",
  previewAssetPath: "",
  viewportCamera: null,
  viewportDrag: null,
  viewportObserver: null,
  viewportLoopRunning: false,
  viewportControlsBound: false,
  layoutDrag: null,
  layoutsInitialized: false,
  layoutControlsBound: false,
  uiMenus: null,
  uiScreen: "mainMenu",
  uiSelectedId: "",
  uiDrag: null,
  uiControlsBound: false,
  lightingControlsBound: false
};

const PALETTE = [
  { mode: "tile", val: 0, label: "Libre",       color: "#141822" },
  { mode: "tile", val: 1, label: "Muro A",      color: "#606c7c" },
  { mode: "tile", val: 2, label: "Muro B",      color: "#86583e" },
  { mode: "tile", val: 3, label: "Muro C",      color: "#842a30" },
  { mode: "tile", val: 4, label: "Salida",      color: "#3ea86c" },
  { mode: "tile", val: 5, label: "Puerta/Reja", color: "#989256" },
  { mode: "ent",  val: "spawn",  label: "Spawn",       color: "#22c55e" },
  { mode: "ent",  val: "item",   label: "Item",        color: "#f59e0b" },
  { mode: "ent",  val: "switch", label: "Interruptor", color: "#14b8a6" },
  { mode: "ent",  val: "npc",    label: "NPC",         color: "#38bdf8" },
  { mode: "ent",  val: "enemy",  label: "Enemigo",     color: "#ef4444" }
];

const TILE_COLORS = ["#121620", "#64748b", "#9a6343", "#992e36", "#22c55e", "#b5a642"];
const ENT_COLORS  = { item: "#f59e0b", switch: "#14b8a6", npc: "#38bdf8", enemy: "#ef4444" };

const LAYOUT_PRESETS = {
  hk: { left: 230, right: 270, content: 166, console: 118, panes: { left: true, right: true, content: true, console: true }, tab: "map" },
  unity: { left: 265, right: 305, content: 190, console: 105, panes: { left: true, right: true, content: true, console: true }, tab: "viewport" },
  unreal: { left: 285, right: 325, content: 235, console: 94, panes: { left: true, right: true, content: true, console: true }, tab: "viewport" }
};

function log(msg) {
  const out = document.getElementById("console-out");
  const ts = new Date().toLocaleTimeString();
  out.textContent += `[${ts}] ${msg}\n`;
  out.scrollTop = out.scrollHeight;
}

function escapeHtml(value) {
  return String(value == null ? "" : value).replace(/[&<>"']/g, ch => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" })[ch]);
}

function currentLayoutConfig() {
  const workspace = document.querySelector(".workspace");
  const rootStyle = getComputedStyle(workspace);
  const width = (property, fallback) => parseInt(rootStyle.getPropertyValue(property), 10) || fallback;
  return {
    left: width("--left-dock-width", 230),
    right: width("--right-dock-width", 270),
    content: parseInt(document.querySelector(".content-browser").style.height, 10) || 166,
    console: parseInt(document.querySelector(".console-dock").style.height, 10) || 118,
    panes: {
      left: !workspace.classList.contains("hide-left"),
      right: !workspace.classList.contains("hide-right"),
      content: !workspace.classList.contains("hide-content"),
      console: !workspace.classList.contains("hide-console")
    },
    tab: state.activeTab || "map"
  };
}

function applyLayoutConfig(config, layoutId) {
  if (!config) return;
  const workspace = document.querySelector(".workspace");
  workspace.style.setProperty("--left-dock-width", `${Math.max(165, Math.min(420, Number(config.left) || 230))}px`);
  workspace.style.setProperty("--right-dock-width", `${Math.max(210, Math.min(440, Number(config.right) || 270))}px`);
  document.querySelector(".content-browser").style.height = `${Math.max(120, Math.min(420, Number(config.content) || 166))}px`;
  document.querySelector(".console-dock").style.height = `${Math.max(64, Math.min(300, Number(config.console) || 118))}px`;
  const panes = config.panes || {};
  workspace.classList.toggle("hide-left", panes.left === false);
  workspace.classList.toggle("hide-right", panes.right === false);
  workspace.classList.toggle("hide-content", panes.content === false);
  workspace.classList.toggle("hide-console", panes.console === false);
  document.querySelectorAll("[data-pane]").forEach(input => { input.checked = panes[input.dataset.pane] !== false; });
  if (config.tab && document.getElementById(`tab-${config.tab}`)) switchTab(config.tab);
  const select = document.getElementById("layout-select");
  if (select && layoutId) select.value = layoutId;
  localStorage.setItem("hk_editor_layout", layoutId || "custom");
  localStorage.setItem("hk_editor_layout_state", JSON.stringify(currentLayoutConfig()));
}

function listSavedLayouts() {
  try { return JSON.parse(localStorage.getItem("hk_editor_saved_layouts") || "[]"); }
  catch (_) { return []; }
}

function populateLayoutOptions() {
  const select = document.getElementById("layout-select");
  select.querySelectorAll("option[data-saved-layout]").forEach(option => option.remove());
  listSavedLayouts().forEach(layout => {
    const option = document.createElement("option");
    option.value = `saved:${layout.id}`;
    option.textContent = layout.name;
    option.dataset.savedLayout = "true";
    select.appendChild(option);
  });
}

function saveNamedLayout() {
  const name = prompt("Nombre para esta disposición:", "Mi layout");
  if (!name || !name.trim()) return;
  const layouts = listSavedLayouts();
  const item = { id: `layout-${Date.now()}`, name: name.trim(), config: currentLayoutConfig() };
  layouts.push(item);
  localStorage.setItem("hk_editor_saved_layouts", JSON.stringify(layouts));
  populateLayoutOptions();
  const select = document.getElementById("layout-select");
  select.value = `saved:${item.id}`;
  localStorage.setItem("hk_editor_layout", select.value);
  localStorage.setItem("hk_editor_layout_state", JSON.stringify(item.config));
  log(`Disposición guardada: ${item.name}`);
}

function initializeLayouts() {
  populateLayoutOptions();
  if (state.layoutsInitialized) return;
  state.layoutsInitialized = true;
  const select = document.getElementById("layout-select");
  select.addEventListener("change", () => {
    const id = select.value;
    if (id.startsWith("saved:")) {
      const saved = listSavedLayouts().find(layout => `saved:${layout.id}` === id);
      if (saved) applyLayoutConfig(saved.config, id);
    } else if (id === "custom") {
      try { applyLayoutConfig(JSON.parse(localStorage.getItem("hk_editor_layout_state") || "{}"), "custom"); }
      catch (_) { applyLayoutConfig(LAYOUT_PRESETS.hk, "hk"); }
    } else applyLayoutConfig(LAYOUT_PRESETS[id], id);
  });
  const active = localStorage.getItem("hk_editor_layout") || "hk";
  if (active.startsWith("saved:")) {
    const saved = listSavedLayouts().find(layout => `saved:${layout.id}` === active);
    if (saved) applyLayoutConfig(saved.config, active);
    else applyLayoutConfig(LAYOUT_PRESETS.hk, "hk");
  } else if (active === "custom") {
    try { applyLayoutConfig(JSON.parse(localStorage.getItem("hk_editor_layout_state") || "{}"), "custom"); }
    catch (_) { applyLayoutConfig(LAYOUT_PRESETS.hk, "hk"); }
  } else applyLayoutConfig(LAYOUT_PRESETS[active] || LAYOUT_PRESETS.hk, LAYOUT_PRESETS[active] ? active : "hk");

  document.getElementById("btn-window-menu").onclick = () => {
    const menu = document.getElementById("window-menu");
    menu.hidden = !menu.hidden;
  };
  document.getElementById("btn-save-layout").onclick = saveNamedLayout;
  document.querySelectorAll("[data-pane]").forEach(input => input.addEventListener("change", () => {
    const workspace = document.querySelector(".workspace");
    const pane = input.dataset.pane;
    workspace.classList.toggle(`hide-${pane}`, !input.checked);
    localStorage.setItem("hk_editor_layout", "custom");
    document.getElementById("layout-select").value = "custom";
    localStorage.setItem("hk_editor_layout_state", JSON.stringify(currentLayoutConfig()));
  }));
  document.addEventListener("pointerdown", ev => {
    if (!ev.target.closest(".window-menu-wrap")) document.getElementById("window-menu").hidden = true;
  });
}

function bindLayoutResizers() {
  if (state.layoutControlsBound) return;
  state.layoutControlsBound = true;
  document.querySelectorAll(".dock-resizer, .content-resizer").forEach(resizer => {
    resizer.addEventListener("pointerdown", ev => {
      ev.preventDefault();
      resizer.setPointerCapture(ev.pointerId);
      resizer.classList.add("dragging");
      state.layoutDrag = { kind: resizer.id, startX: ev.clientX, startY: ev.clientY };
    });
    resizer.addEventListener("pointermove", ev => {
      const drag = state.layoutDrag;
      if (!drag || drag.kind !== resizer.id) return;
      const workspace = document.querySelector(".workspace");
      const rect = workspace.getBoundingClientRect();
      if (drag.kind === "resize-left") {
        workspace.style.setProperty("--left-dock-width", `${Math.max(165, Math.min(420, ev.clientX - rect.left))}px`);
      } else if (drag.kind === "resize-right") {
        workspace.style.setProperty("--right-dock-width", `${Math.max(210, Math.min(440, rect.right - ev.clientX))}px`);
      } else {
        const center = document.querySelector(".center-area").getBoundingClientRect();
        const consoleHeight = workspace.classList.contains("hide-console") ? 0 : document.querySelector(".console-dock").getBoundingClientRect().height;
        const contentHeight = center.bottom - ev.clientY - consoleHeight - 5;
        document.querySelector(".content-browser").style.height = `${Math.max(120, Math.min(420, contentHeight))}px`;
      }
    });
    resizer.addEventListener("pointerup", () => {
      state.layoutDrag = null;
      resizer.classList.remove("dragging");
      localStorage.setItem("hk_editor_layout", "custom");
      document.getElementById("layout-select").value = "custom";
      localStorage.setItem("hk_editor_layout_state", JSON.stringify(currentLayoutConfig()));
    });
  });
}

function setTargetPlatform(platform) {
  state.targetPlatform = platform === "ps2" ? "ps2" : "pc";
  localStorage.setItem("hk_target_platform", state.targetPlatform);
  updateTargetBadge();
  if (state.project) {
    state.project.targetPlatform = state.targetPlatform;
    state.project.targetPS2 = true;
    state.project.targetPC = true;
    state.project.rendererProfile = state.targetPlatform === "ps2" ? "athena-vu1" : "webgl-high";
    state.project.graphicsProfile = state.targetPlatform === "ps2" ? "subsuelo04" : "pc-high";
  }
  document.getElementById("platform-chooser").hidden = true;
  log(`Entorno configurado para ${state.targetPlatform === "ps2" ? "PlayStation 2 · AthenaEnv V4 · perfil Subsuelo04" : "PC · WebGL de alta calidad"}.`);
}

function updateTargetBadge() {
  const button = document.getElementById("btn-target");
  if (!button) return;
  document.body.dataset.target = state.targetPlatform;
  button.textContent = state.targetPlatform === "ps2" ? "Perfil: PS2" : "Perfil: PC";
  button.classList.toggle("ps2-target", state.targetPlatform === "ps2");
  const ps2Export = document.getElementById("btn-export-ps2");
  const pcExport = document.getElementById("btn-export-pc");
  if (ps2Export && pcExport) {
    ps2Export.classList.toggle("target-export", state.targetPlatform === "ps2");
    pcExport.classList.toggle("target-export", state.targetPlatform === "pc");
  }
  updateBudgetBadge();
}

function openPlatformChooser() {
  document.getElementById("platform-chooser").hidden = false;
}

async function api(url, opts) {
  const res = await fetch(url, opts);
  const data = await res.json();
  if (!res.ok || data.error) throw new Error(data.error || "Error API");
  return data;
}

function buildPalette() {
  const bar = document.getElementById("palette-bar");
  bar.innerHTML = "";
  PALETTE.forEach((p, idx) => {
    const btn = document.createElement("button");
    btn.className = "pal-btn" + (idx === 1 ? " active" : "");
    btn.innerHTML = `<span class="swatch" style="background:${p.color}"></span>${p.label}`;
    btn.onclick = () => {
      state.tool = { mode: p.mode, val: p.val };
      bar.querySelectorAll(".pal-btn").forEach(b => b.classList.remove("active"));
      btn.classList.add("active");
    };
    bar.appendChild(btn);
  });
}

function estimateTris(grid) {
  if (!grid) return 0;
  let faces = 0;
  const h = grid.length, w = grid[0].length;
  for (let y = 0; y < h; y++) {
    for (let x = 0; x < w; x++) {
      if (grid[y][x] === 0) { faces += 2; continue; }
      if (x > 0 && grid[y][x - 1] === 0) faces++;
      if (x + 1 < w && grid[y][x + 1] === 0) faces++;
      if (y > 0 && grid[y - 1][x] === 0) faces++;
      if (y + 1 < h && grid[y + 1][x] === 0) faces++;
    }
  }
  return Math.round(faces * 1.15);
}

function drawMapCanvas() {
  const cv = document.getElementById("map-canvas");
  const ctx = cv.getContext("2d");
  if (!state.mapData) return;
  const grid = state.mapData.grid;
  const rows = grid.length, cols = grid[0].length;
  const cell = Math.floor(Math.min(cv.width / cols, cv.height / rows));
  ctx.clearRect(0, 0, cv.width, cv.height);

  for (let y = 0; y < rows; y++) {
    for (let x = 0; x < cols; x++) {
      ctx.fillStyle = TILE_COLORS[grid[y][x]] || TILE_COLORS[1];
      ctx.fillRect(x * cell, y * cell, cell - 1, cell - 1);
    }
  }

  // Spawn del jugador
  const sp = state.mapData.spawn || { x: 2.5, y: 2.5 };
  ctx.fillStyle = "#22c55e";
  ctx.beginPath();
  ctx.arc(sp.x * cell, sp.y * cell, cell * 0.30, 0, Math.PI * 2);
  ctx.fill();

  // Entidades
  (state.mapData.entities || []).forEach((e, idx) => {
    ctx.fillStyle = ENT_COLORS[e.kind] || "#facc15";
    ctx.beginPath();
    ctx.arc(e.x * cell, e.y * cell, cell * 0.28, 0, Math.PI * 2);
    ctx.fill();
    if (idx === state.selectedEntityIdx) {
      ctx.strokeStyle = "#ffffff";
      ctx.lineWidth = 2;
      ctx.stroke();
    }
  });

  updateBudgetBadge();
}

function updateBudgetBadge() {
  const badge = document.getElementById("ps2-budget");
  if (!badge) return;
  badge.textContent = state.targetPlatform === "ps2"
    ? `PS2 Est.: ~${estimateTris(state.mapData && state.mapData.grid)} tris`
    : "PC · WebGL · Modelos 3D";
}

function contentGroup(asset) {
  if (asset.type === "obj") return "3d";
  if (["png", "jpg", "jpeg", "webp"].includes(asset.type)) return "image";
  if (asset.type === "mtl") return "material";
  if (["wav", "ogg"].includes(asset.type)) return "audio";
  return "other";
}

function renderContentBrowser() {
  const grid = document.getElementById("content-grid");
  if (!grid) return;
  const query = (document.getElementById("content-search").value || "").trim().toLowerCase();
  const filter = document.getElementById("content-filter").value || "all";
  const assets = state.contentAssets.filter(asset => {
    const matchesType = filter === "all" || contentGroup(asset) === filter;
    const matchesText = !query || asset.path.toLowerCase().includes(query);
    return matchesType && matchesText;
  });
  document.getElementById("content-count").textContent = `${assets.length} recurso${assets.length === 1 ? "" : "s"}`;
  grid.innerHTML = "";
  if (!assets.length) {
    const empty = document.createElement("div");
    empty.className = "content-empty";
    empty.textContent = state.activeProjPath ? "No hay recursos que coincidan. Importá modelos, materiales o texturas para empezar." : "Abrí un proyecto para explorar sus recursos.";
    grid.appendChild(empty);
    return;
  }
  const icons = { obj: "◇", mtl: "◈", png: "▧", jpg: "▧", jpeg: "▧", webp: "▧", wav: "♫", ogg: "♫" };
  assets.forEach(asset => {
    const card = document.createElement("div");
    card.className = "asset-card" + (asset.path === state.selectedAssetPath ? " selected" : "");
    card.title = `${asset.path}\n${asset.source === "profile" ? "Recurso del perfil Subsuelo04" : "Recurso del proyecto"}`;
    card.draggable = asset.type === "obj";
    const icon = document.createElement("div");
    icon.className = "asset-icon";
    icon.textContent = icons[asset.type] || "·";
    let preview = icon;
    if (contentGroup(asset) === "image") {
      const thumb = document.createElement("img");
      thumb.className = "asset-thumb";
      thumb.alt = "";
      thumb.loading = "lazy";
      thumb.src = `/api/project-asset?path=${encodeURIComponent(state.activeProjPath)}&file=${encodeURIComponent(asset.path)}`;
      preview = thumb;
    }
    const name = document.createElement("div");
    name.className = "asset-card-name";
    name.textContent = asset.name;
    const path = document.createElement("div");
    path.className = "asset-card-path";
    path.textContent = asset.path;
    card.append(preview, name, path);
    card.onclick = () => {
      state.selectedAssetPath = asset.path;
      renderContentBrowser();
      if (asset.type === "obj") {
        const entity = state.mapData && state.mapData.entities && state.mapData.entities[state.selectedEntityIdx];
        if (entity) {
          entity.model = asset.path;
          renderEntityInspector();
          log(`Modelo asignado: ${asset.path}`);
        } else {
          log("Seleccioná una entidad para asignarle este modelo OBJ.");
        }
      }
    };
    card.ondragstart = ev => {
      ev.dataTransfer.setData("text/hk-asset", asset.path);
      ev.dataTransfer.effectAllowed = "copy";
    };
    grid.appendChild(card);
  });
}

async function refreshContentBrowser() {
  if (!state.activeProjPath) { state.contentAssets = []; renderContentBrowser(); return; }
  const data = await api(`/api/content?path=${encodeURIComponent(state.activeProjPath)}`);
  state.contentAssets = data.assets || [];
  renderContentBrowser();
}

function renderLists() {
  const ml = document.getElementById("map-list");
  ml.innerHTML = "";
  state.maps.forEach(m => {
    const li = document.createElement("li");
    li.className = m === state.activeMapName ? "active" : "";
    li.innerHTML = `<span>${m}.json</span><span class="tree-tag">MAP</span>`;
    li.onclick = () => loadMap(m);
    ml.appendChild(li);
  });

  const sl = document.getElementById("script-list");
  sl.innerHTML = "";
  state.scripts.forEach(s => {
    const li = document.createElement("li");
    li.className = s === state.activeScriptName ? "active" : "";
    li.innerHTML = `<span>${s}</span><span class="tree-tag">JS</span>`;
    li.onclick = () => { loadScript(s); switchTab("script"); };
    sl.appendChild(li);
  });

  const el = document.getElementById("entity-list");
  el.innerHTML = "";
  ((state.mapData && state.mapData.entities) || []).forEach((e, idx) => {
    const li = document.createElement("li");
    li.className = idx === state.selectedEntityIdx ? "active" : "";
    li.innerHTML = `<span>${e.label || e.kind}</span><span class="tree-tag">${e.kind.toUpperCase()}</span>`;
    li.onclick = () => { state.selectedEntityIdx = idx; renderLists(); renderEntityInspector(); drawMapCanvas(); };
    el.appendChild(li);
  });
}

function renderEntityInspector() {
  const box = document.getElementById("entity-inspector");
  const ents = (state.mapData && state.mapData.entities) || [];
  const e = ents[state.selectedEntityIdx];
  if (!e) {
    box.innerHTML = '<div class="muted-note">Selecciona una entidad en la lista o coloca una en el mapa.</div>';
    return;
  }
  box.innerHTML = `
    <label>Tipo<input id="ent-kind" value="${escapeHtml(e.kind)}" readonly></label>
    <label>Etiqueta<input id="ent-label" value="${escapeHtml(e.label || "")}"></label>
    <label>Dialogo / Nota<input id="ent-dialog" value="${escapeHtml(e.dialog || "")}"></label>
    <label>Modelo 3D (ruta OBJ)<input id="ent-model" value="${escapeHtml(e.model || "")}" placeholder="assets/models/mi_modelo.obj"></label>
    <div class="row-3">
      <label>Escala<input id="ent-model-scale" type="number" step="0.05" min="0.05" value="${escapeHtml(e.modelScale || 0.55)}"></label>
      <label>Giro Y (rad)<input id="ent-model-rotation" type="number" step="0.1" value="${escapeHtml(e.rotationY || 0)}"></label>
      <label>Altura<input id="ent-model-y" type="number" step="0.1" value="${escapeHtml(e.modelY || 0)}"></label>
    </div>
    <div class="row-3">
      <label>X<input id="ent-x" type="number" step="0.5" value="${escapeHtml(e.x)}"></label>
      <label>Y<input id="ent-y" type="number" step="0.5" value="${escapeHtml(e.y)}"></label>
      <label>&nbsp;<button id="btn-del-ent" class="mini-btn" style="border-color:#ef4444;color:#fca5a5;">Borrar</button></label>
    </div>
  `;
  document.getElementById("ent-label").oninput = ev => { e.label = ev.target.value; renderLists(); };
  document.getElementById("ent-dialog").oninput = ev => { e.dialog = ev.target.value; };
  document.getElementById("ent-model").onchange = ev => { e.model = ev.target.value.trim(); };
  document.getElementById("ent-model-scale").oninput = ev => { e.modelScale = Math.max(0.05, parseFloat(ev.target.value) || 0.55); };
  document.getElementById("ent-model-rotation").oninput = ev => { e.rotationY = parseFloat(ev.target.value) || 0; };
  document.getElementById("ent-model-y").oninput = ev => { e.modelY = parseFloat(ev.target.value) || 0; };
  document.getElementById("ent-x").oninput = ev => { e.x = parseFloat(ev.target.value) || 1.5; drawMapCanvas(); };
  document.getElementById("ent-y").oninput = ev => { e.y = parseFloat(ev.target.value) || 1.5; drawMapCanvas(); };
  document.getElementById("btn-del-ent").onclick = () => {
    ents.splice(state.selectedEntityIdx, 1);
    state.selectedEntityIdx = -1;
    renderLists(); renderEntityInspector(); drawMapCanvas();
  };
}

function syncInspectorFields() {
  if (state.project) {
    document.getElementById("inp-proj-name").value = state.project.name || "";
    document.getElementById("inp-proj-genre").value = state.project.genre || "";
    document.getElementById("inp-proj-author").value = state.project.author || "";
  }
  if (state.mapData) {
    const a = state.mapData.atmosphere || { clearR: 8, clearG: 10, clearB: 16, lightMul: 1.0 };
    document.getElementById("inp-map-name").value = state.mapData.name || "";
    document.getElementById("inp-atmo-r").value = a.clearR;
    document.getElementById("inp-atmo-g").value = a.clearG;
    document.getElementById("inp-atmo-b").value = a.clearB;
    document.getElementById("inp-atmo-light").value = a.lightMul;
    syncLightingInspector();
  }
}

function defaultLighting() {
  return { mode: "realtime", yaw: 0.72, elevation: 0.85, intensity: 1.0, ambient: 0.32, color: "#fff1d0", shadows: true, shadowResolution: 512, bakedFloor: null };
}

function ensureLighting() {
  if (!state.mapData) return null;
  if (!state.mapData.lighting) state.mapData.lighting = defaultLighting();
  else Object.assign(state.mapData.lighting, Object.fromEntries(Object.entries(defaultLighting()).filter(([key]) => key !== "bakedFloor" && state.mapData.lighting[key] === undefined)));
  return state.mapData.lighting;
}

function studioGridHash(grid) {
  let hash = 2166136261;
  for (let y = 0; y < grid.length; y++) {
    const row = grid[y] || [];
    hash = Math.imul(hash ^ row.length, 16777619);
    for (let x = 0; x < row.length; x++) hash = Math.imul(hash ^ (row[x] | 0), 16777619);
  }
  return grid.length + ":" + hash;
}

function syncLightingInspector() {
  const lighting = state.mapData && state.mapData.lighting || defaultLighting();
  document.getElementById("light-mode").value = lighting.mode || "realtime";
  document.getElementById("light-yaw").value = lighting.yaw === undefined ? 0.72 : lighting.yaw;
  document.getElementById("light-elevation").value = lighting.elevation === undefined ? 0.85 : lighting.elevation;
  document.getElementById("light-intensity").value = lighting.intensity === undefined ? 1 : lighting.intensity;
  document.getElementById("light-ambient").value = lighting.ambient === undefined ? 0.32 : lighting.ambient;
  document.getElementById("light-color").value = lighting.color || "#fff1d0";
  document.getElementById("light-shadows").checked = lighting.shadows !== false;
  document.getElementById("light-quality").value = String(lighting.shadowResolution || 512);
  const bake = lighting.bakedFloor;
  const valid = bake && state.mapData && bake.gridHash === studioGridHash(state.mapData.grid);
  const status = document.getElementById("lighting-status");
  if (lighting.mode === "baked") status.textContent = valid ? "Sombras estáticas precalculadas para esta grilla." : "Las sombras precalculadas faltan o quedaron desactualizadas.";
  else if (lighting.mode === "mixed") status.textContent = valid ? "Sombras dinámicas y sombras estáticas precalculadas." : "Sombras dinámicas activas; precociná para sumar oclusión estática.";
  else status.textContent = lighting.shadows === false ? "Luz directa activa, sombras desactivadas." : "Mapa de sombras direccional actualizado en tiempo real.";
}

function bakeMapShadows() {
  if (!state.mapData) return;
  const lighting = ensureLighting();
  const yawValue = Number(lighting.yaw), elevationValue = Number(lighting.elevation);
  const yaw = Number.isFinite(yawValue) ? yawValue : 0.72;
  const elevation = Math.max(0.08, Math.min(1.5, Number.isFinite(elevationValue) ? elevationValue : 0.85));
  const dx = -Math.cos(yaw), dz = -Math.sin(yaw);
  const grid = state.mapData.grid;
  const rows = grid.length, cols = grid[0].length;
  const maxDistance = Math.max(rows, cols) + 2;
  const probes = [[-0.24, -0.24], [0.24, -0.24], [-0.24, 0.24], [0.24, 0.24]];
  const verticalRise = Math.tan(elevation) * 2;
  const values = grid.map((row, y) => row.map((tile, x) => {
    if (tile !== 0) return 1;
    let occluded = 0;
    for (let p = 0; p < probes.length; p++) {
      let blocked = false;
      for (let distance = 0.3; distance < maxDistance; distance += 0.3) {
        const gx = Math.floor(x + 0.5 + probes[p][0] + dx * distance);
        const gy = Math.floor(y + 0.5 + probes[p][1] + dz * distance);
        if (gy < 0 || gy >= rows || gx < 0 || gx >= cols) break;
        if (grid[gy][gx] > 0 && distance * verticalRise < 2.6) { blocked = true; break; }
      }
      if (blocked) occluded++;
    }
    return Math.max(0.35, 1 - occluded / probes.length * 0.65);
  }));
  lighting.bakedFloor = { gridHash: studioGridHash(grid), values, yaw, elevation };
  if (lighting.mode === "realtime") lighting.mode = "baked";
  syncLightingInspector();
  log("Sombras de la grilla precalculadas y guardadas con el mapa.");
}

function bindLightingInspector() {
  if (state.lightingControlsBound) return;
  state.lightingControlsBound = true;
  const controls = ["light-mode", "light-yaw", "light-elevation", "light-intensity", "light-ambient", "light-color", "light-shadows", "light-quality"];
  controls.forEach(id => {
    const el = document.getElementById(id);
    el.addEventListener("input", () => {
      const lighting = ensureLighting();
      if (!lighting) return;
      if (id === "light-mode") lighting.mode = el.value;
      else if (id === "light-yaw") { lighting.yaw = Number(el.value); lighting.bakedFloor = null; }
      else if (id === "light-elevation") { lighting.elevation = Number(el.value); lighting.bakedFloor = null; }
      else if (id === "light-intensity") lighting.intensity = Number(el.value);
      else if (id === "light-ambient") lighting.ambient = Number(el.value);
      else if (id === "light-color") lighting.color = el.value;
      else if (id === "light-shadows") lighting.shadows = el.checked;
      else if (id === "light-quality") lighting.shadowResolution = Number(el.value);
      syncLightingInspector();
    });
    el.addEventListener("change", () => {
      const lighting = state.mapData && state.mapData.lighting;
      if (lighting && lighting.mode === "baked" && !lighting.bakedFloor) syncLightingInspector();
    });
  });
}

function defaultWidgetMenu(screen) {
  const title = state.project && state.project.name || "HK GAME";
  const base = { width: 1280, height: 720, name: screen === "hud" ? "HUD" : screen === "pause" ? "Pause Menu" : "Main Menu" };
  if (screen === "hud") return { ...base, widgets: [
    { id: "hud-panel", type: "panel", name: "Barra superior", x: 24, y: 18, width: 440, height: 56, background: "#08111ddd", color: "#ffffff", text: "" },
    { id: "hud-title", type: "text", name: "Nombre de nivel", x: 44, y: 28, width: 250, height: 34, background: "#00000000", color: "#ffe08a", text: "NIVEL" },
    { id: "hud-progress", type: "progress", name: "Energía", x: 900, y: 30, width: 300, height: 28, background: "#182633", color: "#ffffff", text: "ENERGÍA", value: 0.72 }
  ] };
  if (screen === "pause") return { ...base, widgets: [
    { id: "pause-bg", type: "panel", name: "Fondo", x: 0, y: 0, width: 1280, height: 720, background: "#07101df2", color: "#ffffff", text: "" },
    { id: "pause-title", type: "text", name: "Título", x: 430, y: 230, width: 420, height: 88, background: "#00000000", color: "#ffffff", text: "PAUSA" },
    { id: "pause-resume", type: "button", name: "Continuar", x: 490, y: 355, width: 300, height: 68, background: "#126b62", color: "#ffffff", text: "CONTINUAR" }
  ] };
  return { ...base, widgets: [
    { id: "menu-bg", type: "panel", name: "Fondo", x: 0, y: 0, width: 1280, height: 720, background: "#07101de8", color: "#ffffff", text: "" },
    { id: "menu-title", type: "text", name: "Título", x: 72, y: 84, width: 620, height: 100, background: "#00000000", color: "#f3f5f9", text: title, fontSize: 64 },
    { id: "menu-subtitle", type: "text", name: "Subtítulo", x: 82, y: 185, width: 560, height: 48, background: "#00000000", color: "#57d7d1", text: "HK ENTERTAINMENT" },
    { id: "menu-start", type: "button", name: "Iniciar", x: 82, y: 278, width: 320, height: 70, background: "#126b62", color: "#ffffff", text: "INICIAR JUEGO", action: "start" }
  ] };
}

function ensureUIMenus() {
  if (!state.project) return;
  const saved = state.project.ui && state.project.ui.menus || {};
  state.uiMenus = {
    mainMenu: saved.mainMenu || defaultWidgetMenu("mainMenu"),
    hud: saved.hud || defaultWidgetMenu("hud"),
    pause: saved.pause || defaultWidgetMenu("pause")
  };
}

function currentUIMenu() {
  if (!state.uiMenus) ensureUIMenus();
  return state.uiMenus && state.uiMenus[state.uiScreen];
}

function addUIWidget(type) {
  const menu = currentUIMenu();
  if (!menu) return;
  const presets = {
    panel: { name: "Panel", width: 380, height: 180, background: "#18222dcc", color: "#ffffff", text: "" },
    text: { name: "Texto", width: 360, height: 72, background: "#00000000", color: "#ffffff", text: "Nuevo texto", fontSize: 32 },
    button: { name: "Botón", width: 260, height: 62, background: "#126b62", color: "#ffffff", text: "NUEVO BOTÓN", action: "start" },
    progress: { name: "Progreso", width: 320, height: 32, background: "#192a38", color: "#ffffff", text: "PROGRESO", value: 0.6 },
    image: { name: "Imagen", width: 240, height: 160, background: "#293949", color: "#dce9f2", text: "IMAGEN" }
  };
  const widget = { id: `widget-${Date.now()}`, type, x: 120, y: 120, ...presets[type] };
  menu.widgets.push(widget);
  state.uiSelectedId = widget.id;
  renderUIDesigner();
}

function renderUIWidget(widget) {
  const canvas = document.getElementById("ui-design-canvas");
  const el = document.createElement("div");
  el.className = "ui-widget" + (widget.id === state.uiSelectedId ? " selected" : "");
  el.dataset.widgetId = widget.id;
  el.dataset.type = widget.type;
  el.style.left = `${(widget.x / currentUIMenu().width) * 100}%`;
  el.style.top = `${(widget.y / currentUIMenu().height) * 100}%`;
  el.style.width = `${(widget.width / currentUIMenu().width) * 100}%`;
  el.style.height = `${(widget.height / currentUIMenu().height) * 100}%`;
  el.style.boxSizing = "border-box";
  el.style.background = widget.background || "transparent";
  el.style.color = widget.color || "#ffffff";
  el.style.fontSize = `${Math.max(8, (Number(widget.fontSize) || 18) * canvas.clientWidth / currentUIMenu().width)}px`;
  el.style.setProperty("--progress", `${Math.max(0, Math.min(1, Number(widget.value) || 0)) * 100}%`);
  if (widget.type === "progress") {
    const fill = document.createElement("span"); fill.className = "ui-progress-fill";
    el.appendChild(fill);
  }
  const label = document.createElement("span");
  label.className = "ui-widget-label";
  label.textContent = widget.type === "image" && !widget.text ? "IMAGEN" : widget.text || "";
  el.appendChild(label);
  el.title = `${widget.name} · ${widget.type}`;
  if (widget.id === state.uiSelectedId) {
    const handle = document.createElement("span");
    handle.className = "ui-resize-handle";
    el.appendChild(handle);
  }
  canvas.appendChild(el);
}

function renderUIWidgetList(menu) {
  const list = document.getElementById("ui-widget-list");
  list.innerHTML = "";
  menu.widgets.forEach(widget => {
    const li = document.createElement("li");
    li.className = "ui-widget-list-item" + (widget.id === state.uiSelectedId ? " active" : "");
    const name = document.createElement("span");
    name.textContent = widget.name || widget.type;
    const type = document.createElement("span");
    type.className = "tree-tag";
    type.textContent = widget.type.toUpperCase();
    li.append(name, type);
    li.onclick = () => { state.uiSelectedId = widget.id; renderUIDesigner(); };
    list.appendChild(li);
  });
}

function renderUIInspector(widget) {
  const inspector = document.getElementById("widget-inspector");
  if (!widget) { inspector.innerHTML = '<div class="muted-note">Elegí un widget en la jerarquía o en el diseñador.</div>'; return; }
  inspector.innerHTML = `
    <label>Nombre<input id="widget-name" value="${escapeHtml(widget.name || "")}"></label>
    <label>Tipo<input value="${escapeHtml(widget.type)}" readonly></label>
    <label>Texto / etiqueta<input id="widget-text" value="${escapeHtml(widget.text || "")}"></label>
    <div class="row-2"><label>X<input id="widget-x" type="number" value="${widget.x}"></label><label>Y<input id="widget-y" type="number" value="${widget.y}"></label></div>
    <div class="row-2"><label>Ancho<input id="widget-width" type="number" min="1" value="${widget.width}"></label><label>Alto<input id="widget-height" type="number" min="1" value="${widget.height}"></label></div>
    <div class="row-2"><label>Fondo<input id="widget-background" type="color" value="${/^#[0-9a-f]{6}$/i.test(widget.background || "") ? widget.background : "#18222d"}"></label><label>Texto<input id="widget-color" type="color" value="${/^#[0-9a-f]{6}$/i.test(widget.color || "") ? widget.color : "#ffffff"}"></label></div>
    <label>Tamaño de texto<input id="widget-font-size" type="number" min="8" max="160" value="${Number(widget.fontSize) || 24}"></label>
    <label>Valor de progreso<input id="widget-value" type="number" min="0" max="1" step="0.05" value="${Number(widget.value) || 0}"></label>
    <button id="btn-widget-delete" class="mini-btn">Eliminar widget</button>
  `;
  const connect = (id, key, numeric, visual) => {
    const el = document.getElementById(id);
    const update = () => {
      if (numeric) {
        const value = Number(el.value);
        if (!Number.isFinite(value)) return;
        const menu = currentUIMenu();
        const max = key === "x" ? menu.width - widget.width : key === "y" ? menu.height - widget.height : key === "width" ? menu.width - widget.x : key === "height" ? menu.height - widget.y : Infinity;
        const min = key === "width" ? 24 : key === "height" ? 20 : 0;
        widget[key] = Math.max(min, Math.min(max, value));
        el.value = widget[key];
      } else widget[key] = el.value;
      if (key === "name") renderUIWidgetList(currentUIMenu());
      if (visual) syncUIWidgetVisual(widget);
    };
    el.addEventListener("input", update);
    el.addEventListener("change", update);
  };
  connect("widget-name", "name", false, false);
  connect("widget-text", "text", false, true);
  connect("widget-x", "x", true, true); connect("widget-y", "y", true, true);
  connect("widget-width", "width", true, true); connect("widget-height", "height", true, true);
  connect("widget-background", "background", false, true); connect("widget-color", "color", false, true);
  connect("widget-font-size", "fontSize", true, true); connect("widget-value", "value", true, true);
  document.getElementById("btn-widget-delete").onclick = () => {
    const menu = currentUIMenu();
    menu.widgets = menu.widgets.filter(item => item.id !== widget.id);
    state.uiSelectedId = "";
    renderUIDesigner();
  };
}

function syncUIWidgetVisual(widget) {
  const canvas = document.getElementById("ui-design-canvas");
  const menu = currentUIMenu();
  const el = Array.from(canvas.querySelectorAll(".ui-widget")).find(item => item.dataset.widgetId === widget.id);
  if (!el || !menu) return;
  el.style.left = `${(widget.x / menu.width) * 100}%`; el.style.top = `${(widget.y / menu.height) * 100}%`;
  el.style.width = `${(widget.width / menu.width) * 100}%`; el.style.height = `${(widget.height / menu.height) * 100}%`;
  el.style.boxSizing = "border-box";
  el.style.background = widget.background || "transparent"; el.style.color = widget.color || "#ffffff";
  el.style.fontSize = `${Math.max(8, (Number(widget.fontSize) || 18) * canvas.clientWidth / menu.width)}px`;
  el.style.setProperty("--progress", `${Math.max(0, Math.min(1, Number(widget.value) || 0)) * 100}%`);
  const label = el.querySelector(".ui-widget-label");
  if (label) label.textContent = widget.type === "image" && !widget.text ? "IMAGEN" : widget.text || "";
  if (widget.id === state.uiSelectedId) {
    if (!el.querySelector(".ui-resize-handle")) {
      const handle = document.createElement("span");
      handle.className = "ui-resize-handle";
      el.appendChild(handle);
    }
  }
}

function renderUIDesigner() {
  const menu = currentUIMenu();
  if (!menu) return;
  document.getElementById("ui-screen").value = state.uiScreen;
  document.getElementById("ui-menu-name").value = menu.name || "Menu";
  const canvas = document.getElementById("ui-design-canvas");
  canvas.dataset.resolution = `${menu.width} × ${menu.height}`;
  canvas.style.aspectRatio = `${menu.width} / ${menu.height}`;
  document.getElementById("ui-resolution").value = `${menu.width}x${menu.height}`;
  canvas.innerHTML = "";
  menu.widgets.forEach(renderUIWidget);
  renderUIWidgetList(menu);
  renderUIInspector(menu.widgets.find(widget => widget.id === state.uiSelectedId));
}

function saveUIDesigner() {
  if (!state.project) { log("Abrí un proyecto para guardar la interfaz."); return; }
  if (state.projectMode !== "native") { log("El editor de widgets guarda proyectos HK nativos."); return; }
  const menu = currentUIMenu();
  menu.name = document.getElementById("ui-menu-name").value || menu.name;
  if (!state.project.ui) state.project.ui = {};
  state.project.ui.menus = state.uiMenus;
  saveAll().then(() => log(`Interfaz guardada: ${menu.name}`)).catch(error => log("ERROR guardando la interfaz: " + error.message));
}

function bindUIDesigner() {
  if (state.uiControlsBound) return;
  state.uiControlsBound = true;
  document.querySelectorAll("[data-widget-type]").forEach(button => button.addEventListener("click", () => addUIWidget(button.dataset.widgetType)));
  document.getElementById("ui-screen").addEventListener("change", ev => {
    state.uiScreen = ev.target.value;
    state.uiSelectedId = "";
    renderUIDesigner();
  });
  document.getElementById("ui-menu-name").addEventListener("input", ev => { const menu = currentUIMenu(); if (menu) menu.name = ev.target.value; });
  document.getElementById("ui-resolution").addEventListener("change", ev => {
    const [width, height] = ev.target.value.split("x").map(Number);
    const menu = currentUIMenu();
    if (!menu) return;
    menu.width = width; menu.height = height;
    renderUIDesigner();
  });
  document.getElementById("btn-ui-reset").onclick = () => {
    state.uiMenus[state.uiScreen] = defaultWidgetMenu(state.uiScreen);
    state.uiSelectedId = "";
    renderUIDesigner();
  };
  document.getElementById("btn-ui-save").onclick = saveUIDesigner;
  const canvas = document.getElementById("ui-design-canvas");
  canvas.addEventListener("pointerdown", ev => {
    const item = ev.target.closest(".ui-widget");
    if (!item) { state.uiSelectedId = ""; renderUIDesigner(); return; }
    state.uiSelectedId = item.dataset.widgetId;
    const widget = currentUIMenu().widgets.find(value => value.id === state.uiSelectedId);
    const menu = currentUIMenu();
    const rect = canvas.getBoundingClientRect();
    canvas.setPointerCapture(ev.pointerId);
    state.uiDrag = { id: widget.id, startX: ev.clientX, startY: ev.clientY, x: widget.x, y: widget.y, width: widget.width, height: widget.height, scaleX: menu.width / rect.width, scaleY: menu.height / rect.height, resize: !!ev.target.closest(".ui-resize-handle") };
    renderUIDesigner();
  });
  canvas.addEventListener("pointermove", ev => {
    const drag = state.uiDrag;
    if (!drag) return;
    const menu = currentUIMenu();
    const widget = menu && menu.widgets.find(value => value.id === drag.id);
    if (!widget) return;
    const dx = (ev.clientX - drag.startX) * drag.scaleX, dy = (ev.clientY - drag.startY) * drag.scaleY;
    if (drag.resize) {
      widget.width = Math.max(24, Math.min(menu.width - widget.x, Math.round(drag.width + dx)));
      widget.height = Math.max(20, Math.min(menu.height - widget.y, Math.round(drag.height + dy)));
    } else {
      widget.x = Math.round(Math.max(0, Math.min(menu.width - widget.width, drag.x + dx)));
      widget.y = Math.round(Math.max(0, Math.min(menu.height - widget.height, drag.y + dy)));
    }
    syncUIWidgetVisual(widget);
    ["x", "y", "width", "height"].forEach(key => { const field = document.getElementById(`widget-${key}`); if (field) field.value = widget[key]; });
  });
  canvas.addEventListener("pointerup", () => { state.uiDrag = null; });
}

async function loadProject(path) {
  state.activeProjPath = path;
  state.previewAssetPath = "";
  state.contentAssets = [];
  state.selectedAssetPath = "";
  const data = await api(`/api/project?path=${encodeURIComponent(path)}`);
  state.project = data.project;
  state.projectMode = data.mode || "native";
  state.uiScreen = "mainMenu";
  state.uiSelectedId = "";
  ensureUIMenus();
  state.modelAssets = data.models || [];
  if (state.project.targetPlatform === "pc" || state.project.targetPlatform === "ps2") {
    state.targetPlatform = state.project.targetPlatform;
    localStorage.setItem("hk_target_platform", state.targetPlatform);
    updateTargetBadge();
  }
  state.maps = data.maps;
  state.scripts = data.scripts;
  state.selectedEntityIdx = -1;
  await refreshContentBrowser();
  syncInspectorFields();
  if (state.maps.length) await loadMap(state.maps[0]);
  if (state.scripts.length) await loadScript(state.scripts[0]);
  if (state.activeTab === "ui") renderUIDesigner();
  if (state.activeTab === "viewport") await loadPreviewAssets();
  if (state.playActive) initPlayPreview();
  log(`Proyecto cargado: ${state.project.name} (${path})`);
}

async function loadMap(name) {
  state.activeMapName = name;
  const data = await api(`/api/map?path=${encodeURIComponent(state.activeProjPath)}&name=${encodeURIComponent(name)}`);
  state.mapData = data.map;
  state.selectedEntityIdx = -1;
  frameViewportScene();
  syncInspectorFields();
  renderLists();
  renderEntityInspector();
  drawMapCanvas();
}

async function loadScript(name) {
  state.activeScriptName = name;
  const data = await api(`/api/script?path=${encodeURIComponent(state.activeProjPath)}&name=${encodeURIComponent(name)}`);
  document.getElementById("active-script-name").textContent = `${data.folder || "scripts"}/${name}`;
  document.getElementById("script-editor").value = data.code;
  renderLists();
}

async function saveAll() {
  state.project.name = document.getElementById("inp-proj-name").value;
  state.project.genre = document.getElementById("inp-proj-genre").value;
  state.project.author = document.getElementById("inp-proj-author").value;
  state.project.targetPlatform = state.targetPlatform;
  state.project.targetPS2 = true;
  state.project.targetPC = true;
  state.project.rendererProfile = state.targetPlatform === "ps2" ? "athena-vu1" : "webgl-high";
  state.project.graphicsProfile = state.targetPlatform === "ps2" ? "subsuelo04" : "pc-high";
  if (state.uiMenus) {
    if (!state.project.ui) state.project.ui = {};
    state.project.ui.menus = state.uiMenus;
  }
  state.mapData.name = document.getElementById("inp-map-name").value;
  state.mapData.atmosphere = {
    clearR: parseInt(document.getElementById("inp-atmo-r").value, 10) || 8,
    clearG: parseInt(document.getElementById("inp-atmo-g").value, 10) || 10,
    clearB: parseInt(document.getElementById("inp-atmo-b").value, 10) || 16,
    lightMul: parseFloat(document.getElementById("inp-atmo-light").value) || 1.0
  };
  await api("/api/save-project", { method: "POST", body: JSON.stringify({ path: state.activeProjPath, project: state.project }) });
  await api("/api/save-map", { method: "POST", body: JSON.stringify({ path: state.activeProjPath, name: state.activeMapName, map: state.mapData }) });
  await api("/api/save-script", { method: "POST", body: JSON.stringify({ path: state.activeProjPath, name: state.activeScriptName, code: document.getElementById("script-editor").value }) });
  log("Cambios guardados en disco (project.json, mapa y script).");
}

function applyCanvasTool(ev) {
  if (!state.mapData) return;
  const cv = document.getElementById("map-canvas");
  const rect = cv.getBoundingClientRect();
  const grid = state.mapData.grid;
  const rows = grid.length, cols = grid[0].length;
  const cell = Math.floor(Math.min(cv.width / cols, cv.height / rows));
  const gx = Math.floor(((ev.clientX - rect.left) * (cv.width / rect.width)) / cell);
  const gy = Math.floor(((ev.clientY - rect.top) * (cv.height / rect.height)) / cell);
  if (gx < 0 || gx >= cols || gy < 0 || gy >= rows) return;

  if (state.tool.mode === "tile") {
    grid[gy][gx] = state.tool.val;
    if (state.mapData.lighting && state.mapData.lighting.bakedFloor) {
      state.mapData.lighting.bakedFloor = null;
      syncLightingInspector();
    }
    drawMapCanvas();
  } else if (!state.painting) {
    if (grid[gy][gx] !== 0) { log("Coloca entidades solo sobre celdas libres (0)."); return; }
    if (state.tool.val === "spawn") {
      state.mapData.spawn = { x: gx + 0.5, y: gy + 0.5, ang: -1.5708 };
    } else {
      state.mapData.entities = state.mapData.entities || [];
      state.mapData.entities.push({ kind: state.tool.val, x: gx + 0.5, y: gy + 0.5, label: state.tool.val.toUpperCase(), dialog: "" });
      state.selectedEntityIdx = state.mapData.entities.length - 1;
      renderLists();
      renderEntityInspector();
    }
    drawMapCanvas();
  }
}

function switchTab(name) {
  document.querySelectorAll(".tab").forEach(t => t.classList.toggle("active", t.dataset.tab === name));
  document.querySelectorAll(".tab-panel").forEach(p => p.classList.toggle("active", p.id === "tab-" + name));
  state.playActive = (name === "play");
  state.activeTab = name;
  const designingUI = name === "ui";
  document.getElementById("project-inspector").hidden = designingUI;
  document.getElementById("atmosphere-inspector").hidden = designingUI;
  document.getElementById("lighting-inspector").hidden = designingUI;
  document.getElementById("entity-inspector-section").hidden = designingUI;
  document.getElementById("widget-inspector-section").hidden = !designingUI;
  if (designingUI) renderUIDesigner();
  if (name === "viewport" || name === "play") mountRendererCanvas(name);
  if (state.playActive) initPlayPreview();
  if (name === "viewport") {
    loadPreviewAssets().catch(e => log("ERROR cargando recursos para el viewport: " + e.message));
    if (!state.viewportLoopRunning) {
      state.viewportLoopRunning = true;
      requestAnimationFrame(tickEditorViewport);
    }
  }
}

function mountRendererCanvas(tab) {
  const canvas = document.getElementById("play-gl-canvas");
  const host = document.getElementById(tab === "play" ? "play-stage" : "viewport-canvas-host");
  if (!canvas || !host) return;
  if (canvas.parentElement !== host) host.insertBefore(canvas, host.firstChild);
  if (tab === "play") {
    canvas.width = 960;
    canvas.height = 540;
    canvas.style.width = "";
    canvas.style.height = "";
  } else {
    resizeViewportCanvas();
  }
}

function resizeViewportCanvas() {
  if (state.activeTab !== "viewport") return;
  const host = document.getElementById("viewport-canvas-host");
  const canvas = document.getElementById("play-gl-canvas");
  if (!host || !canvas) return;
  const rect = host.getBoundingClientRect();
  if (rect.width < 2 || rect.height < 2) return;
  const ratio = Math.min(2, window.devicePixelRatio || 1);
  const width = Math.max(1, Math.round(rect.width * ratio));
  const height = Math.max(1, Math.round(rect.height * ratio));
  if (canvas.width !== width || canvas.height !== height) {
    canvas.width = width;
    canvas.height = height;
  }
}

function frameViewportScene() {
  if (!state.mapData || !state.mapData.grid || !state.mapData.grid.length) return;
  const rows = state.mapData.grid.length;
  const cols = state.mapData.grid[0].length;
  state.viewportCamera = {
    target: [cols, 0, rows],
    yaw: 0.72,
    pitch: 0.76,
    distance: Math.max(12, Math.max(rows, cols) * 2.45)
  };
}

function frameViewportSelection() {
  const entity = state.mapData && state.mapData.entities && state.mapData.entities[state.selectedEntityIdx];
  if (!entity) { frameViewportScene(); return; }
  if (!state.viewportCamera) frameViewportScene();
  state.viewportCamera.target = [entity.x * 2, 0, entity.y * 2];
  state.viewportCamera.distance = 7;
}

function tickEditorViewport() {
  if (state.activeTab !== "viewport") { state.viewportLoopRunning = false; return; }
  resizeViewportCanvas();
  if (state.mapData && typeof HKPCRenderer !== "undefined") {
    const ok = HKPCRenderer.renderEditorScene(state.mapData, state.viewportCamera, state.selectedEntityIdx);
    if (ok) {
      const stats = HKPCRenderer.getStats();
      document.getElementById("viewport-stats").textContent = `WebGL · ${stats.triangles.toLocaleString()} tris · ${stats.drawCalls} draw calls`;
    }
  }
  requestAnimationFrame(tickEditorViewport);
}

function pickViewportEntity(clientX, clientY) {
  const canvas = document.getElementById("play-gl-canvas");
  const rect = canvas.getBoundingClientRect();
  const map = state.mapData;
  if (!map || !map.entities || !state.viewportCamera || !rect.width || !rect.height) return -1;
  const camera = state.viewportCamera;
  const yaw = Number(camera.yaw) || 0.72;
  const pitch = Math.max(0.12, Math.min(1.43, Number(camera.pitch) || 0.76));
  const distance = Math.max(3, Number(camera.distance) || 20);
  const target = camera.target;
  const horizontal = Math.cos(pitch) * distance;
  const eye = [target[0] + Math.sin(yaw) * horizontal, target[1] + Math.sin(pitch) * distance, target[2] + Math.cos(yaw) * horizontal];
  const forward = [target[0] - eye[0], target[1] - eye[1], target[2] - eye[2]];
  const forwardLen = Math.hypot(...forward) || 1;
  for (let i = 0; i < 3; i++) forward[i] /= forwardLen;
  const right = [Math.cos(yaw), 0, -Math.sin(yaw)];
  const up = [right[1] * forward[2] - right[2] * forward[1], right[2] * forward[0] - right[0] * forward[2], right[0] * forward[1] - right[1] * forward[0]];
  const focal = rect.height * 0.5 / Math.tan(52 * Math.PI / 360);
  const px = clientX - rect.left, py = clientY - rect.top;
  let best = -1, bestDistance = 28;
  map.entities.forEach((entity, index) => {
    const relative = [entity.x * 2 - eye[0], 0.65 - eye[1], entity.y * 2 - eye[2]];
    const depth = relative[0] * forward[0] + relative[1] * forward[1] + relative[2] * forward[2];
    if (depth <= 0) return;
    const screenX = rect.width * 0.5 + (relative[0] * right[0] + relative[1] * right[1] + relative[2] * right[2]) * focal / depth;
    const screenY = rect.height * 0.5 - (relative[0] * up[0] + relative[1] * up[1] + relative[2] * up[2]) * focal / depth;
    const delta = Math.hypot(screenX - px, screenY - py);
    if (delta < bestDistance) { bestDistance = delta; best = index; }
  });
  return best;
}

function bindViewportControls() {
  if (state.viewportControlsBound) return;
  state.viewportControlsBound = true;
  const canvas = document.getElementById("play-gl-canvas");
  canvas.addEventListener("contextmenu", ev => ev.preventDefault());
  canvas.addEventListener("pointerdown", ev => {
    if (state.activeTab !== "viewport") return;
    canvas.setPointerCapture(ev.pointerId);
    state.viewportDrag = { x: ev.clientX, y: ev.clientY, button: ev.button, moved: false };
  });
  canvas.addEventListener("pointermove", ev => {
    if (!state.viewportDrag || state.activeTab !== "viewport") return;
    const drag = state.viewportDrag;
    const dx = ev.clientX - drag.x, dy = ev.clientY - drag.y;
    if (Math.abs(dx) + Math.abs(dy) > 2) drag.moved = true;
    if (!state.viewportCamera) frameViewportScene();
    const camera = state.viewportCamera;
    if (drag.button === 2 || drag.button === 1) {
      const scale = camera.distance / Math.max(140, canvas.clientHeight) * 1.8;
      const yaw = camera.yaw;
      const right = [Math.cos(yaw), -Math.sin(yaw)];
      const forward = [-Math.sin(yaw), -Math.cos(yaw)];
      camera.target[0] += (-dx * right[0] + dy * forward[0]) * scale;
      camera.target[2] += (-dx * right[1] + dy * forward[1]) * scale;
    } else {
      camera.yaw -= dx * 0.008;
      camera.pitch = Math.max(0.12, Math.min(1.43, camera.pitch + dy * 0.006));
    }
    drag.x = ev.clientX;
    drag.y = ev.clientY;
  });
  canvas.addEventListener("pointerup", ev => {
    if (!state.viewportDrag) return;
    if (!state.viewportDrag.moved && state.activeTab === "viewport") {
      state.selectedEntityIdx = pickViewportEntity(ev.clientX, ev.clientY);
      renderLists();
      renderEntityInspector();
    }
    state.viewportDrag = null;
  });
  canvas.addEventListener("wheel", ev => {
    if (state.activeTab !== "viewport") return;
    ev.preventDefault();
    if (!state.viewportCamera) frameViewportScene();
    state.viewportCamera.distance = Math.max(4, Math.min(220, state.viewportCamera.distance * Math.exp(ev.deltaY * 0.001)));
  }, { passive: false });
  canvas.addEventListener("dragover", ev => { if (ev.dataTransfer.types.includes("text/hk-asset")) { ev.preventDefault(); ev.dataTransfer.dropEffect = "copy"; } });
  canvas.addEventListener("drop", ev => {
    const path = ev.dataTransfer.getData("text/hk-asset");
    if (!path || !state.mapData) return;
    ev.preventDefault();
    const entity = state.mapData.entities && state.mapData.entities[state.selectedEntityIdx];
    if (!entity) { log("Seleccioná una entidad para asignarle el modelo arrastrado."); return; }
    entity.model = path;
    state.selectedAssetPath = path;
    renderEntityInspector();
    renderContentBrowser();
    log(`Modelo asignado: ${path}`);
  });
}

// Vista previa 3D interactiva en vivo dentro del editor
function initPlayPreview() {
  if (!state.mapData) return;
  const sp = state.mapData.spawn || { x: 2.5, y: 2.5, ang: 0 };
  state.playPlayer = { x: sp.x, y: sp.y, ang: sp.ang || 0, crouched: false, lightOn: true };
  loadPreviewAssets().catch(e => log("ERROR cargando recursos para la vista 3D: " + e.message));
}

async function loadPreviewAssets() {
  if (!state.activeProjPath || state.previewAssetPath === state.activeProjPath || typeof HKPCRenderer === "undefined") return;
  const data = await api(`/api/assets?path=${encodeURIComponent(state.activeProjPath)}`);
  const base = `/api/project-asset?path=${encodeURIComponent(state.activeProjPath)}&file=`;
  HKPCRenderer.setAssetSources(data.objFiles || {}, base);
  HKPCRenderer.init("play-gl-canvas");
  state.previewAssetPath = state.activeProjPath;
}

function tickPlayPreview() {
  if (state.playActive && state.mapData && state.playPlayer) {
    const pl = state.playPlayer;
    const grid = state.mapData.grid;
    const k = state.playKeys;
    const spd = pl.crouched ? 0.04 : 0.07;
    if (k.ArrowLeft) pl.ang -= 0.05;
    if (k.ArrowRight) pl.ang += 0.05;
    const fwd = (k.KeyW || k.ArrowUp ? 1 : 0) - (k.KeyS || k.ArrowDown ? 1 : 0);
    const str = (k.KeyD ? 1 : 0) - (k.KeyA ? 1 : 0);
    const dx = (Math.cos(pl.ang) * fwd - Math.sin(pl.ang) * str) * spd;
    const dy = (Math.sin(pl.ang) * fwd + Math.cos(pl.ang) * str) * spd;
    const nx = pl.x + dx, ny = pl.y + dy;
    if (grid[Math.floor(pl.y)] && grid[Math.floor(pl.y)][Math.floor(nx)] === 0) pl.x = nx;
    if (grid[Math.floor(ny)] && grid[Math.floor(ny)][Math.floor(pl.x)] === 0) pl.y = ny;

    const previewScene = {
      id: state.activeMapName,
      grid: grid,
      atmosphere: state.mapData.atmosphere,
      lighting: state.mapData.lighting,
      entities: state.mapData.entities || [],
      player: { x: pl.x, y: pl.y, ang: pl.ang, eyeH: pl.crouched ? 1.04 : 1.55, lightOn: pl.lightOn }
    };
    if (typeof HKPCRenderer !== "undefined" && HKPCRenderer.renderScene(previewScene)) {
      const overlay = document.getElementById("play-canvas");
      const overlayCtx = overlay.getContext("2d");
      overlayCtx.clearRect(0, 0, overlay.width, overlay.height);
      overlayCtx.fillStyle = "rgba(6, 8, 14, 0.76)";
      overlayCtx.fillRect(14, 14, 360, 32);
      overlayCtx.fillStyle = "#facc15";
      overlayCtx.font = "600 15px monospace";
      overlayCtx.fillText(`${state.mapData.name} | ${pl.crouched ? "SIGILO" : "DE PIE"} | PC WEBGL`, 24, 35);
      requestAnimationFrame(tickPlayPreview);
      return;
    }

    const cv = document.getElementById("play-canvas");
    const ctx = cv.getContext("2d");
    const w = cv.width, h = cv.height;
    const atmo = state.mapData.atmosphere || { clearR: 8, clearG: 10, clearB: 16, lightMul: 1.0 };
    const horizon = (h >> 1) + (pl.crouched ? -22 : 0);
    ctx.fillStyle = `rgb(${atmo.clearR + 8},${atmo.clearG + 10},${atmo.clearB + 14})`;
    ctx.fillRect(0, 0, w, horizon);
    ctx.fillStyle = `rgb(${atmo.clearR + 20},${atmo.clearG + 20},${atmo.clearB + 24})`;
    ctx.fillRect(0, horizon, w, h - horizon);

    const rays = 128, colW = Math.ceil(w / rays);
    const wCols = [[0,0,0],[96,108,124],[134,88,62],[132,42,48],[62,168,108],[152,146,86]];
    const lMul = pl.lightOn ? (atmo.lightMul || 1.0) : 0.35;
    for (let i = 0; i < rays; i++) {
      const rayAng = pl.ang + ((2 * i / rays) - 1) * 0.52;
      const rdx = Math.cos(rayAng), rdy = Math.sin(rayAng);
      let mx = Math.floor(pl.x), my = Math.floor(pl.y);
      const dX = Math.abs(1 / (rdx || 1e-5)), dY = Math.abs(1 / (rdy || 1e-5));
      let sX = rdx < 0 ? -1 : 1, sY = rdy < 0 ? -1 : 1;
      let sideX = rdx < 0 ? (pl.x - mx) * dX : (mx + 1 - pl.x) * dX;
      let sideY = rdy < 0 ? (pl.y - my) * dY : (my + 1 - pl.y) * dY;
      let hit = 0, side = 0, g = 0;
      while (hit === 0 && g < 26) {
        g++;
        if (sideX < sideY) { sideX += dX; mx += sX; side = 0; } else { sideY += dY; my += sY; side = 1; }
        if (!grid[my] || grid[my][mx] === undefined) { hit = 1; break; }
        hit = grid[my][mx];
      }
      const dist = Math.max(0.12, ((side === 0 ? sideX - dX : sideY - dY)) * Math.cos(rayAng - pl.ang));
      const lh = Math.min(h * 2, Math.floor(h / dist));
      const b = wCols[hit] || wCols[1];
      const fog = Math.max(0.12, Math.min(1, 1 - dist / 14)) * (side ? 0.78 : 1) * lMul;
      ctx.fillStyle = `rgb(${Math.min(255, b[0]*fog+atmo.clearR*(1-fog))|0},${Math.min(255, b[1]*fog+atmo.clearG*(1-fog))|0},${Math.min(255, b[2]*fog+atmo.clearB*(1-fog))|0})`;
      ctx.fillRect(i * colW, horizon - (lh >> 1), colW, lh);
    }
    ctx.fillStyle = "rgba(6,8,14,0.75)";
    ctx.fillRect(12, 12, 240, 26);
    ctx.fillStyle = "#facc15";
    ctx.font = "600 13px monospace";
    ctx.fillText(`${state.mapData.name} | ${pl.crouched ? "SIGILO" : "DE PIE"}`, 20, 29);
  }
  requestAnimationFrame(tickPlayPreview);
}

async function boot() {
  state.targetPlatform = localStorage.getItem("hk_target_platform") || "pc";
  updateTargetBadge();
  buildPalette();
  const data = await api("/api/projects");
  state.projects = data.projects;
  const sel = document.getElementById("project-select");
  sel.innerHTML = "";
  state.projects.forEach(p => {
    const opt = document.createElement("option");
    opt.value = p.path;
    const tag = p.kind === "external" ? (p.mode === "modular" ? "PS2 MODULAR" : "EXTERNO") : (p.kind === "project" ? "PROYECTO" : "PLANTILLA");
    opt.textContent = `[${tag}] ${p.name}`;
    sel.appendChild(opt);
  });
  sel.onchange = () => loadProject(sel.value);
  if (state.projects.length) await loadProject(state.projects[0].path);

  bindLightingInspector();
  document.getElementById("btn-bake-lighting").onclick = bakeMapShadows;
  bindUIDesigner();
  initializeLayouts();
  bindLayoutResizers();

  const cv = document.getElementById("map-canvas");
  cv.onmousedown = ev => { state.painting = false; applyCanvasTool(ev); state.painting = true; };
  cv.onmousemove = ev => { if (state.painting && state.tool.mode === "tile") applyCanvasTool(ev); };
  window.addEventListener("mouseup", () => { state.painting = false; });

  document.querySelectorAll(".tab").forEach(t => { t.onclick = () => switchTab(t.dataset.tab); });
  document.getElementById("content-search").oninput = renderContentBrowser;
  document.getElementById("content-filter").onchange = renderContentBrowser;
  document.getElementById("btn-frame-scene").onclick = frameViewportScene;
  document.getElementById("btn-frame-selection").onclick = frameViewportSelection;
  bindViewportControls();
  if (!state.viewportObserver) {
    state.viewportObserver = new ResizeObserver(resizeViewportCanvas);
    state.viewportObserver.observe(document.getElementById("viewport-canvas-host"));
    window.addEventListener("resize", resizeViewportCanvas);
  }
  document.getElementById("btn-save").onclick = () => saveAll().catch(e => log("ERROR: " + e.message));
  document.getElementById("btn-play").onclick = () => switchTab("play");
  document.getElementById("btn-target").onclick = openPlatformChooser;
  document.querySelectorAll("[data-platform]").forEach(btn => {
    btn.onclick = () => setTargetPlatform(btn.dataset.platform);
  });
  document.getElementById("btn-import-model").onclick = () => document.getElementById("model-files").click();
  document.getElementById("model-files").onchange = async ev => {
    const files = Array.from(ev.target.files || []);
    for (const file of files) {
      try {
        const bytes = new Uint8Array(await file.arrayBuffer());
        let binary = "";
        for (let i = 0; i < bytes.length; i += 0x8000) {
          binary += String.fromCharCode(...bytes.subarray(i, Math.min(i + 0x8000, bytes.length)));
        }
        const result = await api("/api/import-asset", { method: "POST", body: JSON.stringify({ path: state.activeProjPath, filename: file.name, data: btoa(binary) }) });
        state.previewAssetPath = "";
        if (file.name.toLowerCase().endsWith(".obj")) {
          state.modelAssets.push(result.path);
          state.modelAssets.sort();
          renderLists();
        }
        log(`Recurso importado: ${result.path}`);
      } catch (e) { log(`ERROR importando ${file.name}: ${e.message}`); }
    }
    await refreshContentBrowser().catch(e => log("ERROR actualizando el navegador de contenido: " + e.message));
    if (state.activeTab === "viewport" || state.playActive) await loadPreviewAssets().catch(e => log("ERROR actualizando los recursos 3D: " + e.message));
    ev.target.value = "";
  };
  document.getElementById("btn-reset-play").onclick = initPlayPreview;
  document.getElementById("btn-clear-log").onclick = () => { document.getElementById("console-out").textContent = ""; };

  document.getElementById("btn-open-folder").onclick = async () => {
    const folder = prompt("Ruta completa de la carpeta del proyecto (ej: C:\\proyectos\\mi_juego o /home/user/mi_juego):");
    if (!folder) return;
    try {
      const r = await api("/api/open-folder", { method: "POST", body: JSON.stringify({ folder }) });
      log(`Proyecto externo vinculado (${r.mode}): ${r.path}`);
      await boot();
      sel.value = r.path;
      await loadProject(r.path);
    } catch (e) { log("ERROR: " + e.message); }
  };

  document.getElementById("btn-new-proj").onclick = async () => {
    const name = prompt("Nombre del nuevo juego:", state.targetPlatform === "ps2" ? "Mi Juego PS2" : "Mi Juego PC");
    if (!name) return;
    try {
      const r = await api("/api/new-project", { method: "POST", body: JSON.stringify({ name, slug: name, template: state.activeProjPath, targetPlatform: state.targetPlatform }) });
      log(`Nuevo proyecto creado en ${r.path}`);
      await boot();
      sel.value = r.path;
      await loadProject(r.path);
    } catch (e) { log("ERROR: " + e.message); }
  };

  document.getElementById("btn-add-map").onclick = async () => {
    const name = prompt("Nombre del nuevo mapa (ej: level_02):", `level_0${state.maps.length + 1}`);
    if (!name) return;
    const blank = Array.from({ length: 12 }, (_, y) => Array.from({ length: 12 }, (_, x) => (y === 0 || y === 11 || x === 0 || x === 11 ? 1 : 0)));
    await api("/api/save-map", { method: "POST", body: JSON.stringify({ path: state.activeProjPath, name, map: { name, spawn: { x: 2.5, y: 2.5, ang: 0 }, atmosphere: { clearR: 10, clearG: 12, clearB: 18, lightMul: 1.0 }, grid: blank, entities: [] } }) });
    await loadProject(state.activeProjPath);
    await loadMap(name);
    log(`Mapa ${name}.json creado.`);
  };

  document.getElementById("btn-export-ps2").onclick = async () => {
    await saveAll();
    log("Compilando exportacion PlayStation 2...");
    const r = await api("/api/export-ps2", { method: "POST", body: JSON.stringify({ path: state.activeProjPath }) });
    log(r.stdout || r.stderr);
  };

  document.getElementById("btn-export-pc").onclick = async () => {
    await saveAll();
    log("Compilando exportacion PC (.exe)...");
    const r = await api("/api/export-pc", { method: "POST", body: JSON.stringify({ path: state.activeProjPath }) });
    log(r.stdout || r.stderr);
  };

  const SNIPPETS = {
    onInit: "\n// Se ejecuta al cargar un mapa\n// onInit: function (engine, scene) { engine.notify('Nivel iniciado', 120); },\n",
    onUpdate: "\n// Se ejecuta en cada frame (60 FPS NTSC / 50 FPS PAL)\n// onUpdate: function (engine, scene, dtMs, dtScale) {},\n",
    onInteract: "\n// Se ejecuta al pulsar X (PS2) o E (PC) frente a una entidad\n// onInteract: function (engine, scene, entity) {},\n",
    onDrawHUD: "\n// Dibuja elementos 2D extra sobre el HUD\n// onDrawHUD: function (engine, scene, w, h) {},\n"
  };
  document.querySelectorAll("[data-snippet]").forEach(btn => {
    btn.onclick = () => {
      const ed = document.getElementById("script-editor");
      ed.value += SNIPPETS[btn.dataset.snippet] || "";
    };
  });

  window.addEventListener("keydown", ev => {
    state.playKeys[ev.code] = true;
    if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === "s") { ev.preventDefault(); saveAll(); }
    if (state.playActive && ev.code === "KeyC" && state.playPlayer) state.playPlayer.crouched = !state.playPlayer.crouched;
    if (state.playActive && ev.code === "KeyF" && state.playPlayer) state.playPlayer.lightOn = !state.playPlayer.lightOn;
  });
  window.addEventListener("keyup", ev => { state.playKeys[ev.code] = false; });

  requestAnimationFrame(tickPlayPreview);
}

boot().catch(e => log("ERROR DE ARRANQUE: " + e.message));
