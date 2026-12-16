(async function initOverlay() {
  applyI18n();

  const pathMatch = location.pathname.match(/\/overlay\/([^/?#]+)/);
  const queryId = new URLSearchParams(location.search).get("nodeId");
  const nodeId = decodeURIComponent(pathMatch?.[1] || queryId || "").trim();

  const titleEl = document.getElementById("overlay-title");
  const connEl = document.getElementById("overlay-conn");
  const contentEl = document.getElementById("overlay-content");
  const topBtn = document.getElementById("ov-topmost");
  const autoBtn = document.getElementById("ov-autopop");
  const closeBtn = document.getElementById("ov-close");

  let topMost = true;
  let autoPopup = true;

  function syncButtons() {
    topBtn.classList.toggle("is-active", topMost);
    autoBtn.classList.toggle("is-active", autoPopup);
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

  const [catalog, workspace, liveState, ovStatus] = await Promise.all([
    Api.getCatalog(currentLang),
    Api.getWorkspace(),
    Api.getState(),
    Api.getOverlayStatus().catch(() => null),
  ]);

  if (ovStatus) {
    if (typeof ovStatus.topMost === "boolean") topMost = ovStatus.topMost;
    if (typeof ovStatus.autoPopup === "boolean") autoPopup = ovStatus.autoPopup;
  }
  syncButtons();

  let targetNode = null;
  for (const flow of workspace?.flows || []) {
    const found = (flow.nodes || []).find((n) => n.id === nodeId);
    if (found) {
      targetNode = found;
      break;
    }
  }

  const desc = targetNode ? catalog.find((d) => d.typeId === targetNode.typeId) : null;
  if (!targetNode || !desc) {
    contentEl.innerHTML = `<div class="cpanel-empty">${t("overlay.notFound")} (${nodeId})</div>`;
    return;
  }

  titleEl.textContent = targetNode.title || desc.displayName || nodeId;
  document.title = `${titleEl.textContent} — NaSeqMen`;

  const widget = NodeWidgets.create(targetNode, desc, async (nid, action, data) => {
    await Api.interactNode(nid, action, data);
  });

  if (!widget) {
    contentEl.innerHTML = `<div class="cpanel-empty">${t("overlay.noWidget")}</div>`;
    return;
  }

  contentEl.appendChild(widget);
  if (liveState?.widgets?.[nodeId]) {
    NodeWidgets.applyState(nodeId, liveState.widgets[nodeId]);
  }

  topBtn.addEventListener("click", async () => {
    topMost = !topMost;
    syncButtons();
    await Api.openOverlay(nodeId, topMost, autoPopup);
  });

  autoBtn.addEventListener("click", async () => {
    autoPopup = !autoPopup;
    syncButtons();
    await Api.openOverlay(nodeId, topMost, autoPopup);
  });

  closeBtn.addEventListener("click", async () => {
    await Api.closeOverlay();
  });

  Api.subscribeEvents(
    (evt) => {
      if (evt?.kind === "node.widget" && evt.data?.nodeId === nodeId) {
        NodeWidgets.applyState(nodeId, evt.data.state);
      } else if (evt?.kind === "overlay.status" && evt.data) {
        if (typeof evt.data.topMost === "boolean") topMost = evt.data.topMost;
        if (typeof evt.data.autoPopup === "boolean") autoPopup = evt.data.autoPopup;
        syncButtons();
      }
    },
    (connected) => {
      connEl.classList.toggle("is-online", connected);
      connEl.title = connected ? t("status.connected") : t("status.offline");
    }
  );
})();
