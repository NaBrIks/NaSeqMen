(async function initOverlay() {
  applyI18n();

  const pathMatch = location.pathname.match(/\/overlay\/([^/?#]+)/);
  const params = new URLSearchParams(location.search);
  const queryId = params.get("nodeId");
  const nodeId = decodeURIComponent(pathMatch?.[1] || queryId || "").trim();
  const windowId = (params.get("windowId") || nodeId || "").trim();
  const normalizeView = (v) => {
    const s = String(v || "").trim().toLowerCase();
    return !s || s === "auto" ? "" : s;
  };

  let view = normalizeView(params.get("view"));
  let editingGrid = false;

  const titleEl = document.getElementById("overlay-title");
  const connEl = document.getElementById("overlay-conn");
  const contentEl = document.getElementById("overlay-content");
  const viewSelect = document.getElementById("ov-view-select");
  const editGridBtn = document.getElementById("ov-edit-grid");
  const topBtn = document.getElementById("ov-topmost");
  const autoBtn = document.getElementById("ov-autopop");
  const closeBtn = document.getElementById("ov-close");

  let topMost = true;
  let autoPopup = true;
  let availableVariants = [];

  function syncUrlQuery() {
    const next = new URLSearchParams(location.search);
    if (windowId) next.set("windowId", windowId);
    if (currentLang) next.set("lang", currentLang);
    if (view) next.set("view", view);
    else next.delete("view");
    next.delete("layout");
    const qs = next.toString();
    history.replaceState(null, "", qs ? `${location.pathname}?${qs}` : location.pathname);
  }

  function syncButtons() {
    topBtn.classList.toggle("is-active", topMost);
    autoBtn.classList.toggle("is-active", autoPopup);
    if (editGridBtn) {
      editGridBtn.classList.toggle("is-active", editingGrid);
    }
    if (viewSelect && availableVariants.length > 1) {
      const hasCurrent = availableVariants.some((v) => v.id === view);
      viewSelect.value = hasCurrent ? view : availableVariants[0].id;
    }
  }

  topBtn.textContent = `📌 ${t("overlay.topMost")}`;
  topBtn.title = t("overlay.topMostTip");
  autoBtn.textContent = `⚡ ${t("overlay.autoPopup")}`;
  autoBtn.title = t("overlay.autoPopupTip");
  closeBtn.textContent = "✕";
  closeBtn.title = t("overlay.hideTip");
  if (viewSelect) viewSelect.title = t("overlay.viewTip");
  if (editGridBtn) {
    editGridBtn.textContent = `✎ ${t("ovgrid.edit")}`;
    editGridBtn.title = t("ovgrid.editTip");
  }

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
  } else if (ovStatus) {
    if (typeof ovStatus.topMost === "boolean") topMost = ovStatus.topMost;
    if (typeof ovStatus.autoPopup === "boolean") autoPopup = ovStatus.autoPopup;
  }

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

  if (desc.widgetKind === "overlay-panel" && editGridBtn) {
    editGridBtn.style.display = "inline-flex";
  }

  let currentWidget = null;
  const cachedWidgetStates = { ...(liveState?.widgets || {}) };

  const persistWindowState = async (skipReload = true) => {
    syncUrlQuery();
    await Api.openOverlay({
      nodeId,
      windowId,
      view,
      topMost,
      autoPopup,
      skipReload,
    });
  };

  const syncViewSelector = () => {
    availableVariants = NodeWidgets.getViewVariants(targetNode, desc);
    if (!viewSelect) return;
    if (availableVariants.length > 1) {
      viewSelect.innerHTML = "";
      for (const variant of availableVariants) {
        const opt = document.createElement("option");
        opt.value = variant.id;
        opt.textContent = variant.label;
        viewSelect.appendChild(opt);
      }
      viewSelect.style.display = "inline-block";
    } else {
      viewSelect.style.display = "none";
      viewSelect.innerHTML = "";
    }
    syncButtons();
  };

  const renderWidget = () => {
    syncViewSelector();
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
        workspace,
        catalog,
        liveWidgets: cachedWidgetStates,
        editingGrid,
        onToggleEditGrid: (next) => {
          editingGrid = typeof next === "boolean" ? next : !editingGrid;
          renderWidget();
        },
        onGridChanged: async (patch) => {
          targetNode.parameters = { ...(targetNode.parameters || {}), ...patch };
          renderWidget();
          await Api.updateNodeParameters(nodeId, patch, false);
        },
        onToggleView: async () => {
          const concrete = availableVariants.filter((v) => v.id !== "");
          if (concrete.length >= 2) {
            const idx = concrete.findIndex((v) => v.id === view);
            view = concrete[(idx + 1) % concrete.length].id;
          } else {
            view = view === "expanded" ? "compact" : "expanded";
          }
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
  };

  renderWidget();

  if (editGridBtn) {
    editGridBtn.addEventListener("click", () => {
      editingGrid = !editingGrid;
      renderWidget();
    });
  }

  if (viewSelect) {
    viewSelect.addEventListener("change", async () => {
      view = normalizeView(viewSelect.value);
      syncButtons();
      NodeWidgets.setViewOverride(currentWidget, view);
      await persistWindowState(true);
    });
  }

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
          const st = evt.data.state;
          const prevIds = NodeWidgets._parseWidgetIds(targetNode.parameters?.widgetNodeIds).join(",");
          const nextIds = Array.isArray(st.widgetNodeIds) ? st.widgetNodeIds.join(",") : prevIds;
          const prevCols = Number(targetNode.parameters?.gridCols ?? 4);
          const nextCols = Number(st.gridCols ?? prevCols);
          const prevRows = Number(targetNode.parameters?.gridRows ?? 3);
          const nextRows = Number(st.gridRows ?? prevRows);
          const prevGrid = String(targetNode.parameters?.gridLayout || "");
          const nextGrid = typeof st.gridLayout === "string" ? st.gridLayout : prevGrid;

          if (prevIds !== nextIds || prevCols !== nextCols || prevRows !== nextRows || prevGrid !== nextGrid) {
            targetNode.parameters = {
              ...(targetNode.parameters || {}),
              widgetNodeIds: nextIds,
              gridCols: nextCols,
              gridRows: nextRows,
              gridLayout: nextGrid,
            };
            renderWidget();
          }
        }
      } else if (evt?.kind === "node.parameters" && evt.data?.nodeId === nodeId && evt.data?.parameters) {
        targetNode.parameters = evt.data.parameters;
        renderWidget();
      } else if (evt?.kind === "engine.deployed") {
        Promise.all([Api.getWorkspace(), Api.getState()])
          .then(([nextWs, nextState]) => {
            if (nextWs) {
              workspace = nextWs;
              NodeWidgets.setWorkspaceContext(workspace, catalog);
              const refreshed = findNode(workspace, nodeId);
              if (refreshed) targetNode = refreshed;
            }
            if (nextState?.widgets) {
              Object.assign(cachedWidgetStates, nextState.widgets);
            }
            renderWidget();
          })
          .catch(() => {});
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
      connEl.title = t(connected ? "status.connected" : "status.offline");
    }
  );
})();
