function createInspectorEnabledField(enabled, onChanged) {
  const field = document.createElement("div");
  field.className = "insp-field";
  const label = document.createElement("label");
  label.className = "insp-check";
  const check = document.createElement("input");
  check.type = "checkbox";
  check.checked = enabled;
  check.addEventListener("change", () => onChanged(check.checked));
  label.append(check, document.createTextNode(t("inspector.enabled")));
  field.appendChild(label);
  return field;
}

function renderFlowInspector(flow, callbacks) {
  const container = document.getElementById("inspector-body");
  container.replaceChildren();
  if (!flow) return;

  const section = document.createElement("div");
  section.className = "insp-section";
  const heading = document.createElement("div");
  heading.className = "insp-title";
  heading.textContent = t("inspector.flow");

  const nameField = document.createElement("div");
  nameField.className = "insp-field";
  const label = document.createElement("label");
  label.htmlFor = "flow-name";
  label.textContent = t("inspector.title");
  const name = document.createElement("input");
  name.id = label.htmlFor;
  name.type = "text";
  name.value = flow.name;
  name.addEventListener("change", () => {
    const previous = flow.name;
    flow.name = name.value.trim() || previous;
    name.value = flow.name;
    if (flow.name !== previous) {
      callbacks.onChanged();
      callbacks.onNameChanged();
    }
  });
  nameField.append(label, name);

  const enabled = createInspectorEnabledField(flow.enabled, (value) => {
    flow.enabled = value;
    callbacks.onChanged();
  });

  const description = document.createElement("details");
  description.className = "insp-field flow-description";
  description.open = !flow.description?.trim();
  const summary = document.createElement("summary");
  summary.textContent = t("inspector.flowDescription");
  const text = document.createElement("textarea");
  text.rows = 5;
  text.setAttribute("aria-label", summary.textContent);
  text.value = flow.description ?? "";
  const preview = document.createElement("article");
  preview.className = "help-md graph-markdown";
  preview.innerHTML = HelpPanel.renderMarkdown(flow.description);
  text.addEventListener("input", () => {
    flow.description = text.value;
    preview.innerHTML = HelpPanel.renderMarkdown(text.value);
    callbacks.onChanged();
  });
  description.append(summary, text);
  section.append(heading, nameField, enabled, description, preview);
  container.appendChild(section);
}

