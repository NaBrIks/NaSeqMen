const NodeWidgets = {
  _workspace: null,
  _catalog: null,

  setWorkspaceContext(workspace, catalog) {
    this._workspace = workspace || null;
    this._catalog = Array.isArray(catalog) ? catalog : null;
  },

  getViewVariants(node, desc) {
    const kind = desc?.widgetKind;
    if (kind === "vu-meter") {
      return [
        { id: "horizontal", label: t("vu.horizontal") },
        { id: "vertical", label: t("vu.vertical") },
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
    host.innerHTML = `
      <div class="vu-head">
        <span class="vu-source">—</span>
        <span class="vu-sp-badge" style="display:none"></span>
        <span class="vu-readout">0${unit}</span>
      </div>
      <div class="vu-tracks">
        <div class="vu-track"><div class="vu-fill vu-left" style="width:0%"></div><div class="vu-peak" style="left:0%"></div><div class="vu-setpoint" style="display:none"></div></div>
        <div class="vu-track"><div class="vu-fill vu-right" style="width:0%"></div><div class="vu-peak vu-peak-r" style="left:0%"></div><div class="vu-setpoint vu-setpoint-r" style="display:none"></div></div>
      </div>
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

  _sanitizeCssTrack(raw) {
    const s = String(raw || "").trim();
    if (!s || s.length > 36 || /[;{}<>]/.test(s)) return "1fr";
    return s;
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

    const bgCells = [];
    if (editing) {
      const frame = document.createElement("div");
      frame.className = "ov-grid-editor-frame";

      const mkAddCircle = (cls, tip, onClick) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = `ov-edge-add ${cls}`;
        b.textContent = "+";
        b.title = tip;
        b.addEventListener("click", (e) => {
          e.stopPropagation();
          onClick();
        });
        return b;
      };

      // Top + button (insert row at top)
      const addTop = mkAddCircle("edge-top", t("ovgrid.addTop"), () => {
        if (gridState.rows >= 12) return;
        const shifted = gridState.items.map((it) => ({ ...it, row: it.row + 1 }));
        saveGrid(gridState.cols, gridState.rows + 1, gridState.colSizes, ["1fr", ...gridState.rowSizes], shifted);
      });
      addTop.disabled = gridState.rows >= 12;

      // Bottom + button (append row at bottom)
      const addBottom = mkAddCircle("edge-bottom", t("ovgrid.addBottom"), () => {
        if (gridState.rows >= 12) return;
        saveGrid(gridState.cols, gridState.rows + 1, gridState.colSizes, [...gridState.rowSizes, "1fr"], gridState.items);
      });
      addBottom.disabled = gridState.rows >= 12;

      // Left + button (insert col at left)
      const addLeft = mkAddCircle("edge-left", t("ovgrid.addLeft"), () => {
        if (gridState.cols >= 12) return;
        const shifted = gridState.items.map((it) => ({ ...it, col: it.col + 1 }));
        saveGrid(gridState.cols + 1, gridState.rows, ["1fr", ...gridState.colSizes], gridState.rowSizes, shifted);
      });
      addLeft.disabled = gridState.cols >= 12;

      // Right + button (append col at right)
      const addRight = mkAddCircle("edge-right", t("ovgrid.addRight"), () => {
        if (gridState.cols >= 12) return;
        saveGrid(gridState.cols + 1, gridState.rows, [...gridState.colSizes, "1fr"], gridState.rowSizes, gridState.items);
      });
      addRight.disabled = gridState.cols >= 12;

      // Per-column CSS track size inputs
      const colSizesRow = document.createElement("div");
      colSizesRow.className = "ov-track-cols";
      colSizesRow.style.gridTemplateColumns = gridState.colSizes.join(" ");
      gridState.colSizes.forEach((sz, idx) => {
        const inp = document.createElement("input");
        inp.type = "text";
        inp.className = "ov-track-input";
        inp.value = sz;
        inp.title = t("ovgrid.trackSizeTip");
        inp.addEventListener("change", () => {
          const next = [...gridState.colSizes];
          next[idx] = this._sanitizeCssTrack(inp.value);
          saveGrid(gridState.cols, gridState.rows, next, gridState.rowSizes, gridState.items);
        });
        colSizesRow.appendChild(inp);
      });

      // Per-row CSS track size inputs
      const rowSizesCol = document.createElement("div");
      rowSizesCol.className = "ov-track-rows";
      rowSizesCol.style.gridTemplateRows = gridState.rowSizes.join(" ");
      gridState.rowSizes.forEach((sz, idx) => {
        const inp = document.createElement("input");
        inp.type = "text";
        inp.className = "ov-track-input";
        inp.value = sz;
        inp.title = t("ovgrid.trackSizeTip");
        inp.addEventListener("change", () => {
          const next = [...gridState.rowSizes];
          next[idx] = this._sanitizeCssTrack(inp.value);
          saveGrid(gridState.cols, gridState.rows, gridState.colSizes, next, gridState.items);
        });
        rowSizesCol.appendChild(inp);
      });

      const topBarWrap = document.createElement("div");
      topBarWrap.className = "ov-edit-top";
      topBarWrap.append(addTop, colSizesRow);

      const leftWrap = document.createElement("div");
      leftWrap.className = "ov-edit-left";
      leftWrap.append(addLeft, rowSizesCol);

      const rightWrap = document.createElement("div");
      rightWrap.className = "ov-edit-right";
      rightWrap.appendChild(addRight);

      const bottomWrap = document.createElement("div");
      bottomWrap.className = "ov-edit-bottom";
      bottomWrap.appendChild(addBottom);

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

      // Edge delete buttons inside completely free outer rows/columns
      const mkEdgeDel = (cls, tip, colExpr, rowExpr, onClick) => {
        const b = document.createElement("button");
        b.type = "button";
        b.className = `ov-edge-del ${cls}`;
        b.textContent = "−";
        b.title = tip;
        b.style.gridColumn = colExpr;
        b.style.gridRow = rowExpr;
        b.addEventListener("click", (e) => {
          e.stopPropagation();
          onClick();
        });
        grid.appendChild(b);
      };

      if (gridState.rows > 1 && isRowEmpty(1)) {
        mkEdgeDel("del-top", t("ovgrid.delTop"), "1 / -1", "1", () => {
          const shifted = gridState.items.map((it) => ({ ...it, row: Math.max(1, it.row - 1) }));
          saveGrid(gridState.cols, gridState.rows - 1, gridState.colSizes, gridState.rowSizes.slice(1), shifted);
        });
      }
      if (gridState.rows > 1 && isRowEmpty(gridState.rows)) {
        mkEdgeDel("del-bottom", t("ovgrid.delBottom"), "1 / -1", String(gridState.rows), () => {
          saveGrid(gridState.cols, gridState.rows - 1, gridState.colSizes, gridState.rowSizes.slice(0, -1), gridState.items);
        });
      }
      if (gridState.cols > 1 && isColEmpty(1)) {
        mkEdgeDel("del-left", t("ovgrid.delLeft"), "1", "1 / -1", () => {
          const shifted = gridState.items.map((it) => ({ ...it, col: Math.max(1, it.col - 1) }));
          saveGrid(gridState.cols - 1, gridState.rows, gridState.colSizes.slice(1), gridState.rowSizes, shifted);
        });
      }
      if (gridState.cols > 1 && isColEmpty(gridState.cols)) {
        mkEdgeDel("del-right", t("ovgrid.delRight"), String(gridState.cols), "1 / -1", () => {
          saveGrid(gridState.cols - 1, gridState.rows, gridState.colSizes.slice(0, -1), gridState.rowSizes, gridState.items);
        });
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
      const isVert = host.dataset.viewOverride === "vertical";
      host.classList.toggle("is-vertical", isVert);

      const left = Math.max(0, Math.min(100, Number(state.left ?? state.level ?? 0)));
      const right = Math.max(0, Math.min(100, Number(state.right ?? state.level ?? 0)));
      const peak = Math.max(0, Math.min(100, Number(state.peak ?? left)));
      const showPeak = state.showPeak !== false;
      const hasSetpoint = state.setpoint !== null && state.setpoint !== undefined && state.showSetpoint !== false;
      const sp = hasSetpoint ? Math.max(0, Math.min(100, Number(state.setpoint))) : 0;

      const fillL = host.querySelector(".vu-left");
      const fillR = host.querySelector(".vu-right");
      const peakL = host.querySelector(".vu-peak");
      const peakR = host.querySelector(".vu-peak-r");
      const spL = host.querySelector(".vu-setpoint");
      const spR = host.querySelector(".vu-setpoint-r");
      const spBadge = host.querySelector(".vu-sp-badge");
      const srcEl = host.querySelector(".vu-source");
      const readEl = host.querySelector(".vu-readout");

      if (isVert) {
        if (fillL) { fillL.style.height = `${left}%`; fillL.style.width = ""; }
        if (fillR) { fillR.style.height = `${right}%`; fillR.style.width = ""; }
        if (peakL) { peakL.style.bottom = `${peak}%`; peakL.style.left = ""; peakL.style.display = showPeak ? "" : "none"; }
        if (peakR) { peakR.style.bottom = `${peak}%`; peakR.style.left = ""; peakR.style.display = showPeak ? "" : "none"; }
        if (spL) { spL.style.display = hasSetpoint ? "" : "none"; spL.style.bottom = `${sp}%`; spL.style.left = ""; }
        if (spR) { spR.style.display = hasSetpoint ? "" : "none"; spR.style.bottom = `${sp}%`; spR.style.left = ""; }
      } else {
        if (fillL) { fillL.style.width = `${left}%`; fillL.style.height = ""; }
        if (fillR) { fillR.style.width = `${right}%`; fillR.style.height = ""; }
        if (peakL) { peakL.style.left = `${peak}%`; peakL.style.bottom = ""; peakL.style.display = showPeak ? "" : "none"; }
        if (peakR) { peakR.style.left = `${peak}%`; peakR.style.bottom = ""; peakR.style.display = showPeak ? "" : "none"; }
        if (spL) { spL.style.display = hasSetpoint ? "" : "none"; spL.style.left = `${sp}%`; spL.style.bottom = ""; }
        if (spR) { spR.style.display = hasSetpoint ? "" : "none"; spR.style.left = `${sp}%`; spR.style.bottom = ""; }
      }
      if (spBadge) {
        spBadge.style.display = hasSetpoint ? "" : "none";
        if (hasSetpoint) {
          const spRaw = state.setpointRaw ?? sp;
          spBadge.textContent = `⌖ ${spRaw}${state.unit ?? "%"}`;
        }
      }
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
