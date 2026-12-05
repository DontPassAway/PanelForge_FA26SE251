// Sinh bản đồ kiến trúc 3D (docs/architecture/architecture-3d.html) và ảnh iso cho README từ thư mục groma/.
// Chạy lại sau mỗi lần `groma scan`:  node scripts/groma-3d.mjs
import { readFileSync, writeFileSync, readdirSync, mkdirSync, mkdtempSync, copyFileSync, rmSync } from 'node:fs';
import { join, relative, dirname } from 'node:path';
import { tmpdir } from 'node:os';
import { execSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const gromaDir = join(root, 'groma');
const outFile = join(root, 'docs', 'architecture', 'architecture-3d.html');

const walk = (dir) => readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
  e.isDirectory() ? (e.name.startsWith('.') ? [] : walk(join(dir, e.name)))
    : e.name.endsWith('.md') ? [join(dir, e.name)] : []);

const unquote = (s) => {
  s = s.trim();
  if (s.startsWith("'") && s.endsWith("'")) return s.slice(1, -1).replace(/''/g, "'");
  if (s.startsWith('"') && s.endsWith('"')) return JSON.parse(s);
  return s;
};

// Frontmatter tối giản: chỉ cần type/title/description và groma.id/parent/technology.
function frontmatter(text) {
  const m = text.match(/^---\r?\n([\s\S]*?)\r?\n---/);
  const fm = { groma: {} };
  if (!m) return fm;
  let last = null;
  for (const line of m[1].split(/\r?\n/)) {
    const top = line.match(/^(\w+):\s*(.*)$/);
    const sub = line.match(/^  (id|parent|technology):\s*(.*)$/);
    if (top) { last = top[1]; if (top[1] !== 'groma') fm[top[1]] = top[2]; }
    else if (sub && last === 'groma') fm.groma[sub[1]] = unquote(sub[2]);
    else if (/^\s+\S/.test(line) && (last === 'title' || last === 'description')) fm[last] += ' ' + line.trim();
  }
  for (const k of ['title', 'description']) if (fm[k]) fm[k] = unquote(fm[k]);
  return fm;
}

const nodes = [];
const links = [];
const rows = [];
const fileOwner = {}; // src/... -> id component (từ danh sách code: của component)
const groupOf = {};
const groupTitles = {};

