class DebugPanel {
  constructor(getFlowName) {
    this.getFlowName = getFlowName;
    this.listEl = document.getElementById("debug-list");
    this.filterEl = document.getElementById("debug-filter");
    this.allFlowsEl = document.getElementById("debug-all-flows");
    this.pauseBtn = document.getElementById("btn-debug-pause");
    this.clearBtn = document.getElementById("btn-debug-clear");

    this.entries = [];
    this.items = new Map();
    this.emptyEl = document.createElement("div");
    this.emptyEl.className = "debug-empty";
    this.flowId = null;
    this.renderFrame = null;
    this.paused = false;

    this.filterEl.addEventListener("input", () => this.render());
    this.allFlowsEl.addEventListener("change", () => this.render());
    this.listEl.addEventListener("pointerleave", () => this.scheduleRender());
    this.listEl.addEventListener("focusout", (event) => {
      if (!this.listEl.contains(event.relatedTarget)) this.scheduleRender();
    });
    this.pauseBtn.addEventListener("click", () => {
      this.paused = !this.paused;
      this.pauseBtn.classList.toggle("active", this.paused);
      this.pauseBtn.setAttribute("aria-pressed", String(this.paused));
    });
    this.clearBtn.addEventListener("click", () => {
      if (this.allFlowsEl.checked || this.flowId !== null) {
        Api.clearDebug(this.allFlowsEl.checked ? null : this.flowId);
      }
    });
  }

  setFlow(flowId) {
    this.flowId = flowId;
    this.render();
  }

  setHistory(items) {
    this.entries = items.slice(-200);
    this.render();
  }

  addEntry(entry) {
    if (this.paused) return;
    this.entries.push(entry);
    const expired = this.entries.length > 200 ? this.entries.shift() : null;
    if (this.allFlowsEl.checked || entry.flowId === this.flowId || expired?.flowId === this.flowId) {
      this.scheduleRender();
    }
  }

  scheduleRender() {
    if (this.renderFrame !== null) return;
    this.renderFrame = requestAnimationFrame(() => {
      this.renderFrame = null;
      // Mouse diagnostics can emit their own entries while the user moves toward a value.
      if (this.listEl.matches(":hover, :focus-within")) return;
      const atBottom = this.listEl.scrollHeight - this.listEl.scrollTop - this.listEl.clientHeight < 28;
      this.render();
      if (atBottom) this.listEl.scrollTop = this.listEl.scrollHeight;
    });
  }

  clear(flowId = null) {
    this.entries = flowId === null ? [] : this.entries.filter((entry) => entry.flowId !== flowId);
    if (flowId === null || this.allFlowsEl.checked || this.flowId === flowId) this.render();
  }

  render() {
    const q = this.filterEl.value.trim().toLowerCase();
    const allFlows = this.allFlowsEl.checked;
    const filtered = this.entries.filter((entry) => (allFlows || entry.flowId === this.flowId) &&
      (!q || JSON.stringify(entry).toLowerCase().includes(q)));
    this.listEl.classList.toggle("debug-all-flows", allFlows);
    const visible = new Set(filtered);
    for (const [entry, item] of this.items) {
      if (!visible.has(entry)) {
        item.remove();
        this.items.delete(entry);
      }
    }
    if (filtered.length === 0) {
      this.emptyEl.textContent = t("debug.empty");
      if (!this.emptyEl.parentNode) this.listEl.appendChild(this.emptyEl);
      return;
    }

    this.emptyEl.remove();
    let position = this.listEl.firstChild;
    for (const entry of filtered) {
      let item = this.items.get(entry);
      if (!item) {
        item = this._createItem(entry);
        this.items.set(entry, item);
      }
      if (allFlows) {
        const source = item.querySelector(".debug-item-flow");
        const name = this.getFlowName(entry.flowId) || entry.flowId || t("debug.engine");
        if (source.textContent !== name) source.textContent = source.title = name;
      }
      if (item !== position) this.listEl.insertBefore(item, position);
      position = item.nextSibling;
    }
  }

  _createItem(entry) {
    const item = document.createElement("div");
    item.className = "debug-item";

    const dt = new Date(entry.timestamp);
    const timeStr = dt.toLocaleTimeString([], { hour12: false, hour: "2-digit", minute: "2-digit", second: "2-digit" })
      + "." + String(dt.getMilliseconds()).padStart(3, "0");

    const head = document.createElement("div");
    head.className = "debug-item-head";
    const nodeTitle = this._esc(entry.nodeTitle || entry.nodeId);
    const tag = this._esc(entry.label || "");
    const topic = this._esc(entry.topic || "");
    head.innerHTML = `
      <span class="debug-item-time">${timeStr}</span>
      <span class="debug-item-node" title="${nodeTitle}">${nodeTitle}</span>
      ${tag ? `<span class="debug-item-tag" title="${tag}">${tag}</span>` : ""}
      <span class="debug-item-flow"></span>
      ${topic ? `<span class="debug-item-topic" title="${topic}">${topic}</span>` : ""}
    `;
    item.appendChild(head);

    const tree = document.createElement("div");
    tree.className = "json-tree";
    const valueToShow = entry.fullBasket
      ? {
          payload: entry.payload,
          topic: entry.topic,
          properties: entry.properties || {},
          meta: {
            messageId: entry.messageId,
            sourceNodeId: entry.sourceNodeId,
            sourcePortId: entry.sourcePortId,
          },
        }
      : entry.payload;

    tree.appendChild(this._renderJsonValue(valueToShow, "msg", true));
    item.appendChild(tree);
    return item;
  }

  _renderJsonValue(val, key = null, expandRoot = false) {
    const keyHtml = key !== null ? `<span class="json-key">${this._esc(key)}</span>: ` : "";

    if (val === null || val === undefined) {
      const span = document.createElement("div");
      span.innerHTML = `${keyHtml}<span class="json-null">null</span>`;
      return span;
    }

    if (typeof val === "string") {
      const span = document.createElement("div");
      span.innerHTML = `${keyHtml}<span class="json-string">"${this._esc(val)}"</span>`;
      return span;
    }

    if (typeof val === "number") {
      const span = document.createElement("div");
      span.innerHTML = `${keyHtml}<span class="json-number">${val}</span>`;
      return span;
    }

    if (typeof val === "boolean") {
      const span = document.createElement("div");
      span.innerHTML = `${keyHtml}<span class="json-bool">${val}</span>`;
      return span;
    }

    const isArr = Array.isArray(val);
    const entries = isArr ? val.map((v, i) => [String(i), v]) : Object.entries(val);
    const details = document.createElement("details");
    details.className = "json-branch";
    if (expandRoot) details.open = true;

    const summary = document.createElement("summary");
    summary.innerHTML = `${keyHtml}${isArr ? `Array(${entries.length})` : `Object {${entries.length}}`}`;
    details.appendChild(summary);

    const children = document.createElement("div");
    children.className = "json-children";
    for (const [k, v] of entries) {
      children.appendChild(this._renderJsonValue(v, k, k === "payload"));
    }
    details.appendChild(children);
    return details;
  }

  _esc(s) {
    return String(s).replace(/[&<>"']/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
  }
}
