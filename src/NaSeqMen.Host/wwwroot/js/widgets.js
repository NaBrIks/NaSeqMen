const NodeWidgets = {
  _workspace: null,
  _catalog: null,
  _stateById: new Map(),

  setWorkspaceContext(workspace, catalog) {
    this._workspace = workspace || null;
    this._catalog = Array.isArray(catalog) ? catalog : null;
  },

  getAvailableTagOptions(node, getWidgetStateFn = null) {
    if (!node) return [];
    const readState = (id) => {
      if (typeof getWidgetStateFn === "function") {
        const s = getWidgetStateFn(id);
        if (s) return s;
      }
      if (this._stateById.has(id)) return this._stateById.get(id);
      const escaped = typeof CSS !== "undefined" && CSS.escape ? CSS.escape(id) : id;
      const host = document.querySelector(`[data-widget-node-id="${escaped}"]`);
      return host?._lastState || null;
    };

    const role = node.typeId;
    const result = [];
    const seenKeys = new Set();
    const pushOpt = (tag, field, display) => {
      const k = `${tag}||${field || ""}`;
      if (!tag || seenKeys.has(k)) return;
      seenKeys.add(k);
      result.push({ tag, field: field || "", display: display || tag });
    };

    const neighborIds = new Set();
    for (const flow of this._workspace?.flows || []) {
      for (const edge of flow.edges || []) {
        if (edge.toNodeId === node.id) neighborIds.add(edge.fromNodeId);
        if (edge.fromNodeId === node.id) neighborIds.add(edge.toNodeId);
      }
    }

    for (const nid of neighborIds) {
      const st = readState(nid);
      const catalog = Array.isArray(st?.tagCatalog) ? st.tagCatalog : [];
      for (const desc of catalog) {
        if (!desc?.tag) continue;
        const fields = Array.isArray(desc.fields) ? desc.fields : [];
        const label = desc.label && desc.label !== desc.tag ? `${desc.label} (${desc.tag})` : desc.tag;

        if (role === "controls.vu-meter") {
          const ok = fields.length === 0 || fields.some((f) => {
            const k = String(f.kind || "").toLowerCase();
            return k === "audiometer" || k === "number";
          });
          if (ok) pushOpt(desc.tag, "", label);
        } else if (role === "controls.slider") {
          const writable = fields.filter((f) => {
            const k = String(f.kind || "").toLowerCase();
            const acc = String(f.access || "").toLowerCase();
            return k === "number" && (acc.includes("write") || f.access === 2 || f.access === 3);
          });
          for (const f of writable) {
            const disp = writable.length > 1 ? `${desc.label || desc.tag} · ${f.name} (${desc.tag})` : label;
            pushOpt(desc.tag, f.name, disp);
          }
        } else if (role === "controls.button") {
          const writable = fields.filter((f) => {
            const k = String(f.kind || "").toLowerCase();
            const acc = String(f.access || "").toLowerCase();
            return (k === "bool" || k === "trigger" || k === "text")
              && (acc.includes("write") || f.access === 2 || f.access === 3);
          });
          for (const f of writable) {
            const disp = writable.length > 1 ? `${desc.label || desc.tag} · ${f.name} (${desc.tag})` : label;
            pushOpt(desc.tag, f.name, disp);
          }
        }
      }
    }

    const selfState = readState(node.id);
    for (const s of (selfState?.seenTags || [])) {
      if (!result.some((r) => r.tag === s)) {
        pushOpt(s, "", s);
      }
    }
    return result;
  },

  getViewVariants(node, desc) {
    const kind = desc?.widgetKind;
    if (kind === "vu-meter") {
      return [
        { id: "horizontal", label: t("vu.horizontal") },
        { id: "vertical", label: t("vu.vertical") },
        { id: "radar", label: t("vu.radar") },
      ];
    }
    if (kind === "slider") {
      return [
        { id: "horizontal", label: t("slider.horizontal") },
        { id: "vertical", label: t("slider.vertical") },
      ];
    }
    if (kind === "chat-panel") {
      return [
        { id: "", label: t("cpanel.viewAuto") },
        { id: "compact", label: t("cpanel.viewCompact") },
        { id: "expanded", label: t("cpanel.viewExpanded") },
      ];
    }
    return [];
  },

  create(node, desc, interactFn, opts = {}) {
    const kind = desc?.widgetKind;
    if (!kind) return null;

    const host = document.createElement("div");
    host.className = `node-widget node-widget-${kind}`;
    host.dataset.widgetNodeId = node.id;
    host.dataset.widgetKind = kind;
    const rawView = String(opts.view || "").trim();
    if (rawView && rawView !== "auto") {
      host.dataset.viewOverride = rawView;
      if (rawView === "vertical") host.classList.add("is-vertical");
      if (rawView === "radar") host.classList.add("is-radar");
    }
    host._node = node;
    host._interactFn = interactFn;
    host._opts = opts;
    host.addEventListener("mousedown", (e) => e.stopPropagation());

    if (kind === "button") {
      this._buildButton(host, node, interactFn);
    } else if (kind === "slider") {
      this._buildSlider(host, node, interactFn, opts);
    } else if (kind === "vu-meter") {
      this._buildVuMeter(host, node, opts);
    } else if (kind === "obs-status") {
      this._buildObsStatus(host, node, interactFn);
    } else if (kind === "interception-device") {
      this._buildInterceptionStatus(host, node, interactFn);
    } else if (kind === "hotkey-switch") {
      this._buildHotkeySwitch(host, node);
    } else if (kind === "input-probe") {
      this._buildInputProbe(host, node, interactFn);
    } else if (kind === "chat-panel") {
      this._buildChatPanel(host, node, interactFn, opts);
    } else if (kind === "overlay-panel") {
      this._buildOverlayPanel(host, node, interactFn, opts);
    } else {
      return null;
    }

    return host;
  },

  _buildButton(host, node, interactFn) {
    const btn = document.createElement("button");
    btn.type = "button";
    btn.className = "vbtn";
    btn.textContent = node.parameters?.buttonLabel || "Press";

    const mode = () => (node.parameters?.mode || "momentary").toLowerCase();
    let pressed = false;

    btn.addEventListener("pointerdown", (e) => {
      e.stopPropagation();
      if (mode() === "momentary") {
        pressed = true;
        btn.classList.add("is-active");
        interactFn(node.id, "press");
      }
    });

    const releaseIfMomentary = () => {
      if (pressed && mode() === "momentary") {
        pressed = false;
        btn.classList.remove("is-active");
        interactFn(node.id, "release");
      }
    };

    btn.addEventListener("pointerup", releaseIfMomentary);
    btn.addEventListener("pointerleave", releaseIfMomentary);
    btn.addEventListener("click", (e) => {
      e.stopPropagation();
      if (mode() === "toggle") {
        interactFn(node.id, "press");
      }
    });

    host.appendChild(btn);
  },

  _buildSlider(host, node, interactFn) {
    const min = Number(node.parameters?.min ?? 0);
    const max = Number(node.parameters?.max ?? 100);
    const step = Number(node.parameters?.step ?? 1) || 1;
    const val = Number(node.parameters?.defaultValue ?? min);
    const unit = node.parameters?.unit ?? "%";

    const row = document.createElement("div");
    row.className = "vslider-row";

    const range = document.createElement("input");
    range.type = "range";
    range.className = "vslider-range";
    range.min = String(min);
    range.max = String(max);
    range.step = String(step);
    range.value = String(val);

    const readout = document.createElement("span");
    readout.className = "vslider-val";
    readout.textContent = `${val}${unit}`;

    let lastSent = 0;
    let pendingTimer = null;

    const sendNow = () => {
      lastSent = performance.now();
      interactFn(node.id, "change", { value: Number(range.value) });
    };

    range.addEventListener("pointerdown", () => { range.dataset.dragging = "1"; });
    window.addEventListener("pointerup", () => { delete range.dataset.dragging; });

    range.addEventListener("input", () => {
      const u = node.parameters?.unit ?? "";
      readout.textContent = `${range.value}${u}`;
      const elapsed = performance.now() - lastSent;
      if (elapsed >= 35) {
        clearTimeout(pendingTimer);
        sendNow();
      } else {
        clearTimeout(pendingTimer);
        pendingTimer = setTimeout(sendNow, 35 - elapsed);
      }
    });

    range.addEventListener("change", () => {
      clearTimeout(pendingTimer);
      sendNow();
    });

    row.append(range, readout);
    host.appendChild(row);
  },

  _buildVuMeter(host, node, opts = {}) {
    const unit = node.parameters?.unit ?? "%";
    if (opts.view === "vertical") host.classList.add("is-vertical");
    if (opts.view === "radar") host.classList.add("is-radar");
    const ticks = [0, -6, -12, -18, -24, -30, -36, -42, -48, -54, -60];
    const scaleHtml = ticks.map((db, idx) => {
      const pct = ((db + 60) / 60) * 100;
      const minorCls = idx % 2 === 1 ? " vu-tick-minor" : "";
      const edgeCls = db === 0 ? " vu-tick-top" : (db === -60 ? " vu-tick-bot" : "");
      return `<div class="vu-tick${minorCls}${edgeCls}" style="--vu-pct:${pct}%"><span>${db}</span></div>`;
    }).join("");
    host.innerHTML = `
      <div class="vu-head">
        <span class="vu-source">—</span>
        <span class="vu-sp-badge" style="display:none"></span>
        <span class="vu-readout">0${unit}</span>
      </div>
      <div class="vu-meter-body">
        <div class="vu-tracks">
          <div class="vu-setpoint" style="display:none"></div>
        </div>
        <div class="vu-scale">${scaleHtml}</div>
        <div class="vu-radar-wrap"><svg class="vu-radar-svg" viewBox="0 0 100 100" aria-hidden="true"></svg></div>
      </div>
    `;
    this._syncVuTracks(host.querySelector(".vu-tracks"), 2, false);
  },

  _syncVuTracks(tracksEl, count, showLabels) {
    if (!tracksEl) return;
    const spEl = tracksEl.querySelector(".vu-setpoint");
    if (tracksEl._vuCount !== count) {
      tracksEl.querySelectorAll(".vu-track-slot").forEach((el) => el.remove());
      for (let i = 0; i < count; i++) {
        const slot = document.createElement("div");
        slot.className = "vu-track-slot";
        const track = document.createElement("div");
        track.className = "vu-track";
        track.innerHTML = `<div class="vu-inst"></div><div class="vu-fill"></div><div class="vu-inpeak" style="display:none"></div><div class="vu-peak" style="display:none"></div>`;
        const lbl = document.createElement("span");
        lbl.className = "vu-ch-lbl";
        slot.append(track, lbl);
        tracksEl.insertBefore(slot, spEl || null);
      }
      tracksEl._vuCount = count;
    }
    tracksEl.classList.toggle("has-ch-labels", Boolean(showLabels));
  },

  _getSurroundAzimuths(count, layout) {
    if (count === 1) return [0];
    if (count === 2) return [-30, 30];
    if (count === 3) return [-30, 30, 0];
    if (count === 4) return [-45, 45, -135, 135];
    if (count === 6 || layout === "surround51") return [-30, 30, 0, null, -110, 110];
    if (count === 8 || layout === "surround71") return [-30, 30, 0, null, -140, 140, -90, 90];
    return Array.from({ length: count }, (_, i) => (i * 360) / count);
  },

  _updateVuRadar(host, channels, layout) {
    const svg = host.querySelector(".vu-radar-svg");
    if (!svg) return;
    const count = channels.length;
    const sig = `${count}:${layout || ""}`;
    const angles = this._getSurroundAzimuths(count, layout);

    if (svg._radarSig !== sig) {
      svg._radarSig = sig;
      const ns = "http://www.w3.org/2000/svg";
      svg.replaceChildren();

      for (const ring of [
        { r: 44, stroke: "rgba(239,68,68,0.4)" },
        { r: 38, stroke: "rgba(234,179,8,0.38)" },
        { r: 30, stroke: "rgba(34,197,94,0.35)" },
        { r: 18, stroke: "rgba(148,163,184,0.22)" },
      ]) {
        const c = document.createElementNS(ns, "circle");
        c.setAttribute("cx", "50");
        c.setAttribute("cy", "50");
        c.setAttribute("r", String(ring.r));
        c.setAttribute("fill", "none");
        c.setAttribute("stroke", ring.stroke);
        c.setAttribute("stroke-width", "0.8");
        svg.appendChild(c);
      }

      const nodes = [];
      for (let i = 0; i < count; i++) {
        const deg = angles[i];
        const ch = channels[i];
        const g = document.createElementNS(ns, "g");
        if (deg === null) {
          const lfe = document.createElementNS(ns, "circle");
          lfe.setAttribute("cx", "50");
          lfe.setAttribute("cy", "50");
          lfe.setAttribute("r", "4");
          lfe.setAttribute("class", "vu-radar-lfe");
          g.appendChild(lfe);
          svg.appendChild(g);
          nodes.push({ isLfe: true, el: lfe });
        } else {
          const rad = (deg - 90) * (Math.PI / 180);
          const bgLine = document.createElementNS(ns, "line");
          bgLine.setAttribute("x1", "50");
          bgLine.setAttribute("y1", "50");
          bgLine.setAttribute("x2", (50 + Math.cos(rad) * 44).toFixed(1));
          bgLine.setAttribute("y2", (50 + Math.sin(rad) * 44).toFixed(1));
          bgLine.setAttribute("stroke", "rgba(148,163,184,0.18)");
          bgLine.setAttribute("stroke-width", "1");

          const sector = document.createElementNS(ns, "path");
          sector.setAttribute("fill-opacity", "0.78");
          const lbl = document.createElementNS(ns, "text");
          lbl.setAttribute("x", (50 + Math.cos(rad) * 47.5).toFixed(1));
          lbl.setAttribute("y", (50 + Math.sin(rad) * 47.5 + 1.5).toFixed(1));
          lbl.setAttribute("text-anchor", "middle");
          lbl.setAttribute("class", "vu-radar-lbl");
          lbl.textContent = ch?.label || String(i + 1);

          g.append(bgLine, sector, lbl);
          svg.appendChild(g);
          nodes.push({ isLfe: false, deg, el: sector });
        }
      }
      svg._radarNodes = nodes;
    }

    const nodes = svg._radarNodes || [];
    const halfSpan = count <= 2 ? 22 : (count <= 4 ? 18 : Math.max(10, Math.min(20, 150 / count)));
    for (let i = 0; i < count; i++) {
      const ch = channels[i];
      const n = nodes[i];
      if (!ch || !n) continue;
      const pct = Math.max(0, Math.min(100, Number(ch.peak ?? ch.rms ?? 0)));
      const color = pct >= 85 ? "#ef4444" : (pct >= 66.7 ? "#eab308" : "#22c55e");
      if (n.isLfe) {
        n.el.setAttribute("r", (3 + (pct / 100) * 11).toFixed(1));
        n.el.setAttribute("fill", color);
      } else {
        const radius = 5 + (pct / 100) * 39;
        const a1 = (n.deg - halfSpan - 90) * (Math.PI / 180);
        const a2 = (n.deg + halfSpan - 90) * (Math.PI / 180);
        const x1 = (50 + Math.cos(a1) * radius).toFixed(2);
        const y1 = (50 + Math.sin(a1) * radius).toFixed(2);
        const x2 = (50 + Math.cos(a2) * radius).toFixed(2);
        const y2 = (50 + Math.sin(a2) * radius).toFixed(2);
        n.el.setAttribute("d", `M50,50 L${x1},${y1} A${radius.toFixed(1)},${radius.toFixed(1)} 0 0,1 ${x2},${y2} Z`);
        n.el.setAttribute("fill", color);
      }
    }
  },

  _buildObsStatus(host, node, interactFn) {
    host.innerHTML = `
      <div class="obs-widget-row">
        <span class="obs-dot"></span>
        <span class="obs-text">Offline</span>
        <button type="button" class="mini-btn obs-refresh" title="Refresh OBS scenes & inputs">↻</button>
      </div>
      <div class="obs-scene"></div>
    `;
    host.querySelector(".obs-refresh").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "refresh");
    });
  },

  _buildInterceptionStatus(host, node, interactFn) {
    host._node = node;
    const isHub = node.typeId === "interception.hub";
    const showAllActive = Boolean(node._showAllHubPorts);
    host.innerHTML = `
      <div class="ic-widget-row">
        <span class="ic-dot"></span>
        <span class="ic-text">${t("ic.idle")}</span>
      </div>
      <div class="ic-actions">
        <button type="button" class="mini-btn ic-scan">${t("ic.scan")}</button>
        <button type="button" class="mini-btn ic-reconnect" title="${t("ic.reconnectTitle")}">${t("ic.reconnect")}</button>
        ${isHub ? `<button type="button" class="mini-btn ic-all-ports${showAllActive ? " is-active" : ""}" title="Toggle showing all 20 KB/Mouse sockets vs assigned/wired only">${showAllActive ? t("ic.activeOnly") : t("ic.all20")}</button>` : ""}
        <button type="button" class="mini-btn danger ic-panic" title="Emergency release all filters">${t("ic.release")}</button>
      </div>
    `;
    host.querySelector(".ic-scan").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "refreshDevices");
    });
    host.querySelector(".ic-reconnect").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "reconnect");
    });
    const toggleBtn = host.querySelector(".ic-all-ports");
    if (toggleBtn) {
      toggleBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        interactFn(node.id, "__toggleHubPorts");
      });
    }
    host.querySelector(".ic-panic").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "panicRelease");
    });
  },

  _buildHotkeySwitch(host, node) {
    const rules = Array.isArray(node.parameters?.rules) ? node.parameters.rules.filter((r) => r?.enabled !== false && r?.from) : [];
    const lines = rules.slice(0, 4).map((r) => {
      const target = r.mode === "suppressOnly" || !r.to ? "block" : r.to;
      return `<div class="hsw-line"><span class="hsw-from">${r.from}</span><span class="hsw-arr">→</span><span class="hsw-to">${target}</span></div>`;
    }).join("");
    const extra = rules.length > 4 ? `<div class="hsw-more">+${rules.length - 4} more…</div>` : "";
    host.innerHTML = `
      <div class="hsw-list">${lines || '<div class="hsw-more">Add rules in Inspector</div>'}${extra}</div>
      <div class="hsw-last"></div>
    `;
  },

  _buildInputProbe(host, node, interactFn) {
    host.innerHTML = `
      <div class="probe-controls">
        <button type="button" class="probe-arm-btn">${t("ic.probeArm")}</button>
        <button type="button" class="mini-btn probe-clear" title="${t("ic.probeClearTitle")}">${t("ic.probeClear")}</button>
      </div>
      <div class="probe-term"><div class="probe-empty">${t("ic.probeWaiting")}</div></div>
    `;
    host.querySelector(".probe-arm-btn").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "toggle");
    });
    host.querySelector(".probe-clear").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "clear");
    });
  },

  _parseWidgetIds(raw) {
    if (Array.isArray(raw)) {
      return raw.map((x) => String(x || "").trim()).filter(Boolean);
    }
    return String(raw || "")
      .split(/[,;\r\n]+/)
      .map((x) => x.trim())
      .filter(Boolean);
  },

  _findWorkspaceNode(nodeId, ws) {
    const workspace = ws || this._workspace;
    for (const flow of workspace?.flows || []) {
      const found = (flow.nodes || []).find((n) => n.id === nodeId);
      if (found) return found;
    }
    return null;
  },

  getOverlayWidgetIds(node, ws) {
    const workspace = ws || this._workspace;
    const result = [];
    const seen = new Set();
    if (node?.id) {
      for (const flow of workspace?.flows || []) {
        for (const edge of flow.edges || []) {
          if (edge.toNodeId === node.id && (edge.toPortId === "widgets" || edge.fromPortId === "__ui")) {
            if (!seen.has(edge.fromNodeId)) {
              seen.add(edge.fromNodeId);
              result.push(edge.fromNodeId);
            }
          }
        }
      }
    }
    for (const pid of this._parseWidgetIds(node?.parameters?.widgetNodeIds)) {
      if (!seen.has(pid)) {
        seen.add(pid);
        result.push(pid);
      }
    }
    return result;
  },

  refreshOverlaySummaries(ws) {
    const workspace = ws || this._workspace;
    document.querySelectorAll('.canvas-container [data-widget-kind="overlay-panel"]').forEach((host) => {
      const pills = host.querySelector(".ovpanel-badges");
      if (pills && host._node) {
        this._renderOverlayBadges(pills, this.getOverlayWidgetIds(host._node, workspace), workspace);
      }
    });
  },

  _renderOverlayBadges(pills, ids, ws) {
    pills.innerHTML = "";
    if (ids.length === 0) {
      const empty = document.createElement("span");
      empty.className = "ovpanel-empty";
      empty.textContent = t("overlay.panelEmpty");
      pills.appendChild(empty);
      return;
    }
    for (const cid of ids) {
      const cn = this._findWorkspaceNode(cid, ws);
      const badge = document.createElement("span");
      badge.className = "ovpanel-badge";
      badge.textContent = cn?.title || cid;
      badge.title = cid;
      pills.appendChild(badge);
    }
  },

  _cssNumericUnits: [
    "fr", "px", "%",
    "em", "rem", "ch", "rch", "ex", "rex", "cap", "rcap", "ic", "ric", "lh", "rlh",
    "vw", "vh", "vmin", "vmax", "vi", "vb",
    "svw", "svh", "svi", "svb", "svmin", "svmax",
    "lvw", "lvh", "lvi", "lvb", "lvmin", "lvmax",
    "dvw", "dvh", "dvi", "dvb", "dvmin", "dvmax",
    "cqw", "cqh", "cqi", "cqb", "cqmin", "cqmax",
    "cm", "mm", "Q", "in", "pc", "pt",
  ],

  _getCssUnitPattern() {
    if (!this._cssUnitPattern) {
      const sorted = [...this._cssNumericUnits]
        .sort((a, b) => b.length - a.length)
        .map((u) => u.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
      this._cssUnitPattern = sorted.join("|");
    }
    return this._cssUnitPattern;
  },

  _canonicalCssUnit(u) {
    const low = String(u || "").toLowerCase();
    return low === "q" ? "Q" : low;
  },

  _minForCssUnit(unit) {
    const u = this._canonicalCssUnit(unit);
    if (u === "px") return 16;
    if (u === "%" || u.startsWith("vw") || u.startsWith("vh") || u.startsWith("vi") || u.startsWith("vb") ||
        u.startsWith("sv") || u.startsWith("lv") || u.startsWith("dv") || u.startsWith("cq") || u === "vmin" || u === "vmax") {
      return 1;
    }
    return 0.1;
  },

  _defaultNumForCssUnit(unit) {
    const u = this._canonicalCssUnit(unit);
    if (u === "px") return 100;
    if (u === "%" || u.startsWith("vw") || u.startsWith("vh") || u.startsWith("vi") || u.startsWith("vb") ||
        u.startsWith("sv") || u.startsWith("lv") || u.startsWith("dv") || u.startsWith("cq") || u === "vmin" || u === "vmax") {
      return 25;
    }
    if (u === "mm") return 20;
    if (u === "pt" || u === "pc" || u === "Q") return 12;
    return 1;
  },

  _sanitizeCssTrack(raw) {
    const s = String(raw || "").trim();
    if (!s || s.length > 36 || /[;{}<>]/.test(s)) return "1fr";
    return s;
  },

  _parseCssTrack(raw) {
    const s = String(raw || "").trim();
    const low = s.toLowerCase();
    if (low === "auto" || low === "min-content" || low === "max-content") {
      return { num: null, unit: low, isCustom: false, raw: low };
    }
    const re = new RegExp(`^([+-]?\\d+(?:\\.\\d+)?)\\s*(${this._getCssUnitPattern()})$`, "i");
    const m = re.exec(s);
    if (m) {
      return { num: parseFloat(m[1]), unit: this._canonicalCssUnit(m[2]), isCustom: false, raw: s };
    }
    return { num: null, unit: "custom", isCustom: true, raw: s || "1fr" };
  },

  _ensureRichTooltip() {
    let tip = document.getElementById("ov-rich-tooltip");
    if (!tip) {
      tip = document.createElement("div");
      tip.id = "ov-rich-tooltip";
      tip.className = "ov-rich-tooltip";
      document.body.appendChild(tip);
    }
    return tip;
  },

  _hideRichTooltip() {
    const tip = document.getElementById("ov-rich-tooltip");
    if (tip) {
      tip.classList.remove("is-visible");
      tip._anchor = null;
    }
  },

  _showRichTooltip(anchorEl, titleText, rows) {
    const tip = this._ensureRichTooltip();
    tip._anchor = anchorEl;
    tip.replaceChildren();

    const title = document.createElement("div");
    title.className = "ov-tip-title";
    title.textContent = titleText;
    tip.appendChild(title);

    for (const row of rows) {
      const line = document.createElement("div");
      line.className = "ov-tip-row";
      if (row.key) {
        const kbd = document.createElement("span");
        kbd.className = "ov-tip-key";
        kbd.textContent = row.key;
        line.appendChild(kbd);
      }
      const desc = document.createElement("span");
      desc.textContent = row.text;
      line.appendChild(desc);
      tip.appendChild(line);
    }

    tip.classList.add("is-visible");
    const ar = anchorEl.getBoundingClientRect();
    const tr = tip.getBoundingClientRect();
    const pad = 6;
    let left = ar.left + (ar.width - tr.width) / 2;
    left = Math.max(pad, Math.min(window.innerWidth - tr.width - pad, left));
    let top = ar.bottom + 6;
    if (top + tr.height + pad > window.innerHeight) {
      top = Math.max(pad, ar.top - tr.height - 6);
    }
    tip.style.left = `${Math.round(left)}px`;
    tip.style.top = `${Math.round(top)}px`;
  },

  _createTrackEditor(rawValue, onLivePreview, onCommit) {
    const ctrl = document.createElement("div");
    ctrl.className = "ov-track-ctrl";

    const inp = document.createElement("input");
    inp.type = "text";
    inp.className = "ov-track-input";
    inp.value = rawValue;

    const sel = document.createElement("select");
    sel.className = "ov-track-unit";
    const unitGroups = [
      {
        labelKey: "ovgrid.grpCommon",
        options: [
          { value: "fr", label: "fr" },
          { value: "px", label: "px" },
          { value: "%", label: "%" },
          { value: "auto", label: "auto" },
          { value: "min-content", label: "min" },
          { value: "max-content", label: "max" },
        ],
      },
      {
        labelKey: "ovgrid.grpFont",
        options: ["em", "rem", "ch", "rch", "ex", "rex", "cap", "rcap", "ic", "ric", "lh", "rlh"].map((u) => ({ value: u, label: u })),
      },
      {
        labelKey: "ovgrid.grpViewport",
        options: [
          "vw", "vh", "vmin", "vmax", "vi", "vb",
          "svw", "svh", "svi", "svb", "svmin", "svmax",
          "lvw", "lvh", "lvi", "lvb", "lvmin", "lvmax",
          "dvw", "dvh", "dvi", "dvb", "dvmin", "dvmax",
        ].map((u) => ({ value: u, label: u })),
      },
      {
        labelKey: "ovgrid.grpContainer",
        options: ["cqw", "cqh", "cqi", "cqb", "cqmin", "cqmax"].map((u) => ({ value: u, label: u })),
      },
      {
        labelKey: "ovgrid.grpAbsolute",
        options: ["cm", "mm", "Q", "in", "pc", "pt"].map((u) => ({ value: u, label: u })),
      },
      {
        labelKey: "ovgrid.grpCustom",
        options: [{ value: "custom", label: t("ovgrid.unitCustom") }],
      },
    ];
    for (const grp of unitGroups) {
      const og = document.createElement("optgroup");
      og.label = t(grp.labelKey);
      for (const opt of grp.options) {
        const o = document.createElement("option");
        o.value = opt.value;
        o.textContent = opt.label;
        og.appendChild(o);
      }
      sel.appendChild(og);
    }

    const syncSelect = (val) => {
      const parsed = this._parseCssTrack(val);
      sel.value = parsed.unit;
    };
    syncSelect(rawValue);

    let commitTimer = null;
    const scheduleCommit = (val) => {
      if (commitTimer) clearTimeout(commitTimer);
      commitTimer = setTimeout(() => {
        commitTimer = null;
        onCommit(val);
      }, 260);
    };

    const unitPat = this._getCssUnitPattern();
    const topUnitRe = new RegExp(`^([+-]?\\d+(?:\\.\\d+)?)\\s*(${unitPat})?$`, "i");
    const innerUnitRe = new RegExp(`([+-]?\\d+(?:\\.\\d+)?)\\s*(${unitPat})`, "i");

    const stepNumericValue = (dir, e) => {
      const raw = String(inp.value || "").trim();
      const m = topUnitRe.exec(raw);
      let num;
      let unit;
      if (m) {
        num = parseFloat(m[1]);
        unit = m[2] ? this._canonicalCssUnit(m[2]) : "fr";
      } else if (raw === "" || raw.toLowerCase() === "auto") {
        num = 1;
        unit = "fr";
      } else {
        // Custom CSS expression with a numeric+unit token (e.g. minmax(80px, 1fr), fit-content(12rem))
        const inner = innerUnitRe.exec(raw);
        if (!inner) return false;
        const step = e.altKey ? 0.1 : (e.shiftKey ? 10 : 1);
        const u = this._canonicalCssUnit(inner[2]);
        const min = u === "px" ? 10 : this._minForCssUnit(u);
        const nextN = Math.max(min, Math.round((parseFloat(inner[1]) + dir * step) * 100) / 100);
        const updated = raw.slice(0, inner.index) + `${nextN}${u}` + raw.slice(inner.index + inner[0].length);
        inp.value = updated;
        syncSelect(updated);
        onLivePreview(updated);
        scheduleCommit(updated);
        return true;
      }

      const step = e.altKey ? 0.1 : (e.shiftKey ? 10 : 1);
      const min = this._minForCssUnit(unit);
      const nextNum = Math.max(min, Math.round((num + dir * step) * 100) / 100);
      const nextVal = `${nextNum}${unit}`;
      inp.value = nextVal;
      syncSelect(nextVal);
      onLivePreview(nextVal);
      scheduleCommit(nextVal);
      return true;
    };

    inp.addEventListener("wheel", (e) => {
      e.preventDefault();
      e.stopPropagation();
      stepNumericValue(e.deltaY < 0 ? 1 : -1, e);
    }, { passive: false });

    inp.addEventListener("keydown", (e) => {
      if (e.key === "ArrowUp" || e.key === "ArrowDown") {
        if (stepNumericValue(e.key === "ArrowUp" ? 1 : -1, e)) {
          e.preventDefault();
        }
      } else if (e.key === "Enter") {
        inp.blur();
      }
    });

    inp.addEventListener("change", () => {
      if (commitTimer) {
        clearTimeout(commitTimer);
        commitTimer = null;
      }
      const nextVal = this._sanitizeCssTrack(inp.value);
      inp.value = nextVal;
      syncSelect(nextVal);
      onCommit(nextVal);
    });

    sel.addEventListener("change", () => {
      if (commitTimer) {
        clearTimeout(commitTimer);
        commitTimer = null;
      }
      const chosen = sel.value;
      if (chosen === "custom") {
        inp.focus();
        inp.select();
        return;
      }
      if (chosen === "auto" || chosen === "min-content" || chosen === "max-content") {
        inp.value = chosen;
        onCommit(chosen);
        return;
      }
      const parsed = this._parseCssTrack(inp.value);
      const fallbackNum = this._defaultNumForCssUnit(chosen);
      let num = parsed.num != null ? parsed.num : fallbackNum;
      if (chosen === "px" && parsed.unit === "fr") num = Math.max(40, Math.round(num * 100));
      else if (chosen === "fr" && parsed.unit === "px") num = Math.max(0.5, Math.round((num / 100) * 10) / 10);
      else if (chosen === "%" && parsed.unit === "fr") num = Math.max(10, Math.min(100, Math.round(num * 25)));
      else if (parsed.num == null) num = fallbackNum;
      const nextVal = `${num}${chosen}`;
      inp.value = nextVal;
      onCommit(nextVal);
    });

    const tipRows = [
      { key: "Wheel", text: t("ovgrid.tipWheel").replace(/^Wheel:\s*|^Колесо:\s*/i, "") },
      { key: "Alt+Wheel", text: t("ovgrid.tipAlt").replace(/^Alt \+ Wheel:\s*|^Alt \+ колесо:\s*/i, "") },
      { key: "Shift+Wheel", text: t("ovgrid.tipShift").replace(/^Shift \+ Wheel:\s*|^Shift \+ колесо:\s*/i, "") },
      { key: "CSS", text: t("ovgrid.tipUnits").replace(/^Units:\s*|^Единицы:\s*/i, "") },
    ];
    ctrl.addEventListener("mouseenter", () => {
      this._showRichTooltip(ctrl, t("ovgrid.tipTitle"), tipRows);
    });
    ctrl.addEventListener("mouseleave", () => {
      this._hideRichTooltip();
    });

    ctrl.append(inp, sel);
    return ctrl;
  },

  _reconcileGridLayout(ids, rawCols, rawRows, rawLayoutJson) {
    let cols = Math.max(1, Math.min(12, Number(rawCols) || 4));
    let rows = Math.max(1, Math.min(12, Number(rawRows) || 3));

    let parsedItems = [];
    let colSizesRaw = [];
    let rowSizesRaw = [];

    const unpack = (val) => {
      if (Array.isArray(val)) {
        parsedItems = val;
      } else if (val && typeof val === "object") {
        if (Array.isArray(val.items)) parsedItems = val.items;
        if (Array.isArray(val.colSizes)) colSizesRaw = val.colSizes;
        if (Array.isArray(val.rowSizes)) rowSizesRaw = val.rowSizes;
      }
    };

    if (typeof rawLayoutJson === "string" && rawLayoutJson.trim()) {
      try {
        unpack(JSON.parse(rawLayoutJson));
      } catch {
        parsedItems = [];
      }
    } else {
      unpack(rawLayoutJson);
    }

    const byId = new Map();
    for (const item of parsedItems) {
      if (!item || !item.nodeId) continue;
      byId.set(item.nodeId, item);
    }

    const occupied = (c, r, cs, rs, placed) => {
      for (const p of placed) {
        if (c < p.col + p.colSpan && c + cs > p.col && r < p.row + p.rowSpan && r + rs > p.row) {
          return true;
        }
      }
      return false;
    };

    const items = [];
    for (const cid of ids) {
      const saved = byId.get(cid);
      if (saved) {
        const colSpan = Math.max(1, Math.min(cols, Number(saved.colSpan) || 1));
        const rowSpan = Math.max(1, Math.min(12, Number(saved.rowSpan) || 1));
        const col = Math.max(1, Math.min(cols - colSpan + 1, Number(saved.col) || 1));
        const row = Math.max(1, Number(saved.row) || 1);
        if (row + rowSpan - 1 > rows) rows = Math.min(12, row + rowSpan - 1);
        items.push({
          nodeId: cid,
          col,
          row,
          colSpan,
          rowSpan: Math.min(rows, rowSpan),
          view: String(saved.view || "").trim(),
        });
      }
    }

    for (const cid of ids) {
      if (items.some((x) => x.nodeId === cid)) continue;
      let found = null;
      for (let r = 1; r <= rows && !found; r++) {
        for (let c = 1; c <= cols && !found; c++) {
          if (!occupied(c, r, 1, 1, items)) {
            found = { nodeId: cid, col: c, row: r, colSpan: 1, rowSpan: 1, view: "" };
          }
        }
      }
      if (!found) {
        rows = Math.min(12, rows + 1);
        found = { nodeId: cid, col: 1, row: rows, colSpan: 1, rowSpan: 1, view: "" };
      }
      items.push(found);
    }

    const colSizes = Array.from({ length: cols }, (_, i) => this._sanitizeCssTrack(colSizesRaw[i] ?? "1fr"));
    const rowSizes = Array.from({ length: rows }, (_, i) => this._sanitizeCssTrack(rowSizesRaw[i] ?? "1fr"));

    return { cols, rows, colSizes, rowSizes, items };
  },

  _buildOverlayPanel(host, node, interactFn, opts = {}) {
    const ids = this.getOverlayWidgetIds(node, opts.workspace);

    if (!opts.isOverlay) {
      const wrap = document.createElement("div");
      wrap.className = "ovpanel-summary";

      const pills = document.createElement("div");
      pills.className = "ovpanel-badges";
      this._renderOverlayBadges(pills, ids, opts.workspace);

      const openBtn = document.createElement("button");
      openBtn.type = "button";
      openBtn.className = "mini-btn ovpanel-open-btn";
      openBtn.textContent = `⧉ ${t("overlay.openWindow")}`;
      openBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        Api.openOverlay({ nodeId: node.id });
      });

      wrap.append(pills, openBtn);
      host.appendChild(wrap);
      return;
    }

    const editing = Boolean(opts.editingGrid);
    host.classList.toggle("is-editing-grid", editing);

    const gridState = this._reconcileGridLayout(
      ids,
      opts.gridCols ?? node.parameters?.gridCols,
      opts.gridRows ?? node.parameters?.gridRows,
      opts.gridLayout ?? node.parameters?.gridLayout
    );

    const saveGrid = (nextCols, nextRows, nextColSizes, nextRowSizes, nextItems) => {
      const payload = {
        colSizes: nextColSizes.slice(0, nextCols),
        rowSizes: nextRowSizes.slice(0, nextRows),
        items: nextItems,
      };
      const serialized = JSON.stringify(payload);
      node.parameters = {
        ...(node.parameters || {}),
        gridCols: nextCols,
        gridRows: nextRows,
        gridLayout: serialized,
      };
      opts.onGridChanged?.({ gridCols: nextCols, gridRows: nextRows, gridLayout: serialized });
    };

    const grid = document.createElement("div");
    grid.className = `ov-grid-container${editing ? " is-editing" : ""}`;
    grid.style.gridTemplateColumns = gridState.colSizes.join(" ");
    grid.style.gridTemplateRows = gridState.rowSizes.join(" ");

    const isColEmpty = (colIdx) => !gridState.items.some((it) => colIdx >= it.col && colIdx < it.col + it.colSpan);
    const isRowEmpty = (rowIdx) => !gridState.items.some((it) => rowIdx >= it.row && rowIdx < it.row + it.rowSpan);

    if (host._ovResizeObserver) {
      host._ovResizeObserver.disconnect();
      host._ovResizeObserver = null;
    }
    this._hideRichTooltip();

    const bgCells = [];
    if (editing) {
      const frame = document.createElement("div");
      frame.className = "ov-grid-editor-frame";

      const insertColAt = (gapIdx) => {
        if (gridState.cols >= 12) return;
        const nextColSizes = [...gridState.colSizes];
        nextColSizes.splice(gapIdx, 0, "1fr");
        const nextItems = gridState.items.map((it) => {
          if (it.col > gapIdx) return { ...it, col: it.col + 1 };
          if (it.col <= gapIdx && it.col + it.colSpan - 1 >= gapIdx + 1) {
            return { ...it, colSpan: it.colSpan + 1 };
          }
          return it;
        });
        saveGrid(gridState.cols + 1, gridState.rows, nextColSizes, gridState.rowSizes, nextItems);
      };

      const insertRowAt = (gapIdx) => {
        if (gridState.rows >= 12) return;
        const nextRowSizes = [...gridState.rowSizes];
        nextRowSizes.splice(gapIdx, 0, "1fr");
        const nextItems = gridState.items.map((it) => {
          if (it.row > gapIdx) return { ...it, row: it.row + 1 };
          if (it.row <= gapIdx && it.row + it.rowSpan - 1 >= gapIdx + 1) {
            return { ...it, rowSpan: it.rowSpan + 1 };
          }
          return it;
        });
        saveGrid(gridState.cols, gridState.rows + 1, gridState.colSizes, nextRowSizes, nextItems);
      };

      const deleteColAt = (colIdx) => {
        if (gridState.cols <= 1 || !isColEmpty(colIdx)) return;
        const nextColSizes = gridState.colSizes.filter((_, i) => i !== colIdx - 1);
        const nextItems = gridState.items.map((it) => (it.col > colIdx ? { ...it, col: it.col - 1 } : it));
        saveGrid(gridState.cols - 1, gridState.rows, nextColSizes, gridState.rowSizes, nextItems);
      };

      const deleteRowAt = (rowIdx) => {
        if (gridState.rows <= 1 || !isRowEmpty(rowIdx)) return;
        const nextRowSizes = gridState.rowSizes.filter((_, i) => i !== rowIdx - 1);
        const nextItems = gridState.items.map((it) => (it.row > rowIdx ? { ...it, row: it.row - 1 } : it));
        saveGrid(gridState.cols, gridState.rows - 1, gridState.colSizes, nextRowSizes, nextItems);
      };

      const mkTeardropPin = (cls, tip, disabled, onClick) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = `ov-pin-add ${cls}`;
        b.title = tip;
        b.disabled = disabled;
        const plus = document.createElement("span");
        plus.textContent = "+";
        b.appendChild(plus);
        b.addEventListener("click", (e) => {
          e.stopPropagation();
          onClick();
        });
        return b;
      };

      // Top teardrop + pins (cols + 1 gaps, pointing down into gaps)
      const topPinsRail = document.createElement("div");
      topPinsRail.className = "ov-pins-top";
      const topPinBtns = [];
      for (let g = 0; g <= gridState.cols; g++) {
        const pin = mkTeardropPin("pin-top", t("ovgrid.insertCol"), gridState.cols >= 12, () => insertColAt(g));
        topPinsRail.appendChild(pin);
        topPinBtns.push(pin);
      }

      // Left teardrop + pins (rows + 1 gaps, pointing right into gaps)
      const leftPinsRail = document.createElement("div");
      leftPinsRail.className = "ov-pins-left";
      const leftPinBtns = [];
      for (let g = 0; g <= gridState.rows; g++) {
        const pin = mkTeardropPin("pin-left", t("ovgrid.insertRow"), gridState.rows >= 12, () => insertRowAt(g));
        leftPinsRail.appendChild(pin);
        leftPinBtns.push(pin);
      }

      // Per-column CSS track size controls (with wheel scrub + unit selector + rich tooltip)
      const colSizesRow = document.createElement("div");
      colSizesRow.className = "ov-track-cols";
      colSizesRow.style.gridTemplateColumns = gridState.colSizes.join(" ");
      let positionRails = () => {};
      gridState.colSizes.forEach((sz, idx) => {
        const editor = this._createTrackEditor(
          sz,
          (liveVal) => {
            const next = [...gridState.colSizes];
            next[idx] = liveVal;
            const css = next.join(" ");
            grid.style.gridTemplateColumns = css;
            colSizesRow.style.gridTemplateColumns = css;
            requestAnimationFrame(positionRails);
          },
          (finalVal) => {
            const next = [...gridState.colSizes];
            next[idx] = finalVal;
            saveGrid(gridState.cols, gridState.rows, next, gridState.rowSizes, gridState.items);
          }
        );
        colSizesRow.appendChild(editor);
      });

      // Per-row CSS track size controls
      const rowSizesCol = document.createElement("div");
      rowSizesCol.className = "ov-track-rows";
      rowSizesCol.style.gridTemplateRows = gridState.rowSizes.join(" ");
      gridState.rowSizes.forEach((sz, idx) => {
        const editor = this._createTrackEditor(
          sz,
          (liveVal) => {
            const next = [...gridState.rowSizes];
            next[idx] = liveVal;
            const css = next.join(" ");
            grid.style.gridTemplateRows = css;
            rowSizesCol.style.gridTemplateRows = css;
            requestAnimationFrame(positionRails);
          },
          (finalVal) => {
            const next = [...gridState.rowSizes];
            next[idx] = finalVal;
            saveGrid(gridState.cols, gridState.rows, gridState.colSizes, next, gridState.items);
          }
        );
        rowSizesCol.appendChild(editor);
      });

      // Right edge empty-row delete rail (rows slots)
      const rightDelRail = document.createElement("div");
      rightDelRail.className = "ov-del-rows";
      const rightDelSlots = [];
      for (let r = 1; r <= gridState.rows; r++) {
        if (gridState.rows > 1 && isRowEmpty(r)) {
          const b = document.createElement("button");
          b.type = "button";
          b.className = "ov-edge-del";
          b.textContent = "−";
          b.title = t("ovgrid.delRow");
          b.addEventListener("click", (e) => {
            e.stopPropagation();
            deleteRowAt(r);
          });
          rightDelRail.appendChild(b);
          rightDelSlots.push({ track: r, el: b });
        }
      }

      // Bottom edge empty-col delete rail (cols slots)
      const bottomDelRail = document.createElement("div");
      bottomDelRail.className = "ov-del-cols";
      const bottomDelSlots = [];
      for (let c = 1; c <= gridState.cols; c++) {
        if (gridState.cols > 1 && isColEmpty(c)) {
          const b = document.createElement("button");
          b.type = "button";
          b.className = "ov-edge-del";
          b.textContent = "−";
          b.title = t("ovgrid.delCol");
          b.addEventListener("click", (e) => {
            e.stopPropagation();
            deleteColAt(c);
          });
          bottomDelRail.appendChild(b);
          bottomDelSlots.push({ track: c, el: b });
        }
      }

      const topBarWrap = document.createElement("div");
      topBarWrap.className = "ov-edit-top";
      topBarWrap.append(topPinsRail, colSizesRow);

      const leftWrap = document.createElement("div");
      leftWrap.className = "ov-edit-left";
      leftWrap.append(leftPinsRail, rowSizesCol);

      const rightWrap = document.createElement("div");
      rightWrap.className = "ov-edit-right";
      rightWrap.appendChild(rightDelRail);

      const bottomWrap = document.createElement("div");
      bottomWrap.className = "ov-edit-bottom";
      bottomWrap.appendChild(bottomDelRail);

      frame.append(topBarWrap, leftWrap, grid, rightWrap, bottomWrap);
      host.appendChild(frame);

      // Background grid cells
      for (let r = 1; r <= gridState.rows; r++) {
        for (let c = 1; c <= gridState.cols; c++) {
          const cell = document.createElement("div");
          cell.className = "ov-grid-bg-cell";
          cell.style.gridColumn = String(c);
          cell.style.gridRow = String(r);
          cell.dataset.col = String(c);
          cell.dataset.row = String(r);
          bgCells.push(cell);
          grid.appendChild(cell);
        }
      }

      positionRails = () => {
        if (!grid.isConnected || bgCells.length === 0) return;
        const firstRowCells = [];
        for (let c = 1; c <= gridState.cols; c++) {
          firstRowCells.push(bgCells[c - 1]?.getBoundingClientRect());
        }
        const firstColCells = [];
        for (let r = 1; r <= gridState.rows; r++) {
          firstColCells.push(bgCells[(r - 1) * gridState.cols]?.getBoundingClientRect());
        }

        const topBase = topPinsRail.getBoundingClientRect().left;
        if (firstRowCells[0] && firstRowCells[gridState.cols - 1]) {
          for (let g = 0; g <= gridState.cols; g++) {
            let x;
            if (g === 0) x = firstRowCells[0].left - topBase;
            else if (g === gridState.cols) x = firstRowCells[gridState.cols - 1].right - topBase;
            else x = (firstRowCells[g - 1].right + firstRowCells[g].left) / 2 - topBase;
            topPinBtns[g].style.left = `${x}px`;
          }
          const botBase = bottomDelRail.getBoundingClientRect().left;
          for (const slot of bottomDelSlots) {
            const r = firstRowCells[slot.track - 1];
            if (r) slot.el.style.left = `${(r.left + r.right) / 2 - botBase}px`;
          }
        }

        const leftBase = leftPinsRail.getBoundingClientRect().top;
        if (firstColCells[0] && firstColCells[gridState.rows - 1]) {
          for (let g = 0; g <= gridState.rows; g++) {
            let y;
            if (g === 0) y = firstColCells[0].top - leftBase;
            else if (g === gridState.rows) y = firstColCells[gridState.rows - 1].bottom - leftBase;
            else y = (firstColCells[g - 1].bottom + firstColCells[g].top) / 2 - leftBase;
            leftPinBtns[g].style.top = `${y}px`;
          }
          const rightBase = rightDelRail.getBoundingClientRect().top;
          for (const slot of rightDelSlots) {
            const r = firstColCells[slot.track - 1];
            if (r) slot.el.style.top = `${(r.top + r.bottom) / 2 - rightBase}px`;
          }
        }
      };

      requestAnimationFrame(positionRails);
      if (typeof ResizeObserver !== "undefined") {
        const ro = new ResizeObserver(() => requestAnimationFrame(positionRails));
        ro.observe(grid);
        host._ovResizeObserver = ro;
      }
    } else {
      host.appendChild(grid);
    }

    if (gridState.items.length === 0) {
      const empty = document.createElement("div");
      empty.className = "cpanel-empty ov-grid-empty";
      empty.textContent = t("overlay.panelEmpty");
      grid.appendChild(empty);
      return;
    }

    const ghost = document.createElement("div");
    ghost.className = "ov-grid-ghost";
    ghost.style.display = "none";
    grid.appendChild(ghost);

    const catalog = opts.catalog || this._catalog || [];
    const liveWidgets = opts.liveWidgets || {};

    const cellFromPoint = (clientX, clientY) => {
      if (bgCells.length > 0) {
        let best = { col: 1, row: 1, dist: Infinity };
        for (const cell of bgCells) {
          const r = cell.getBoundingClientRect();
          if (clientX >= r.left && clientX <= r.right && clientY >= r.top && clientY <= r.bottom) {
            return { col: Number(cell.dataset.col), row: Number(cell.dataset.row) };
          }
          const cx = (r.left + r.right) / 2;
          const cy = (r.top + r.bottom) / 2;
          const d = Math.hypot(clientX - cx, clientY - cy);
          if (d < best.dist) best = { col: Number(cell.dataset.col), row: Number(cell.dataset.row), dist: d };
        }
        return { col: best.col, row: best.row };
      }
      const rect = grid.getBoundingClientRect();
      const relX = Math.max(0, Math.min(rect.width - 1, clientX - rect.left));
      const relY = Math.max(0, Math.min(rect.height - 1, clientY - rect.top));
      const col = Math.max(1, Math.min(gridState.cols, Math.floor((relX / Math.max(1, rect.width)) * gridState.cols) + 1));
      const row = Math.max(1, Math.min(gridState.rows, Math.floor((relY / Math.max(1, rect.height)) * gridState.rows) + 1));
      return { col, row };
    };

    for (const item of gridState.items) {
      const childNode = this._findWorkspaceNode(item.nodeId, opts.workspace);
      const childDesc = childNode ? catalog.find((d) => d.typeId === childNode.typeId) : null;
      if (!childNode || !childDesc?.widgetKind) continue;

      const variants = this.getViewVariants(childNode, childDesc);
      const activeView = item.view || (variants[0]?.id ?? "");

      const slot = document.createElement("section");
      slot.className = `ov-grid-item ov-kind-${childDesc.widgetKind}`;
      slot.style.gridColumn = `${item.col} / span ${item.colSpan}`;
      slot.style.gridRow = `${item.row} / span ${item.rowSpan}`;

      const itemBar = document.createElement("div");
      itemBar.className = "ov-item-bar";

      const titleEl = document.createElement("span");
      titleEl.className = "ov-child-title";
      titleEl.textContent = childNode.title || childDesc.displayName || item.nodeId;
      itemBar.appendChild(titleEl);

      let childWidget = null;
      if (editing) {
        itemBar.title = t("ovgrid.dragTip");
        if (variants.length > 1) {
          const sel = document.createElement("select");
          sel.className = "ov-item-view";
          sel.title = t("ovgrid.widgetViewTip");
          for (const v of variants) {
            const o = document.createElement("option");
            o.value = v.id;
            o.textContent = v.label;
            if (v.id === activeView) o.selected = true;
            sel.appendChild(o);
          }
          sel.addEventListener("pointerdown", (e) => e.stopPropagation());
          sel.addEventListener("change", () => {
            item.view = sel.value;
            this.setViewOverride(childWidget, item.view);
            saveGrid(gridState.cols, gridState.rows, gridState.colSizes, gridState.rowSizes, gridState.items);
          });
          itemBar.appendChild(sel);
        }

        const spanBadge = document.createElement("span");
        spanBadge.className = "ov-item-span";
        spanBadge.textContent = `${item.colSpan}×${item.rowSpan}`;
        itemBar.appendChild(spanBadge);

        // Drag widget to another cell
        itemBar.addEventListener("pointerdown", (e) => {
          if (e.button !== 0 || e.target.closest("select")) return;
          e.preventDefault();
          e.stopPropagation();
          let nextCol = item.col;
          let nextRow = item.row;
          ghost.style.display = "block";
          ghost.style.gridColumn = `${nextCol} / span ${item.colSpan}`;
          ghost.style.gridRow = `${nextRow} / span ${item.rowSpan}`;
          slot.classList.add("is-moving");

          const onMove = (me) => {
            const pt = cellFromPoint(me.clientX, me.clientY);
            nextCol = Math.max(1, Math.min(gridState.cols - item.colSpan + 1, pt.col));
            nextRow = Math.max(1, Math.min(gridState.rows - item.rowSpan + 1, pt.row));
            ghost.style.gridColumn = `${nextCol} / span ${item.colSpan}`;
            ghost.style.gridRow = `${nextRow} / span ${item.rowSpan}`;
          };

          const onUp = () => {
            window.removeEventListener("pointermove", onMove);
            window.removeEventListener("pointerup", onUp);
            ghost.style.display = "none";
            slot.classList.remove("is-moving");
            if (nextCol !== item.col || nextRow !== item.row) {
              item.col = nextCol;
              item.row = nextRow;
              saveGrid(gridState.cols, gridState.rows, gridState.colSizes, gridState.rowSizes, gridState.items);
            }
          };

          window.addEventListener("pointermove", onMove);
          window.addEventListener("pointerup", onUp);
        });
      }

      slot.appendChild(itemBar);

      childWidget = this.create(childNode, childDesc, interactFn, {
        isOverlay: true,
        isCompositeChild: true,
        view: activeView,
        onToggleView: async () => {
          if (variants.length < 2) return;
          const idx = variants.findIndex((v) => v.id === (item.view || variants[0].id));
          item.view = variants[(idx + 1) % variants.length].id;
          this.setViewOverride(childWidget, item.view);
          saveGrid(gridState.cols, gridState.rows, gridState.colSizes, gridState.rowSizes, gridState.items);
        },
      });
      if (childWidget) {
        slot.appendChild(childWidget);
        if (liveWidgets[item.nodeId]) {
          this._applyStateToHost(childWidget, item.nodeId, liveWidgets[item.nodeId]);
        }
      }

      if (editing) {
        const resizer = document.createElement("div");
        resizer.className = "ov-item-resize";
        resizer.title = t("ovgrid.resizeTip");
        resizer.addEventListener("pointerdown", (e) => {
          if (e.button !== 0) return;
          e.preventDefault();
          e.stopPropagation();
          let nextCs = item.colSpan;
          let nextRs = item.rowSpan;
          ghost.style.display = "block";
          ghost.style.gridColumn = `${item.col} / span ${nextCs}`;
          ghost.style.gridRow = `${item.row} / span ${nextRs}`;

          const onMove = (me) => {
            const pt = cellFromPoint(me.clientX, me.clientY);
            nextCs = Math.max(1, Math.min(gridState.cols - item.col + 1, pt.col - item.col + 1));
            nextRs = Math.max(1, Math.min(gridState.rows - item.row + 1, pt.row - item.row + 1));
            ghost.style.gridColumn = `${item.col} / span ${nextCs}`;
            ghost.style.gridRow = `${item.row} / span ${nextRs}`;
          };

          const onUp = () => {
            window.removeEventListener("pointermove", onMove);
            window.removeEventListener("pointerup", onUp);
            ghost.style.display = "none";
            if (nextCs !== item.colSpan || nextRs !== item.rowSpan) {
              item.colSpan = nextCs;
              item.rowSpan = nextRs;
              saveGrid(gridState.cols, gridState.rows, gridState.colSizes, gridState.rowSizes, gridState.items);
            }
          };

          window.addEventListener("pointermove", onMove);
          window.addEventListener("pointerup", onUp);
        });
        slot.appendChild(resizer);
      }

      grid.appendChild(slot);
    }
  },

  _buildChatPanel(host, node, interactFn, opts = {}) {
    host._interactFn = interactFn;
    host.innerHTML = `
      <div class="cpanel-head">
        <div class="cpanel-sources"></div>
        <div class="cpanel-actions">
          <button type="button" class="mini-btn cpanel-popout-btn" title="${t("cpanel.popout")}">⧉</button>
          <button type="button" class="mini-btn cpanel-mode-btn" title="${t("cpanel.modeCompact")}">≡</button>
          <button type="button" class="mini-btn cpanel-refresh" title="${t("cpanel.refresh")}">↻</button>
        </div>
      </div>
      <div class="cpanel-summary"></div>
      <div class="cpanel-list"><div class="cpanel-empty">${t("cpanel.waiting")}</div></div>
    `;
    const popBtn = host.querySelector(".cpanel-popout-btn");
    if (opts.isOverlay || window.location.pathname.startsWith("/overlay/")) {
      popBtn.style.display = "none";
    } else {
      popBtn.addEventListener("click", (e) => {
        e.stopPropagation();
        Api.openOverlay({ nodeId: node.id });
      });
    }
    host.querySelector(".cpanel-mode-btn").addEventListener("click", (e) => {
      e.stopPropagation();
      if (typeof opts.onToggleView === "function") {
        opts.onToggleView(host);
        return;
      }
      interactFn(node.id, "toggleMode");
    });
    host.querySelector(".cpanel-refresh").addEventListener("click", (e) => {
      e.stopPropagation();
      interactFn(node.id, "refresh");
    });
    const listEl = host.querySelector(".cpanel-list");
    listEl.addEventListener("wheel", (e) => e.stopPropagation(), { passive: true });
    listEl.addEventListener("mousedown", (e) => e.stopPropagation());
  },

  setViewOverride(rootEl, view) {
    const raw = String(view || "").trim();
    const normalized = raw && raw !== "auto" ? raw : "";
    const targets = [];
    if (rootEl?.dataset?.widgetNodeId) {
      targets.push(rootEl);
    }
    if (rootEl?.querySelectorAll) {
      rootEl.querySelectorAll("[data-widget-node-id]").forEach((el) => targets.push(el));
    }
    for (const el of targets) {
      if (normalized) el.dataset.viewOverride = normalized;
      else delete el.dataset.viewOverride;
      el.classList.toggle("is-vertical", normalized === "vertical");
      el.classList.toggle("is-radar", normalized === "radar");
      if (el._lastState && el.dataset.widgetNodeId) {
        this._applyStateToHost(el, el.dataset.widgetNodeId, el._lastState);
      }
    }
  },

  applyState(nodeId, state) {
    if (!nodeId || !state) return;
    this._stateById.set(nodeId, state);
    const escaped = typeof CSS !== "undefined" && CSS.escape ? CSS.escape(nodeId) : nodeId;
    const hosts = document.querySelectorAll(`[data-widget-node-id="${escaped}"]`);
    for (const host of hosts) {
      this._applyStateToHost(host, nodeId, state);
    }
  },

  _applyStateToHost(host, nodeId, state) {
    if (!host || !state) return;
    this._stateById.set(nodeId, state);
    host._lastState = state;
    const kind = host.dataset.widgetKind;

    if (kind === "button") {
      const btn = host.querySelector(".vbtn");
      if (btn) {
        btn.classList.toggle("is-active", Boolean(state.active));
        if (state.label) btn.textContent = state.label;
      }
    } else if (kind === "slider") {
      const range = host.querySelector(".vslider-range");
      const readout = host.querySelector(".vslider-val");
      if (range && !range.dataset.dragging && typeof state.value === "number") {
        if (typeof state.min === "number") range.min = String(state.min);
        if (typeof state.max === "number") range.max = String(state.max);
        if (typeof state.step === "number") range.step = String(state.step);
        range.value = String(state.value);
      }
      if (readout && typeof state.value === "number") {
        readout.textContent = `${state.value}${state.unit ?? ""}`;
      }
    } else if (kind === "vu-meter") {
      const viewMode = host.dataset.viewOverride || "";
      const isVert = viewMode === "vertical";
      const isRadar = viewMode === "radar";
      host.classList.toggle("is-vertical", isVert);
      host.classList.toggle("is-radar", isRadar);

      const fallbackVal = Math.max(0, Math.min(100, Number(state.level ?? 0)));
      const fallbackHold = Math.max(0, Math.min(100, Number(state.peak ?? fallbackVal)));
      const channels = Array.isArray(state.channels) && state.channels.length > 0
        ? state.channels
        : [
            { rms: fallbackVal, peak: fallbackVal, inPeak: 0, hold: fallbackHold, label: "L" },
            { rms: fallbackVal, peak: fallbackVal, inPeak: 0, hold: fallbackHold, label: "R" },
          ];

      const showPeak = state.showPeak !== false;
      const hasSetpoint = state.setpoint !== null && state.setpoint !== undefined && state.showSetpoint !== false;
      const sp = hasSetpoint ? Math.max(0, Math.min(100, Number(state.setpoint))) : 0;

      const tracksEl = host.querySelector(".vu-tracks");
      if (isRadar) {
        this._updateVuRadar(host, channels, state.layout || "");
      } else if (tracksEl) {
        this._syncVuTracks(tracksEl, channels.length, channels.length > 2);
        const slots = tracksEl.querySelectorAll(".vu-track-slot");
        for (let i = 0; i < channels.length; i++) {
          const ch = channels[i];
          const slot = slots[i];
          if (!slot) continue;
          const rms = Math.max(0, Math.min(100, Number(ch.rms ?? ch.peak ?? 0)));
          const inst = Math.max(rms, Math.max(0, Math.min(100, Number(ch.peak ?? rms))));
          const hold = Math.max(0, Math.min(100, Number(ch.hold ?? inst)));
          const inPk = Math.max(0, Math.min(100, Number(ch.inPeak ?? 0)));
          const peakColor = hold >= 85 ? "#ef4444" : (hold >= 66.7 ? "#eab308" : "#4ade80");

          const fillEl = slot.querySelector(".vu-fill");
          const instEl = slot.querySelector(".vu-inst");
          const peakEl = slot.querySelector(".vu-peak");
          const inPkEl = slot.querySelector(".vu-inpeak");
          const chLblEl = slot.querySelector(".vu-ch-lbl");

          if (isVert) {
            if (fillEl) fillEl.style.clipPath = `inset(${100 - rms}% 0 0 0)`;
            if (instEl) instEl.style.clipPath = `inset(${100 - inst}% 0 0 0)`;
            if (peakEl) { peakEl.style.bottom = `${hold}%`; peakEl.style.left = ""; peakEl.style.background = peakColor; peakEl.style.display = showPeak && hold > 0 ? "" : "none"; }
            if (inPkEl) { inPkEl.style.bottom = `${inPk}%`; inPkEl.style.left = ""; inPkEl.style.display = inPk > 1 ? "" : "none"; }
          } else {
            if (fillEl) fillEl.style.clipPath = `inset(0 ${100 - rms}% 0 0)`;
            if (instEl) instEl.style.clipPath = `inset(0 ${100 - inst}% 0 0)`;
            if (peakEl) { peakEl.style.left = `${hold}%`; peakEl.style.bottom = ""; peakEl.style.background = peakColor; peakEl.style.display = showPeak && hold > 0 ? "" : "none"; }
            if (inPkEl) { inPkEl.style.left = `${inPk}%`; inPkEl.style.bottom = ""; inPkEl.style.display = inPk > 1 ? "" : "none"; }
          }
          if (chLblEl) chLblEl.textContent = ch.label || String(i + 1);
        }

        const spEl = tracksEl.querySelector(".vu-setpoint");
        if (spEl) {
          spEl.style.display = hasSetpoint ? "" : "none";
          if (isVert) { spEl.style.bottom = `${sp}%`; spEl.style.left = ""; }
          else { spEl.style.left = `${sp}%`; spEl.style.bottom = ""; }
        }
      }

      const spBadge = host.querySelector(".vu-sp-badge");
      const srcEl = host.querySelector(".vu-source");
      const readEl = host.querySelector(".vu-readout");
      if (spBadge) {
        spBadge.style.display = hasSetpoint ? "" : "none";
        if (hasSetpoint) {
          spBadge.textContent = `⌖ ${state.setpointText || (sp + (state.unit ?? "%"))}`;
        }
      }
      if (srcEl) srcEl.textContent = state.source || state.tag || "Signal";
      if (readEl) {
        readEl.textContent = state.db !== null && state.db !== undefined
          ? `${Number(state.db).toFixed(1)} dB`
          : `${Math.round(Number(state.level ?? 0))}${state.unit ?? "%"}`;
      }
    } else if (kind === "obs-status") {
      const dot = host.querySelector(".obs-dot");
      const txt = host.querySelector(".obs-text");
      const sceneEl = host.querySelector(".obs-scene");
      if (dot) {
        dot.classList.toggle("ok", Boolean(state.connected));
        dot.classList.toggle("err", Boolean(state.error));
      }
      if (txt) {
        txt.textContent = state.connected
          ? `Connected${state.obsVersion ? " v" + state.obsVersion : ""}`
          : (state.error || "Offline");
      }
      if (sceneEl) {
        sceneEl.textContent = state.scene ? `Scene: ${state.scene}` : "";
      }
    } else if (kind === "interception-device") {
      const dot = host.querySelector(".ic-dot");
      const txt = host.querySelector(".ic-text");
      const chCount = Object.keys(state.boundSlots || {}).length;
      const isWaiting = Boolean(
        state.driverAvailable &&
        state.active &&
        !state.panicTriggered &&
        ((state.mode === "hub" && !state.monitorAll && (state.configuredChannels || 0) > 0 && chCount === 0) ||
         (state.mode !== "hub" && !(state.resolvedSlot > 0)))
      );
      if (dot) {
        dot.classList.toggle("ok", Boolean(state.driverAvailable && state.active && !state.panicTriggered && !isWaiting));
        dot.classList.toggle("err", Boolean(state.panicTriggered || (!state.driverAvailable && state.active) || isWaiting));
      }
      if (txt) {
        if (state.panicTriggered) txt.textContent = "PANIC: Released";
        else if (!state.driverAvailable) txt.textContent = t("ic.dllMissing");
        else if (isWaiting) txt.textContent = t("ic.waitingDevice");
        else if (state.mode === "hub" && state.active) {
          txt.textContent = state.monitorAll ? `Hooked: ALL (${chCount} ch)` : `Hooked: ${chCount} ch`;
        }
        else if (state.resolvedSlot > 0) txt.textContent = `Hooked slot #${state.resolvedSlot}`;
        else if (state.active) txt.textContent = t("ic.waitingDevice");
        else txt.textContent = `Driver OK (${(state.devices || []).length} dev)`;
      }

      // Decorate Interception Hub output ports directly on the node card with bound brand names
      if (state.mode === "hub") {
        const card = host.closest(".node-card");
        if (card) {
          const devices = state.devices || [];
          const devBySlot = new Map(devices.map((d) => [d.slot, d]));
          const bound = state.boundSlots || {};
          const nodeParams = host._node?.parameters || {};

          const matchesRawFilter = (dev, rawFilter, wantKind) => {
            if (wantKind && dev.kind !== wantKind) return false;
            const f = String(rawFilter || "").trim();
            if (!f) return false;
            if (/^\d+$/.test(f)) return Number(f) === dev.slot;
            let hwidPart = f;
            let wantInst = 1;
            const hashIdx = f.lastIndexOf("#");
            if (hashIdx > 0 && hashIdx < f.length - 1 && /^\d+$/.test(f.slice(hashIdx + 1))) {
              hwidPart = f.slice(0, hashIdx).trim();
              wantInst = Number(f.slice(hashIdx + 1));
            }
            if (hwidPart !== "*" && !dev.hardwareId.toLowerCase().includes(hwidPart.toLowerCase())) {
              return false;
            }
            return (dev.instanceIndex || 1) === wantInst;
          };

          const shortBrand = (dev) => {
            if (!dev) return "";
            if (dev.vendorName && dev.vendorName.trim()) return dev.vendorName.trim();
            const raw = String(dev.displayName || "").replace(/\s*\([^)]*\)\s*$/, "");
            const dash = raw.indexOf("—");
            const s = (dash > 0 ? raw.slice(0, dash) : raw).trim();
            return s.length > 14 ? s.slice(0, 14) : s;
          };

          const sockets = card.querySelectorAll('.port-socket[data-dir="output"]');
          for (const socket of sockets) {
            const portId = socket.dataset.portId || "";
            const m = portId.match(/^(kb|mouse)(\d+)$/);
            if (!m) continue;

            const kindPrefix = m[1];
            const idx = m[2];
            const wantKind = kindPrefix === "mouse" ? "mouse" : "keyboard";

            const row = socket.closest(".port-row");
            const lbl = row?.querySelector(".port-label");
            if (!row || !lbl) continue;

            const baseLabel = row.dataset.baseLabel || `${kindPrefix === "mouse" ? "Mouse" : "KB"} ${idx}`;

            const slot = bound[portId];
            let dev = slot ? devBySlot.get(slot) : null;
            let isLive = Boolean(dev);

            const rawFilter = String(nodeParams[`${portId}Filter`] || "").trim();
            if (!dev && rawFilter) {
              dev = devices.find((d) => matchesRawFilter(d, rawFilter, wantKind)) || null;
            }

            row.classList.remove("is-hub-bound", "is-hub-unbound", "is-hub-pending");
            if (dev) {
              const brand = shortBrand(dev);
              const suffix = brand || `#${dev.slot}`;
              lbl.textContent = isLive ? `${baseLabel} · ${suffix}` : `${baseLabel} · ${suffix} (deploy)`;
              row.title = `${baseLabel} → ${dev.displayName || dev.hardwareId}\n${dev.hardwareId}${isLive ? "" : "\nPending Deploy"}`;
              row.classList.add(isLive ? "is-hub-bound" : "is-hub-pending");
            } else if (rawFilter) {
              lbl.textContent = `${baseLabel} · …`;
              row.title = `${baseLabel} filter: ${rawFilter} (offline or pending Deploy)`;
              row.classList.add("is-hub-pending");
            } else {
              lbl.textContent = baseLabel;
              row.title = `${baseLabel} (not assigned)`;
              row.classList.add("is-hub-unbound");
            }
          }
        }
      }
    } else if (kind === "hotkey-switch") {
      const lastEl = host.querySelector(".hsw-last");
      if (lastEl) {
        lastEl.textContent = state.lastMatch ? `Last: ${state.lastMatch}` : `${state.ruleCount ?? 0} active rules`;
      }
    } else if (kind === "input-probe") {
      const btn = host.querySelector(".probe-arm-btn");
      const term = host.querySelector(".probe-term");
      if (btn) {
        btn.classList.toggle("is-armed", Boolean(state.armed));
        btn.classList.toggle("is-blocking", Boolean(state.blocking));
        if (state.armed) {
          btn.textContent = t(state.blocking ? "ic.probeBlocking" : "ic.probeCapturing")
            .replace("{s}", state.remainingSec ?? 0);
        } else {
          const reason = {
            "idle timeout": t("ic.probeIdleTimeout"),
            "max duration": t("ic.probeMaxDuration"),
          }[state.reason] || state.reason;
          btn.textContent = reason ? `${t("ic.probeArm")} (${reason})` : t("ic.probeArm");
        }
      }
      if (term && Array.isArray(state.lines)) {
        if (state.lines.length === 0) {
          term.innerHTML = `<div class="probe-empty">${t("ic.probeWaiting")}</div>`;
        } else {
          term.innerHTML = state.lines.map((l) => `
            <div class="probe-line${l.blocked ? " is-blocked" : ""}">
              <span class="probe-dev">${l.device || ""}</span>
              <span class="probe-ph">${l.phase || ""}</span>
              <span class="probe-key">${l.key || ""}</span>
              <span class="probe-ex">${l.extra || ""}</span>
              ${l.blocked ? `<span class="probe-blk">${t("ic.probeBlocked")}</span>` : ""}
            </div>
          `).join("");
          term.scrollTop = term.scrollHeight;
        }
      }
    } else if (kind === "chat-panel") {
      this._applyChatPanelState(host, nodeId, state);
    } else if (kind === "overlay-panel") {
      this._applyOverlayPanelState(host, nodeId, state);
    }
  },

  _applyOverlayPanelState(host, nodeId, state) {
    const opts = host._opts || {};
    if (host._node) {
      host._node.parameters = {
        ...(host._node.parameters || {}),
        widgetNodeIds: Array.isArray(state.widgetNodeIds) ? state.widgetNodeIds.join(", ") : (host._node.parameters?.widgetNodeIds || ""),
        gridCols: state.gridCols ?? host._node.parameters?.gridCols ?? 4,
        gridRows: state.gridRows ?? host._node.parameters?.gridRows ?? 3,
        gridLayout: typeof state.gridLayout === "string" ? state.gridLayout : (host._node.parameters?.gridLayout || ""),
      };
    }
    if (!opts.isOverlay) {
      const pills = host.querySelector(".ovpanel-badges");
      if (pills) {
        const mergedIds = this.getOverlayWidgetIds(host._node || { id: nodeId, parameters: { widgetNodeIds: state.widgetNodeIds } }, opts.workspace);
        this._renderOverlayBadges(pills, mergedIds, opts.workspace);
      }
    }
  },

  _applyChatPanelState(host, nodeId, state) {
    host._lastState = state;
    const srcEl = host.querySelector(".cpanel-sources");
    const modeBtn = host.querySelector(".cpanel-mode-btn");
    const sumEl = host.querySelector(".cpanel-summary");
    const listEl = host.querySelector(".cpanel-list");
    const interactFn = host._interactFn;
    const online = new Set(state.onlineSources || []);
    const activeFilter = state.filter || "all";
    const viewOverride = host.dataset.viewOverride || "";
    const expanded = viewOverride === "compact" ? false : (viewOverride === "expanded" ? true : Boolean(state.expanded));
    const bySource = state.counts?.bySource || {};

    if (modeBtn) {
      modeBtn.classList.toggle("is-active", expanded);
      modeBtn.textContent = expanded ? "☰" : "≡";
      modeBtn.title = t(expanded ? "cpanel.modeExpanded" : "cpanel.modeCompact");
    }

    if (srcEl) {
      srcEl.innerHTML = "";
      const pills = [
        { key: "all", label: t("cpanel.all"), showAlways: true },
        { key: "codex", label: "Codex", showAlways: true },
        { key: "antigravity", label: "AGY", showAlways: true },
      ];
      const extraKeys = [...new Set([...Object.keys(bySource), ...online])]
        .filter((k) => k && k !== "codex" && k !== "antigravity")
        .sort();
      for (const k of extraKeys) {
        if (online.has(k) || (bySource[k]?.total || 0) > 0) {
          pills.push({ key: k, label: k === "claude" ? "Claude" : k.toUpperCase(), showAlways: true });
        }
      }
      for (const p of pills) {
        if (!p.showAlways) continue;
        const btn = document.createElement("button");
        btn.type = "button";
        const isOnline = p.key === "all" ? online.size > 0 : online.has(p.key);
        btn.className = `cpanel-src-pill${activeFilter === p.key ? " is-active" : ""}${isOnline ? " is-online" : " is-offline"}`;
        btn.disabled = p.key !== "all" && !isOnline && (bySource[p.key]?.total || 0) === 0;
        const dot = p.key === "all" ? "" : `<span class="cpanel-src-dot"></span>`;
        const cnt = p.key === "all" ? (state.counts?.total ?? 0) : (bySource[p.key]?.total ?? 0);
        btn.innerHTML = `${dot}<span>${p.label}</span><span class="cpanel-src-cnt">${cnt}</span>`;
        btn.addEventListener("click", (e) => {
          e.stopPropagation();
          interactFn?.(nodeId, "filter", { source: p.key });
        });
        srcEl.appendChild(btn);
      }
    }

    if (sumEl) {
      const c = state.counts || {};
      sumEl.innerHTML = `
        <span class="cpanel-stat st-attention" title="${t("cpanel.stateAttention")}">! ${c.attention ?? 0}</span>
        <span class="cpanel-stat st-working" title="${t("cpanel.stateWorking")}">⟳ ${c.working ?? 0}</span>
        <span class="cpanel-stat st-ready" title="${t("cpanel.stateReady")}">● ${c.ready ?? 0}</span>
        <span class="cpanel-stat st-read" title="${t("cpanel.stateRead")}">✓ ${c.read ?? 0}</span>
        ${state.hideWorkingFromList ? `<span class="cpanel-legacy-tag">${t("cpanel.legacyMode")}</span>` : ""}
      `;
    }

    if (listEl) {
      const rows = Array.isArray(state.rows) ? state.rows : [];
      if (rows.length === 0) {
        listEl.innerHTML = `<div class="cpanel-empty">${t("cpanel.empty")}</div>`;
        return;
      }

      const stateMarks = {
        attention: "!",
        working: "⟳",
        ready: "●",
        read: "",
      };

      const prevScroll = listEl.scrollTop;
      listEl.innerHTML = "";
      for (const r of rows) {
        const mark = stateMarks[r.state] ?? "";
        const rawDetail = String(r.detail || "").trim();
        let ageText = "";
        let flagsText = rawDetail;
        const ageMatch = rawDetail.match(/(?:^|\s·\s)(now|\d+[mhd])$/);
        if (ageMatch) {
          ageText = ageMatch[1];
          flagsText = rawDetail.slice(0, ageMatch.index).trim();
        }
        const rawCtx = String(r.context || "").trim();
        const shortProj = rawCtx.split("·")[0].trim();
        const modelText = [r.model, r.reasoningEffort].filter(Boolean).join(" ");

        const item = document.createElement("button");
        item.type = "button";
        item.className = `cpanel-row st-${r.state}${expanded ? " is-expanded" : " is-compact"}`;
        item.title = `${r.source} · ${r.title}${rawCtx ? "\n" + rawCtx : ""}${rawDetail ? "\n" + rawDetail : ""}`;

        const top = document.createElement("div");
        top.className = "cpanel-row-top";

        const markEl = document.createElement("span");
        markEl.className = `cpanel-mark st-${r.state}`;
        markEl.textContent = mark;

        const srcTag = document.createElement("span");
        srcTag.className = `cpanel-src-tag src-${r.source}`;
        srcTag.textContent = r.source === "antigravity" ? "AGY" : r.source === "codex" ? "CDX" : r.source.toUpperCase();

        const titleEl = document.createElement("span");
        titleEl.className = "cpanel-row-title";
        titleEl.textContent = r.title;

        top.append(markEl, srcTag, titleEl);

        if (!expanded) {
          if (shortProj) {
            const projEl = document.createElement("span");
            projEl.className = "cpanel-row-proj";
            projEl.textContent = shortProj;
            top.appendChild(projEl);
          }
          if (modelText) {
            const mdlEl = document.createElement("span");
            mdlEl.className = "cpanel-row-model";
            mdlEl.textContent = modelText;
            top.appendChild(mdlEl);
          }
          const ageEl = document.createElement("span");
          ageEl.className = "cpanel-row-age";
          ageEl.textContent = ageText;
          top.appendChild(ageEl);
          item.appendChild(top);
        } else {
          if (flagsText) {
            const flgEl = document.createElement("span");
            flgEl.className = "cpanel-row-flags";
            flgEl.textContent = flagsText;
            top.appendChild(flgEl);
          }
          const ageEl = document.createElement("span");
          ageEl.className = "cpanel-row-age";
          ageEl.textContent = ageText;
          top.appendChild(ageEl);
          item.appendChild(top);

          const metaParts = [rawCtx, modelText].filter(Boolean);
          if (metaParts.length > 0) {
            const meta = document.createElement("div");
            meta.className = "cpanel-row-meta";
            meta.textContent = metaParts.join(" · ");
            item.appendChild(meta);
          }
        }

        item.addEventListener("click", (e) => {
          e.stopPropagation();
          interactFn?.(nodeId, "open", { id: r.id });
        });
        listEl.appendChild(item);
      }
      listEl.scrollTop = prevScroll;
    }
  },
};
