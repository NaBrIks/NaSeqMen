// SPDX-License-Identifier: MIT
const widths = { full: 48, medium: 39, compact: 31 };
const heights = { full: 37, medium: 28, compact: 22 };
const accents = ["#528ede", "#9877df", "#46b899", "#d09048"];
const colorModes = {
  type: ["#fcd34d", "#9ca3af", "#fcd34d"],
  level: ["#93c5fd", "#93c5fd", "#c4b5fd"],
  random: ["#f9a8d4", "#67e8f9", "#fdba74"],
};
const subdued = "#687487";

function add(parent, name, attributes) {
  const element = document.createElementNS("http://www.w3.org/2000/svg", name);
  for (const [key, value] of Object.entries(attributes)) {
    element.setAttribute(key, value);
  }
  parent.appendChild(element);
  return element;
}

function drawNode(svg, node, accent, detail, highlight) {
  const { x, y, w, h } = node;
  const card = add(svg, "g", { transform: `translate(${x} ${y})` });
  add(card, "rect", { class: "preview-card", width: w, height: h, rx: 4,
    stroke: highlight ? "#fde68a" : "#4b5567", "stroke-width": highlight ? 1.5 : 1 });
  add(card, "path", { fill: accent, d: `M0 4 Q0 0 4 0 H${w - 4} Q${w} 0 ${w} 4 V8 H0Z` });
  add(card, "path", { class: "preview-title", d: `M5 4 H${Math.round(w * 0.6)}` });

  for (let index = 0; index < detail; index++) {
    const row = 13 + index * 6;
    const end = w - (index % 2 ? 17 : 8);
    add(card, "path", { class: "preview-detail", d: `M7 ${row} H${end}` });
  }
}

function drawGraph(svg, centers, size, edges, options = {}) {
  svg.setAttribute("viewBox", `0 0 168 ${options.height ?? 80}`);
  const nodes = centers.map(([cx, cy]) => ({
    x: cx - size[0] / 2, y: cy - size[1] / 2, w: size[0], h: size[1], cy,
  }));
  const wires = edges.map(([from, to, color, offset = 0], index) => {
    const a = nodes[from];
    const b = nodes[to];
    const start = [a.x + a.w, a.cy + 2];
    const end = [b.x, b.cy + 2 + offset];
    const bend = (start[0] + end[0]) / 2;
    const curve = `M${start[0]} ${start[1]} C${bend} ${start[1]},${bend} ${end[1]},${end[0]} ${end[1]}`;
    add(svg, "path", { class: options.flash && index !== 1 ? "preview-wire preview-flash-path" : "preview-wire",
      d: curve, stroke: color, "stroke-width": options.thick ? 3.2 : 1.8 });
    return { start, end, color };
  });
  nodes.forEach((node, index) => {
    drawNode(svg, node, accents[index], options.detail, options.flash && index !== 1);
  });
  for (const { start, end, color } of wires) {
    for (const [cx, cy] of [start, end]) {
      add(svg, "circle", { cx, cy, r: options.thick ? 2.5 : 1.8, fill: color });
    }
  }
}

const branched = [[26, 20], [26, 61], [83, 36], [142, 51]];
for (const svg of document.querySelectorAll("[data-wire-preview]")) {
  const [first, second, third] = colorModes[svg.dataset.wirePreview];
  drawGraph(svg, branched, [37, 25], [[0, 2, first, -5], [1, 2, second, 5], [2, 3, third]],
    { detail: 2, thick: true });
}

const chain = [[28, 32], [84, 47], [140, 34]];
const detail = { full: 4, medium: 2, compact: 1 };
for (const svg of document.querySelectorAll("[data-density-preview]")) {
  const mode = svg.dataset.densityPreview;
  drawGraph(svg, chain, [widths[mode], heights[mode]], [[0, 1, subdued], [1, 2, subdued]], { detail: detail[mode] });
}

drawGraph(document.querySelector("[data-flash-preview]"), [[26, 18], [26, 53], [83, 29], [142, 42]], [36, 22],
  [[0, 2, "#fde68a", -4], [1, 2, subdued, 4], [2, 3, "#fde68a"]], { detail: 1, thick: true, flash: true, height: 68 });