function renderInspector(node, descriptor, callbacks) {
  const container = document.getElementById("inspector-body");
  container.innerHTML = "";

  if (!node || !descriptor) {
    container.innerHTML = `<div class="debug-empty">${t("inspector.empty")}</div>`;
    return;
  }

  // General section
  const general = document.createElement("div");
  general.className = "insp-section";
  general.innerHTML = `<div class="insp-title">${t("inspector.general")}</div>`;

  const titleField = document.createElement("div");
  titleField.className = "insp-field";
  titleField.innerHTML = `<label>${t("inspector.title")}</label>`;
  const titleInput = document.createElement("input");
  titleInput.type = "text";
  titleInput.value = node.title || descriptor.displayName;
  titleInput.addEventListener("input", () => {
    node.title = titleInput.value;
    callbacks.onChanged();
  });
  titleField.appendChild(titleInput);
  general.appendChild(titleField);

  if (!descriptor.editorOnly) {
    general.appendChild(createInspectorEnabledField(node.enabled, (value) => {
      node.enabled = value;
      callbacks.onChanged();
    }));
  }

  if (descriptor.description) {
    const descEl = document.createElement("div");
    descEl.className = "insp-desc";
    descEl.textContent = descriptor.description;
    general.appendChild(descEl);
  }

  const btnRow = document.createElement("div");
  btnRow.className = "insp-btn-row";
  if (descriptor.supportsManualTrigger) {
    const trig = document.createElement("button");
    trig.className = "btn-secondary";
    trig.textContent = "▶ " + t("inspector.trigger");
    trig.addEventListener("click", () => callbacks.onTrigger(node.id));
    btnRow.appendChild(trig);
  }
  if (callbacks.onOpenHelp) {
    const helpBtn = document.createElement("button");
    helpBtn.className = "btn-secondary";
    helpBtn.textContent = "? " + t("help.openDocs");
    helpBtn.addEventListener("click", () => callbacks.onOpenHelp(node.typeId));
    btnRow.appendChild(helpBtn);
  }
  const del = document.createElement("button");
  del.className = "btn-secondary";
  del.style.color = "#f87171";
  del.textContent = t("inspector.delete");
  del.addEventListener("click", () => callbacks.onDelete());
  btnRow.appendChild(del);
  general.appendChild(btnRow);

  container.appendChild(general);

  // Parameters section
  const isHubNode = node.typeId === "interception.hub";
  const hubFilterKeys = isHubNode
    ? new Set([
        ...Array.from({ length: 10 }, (_, i) => `kb${i + 1}Filter`),
        ...Array.from({ length: 10 }, (_, i) => `mouse${i + 1}Filter`),
      ])
    : null;

  const renderParamField = (p) => {
      const field = document.createElement("div");
      field.className = "insp-field";
      const val = node.parameters?.[p.key] ?? p.defaultValue ?? "";

      if (p.kind === "boolean") {
        const lbl = document.createElement("label");
        lbl.className = "insp-check";
        const chk = document.createElement("input");
        chk.type = "checkbox";
        chk.checked = Boolean(val);
        chk.addEventListener("change", () => {
          node.parameters[p.key] = chk.checked;
          callbacks.onChanged();
        });
        lbl.append(chk, document.createTextNode(p.label));
        field.appendChild(lbl);
      } else {
        const lbl = document.createElement("label");
        lbl.textContent = p.label;
        field.appendChild(lbl);

        if (p.kind === "select") {
          const sel = document.createElement("select");
          for (const opt of p.options || []) {
            const o = document.createElement("option");
            o.value = opt.value;
            o.textContent = opt.label;
            if (String(val) === String(opt.value)) o.selected = true;
            sel.appendChild(o);
          }
          sel.addEventListener("change", () => {
            node.parameters[p.key] = sel.value;
            callbacks.onChanged();
          });
          field.appendChild(sel);
        } else if (p.kind === "multiline") {
          const isScriptParam = p.key === "rulesScript" || p.key === "code";
          const ta = document.createElement("textarea");
          ta.id = `node-parameter-${p.key}`;
          lbl.htmlFor = ta.id;
          ta.rows = descriptor.widgetKind === "markdown" ? 5 : (isScriptParam ? 14 : 8);
          ta.className = "insp-code";
          ta.spellcheck = false;
          ta.value = val;
          ta.addEventListener("input", () => {
            node.parameters[p.key] = ta.value;
            callbacks.onChanged();
          });
          field.appendChild(ta);

          if (isScriptParam && callbacks.onApplyParameters) {
            const bar = document.createElement("div");
            bar.className = "insp-script-bar";

            const applyBtn = document.createElement("button");
            applyBtn.type = "button";
            applyBtn.className = "btn-secondary insp-script-apply";
            applyBtn.textContent = t("script.applyHot");

            const resetBtn = document.createElement("button");
            resetBtn.type = "button";
            resetBtn.className = "btn-secondary";
            resetBtn.textContent = t("script.resetDefault");

            const statusEl = document.createElement("span");
            statusEl.className = "insp-script-status";

            const updateCompileBanner = (ws) => {
              if (ws?.compileError) {
                statusEl.classList.add("is-err");
                statusEl.classList.remove("is-ok");
                statusEl.textContent = ws.compileError;
                statusEl.title = ws.compileError;
              } else {
                statusEl.classList.remove("is-err");
              }
            };

            applyBtn.addEventListener("click", async () => {
              applyBtn.disabled = true;
              statusEl.classList.remove("is-err", "is-ok");
              statusEl.textContent = t("script.compiling");
              try {
                const res = await callbacks.onApplyParameters(node.id, { [p.key]: ta.value }, false);
                const err = res?.widgetState?.compileError;
                if (err) {
                  statusEl.classList.add("is-err");
                  statusEl.textContent = err;
                } else {
                  statusEl.classList.add("is-ok");
                  statusEl.textContent = res?.hotReloaded ? t("script.hotApplied") : t("script.saved");
                }
              } finally {
                applyBtn.disabled = false;
              }
            });

            resetBtn.addEventListener("click", async () => {
              const defVal = p.defaultValue ?? "";
              ta.value = defVal;
              node.parameters[p.key] = defVal;
              if (callbacks.onApplyParameters) {
                const res = await callbacks.onApplyParameters(node.id, { [p.key]: defVal }, false);
                if (!res?.widgetState?.compileError) {
                  statusEl.classList.remove("is-err");
                  statusEl.classList.add("is-ok");
                  statusEl.textContent = t("script.resetOk");
                }
              } else {
                callbacks.onChanged();
              }
            });

            bar.append(applyBtn, resetBtn, statusEl);
            field.appendChild(bar);

            const ws = callbacks.getWidgetState ? callbacks.getWidgetState(node.id) : null;
            updateCompileBanner(ws);

            // Unity-style live fields inspector for chat rule scripts
            if (p.key === "rulesScript") {
              const fieldsBox = document.createElement("details");
              fieldsBox.className = "key-builder-details insp-live-fields";
              fieldsBox.open = true;
              const sum = document.createElement("summary");
              sum.textContent = ws?.baseClass
                ? `${t("script.baseFields")} (${ws.baseClass})`
                : t("script.baseFields");
              const body = document.createElement("div");
              body.className = "insp-fields-body";
              fieldsBox.append(sum, body);

              const renderSamples = (stateObj) => {
                body.innerHTML = "";
                updateCompileBanner(stateObj);
                const samples = stateObj?.liveSamples;
                if (!Array.isArray(samples) || samples.length === 0) {
                  body.innerHTML = `<div class="insp-desc">${t("script.noSamples")}</div>`;
                  return;
                }

                let activeIdx = Number(fieldsBox.dataset.sampleIdx || 0);
                if (activeIdx >= samples.length) activeIdx = 0;

                const sel = document.createElement("select");
                sel.className = "insp-sample-select";
                samples.forEach((s, idx) => {
                  const opt = document.createElement("option");
                  opt.value = String(idx);
                  opt.textContent = s.label || `#${idx + 1}`;
                  if (idx === activeIdx) opt.selected = true;
                  sel.appendChild(opt);
                });

                const tbl = document.createElement("div");
                tbl.className = "insp-fields-table";

                const drawTable = (idx) => {
                  const fMap = samples[idx]?.fields || {};
                  tbl.innerHTML = "";
                  for (const [k, v] of Object.entries(fMap)) {
                    const row = document.createElement("div");
                    row.className = "insp-field-kv";
                    const keyBtn = document.createElement("button");
                    keyBtn.type = "button";
                    keyBtn.className = "insp-field-key";
                    keyBtn.textContent = k;
                    if (!k.startsWith("→")) {
                      keyBtn.title = t("script.insertField");
                      keyBtn.addEventListener("click", () => {
                        const start = ta.selectionStart ?? ta.value.length;
                        const end = ta.selectionEnd ?? ta.value.length;
                        ta.setRangeText(k, start, end, "end");
                        ta.focus();
                        node.parameters[p.key] = ta.value;
                        callbacks.onChanged();
                      });
                    } else {
                      row.classList.add("is-output");
                    }
                    const valEl = document.createElement("span");
                    valEl.className = "insp-field-val";
                    const textVal = v === null || v === undefined || v === "" ? "—" : String(v);
                    valEl.textContent = textVal;
                    valEl.title = textVal;
                    row.append(keyBtn, valEl);
                    tbl.appendChild(row);
                  }
                };

                sel.addEventListener("change", () => {
                  activeIdx = Number(sel.value);
                  fieldsBox.dataset.sampleIdx = String(activeIdx);
                  drawTable(activeIdx);
                });

                drawTable(activeIdx);
                body.append(sel, tbl);
              };

              renderSamples(ws);
              window.InspectorLiveRefresh = (updatedNodeId, nextState) => {
                if (updatedNodeId === node.id && body.isConnected) {
                  renderSamples(nextState);
                }
              };

              field.appendChild(fieldsBox);
            }
          }
        } else if ((p.kind === "key" || p.kind === "keyCombo") && typeof KeyPicker !== "undefined") {
          const ctrl = KeyPicker.createInspectorControl(val, p.placeholder, p.kind, (nextVal) => {
            node.parameters[p.key] = nextVal;
            callbacks.onChanged();
          });
          field.appendChild(ctrl);
        } else if (p.kind === "ruleList" && typeof KeyPicker !== "undefined") {
          const ctrl = KeyPicker.createRuleListEditor(val, (nextRules) => {
            node.parameters[p.key] = nextRules;
            callbacks.onChanged();
          });
          field.appendChild(ctrl);
        } else if (descriptor.typeId === "controls.overlay-panel" && p.key === "widgetNodeIds" && typeof NodeWidgets !== "undefined") {
          const inp = document.createElement("input");
          inp.type = "text";
          inp.value = val;
          if (p.placeholder) inp.placeholder = p.placeholder;

          const picker = document.createElement("div");
          picker.className = "insp-widget-picker";

          const ws = NodeWidgets._workspace;
          const cat = NodeWidgets._catalog || [];
          const wiredSet = new Set();
          for (const flow of ws?.flows || []) {
            for (const edge of flow.edges || []) {
              if (edge.toNodeId === node.id && (edge.toPortId === "widgets" || edge.fromPortId === "__ui")) {
                wiredSet.add(edge.fromNodeId);
              }
            }
          }
          const selectedSet = new Set(NodeWidgets._parseWidgetIds(val));
          const candidates = [];
          for (const flow of ws?.flows || []) {
            for (const cand of flow.nodes || []) {
              if (cand.id === node.id) continue;
              const cd = cat.find((d) => d.typeId === cand.typeId);
              if (!cd?.widgetKind || cd.widgetKind === "markdown" || cd.widgetKind === "overlay-panel") continue;
              candidates.push({ flowName: flow.name, node: cand, desc: cd });
            }
          }

          if (candidates.length === 0) {
            const empty = document.createElement("div");
            empty.className = "insp-desc";
            empty.textContent = t("overlay.noWidgetsInWorkspace");
            picker.appendChild(empty);
          } else {
            for (const c of candidates) {
              const row = document.createElement("label");
              row.className = "insp-check insp-widget-opt";
              const chk = document.createElement("input");
              chk.type = "checkbox";
              const isWired = wiredSet.has(c.node.id);
              chk.checked = selectedSet.has(c.node.id) || isWired;
              if (isWired) chk.disabled = true;
              chk.addEventListener("change", async () => {
                if (chk.checked) selectedSet.add(c.node.id);
                else selectedSet.delete(c.node.id);
                const nextStr = Array.from(selectedSet).join(", ");
                inp.value = nextStr;
                node.parameters[p.key] = nextStr;
                callbacks.onChanged();
                if (callbacks.onApplyParameters) {
                  await callbacks.onApplyParameters(node.id, { [p.key]: nextStr }, false);
                }
              });
              const txt = document.createElement("span");
              txt.className = "insp-widget-opt-name";
              txt.textContent = `${c.node.title || c.desc.displayName} (${c.flowName})${isWired ? " ■" : ""}`;
              txt.title = c.node.id;
              row.append(chk, txt);
              picker.appendChild(row);
            }
          }

          inp.addEventListener("change", async () => {
            node.parameters[p.key] = inp.value;
            const nextIds = new Set(NodeWidgets._parseWidgetIds(inp.value));
            selectedSet.clear();
            nextIds.forEach((id) => selectedSet.add(id));
            picker.querySelectorAll("input[type='checkbox']").forEach((cb, i) => {
              if (candidates[i]) cb.checked = selectedSet.has(candidates[i].node.id) || wiredSet.has(candidates[i].node.id);
            });
            callbacks.onChanged();
            if (callbacks.onApplyParameters) {
              await callbacks.onApplyParameters(node.id, { [p.key]: inp.value }, false);
            }
          });

          field.append(picker, inp);
        } else if ((descriptor.typeId === "controls.vu-meter" || descriptor.typeId === "controls.slider" || descriptor.typeId === "controls.button") && p.key === "tag") {
          const sel = document.createElement("select");
          const customInp = document.createElement("input");
          customInp.type = "text";
          customInp.value = val;
          customInp.placeholder = p.placeholder || "";
          customInp.style.marginTop = "4px";
          let activeOptions = [];

          const populateTags = () => {
            const curTag = String(node.parameters?.tag ?? val ?? "");
            const curField = String(node.parameters?.field ?? "");
            activeOptions = typeof NodeWidgets !== "undefined" && NodeWidgets.getAvailableTagOptions
              ? NodeWidgets.getAvailableTagOptions(node, callbacks.getWidgetState)
              : [];
            sel.replaceChildren();

            const firstOpt = document.createElement("option");
            firstOpt.value = "";
            firstOpt.textContent = t("tag.firstInFrame");
            sel.appendChild(firstOpt);

            let matchedIdx = "";
            activeOptions.forEach((item, idx) => {
              const opt = document.createElement("option");
              opt.value = String(idx);
              opt.textContent = item.display;
              sel.appendChild(opt);
              if (matchedIdx === "" && curTag === item.tag && (!curField || curField === (item.field || ""))) {
                matchedIdx = String(idx);
              }
            });

            const customOpt = document.createElement("option");
            customOpt.value = "__custom__";
            customOpt.textContent = t("tag.custom");
            sel.appendChild(customOpt);

            const isCustom = Boolean(curTag && matchedIdx === "");
            sel.value = isCustom ? "__custom__" : matchedIdx;
            customInp.style.display = isCustom ? "" : "none";
          };

          populateTags();
          sel.addEventListener("pointerdown", populateTags);
          sel.addEventListener("focus", populateTags);

          sel.addEventListener("change", () => {
            if (sel.value === "__custom__") {
              customInp.style.display = "";
              customInp.value = node.parameters.tag || "";
              customInp.focus();
            } else if (sel.value === "") {
              customInp.style.display = "none";
              customInp.value = "";
              node.parameters.tag = "";
              node.parameters.field = "";
              callbacks.onChanged();
            } else {
              const picked = activeOptions[Number(sel.value)];
              if (picked) {
                customInp.style.display = "none";
                customInp.value = picked.tag;
                node.parameters.tag = picked.tag;
                node.parameters.field = picked.field || "";
                callbacks.onChanged();
              }
            }
          });

          customInp.addEventListener("input", () => {
            node.parameters.tag = customInp.value;
            callbacks.onChanged();
          });

          field.append(sel, customInp);
        } else {
          const inp = document.createElement("input");
          inp.type = p.secret ? "password" : (p.kind === "number" ? "number" : "text");
          inp.value = val;
          if (p.placeholder) inp.placeholder = p.placeholder;

          inp.addEventListener("input", () => {
            node.parameters[p.key] = p.kind === "number" ? Number(inp.value) : inp.value;
            callbacks.onChanged();
          });
          field.appendChild(inp);
        }
      }

      if (p.description) {
        const d = document.createElement("div");
        d.className = "insp-desc";
        d.textContent = p.description;
        field.appendChild(d);
      }

      return field;
  };

  // Unified visual Device & Channel Mapper for Interception Hub / Device (placed right above Parameters)
  if (descriptor.widgetKind === "interception-device") {
    const icSec = document.createElement("div");
    icSec.className = "insp-section";

    const head = document.createElement("div");
    head.className = "ic-map-head";
    const headTitle = document.createElement("div");
    headTitle.className = "insp-title";
    headTitle.style.marginBottom = "0";
    headTitle.textContent = t(isHubNode ? "ic.hubChannels" : "ic.connectedDevices");

    const scanBtn = document.createElement("button");
    scanBtn.type = "button";
    scanBtn.className = "mini-btn";
    scanBtn.textContent = `↻ ${t("ic.scan")}`;
    scanBtn.title = t("ic.scanTitle");
    head.append(headTitle, scanBtn);

    const hint = document.createElement("div");
    hint.className = "insp-desc";
    hint.style.marginBottom = "6px";
    hint.textContent = t(isHubNode ? "ic.hubHint" : "ic.deviceHint");

    const devList = document.createElement("div");
    devList.className = "ic-dev-list";

    const matchesFilter = (dev, rawFilter) => {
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

    const makeFilterValue = (dev, allDevices) => {
      const sameHwidCount = allDevices.filter(
        (d) => d.kind === dev.kind && d.hardwareId.toLowerCase() === dev.hardwareId.toLowerCase()
      ).length;
      return sameHwidCount > 1 ? `${dev.hardwareId}#${dev.instanceIndex || 1}` : dev.hardwareId;
    };

    const renderDevices = (snap) => {
      devList.innerHTML = "";
      if (!snap) {
        devList.innerHTML = `<div class="insp-desc">${t("ic.scanning")}</div>`;
        return;
      }
      if (!snap.driverAvailable) {
        devList.innerHTML = `
          <div class="insp-desc" style="color:#f87171">${snap.lastError || "Interception DLL / driver not available"}</div>
          <div class="insp-desc" style="margin-top:4px">
            Install <strong>oblitum/Interception</strong> + reboot, and put 64-bit <code>interception.dll</code> in <code>plugins\\NaSeqMen.Nodes.Interception\\</code> or set <code>NASEQMEN_INTERCEPTION_DLL</code> / <strong>DLL Path</strong>.
          </div>
        `;
        return;
      }
      const devices = snap.devices || [];
      if (devices.length === 0) {
        devList.innerHTML = `<div class="insp-desc">${t("ic.noDevices")}</div>`;
        return;
      }

      if (isHubNode) {
        const groups = [
          {
            kind: "keyboard",
            title: t("ic.keyboards"),
            prefix: "kb",
            labelPrefix: t("ic.keyboardChannel"),
            keys: Array.from({ length: 10 }, (_, i) => `kb${i + 1}Filter`),
          },
          {
            kind: "mouse",
            title: t("ic.mice"),
            prefix: "mouse",
            labelPrefix: t("ic.mouseChannel"),
            keys: Array.from({ length: 10 }, (_, i) => `mouse${i + 1}Filter`),
          },
        ];

        for (const grp of groups) {
          const grpDevs = devices.filter((d) => d.kind === grp.kind);
          const grpLbl = document.createElement("div");
          grpLbl.className = "ic-grp-lbl";
          grpLbl.textContent = `${grp.title} (${grpDevs.length})`;
          devList.appendChild(grpLbl);

          const matchedKeys = new Set();

          for (const dev of grpDevs) {
            const assignedKey = grp.keys.find((k) => matchesFilter(dev, node.parameters?.[k])) || "";
            if (assignedKey) matchedKeys.add(assignedKey);

            const row = document.createElement("div");
            row.className = `ic-dev-row${assignedKey ? " is-assigned" : ""}`;

            const chk = document.createElement("input");
            chk.type = "checkbox";
            chk.className = "ic-dev-chk";
            chk.checked = Boolean(assignedKey);
            chk.title = t(assignedKey ? "ic.unassign" : "ic.assign");
            chk.addEventListener("change", () => {
              if (chk.checked) {
                const freeKey = grp.keys.find((k) => !String(node.parameters?.[k] || "").trim());
                if (!freeKey) {
                  chk.checked = false;
                  return;
                }
                node.parameters[freeKey] = makeFilterValue(dev, devices);
              } else if (assignedKey) {
                node.parameters[assignedKey] = "";
              }
              callbacks.onChanged();
              renderInspector(node, descriptor, callbacks);
            });

            const info = document.createElement("div");
            info.className = "ic-dev-info";
            const nameLine = document.createElement("div");
            nameLine.className = "ic-dev-name";
            const slotBadge = document.createElement("span");
            slotBadge.className = "ic-slot-tag";
            slotBadge.textContent = `${dev.kind === "keyboard" ? "KB" : "M"}#${dev.slot}`;
            const brandSpan = document.createElement("span");
            brandSpan.textContent = dev.displayName || dev.hardwareId;
            brandSpan.title = `${dev.displayName || ""}\n${dev.hardwareId}`;
            nameLine.append(slotBadge, brandSpan);

            const hwidLine = document.createElement("div");
            hwidLine.className = "ic-dev-hwid";
            hwidLine.textContent = dev.hardwareId;
            hwidLine.title = dev.hardwareId;
            info.append(nameLine, hwidLine);

            const sel = document.createElement("select");
            sel.className = "ic-port-sel";
            sel.title = t("ic.choosePort");
            const offOpt = document.createElement("option");
            offOpt.value = "";
            offOpt.textContent = t("ic.off");
            if (!assignedKey) offOpt.selected = true;
            sel.appendChild(offOpt);

            grp.keys.forEach((k, i) => {
              const o = document.createElement("option");
              o.value = k;
              const occupied = Boolean(String(node.parameters?.[k] || "").trim()) && k !== assignedKey;
              o.textContent = `${grp.labelPrefix} ${i + 1}${occupied ? " •" : ""}`;
              if (k === assignedKey) o.selected = true;
              sel.appendChild(o);
            });

            sel.addEventListener("change", () => {
              const targetKey = sel.value;
              const prevTargetVal = targetKey ? String(node.parameters?.[targetKey] || "") : "";
              if (assignedKey) node.parameters[assignedKey] = "";
              if (targetKey) {
                if (prevTargetVal && assignedKey) {
                  // Swap smoothly if moving onto an already-occupied slot
                  node.parameters[assignedKey] = prevTargetVal;
                }
                node.parameters[targetKey] = makeFilterValue(dev, devices);
              }
              callbacks.onChanged();
              renderInspector(node, descriptor, callbacks);
            });

            row.append(chk, info, sel);
            devList.appendChild(row);
          }

          // Show any configured filter that didn't match a currently connected device (e.g. unplugged)
          grp.keys.forEach((k, i) => {
            const rawVal = String(node.parameters?.[k] || "").trim();
            if (!rawVal || matchedKeys.has(k)) return;

            const row = document.createElement("div");
            row.className = "ic-dev-row is-offline";

            const badge = document.createElement("span");
            badge.className = "ic-slot-tag is-warn";
            badge.textContent = `${grp.labelPrefix} ${i + 1}`;

            const info = document.createElement("div");
            info.className = "ic-dev-info";
            const name = document.createElement("div");
            name.className = "ic-dev-name";
            name.textContent = t("ic.offline");
            const hardwareId = document.createElement("div");
            hardwareId.className = "ic-dev-hwid";
            hardwareId.textContent = rawVal;
            info.append(name, hardwareId);

            const clr = document.createElement("button");
            clr.type = "button";
            clr.className = "mini-btn danger";
            clr.textContent = "×";
            clr.title = t("ic.clearFilter");
            clr.addEventListener("click", () => {
              node.parameters[k] = "";
              callbacks.onChanged();
              renderInspector(node, descriptor, callbacks);
            });

            row.append(badge, info, clr);
            devList.appendChild(row);
          });
        }
      } else {
        // Single Interception Device node: show selectable cards with active highlight
        const curKind = String(node.parameters?.deviceKind || "").toLowerCase();
        const curFilter = String(node.parameters?.hardwareIdFilter || "").trim();
        const curInst = Number(node.parameters?.instanceIndex || 1);

        for (const dev of devices) {
          const isSelected = curKind === dev.kind && curFilter &&
            dev.hardwareId.toLowerCase().includes(curFilter.toLowerCase()) &&
            (dev.instanceIndex || 1) === curInst;

          const row = document.createElement("button");
          row.type = "button";
          row.className = `ic-dev-row ic-dev-btn${isSelected ? " is-assigned" : ""}`;

          const badge = document.createElement("span");
          badge.className = "ic-slot-tag";
          badge.textContent = `${dev.kind === "keyboard" ? "KB" : "M"}#${dev.slot}`;

          const info = document.createElement("div");
          info.className = "ic-dev-info";
          const nameLine = document.createElement("div");
          nameLine.className = "ic-dev-name";
          nameLine.textContent = dev.displayName || dev.hardwareId;
          const hwidLine = document.createElement("div");
          hwidLine.className = "ic-dev-hwid";
          hwidLine.textContent = dev.hardwareId;
          info.append(nameLine, hwidLine);

          const mark = document.createElement("span");
          mark.className = "ic-sel-mark";
          mark.textContent = t(isSelected ? "ic.selected" : "ic.select");

          row.append(badge, info, mark);
          row.addEventListener("click", () => {
            node.parameters.deviceKind = dev.kind;
            node.parameters.hardwareIdFilter = dev.hardwareId;
            node.parameters.instanceIndex = dev.instanceIndex || 1;
            callbacks.onChanged();
            renderInspector(node, descriptor, callbacks);
          });
          devList.appendChild(row);
        }
      }
    };

    const cachedState = callbacks.getWidgetState ? callbacks.getWidgetState(node.id) : null;
    if (cachedState && Array.isArray(cachedState.devices) && cachedState.devices.length > 0) {
      renderDevices(cachedState);
    } else {
      renderDevices(null);
      Api.getInterceptionDevices(node.parameters?.dllPath || "").then((snap) => {
        if (devList.isConnected) renderDevices(snap);
      }).catch(() => {});
    }

    scanBtn.addEventListener("click", async () => {
      devList.innerHTML = `<div class="insp-desc">Scanning…</div>`;
      const snap = await Api.getInterceptionDevices(node.parameters?.dllPath || "");
      renderDevices(snap);
    });

    icSec.append(head, hint, devList);
    container.appendChild(icSec);
  }

  if (descriptor.parameters?.length > 0) {
    const pSec = document.createElement("div");
    pSec.className = "insp-section";
    pSec.innerHTML = `<div class="insp-title">${t("inspector.parameters")}</div>`;

    const hiddenHubParams = [];
    for (const p of descriptor.parameters) {
      if (hubFilterKeys && hubFilterKeys.has(p.key)) {
        hiddenHubParams.push(p);
        continue;
      }
      pSec.appendChild(renderParamField(p));
    }

    if (hiddenHubParams.length > 0) {
      const adv = document.createElement("details");
      adv.className = "key-builder-details";
      adv.style.marginTop = "8px";
      const sum = document.createElement("summary");
      sum.textContent = "Advanced: Raw HWID Filter Strings (KB 1–10 / Mouse 1–10)";
      adv.appendChild(sum);
      const wrap = document.createElement("div");
      wrap.style.marginTop = "6px";
      for (const p of hiddenHubParams) {
        wrap.appendChild(renderParamField(p));
      }
      adv.appendChild(wrap);
      pSec.appendChild(adv);
    }

    container.appendChild(pSec);
  }

  if (!descriptor.inputs?.length && !descriptor.outputs?.length) return;

  // Ports section
  const portsSec = document.createElement("div");
  portsSec.className = "insp-section";
  portsSec.innerHTML = `<div class="insp-title">${t("inspector.ports")}</div>`;
  const list = document.createElement("div");
  list.className = "insp-port-list";

  const makePortRowEl = (port) => {
    const details = document.createElement("details");
    details.className = "insp-live-port";
    const row = document.createElement("summary");
    row.className = "insp-port-row";
    const dot = document.createElement("span");
    dot.className = "insp-port-dot";
    dot.style.background = getPortColor(port.dataType);
    const label = document.createElement("span");
    label.className = "insp-port-name";
    label.textContent = `${t(port.direction === "input" ? "port.input" : "port.output")} · ${port.label}`;
    const value = document.createElement("span");
    value.className = "insp-port-value";
    const full = document.createElement("pre");
    row.append(dot, label, value);
    details.append(row, full);
    callbacks.onPort(row, node.id, port, port.direction);
    details.addEventListener("toggle", () => callbacks.refreshPort(row));
    full.addEventListener("pointerleave", () => callbacks.refreshPort(row));
    return details;
  };

  const unusedHubPorts = [];
  for (const port of [...(descriptor.inputs || []), ...(descriptor.outputs || [])]) {
    if (isHubNode && port.direction === "output" && port.id !== "all") {
      const fVal = String(node.parameters?.[`${port.id}Filter`] || "").trim();
      if (!fVal && !node._showAllHubPorts) {
        unusedHubPorts.push(port);
        continue;
      }
    }
    list.appendChild(makePortRowEl(port));
  }

  portsSec.appendChild(list);

  if (unusedHubPorts.length > 0) {
    const unusedDetails = document.createElement("details");
    unusedDetails.className = "key-builder-details";
    unusedDetails.style.marginTop = "6px";
    const sum = document.createElement("summary");
    sum.textContent = `Unassigned Hub Channels (${unusedHubPorts.length})`;
    unusedDetails.appendChild(sum);
    const hiddenList = document.createElement("div");
    hiddenList.className = "insp-port-list";
    hiddenList.style.marginTop = "4px";
    for (const port of unusedHubPorts) {
      hiddenList.appendChild(makePortRowEl(port));
    }
    unusedDetails.appendChild(hiddenList);
    portsSec.appendChild(unusedDetails);
  }

  container.appendChild(portsSec);

  // Live OBS scenes & audio inputs picker
  if (descriptor.widgetKind === "obs-status") {
    const obsState = callbacks.getWidgetState ? callbacks.getWidgetState(node.id) : null;
    if (obsState && ((obsState.inputs?.length > 0) || (obsState.scenes?.length > 0))) {
      const obsSec = document.createElement("div");
      obsSec.className = "insp-section";
      obsSec.innerHTML = `<div class="insp-title">OBS Discovered</div>`;

      if (obsState.inputs?.length > 0) {
        const lbl = document.createElement("div");
        lbl.className = "insp-desc";
        lbl.textContent = "Audio Inputs (click to set):";
        const chips = document.createElement("div");
        chips.className = "insp-chip-list";
        for (const name of obsState.inputs) {
          const c = document.createElement("button");
          c.type = "button";
          c.className = "insp-chip";
          c.textContent = name;
          c.addEventListener("click", () => {
            node.parameters.audioSource = name;
            callbacks.onChanged();
            renderInspector(node, descriptor, callbacks);
          });
          chips.appendChild(c);
        }
        obsSec.append(lbl, chips);
      }

      if (obsState.scenes?.length > 0) {
        const lbl = document.createElement("div");
        lbl.className = "insp-desc";
        lbl.style.marginTop = "6px";
        lbl.textContent = "Scenes (click to set default):";
        const chips = document.createElement("div");
        chips.className = "insp-chip-list";
        for (const name of obsState.scenes) {
          const c = document.createElement("button");
          c.type = "button";
          c.className = "insp-chip";
          c.textContent = name;
          c.addEventListener("click", () => {
            node.parameters.sceneName = name;
            callbacks.onChanged();
            renderInspector(node, descriptor, callbacks);
          });
          chips.appendChild(c);
        }
        obsSec.append(lbl, chips);
      }

      container.appendChild(obsSec);
    }
  }
}

function renderInfoPanel(workspace, catalog, pluginsInfo = null) {
  const el = document.getElementById("info-body");
  const flowCount = workspace?.flows?.length || 0;
  const nodeCount = (workspace?.flows || []).reduce((s, f) => s + f.nodes.length, 0);
  const edgeCount = (workspace?.flows || []).reduce((s, f) => s + f.edges.length, 0);

  const plugins = pluginsInfo?.plugins || [];
  const pluginsHtml = plugins.length > 0
    ? `
      <div class="insp-section">
        <div class="insp-title">Modules &amp; Plugins (${plugins.length})</div>
        ${pluginsInfo?.pluginsDirectory ? `<div class="insp-desc" style="margin-bottom:6px;word-break:break-all;">Dir: ${pluginsInfo.pluginsDirectory}</div>` : ""}
        <div class="insp-port-list">
          ${plugins.map((p) => {
            const dotColor = p.error ? "#ef4444" : (p.source === "plugin" ? "#34d399" : "#60a5fa");
            const badge = p.error ? "ERR" : (p.source === "plugin" ? "PLUGIN" : "CORE");
            return `
              <div class="insp-port-row" title="${p.error || p.assemblyPath || p.pluginId}">
                <span class="insp-port-dot" style="background:${dotColor}"></span>
                <span>${p.displayName}</span>
                <span style="margin-left:auto;color:var(--text-dim);font-family:var(--font-mono);font-size:10px">${badge} · ${(p.nodeTypeIds || []).length}</span>
              </div>
            `;
          }).join("")}
        </div>
      </div>
    `
    : "";

  el.innerHTML = `
    <div class="insp-section">
      <div class="insp-title">${t("info.paradigm")}</div>
      <div class="insp-desc">${t("info.paradigmText")}</div>
    </div>
    <div class="insp-section">
      <div class="insp-title">${t("info.summary")}</div>
      <div class="insp-desc">Flows: ${flowCount} · Nodes: ${nodeCount} · Wires: ${edgeCount}</div>
    </div>
    ${pluginsHtml}
    <div class="insp-section">
      <div class="insp-title">${t("info.catalog")} (${catalog.length})</div>
      <div class="insp-port-list">
        ${catalog.map((d) => `
          <div class="insp-port-row info-doc-link" data-doc-type="${d.typeId}" title="${t("help.openDocs")}">
            <span class="insp-port-dot" style="background:${d.color}"></span>
            <span class="info-doc-name">${d.displayName}</span>
            <span class="info-doc-id">${d.typeId}</span>
            <button type="button" class="info-help-btn" data-doc-type="${d.typeId}" title="${t("help.openDocs")}">?</button>
          </div>
        `).join("")}
      </div>
    </div>
  `;

  el.querySelectorAll(".info-doc-link").forEach((row) => {
    row.addEventListener("click", () => {
      if (typeof HelpPanel !== "undefined") {
        HelpPanel.showNode(row.dataset.docType, true);
      }
    });
  });
}
