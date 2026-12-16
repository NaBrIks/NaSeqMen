(async function initOverlay() {
  applyI18n();

  const pathMatch = location.pathname.match(/\/overlay\/([^/?#]+)/);
  const params = new URLSearchParams(location.search);
  const queryId = params.get("nodeId");
  const nodeId = decodeURIComponent(pathMatch?.[1] || queryId || "").trim();
  const windowId = (params.get("windowId") || nodeId || "").trim();
  const normalizeView = (v) => {
    const s = String(v || "").trim().toLowerCase();
    return s === "compact" || s === "expanded" ? s : "";
  };
  const normalizeLayout = (l) => {
    const s = String(l || "").trim().toLowerCase();
    return s === "column" || s === "row" || s === "grid" ? s : "";
  };

  let view = normalizeView(params.get("view"));
  let layout = normalizeLayout(params.get("layout"));

  const titleEl = document.getElementById("overlay-title");
  const connEl = document.getElementById("overlay-conn");
  const contentEl = document.getElementById("overlay-content");
  const viewBtn = document.getElementById("ov-view");
  const topBtn = document.getElementById("ov-topmost");
  const autoBtn = document.getElementById("ov-autopop");
  const closeBtn = document.getElementById("ov-close");

  let topMost = true;
  let autoPopup = true;

  function syncUrlQuery() {
    const next = new URLSearchParams(location.search);
    if (windowId) next.set("windowId", windowId);
    if (view) next.set("view", view);
    else next.delete("view");
    if (layout) next.set("layout", layout);
    else next.delete("layout");
    const qs = next.toString();
    history.replaceState(null, "", qs ? `${location.pathname}?${qs}` : location.pathname);
  }

  function syncButtons() {
    topBtn.classList.toggle("is-active", topMost);
    autoBtn.classList.toggle("is-active", autoPopup);
    if (viewBtn) {
      viewBtn.classList.toggle("is-active", Boolean(view));
      const key = view === "compact" ? "overlay.viewCompact" : view === "expanded" ? "overlay.viewExpanded" : "overlay.viewAuto";
      viewBtn.textContent = `${view === "expanded" ? "☰" : "≡"} ${t(key)}`;
      viewBtn.title = t("overlay.viewTip");
    }
  }

  topBtn.textContent = `📌 ${t("overlay.topMost")}`;
  topBtn.title = t("overlay.topMostTip");
  autoBtn.textContent = `⚡ ${t("overlay.autoPopup")}`;
  autoBtn.title = t("overlay.autoPopupTip");
  closeBtn.title = t("overlay.hideTip");

  if (!nodeId) {
    contentEl.innerHTML = `<div class="cpanel-empty">${t("overlay.missingNode")}</div>`;
    return;
  }

  let [catalog, workspace, liveState, ovStatus] = await Promise.all([
    Api.getCatalog(currentLang),
    Api.getWorkspace(),
    Api.getState(),
    Api.getOverlayStatus().catch(() => null),
  ]);

  NodeWidgets.setWorkspaceContext(workspace, catalog);

  const winStatus = ovStatus?.windows?.find((w) => w.windowId === windowId) || null;
  if (winStatus) {
    if (typeof winStatus.topMost === "boolean") topMost = winStatus.topMost;
    if (typeof winStatus.autoPopup === "boolean") autoPopup = winStatus.autoPopup;
    if (!view && winStatus.view) view = normalizeView(winStatus.view);
    if (!layout && winStatus.layout) layout = normalizeLayout(winStatus.layout);
  } else if (ovStatus) {
    if (typeof ovStatus.topMost === "boolean") topMost = ovStatus.topMost;
    if (typeof ovStatus.autoPopup === "boolean") autoPopup = ovStatus.autoPopup;
  }
  syncButtons();

  const findNode = (ws, id) => {
    for (const flow of ws?.flows || []) {
      const found = (flow.nodes || []).find((n) => n.id === id);
      if (found) return found;
    }
    return null;
  };

  let targetNode = findNode(workspace, nodeId);
  const desc = targetNode ? catalog.find((d) => d.typeId === targetNode.typeId) : null;
  if (!targetNode || !desc) {
    contentEl.innerHTML = `<div class="cpanel-empty">${t("overlay.notFound")} (${nodeId})</div>`;
    return;
  }

  const baseTitle = targetNode.title || desc.displayName || nodeId;
  titleEl.textContent = baseTitle;
  document.title = `${baseTitle} — NaSeqMen`;

  let currentWidget = null;
  const cachedWidgetStates = { ...(liveState?.widgets || {}) };

  const persistWindowState = async (skipReload = true) => {
    syncUrlQuery();
    await Api.openOverlay({
      nodeId,
      windowId,
      view,
      layout,
      topMost,
      autoPopup,
      skipReload,
    });
  };

  const renderWidget = () => {
    contentEl.innerHTML = "";
    const widget = NodeWidgets.create(
      targetNode,
      desc,
      async (nid, action, data) => {
        await Api.interactNode(nid, action, data);
      },
      {
        isOverlay: true,
        view,
        layout,
        workspace,
        catalog,
        liveWidgets: cachedWidgetStates,
        onToggleView: async () => {
          view = view === "expanded" ? "compact" : "expanded";
          syncButtons();
          NodeWidgets.setViewOverride(currentWidget, view);
          await persistWindowState(true);
        },
      }
    );

    if (!widget) {
      contentEl.innerHTML = `<div class="cpanel-empty">${t("overlay.noWidget")}</div>`;
      return;
    }

    currentWidget = widget;
    contentEl.appendChild(widget);
    if (cachedWidgetStates[nodeId]) {
      NodeWidgets.applyState(nodeId, cachedWidgetStates[nodeId]);
    }
    if (desc.widgetKind === "chat-panel" || desc.widgetKind === "overlay-panel") {
      viewBtn.style.display = "inline-flex";
    }
  };

  renderWidget();

  viewBtn.addEventListener("click", async () => {
    view = view === "" ? "compact" : view === "compact" ? "expanded" : "";
    syncButtons();
    if (desc.widgetKind === "overlay-panel") {
      renderWidget();
    } else {
      NodeWidgets.setViewOverride(currentWidget, view);
    }
    await persistWindowState(true);
  });

  topBtn.addEventListener("click", async () => {
    topMost = !topMost;
    syncButtons();
    await persistWindowState(true);
  });

  autoBtn.addEventListener("click", async () => {
    autoPopup = !autoPopup;
    syncButtons();
    await persistWindowState(true);
  });

  closeBtn.addEventListener("click", async () => {
    await Api.closeOverlay(windowId);
  });

  Api.subscribeEvents(
    (evt) => {
      if (evt?.kind === "node.widget" && evt.data?.nodeId && evt.data?.state) {
        const eid = evt.data.nodeId;
        cachedWidgetStates[eid] = evt.data.state;
        NodeWidgets.applyState(eid, evt.data.state);

        if (eid === nodeId && desc.widgetKind === "overlay-panel") {
          const prevIds = NodeWidgets._parseWidgetIds(targetNode.parameters?.widgetNodeIds).join(",");
          const nextIds = Array.isArray(evt.data.state.widgetNodeIds) ? evt.data.state.widgetNodeIds.join(",") : prevIds;
          const nextLayout = evt.data.state.layout || targetNode.parameters?.layout;
          if (prevIds !== nextIds || (!layout && nextLayout !== targetNode.parameters?.layout)) {
            targetNode.parameters = {
              ...(targetNode.parameters || {}),
              widgetNodeIds: nextIds,
              layout: nextLayout,
              view: evt.data.state.view || targetNode.parameters?.view,
            };
            renderWidget();
          }
        }
      } else if (evt?.kind === "node.parameters" && evt.data?.nodeId === nodeId && evt.data?.parameters) {
        targetNode.parameters = evt.data.parameters;
        renderWidget();
      } else if (evt?.kind === "overlay.status" && evt.data) {
        const w = evt.data.windows?.find((x) => x.windowId === windowId);
        const src = w || evt.data;
        if (typeof src.topMost === "boolean") topMost = src.topMost;
        if (typeof src.autoPopup === "boolean") autoPopup = src.autoPopup;
        if (typeof src.view === "string") {
          const nextView = normalizeView(src.view);
          if (nextView !== view) {
            view = nextView;
            NodeWidgets.setViewOverride(currentWidget, view);
          }
        }
        syncButtons();
      }
    },
    (connected) => {
      connEl.classList.toggle("is-online", connected);
      connEl.title = connected ? t("status.connected") : t("status.offline");
    }
  );
})();
