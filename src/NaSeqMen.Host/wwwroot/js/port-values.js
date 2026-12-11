class PortValues {
  constructor() {
    this.selected = null;
    this.hovered = null;
    this.streams = new Map();
    this.frame = null;
  }

  select(nodeId) {
    this.selected = nodeId;
    this.sync();
  }

  reset() {
    for (const { stream } of this.streams.values()) stream.close();
    this.streams.clear();
    this.sync();
    this.update();
  }

  bind(element, nodeId, port, direction) {
    element.portValue = { nodeId, portId: port.id, direction,
      hint: [`${port.label} · ${port.dataType}`, port.description].filter(Boolean).join("\n") };
    const inspect = () => {
      this.hovered = element;
      this.sync();
      this.render(element);
    };
    const stop = () => {
      if (this.hovered !== element || element.matches(":hover, :focus")) return;
      this.hovered = null;
      this.sync();
    };
    element.addEventListener("pointerenter", inspect);
    element.addEventListener("pointerleave", stop);
    element.addEventListener("focus", inspect);
    element.addEventListener("blur", stop);
    this.render(element);
  }

  sync() {
    if (this.hovered && !this.hovered.isConnected) this.hovered = null;
    const requested = new Set([this.selected, this.hovered?.portValue.nodeId].filter(Boolean));
    for (const [id, { stream }] of this.streams) {
      if (requested.has(id)) continue;
      stream.close();
      this.streams.delete(id);
    }
    for (const id of requested) {
      if (this.streams.has(id)) continue;
      const stream = new EventSource(`/api/nodes/${encodeURIComponent(id)}/port-values`);
      const values = new Map();
      this.streams.set(id, { stream, values });
      stream.onmessage = (event) => {
        const sample = JSON.parse(event.data);
        values.set(`${sample.isInput ? "input" : "output"}/${sample.portId}`, sample);
        this.scheduleUpdate();
      };
      stream.onerror = () => {
        values.clear();
        this.scheduleUpdate();
      };
    }
  }

  scheduleUpdate() {
    if (this.frame !== null) return;
    this.frame = requestAnimationFrame(() => {
      this.frame = null;
      this.sync();
      this.update();
    });
  }

  update() {
    if (this.hovered) this.render(this.hovered);
    document.querySelectorAll("#inspector-body .insp-live-port > summary").forEach((element) => this.render(element));
  }

  render(element) {
    const { nodeId, portId, direction, hint } = element.portValue;
    const sample = this.streams.get(nodeId)?.values.get(`${direction}/${portId}`);
    const error = !sample ? t("port.waiting") : sample.error ? t(`port.${sample.error}`) : null;
    const body = error ?? JSON.stringify(sample.payload, null, 2);
    const caption = error ?? (Array.isArray(sample.payload) ? `${t("port.items")} ${sample.payload.length}` : body);
    const compact = error ?? JSON.stringify(sample.payload);
    const preview = compact.length > 360 ? `${compact.slice(0, 360)}…\n${t("port.fullValue")}` : compact;
    const tooltip = `${hint}\n\n${caption === body ? "" : `${caption}\n`}${preview}`;
    if (element.dataset.tooltip !== tooltip) element.dataset.tooltip = tooltip;
    const details = element.parentElement;
    if (!details?.classList.contains("insp-live-port")) return;

    const shortValue = element.querySelector(".insp-port-value");
    const brief = caption.replace(/\s+/g, " ").slice(0, 72);
    if (shortValue.textContent !== brief) shortValue.textContent = brief;
    if (!details.open) return;
    const full = details.querySelector("pre");
    if (!full.matches(":hover") && full.textContent !== body) full.textContent = body;
  }
}
