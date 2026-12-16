const NodeWidgets = {
  _workspace: null,
  _catalog: null,

  setWorkspaceContext(workspace, catalog) {
    this._workspace = workspace || null;
    this._catalog = Array.isArray(catalog) ? catalog : null;
  },

  getViewVariants(node, desc, opts = {}) {
    const kind = desc?.widgetKind;
    if (kind === "chat-panel") {
      return [
        { id: "", label: t("cpanel.viewAuto") },
        { id: "compact", label: t("cpanel.viewCompact") },
        { id: "expanded", label: t("cpanel.viewExpanded") },
      ];
    }
    if (kind === "overlay-panel") {
      const ids = this.getOverlayWidgetIds(node, opts.workspace);
      const catalog = opts.catalog || this._catalog || [];
      const merged = new Map();
      for (const cid of ids) {
        const cn = this._findWorkspaceNode(cid, opts.workspace);
        const cd = cn ? catalog.find((d) => d.typeId === cn.typeId) : null;
        if (!cn || !cd) continue;
        for (const v of this.getViewVariants(cn, cd, opts)) {
          if (!merged.has(v.id)) merged.set(v.id, v);
        }
      }
      return merged.size > 1 ? Array.from(merged.values()) : [];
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
    }
    host._node = node;
    host._interactFn = interactFn;
    host._opts = opts;
    host.addEventListener("mousedown", (e) => e.stopPropagation());

    if (kind === "button") {
      this._buildButton(host, node, interactFn);
    } else if (kind === "slider") {
      this._buildSlider(host, node, interactFn);
    } else if (kind === "vu-meter") {
      this._buildVuMeter(host, node);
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

  _buildVuMeter(host, node) {
    const unit = node.parameters?.unit ?? "%";
    host.innerHTML = `
      <div class="vu-head">
        <span class="vu-source">—</span>
        <span class="vu-readout">0${unit}</span>
      </div>
      <div class="vu-track"><div class="vu-fill vu-left" style="width:0%"></div><div class="vu-peak" style="left:0%"></div></div>
      <div class="vu-track"><div class="vu-fill vu-right" style="width:0%"></div><div class="vu-peak vu-peak-r" style="left:0%"></div></div>
    `;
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

  _buildOverlayPanel(host, node, interactFn, opts = {}) {
    const ids = this.getOverlayWidgetIds(node, opts.workspace);
    const layout = opts.layout || node.parameters?.layout || "column";
    const rawView = String(opts.view || node.parameters?.view || "").trim();
    const childView = rawView && rawView !== "auto" ? rawView : "";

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

    const grid = document.createElement("div");
    grid.className = `ov-composite-grid layout-${layout}`;
    host.appendChild(grid);

    if (ids.length === 0) {
      grid.innerHTML = `<div class="cpanel-empty">${t("overlay.panelEmpty")}</div>`;
      return;
    }

    const catalog = opts.catalog || this._catalog || [];
    const liveWidgets = opts.liveWidgets || {};
    for (const cid of ids) {
      const childNode = this._findWorkspaceNode(cid, opts.workspace);
      const childDesc = childNode ? catalog.find((d) => d.typeId === childNode.typeId) : null;
      if (!childNode || !childDesc?.widgetKind) continue;

      const slot = document.createElement("section");
      slot.className = `ov-child-slot ov-kind-${childDesc.widgetKind}`;
      const hdr = document.createElement("div");
      hdr.className = "ov-child-title";
      hdr.textContent = childNode.title || childDesc.displayName || cid;
      slot.appendChild(hdr);

      const childWidget = this.create(childNode, childDesc, interactFn, {
        isOverlay: true,
        isCompositeChild: true,
        view: childView,
        onToggleView: opts.onToggleView,
      });
      if (childWidget) {
        slot.appendChild(childWidget);
        grid.appendChild(slot);
        if (liveWidgets[cid]) {
          this._applyStateToHost(childWidget, cid, liveWidgets[cid]);
        }
      }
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
      if (el._lastState && el.dataset.widgetNodeId) {
        this._applyStateToHost(el, el.dataset.widgetNodeId, el._lastState);
      }
    }
  },

  applyState(nodeId, state) {
    if (!nodeId || !state) return;
    const escaped = typeof CSS !== "undefined" && CSS.escape ? CSS.escape(nodeId) : nodeId;
    const hosts = document.querySelectorAll(`[data-widget-node-id="${escaped}"]`);
    for (const host of hosts) {
      this._applyStateToHost(host, nodeId, state);
    }
  },

  _applyStateToHost(host, nodeId, state) {
    if (!host || !state) return;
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
      const left = Math.max(0, Math.min(100, Number(state.left ?? state.level ?? 0)));
      const right = Math.max(0, Math.min(100, Number(state.right ?? state.level ?? 0)));
      const peak = Math.max(0, Math.min(100, Number(state.peak ?? left)));

      const fillL = host.querySelector(".vu-left");
      const fillR = host.querySelector(".vu-right");
      const peakL = host.querySelector(".vu-peak");
      const peakR = host.querySelector(".vu-peak-r");
      const srcEl = host.querySelector(".vu-source");
      const readEl = host.querySelector(".vu-readout");

      if (fillL) fillL.style.width = `${left}%`;
      if (fillR) fillR.style.width = `${right}%`;
      if (peakL) peakL.style.left = `${peak}%`;
      if (peakR) peakR.style.left = `${peak}%`;
      if (srcEl) srcEl.textContent = state.source || "Signal";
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
        layout: state.layout || host._node.parameters?.layout || "column",
        view: state.view || host._node.parameters?.view || "auto",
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
        { key: "claude", label: "Claude", showAlways: online.has("claude") || (bySource.claude?.total || 0) > 0 },
      ];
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