// Ô bảng trỏ tới phần tử groma ("id") hoặc tới file nguồn (../src/...) -> quy về id component.
const endpoint = (cell = '') => {
  const m = cell.match(/\]\(([^)"\s]+)(?:\s+"([^"]+)")?\)/);
  if (!m) return null;
  if (m[2]) return m[2];
  const i = m[1].indexOf('src/');
  return i >= 0 ? fileOwner[m[1].slice(i)] ?? null : null;
};

for (const file of walk(gromaDir)) {
  const text = readFileSync(file, 'utf8');
  const fm = frontmatter(text);
  const rel = relative(gromaDir, file).replace(/\\/g, '/');
  const id = fm.groma.id;

  if (fm.type === 'Groma Group') {
    groupTitles[id] = fm.title;
    for (const m of (text.split('## Members')[1] ?? '').matchAll(/"([^"]+)"\)/g)) groupOf[m[1]] = id;
    continue;
  }

  if (fm.type?.startsWith('C4 ')) {
    const kind = fm.type === 'C4 System' && rel.startsWith('externals/') ? 'External' : fm.type.slice(3);
    nodes.push({ id, name: fm.title, kind, description: fm.description ?? '',
      technology: fm.groma.technology ?? '', file: 'groma/' + rel });
    if (fm.groma.parent) links.push({ source: id, target: fm.groma.parent, kind: 'parent' });
    const head = text.split(/\r?\n---/)[0];
    for (const m of head.matchAll(/^\s+file: (src\/\S+)$/gm)) fileOwner[m[1]] ??= id;
  }

  // Bảng Relationships (và các bước trong Flows): | Nguồn | Đích | Mô tả | (Công nghệ) |
  for (const row of text.split(/\r?\n/).filter((l) => l.startsWith('| ['))) rows.push(row.split('|').slice(1, -1).map((c) => c.trim()));
}

const seen = new Set();
const unresolved = [];
for (const cells of rows) {
  const src = endpoint(cells[0]);
  const dst = endpoint(cells[1]);
  if (!src || !dst) { unresolved.push(cells.slice(0, 2).join(' -> ')); continue; }
  const key = src + '->' + dst;
  if (src === dst || seen.has(key)) continue;
  seen.add(key);
  links.push({ source: src, target: dst, kind: 'uses', label: cells[2] ?? '', technology: cells[3] ?? '' });
}
if (unresolved.length) console.warn('Không quy được về component:', unresolved);

for (const n of nodes) n.group = groupTitles[groupOf[n.id]] ?? null;
const ids = new Set(nodes.map((n) => n.id));
const dangling = links.filter((l) => !ids.has(l.source) || !ids.has(l.target));
if (dangling.length) console.warn('Bỏ quan hệ trỏ tới id không có:', dangling.map((l) => l.source + '->' + l.target));
const data = { nodes, links: links.filter((l) => ids.has(l.source) && ids.has(l.target)) };

const html = template()
  .replace('__DATA__', () => JSON.stringify(data).replace(/</g, '\\u003c'))
  .replace('__GENERATED__', new Date().toISOString().slice(0, 10));
mkdirSync(dirname(outFile), { recursive: true });
writeFileSync(outFile, html);
console.log('Đã ghi ' + relative(root, outFile) + ': ' + nodes.length + ' node, ' + data.links.length + ' cạnh.');

// Ảnh góc nhìn iso cho README (GitHub không chạy JS): lấy ảnh cover mà `groma export` sinh ra.
const tmp = mkdtempSync(join(tmpdir(), 'groma-export-'));
try {
  execSync('groma export "' + tmp + '"', { cwd: root, stdio: 'ignore' });
  for (const theme of ['dark', 'light']) {
    copyFileSync(join(tmp, 'cover-' + theme + '.png'), join(dirname(outFile), 'groma-map-' + theme + '.png'));
  }
  console.log('Đã cập nhật ảnh docs/architecture/groma-map-{dark,light}.png');
} catch (e) {
  console.warn('Không chạy được `groma export` (cài: npm i -g groma.md), giữ ảnh cũ:', e.message);
} finally {
  rmSync(tmp, { recursive: true, force: true });
}

// Trang tĩnh, mở thẳng bằng trình duyệt (cần mạng để tải thư viện từ esm.sh).
// Không dùng backtick hay ${} trong phần JS phía trình duyệt bên dưới.
function template() {
  return String.raw`<!doctype html>
<html lang="vi">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>PanelForge Backend – Kiến trúc 3D</title>
<style>
  html, body { margin: 0; height: 100%; background: #0d1117; color: #e6edf3; font: 14px/1.45 system-ui, "Segoe UI", sans-serif; overflow: hidden; }
  #graph { position: fixed; inset: 0; }
  .card { position: fixed; background: rgba(22,27,34,.92); border: 1px solid #30363d; border-radius: 10px; padding: 12px 14px; }
  #legend { top: 12px; left: 12px; max-width: 280px; }
  #legend h1 { font-size: 16px; margin: 0 0 4px; }
  #legend .muted, #info .muted { color: #8b949e; font-size: 12px; }
  #legend ul { list-style: none; padding: 0; margin: 8px 0; }
  #legend li { display: flex; align-items: center; gap: 8px; margin: 2px 0; }
  .dot { width: 10px; height: 10px; border-radius: 50%; flex: none; }
  #info { top: 12px; right: 12px; width: 340px; max-height: calc(100% - 50px); overflow: auto; display: none; }
  #info h2 { font-size: 16px; margin: 0 0 2px; }
  #info h3 { font-size: 12px; text-transform: uppercase; color: #8b949e; margin: 12px 0 4px; }
  #info ul { padding-left: 16px; margin: 0; }
  #info button.link { background: none; border: 0; color: #58a6ff; padding: 0; cursor: pointer; font: inherit; text-align: left; }
  #info .close { position: absolute; top: 6px; right: 8px; background: none; border: 0; color: #8b949e; font-size: 18px; cursor: pointer; }
  label { cursor: pointer; user-select: none; }
  code { font-size: 12px; color: #8b949e; word-break: break-all; }
</style>
</head>
<body>
<div id="graph"></div>
<div id="legend" class="card">
  <h1>PanelForge Backend – Kiến trúc 3D</h1>
  <div class="muted">Sinh từ <code>groma/</code> ngày __GENERATED__. Kéo để xoay, cuộn để zoom, bấm vào node để xem chi tiết.</div>
  <ul id="legend-list"></ul>
  <label><input type="checkbox" id="toggle-parent" checked> Hiện quan hệ cha – con</label>
</div>
<div id="info" class="card" role="dialog" aria-label="Chi tiết thành phần">
  <button class="close" id="info-close" aria-label="Đóng">×</button>
  <div id="info-body"></div>
</div>
<script type="importmap">
{ "imports": {
  "three": "https://esm.sh/three@0.187.0",
  "three/": "https://esm.sh/three@0.187.0/",
  "3d-force-graph": "https://esm.sh/3d-force-graph@1.80.3?external=three",
  "three-spritetext": "https://esm.sh/three-spritetext@1?external=three"
} }
</script>
<script type="module">
import ForceGraph3D from '3d-force-graph';
import SpriteText from 'three-spritetext';

const data = __DATA__;
const KIND = {
  System:    { label: 'Hệ thống PanelForge', color: '#e76f51', size: 40 },
  Container: { label: 'Container (API, AI)', color: '#2a9d8f', size: 20 },
  Actor:     { label: 'Người dùng (vai trò)', color: '#f2c14e', size: 8 },
  External:  { label: 'Hệ thống ngoài', color: '#9aa5b1', size: 8 },
  Component: { label: 'Component (chưa có nhóm)', color: '#8ecae6', size: 4 }
};
const PALETTE = ['#a78bfa', '#f472b6', '#34d399', '#fb923c', '#60a5fa', '#a3e635', '#f87171'];
const groups = [...new Set(data.nodes.map(n => n.group).filter(Boolean))].sort();
const groupColor = Object.fromEntries(groups.map((g, i) => [g, PALETTE[i % PALETTE.length]]));
const colorOf = n => (n.kind === 'Component' && n.group) ? groupColor[n.group] : KIND[n.kind].color;

const legend = document.getElementById('legend-list');
function addLegend(color, text) {
  const li = document.createElement('li');
  const dot = document.createElement('span');
  dot.className = 'dot'; dot.style.background = color;
  li.append(dot, document.createTextNode(text));
  legend.append(li);
}
for (const k of ['System', 'Container', 'Actor', 'External']) addLegend(KIND[k].color, KIND[k].label);
for (const g of groups) addLegend(groupColor[g], 'Component · ' + g);
if (data.nodes.some(n => n.kind === 'Component' && !n.group)) addLegend(KIND.Component.color, KIND.Component.label);

// Người dùng ở tầng trên, hệ thống ngoài ở tầng dưới, phần còn lại tự bố trí.
for (const n of data.nodes) {
  if (n.kind === 'Actor') n.fy = 160;
  if (n.kind === 'External' && n.id !== 'panelforge-web-frontend') n.fy = -160;
}

let showParent = true;
const byId = Object.fromEntries(data.nodes.map(n => [n.id, n]));
const graph = ForceGraph3D()(document.getElementById('graph'))
  .backgroundColor('#0d1117')
  .graphData(data)
  .nodeVal(n => KIND[n.kind].size)
  .nodeColor(colorOf)
  .nodeOpacity(0.95)
  .nodeLabel(n => n.description || n.name)
  .nodeThreeObjectExtend(true)
  .nodeThreeObject(n => {
    const s = new SpriteText(n.name);
    s.color = '#e6edf3';
    s.textHeight = n.kind === 'Component' ? 3 : 4.5;
    s.backgroundColor = 'rgba(13,17,23,.6)';
    s.padding = 1;
    s.position.y = Math.cbrt(KIND[n.kind].size) * 4 + 4;
    return s;
  })
  .linkVisibility(l => l.kind === 'uses' || showParent)
  .linkColor(l => l.kind === 'uses' ? 'rgba(230,237,243,.75)' : 'rgba(139,148,158,.25)')
  .linkWidth(l => l.kind === 'uses' ? 0.8 : 0)
  .linkDirectionalArrowLength(l => l.kind === 'uses' ? 4 : 0)
  .linkDirectionalArrowRelPos(1)
  .linkDirectionalParticles(l => l.kind === 'uses' ? 2 : 0)
  .linkDirectionalParticleWidth(1.2)
  .linkLabel(l => l.kind === 'uses' ? (l.label + (l.technology ? ' (' + l.technology + ')' : '')) : 'thuộc')
  .onNodeClick(focus);

graph.d3Force('link').distance(l => l.kind === 'parent' ? 35 : 70);

document.getElementById('toggle-parent').addEventListener('change', e => {
  showParent = e.target.checked;
  graph.linkVisibility(graph.linkVisibility());
});

const info = document.getElementById('info');
const body = document.getElementById('info-body');
document.getElementById('info-close').onclick = () => { info.style.display = 'none'; };

function el(tag, text, cls) {
  const e = document.createElement(tag);
  if (text) e.textContent = text;
  if (cls) e.className = cls;
  return e;
}
function nodeButton(n) {
  const b = el('button', n.name, 'link');
  b.onclick = () => focus(n);
  return b;
}
function relList(title, items) {
  if (!items.length) return;
  body.append(el('h3', title));
  const ul = el('ul');
  for (const [n, text] of items) {
    const li = el('li');
    li.append(nodeButton(n));
    if (text) li.append(document.createTextNode(' – ' + text));
    ul.append(li);
  }
  body.append(ul);
}
const idOf = x => typeof x === 'object' ? x.id : x;

function focus(n) {
  const r = 120 + Math.cbrt(KIND[n.kind].size) * 20;
  const d = Math.hypot(n.x, n.y, n.z) || 1;
  graph.cameraPosition({ x: n.x * (1 + r / d), y: n.y * (1 + r / d), z: n.z * (1 + r / d) }, n, 1200);

  body.replaceChildren();
  body.append(el('h2', n.name));
  body.append(el('div', KIND[n.kind].label.split(' (')[0] + (n.group ? ' · ' + n.group : ''), 'muted'));
  if (n.description) body.append(el('p', n.description));
  if (n.technology) body.append(el('div', 'Công nghệ: ' + n.technology, 'muted'));

  const links = graph.graphData().links;
  const parent = links.find(l => l.kind === 'parent' && idOf(l.source) === n.id);
  if (parent) relList('Thuộc', [[byId[idOf(parent.target)], '']]);
  relList('Thành phần con', links.filter(l => l.kind === 'parent' && idOf(l.target) === n.id).map(l => [byId[idOf(l.source)], '']));
  relList('Gọi tới', links.filter(l => l.kind === 'uses' && idOf(l.source) === n.id).map(l => [byId[idOf(l.target)], l.label]));
  relList('Được gọi bởi', links.filter(l => l.kind === 'uses' && idOf(l.target) === n.id).map(l => [byId[idOf(l.source)], l.label]));

  body.append(el('h3', 'File groma'));
  body.append(el('code', n.file));
  info.style.display = 'block';
}
</script>
</body>
</html>
`;
}
