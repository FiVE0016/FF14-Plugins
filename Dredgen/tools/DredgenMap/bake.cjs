'use strict';
const fs = require('node:fs');
const zlib = require('node:zlib');
const path = require('node:path');
// Bounds in metres. Keep the first three values aligned with PvpMapSheet.
const fields = {
  // center X, Z, width, min Y, max Y
  s5p1: [0, 0, 204, -2, 5.3],
  s5p2: [0, -4, 165, -2, 2],
  s5p3: [0, 0, 220, -2, 10],
  s5p4: [0, 0, 188, -2, 3],
  s5p5: [0, 0, 252, -3, 6],
  s5p6: [100, 100, 212, -4, 3],
  s5p7: [100, 100, 191, -2, 14],
  s1p1: [55, -23, 257, -3, 30],
  e3p1: [-20, 20, 555, -30, 35],
  s2p1: [-10, 10, 790, -4, 48],
  r2p1: [0, 16, 724, -7, 41],
  l1p3: [0, 0, 762, -25, 38],
  y6p1: [0, 0, 726, -30, 57],
};
const lerp = (a, b, t) => ({ x: a.x + t * (b.x - a.x), z: a.z + t * (b.z - a.z), y: a.y + t * (b.y - a.y) });
const distance = (a, b) => Math.hypot(a.x - b.x, a.z - b.z);
const gridKey = (x, z) => x * 0x10000 + z;
const cell = (x) => Math.floor(x / 6);

function clip(points, axis, bound, sign) {
  if (points.every((v) => sign * (v[axis] - bound) >= 0)) return points;
  const output = [];
  let a = points.at(-1);
  for (const b of points) {
    const insideA = sign * (a[axis] - bound) >= 0,
      insideB = sign * (b[axis] - bound) >= 0;
    if (insideA !== insideB) {
      const cut = lerp(a, b, (bound - a[axis]) / (b[axis] - a[axis]));
      cut[axis] = bound;
      output.push(cut);
    }
    if (insideB) output.push(b);
    a = b;
  }
  return output;
}

function readTriangles(bytes, [cx, cz, span, lo, hi], name) {
  if (!bytes.length || bytes.length % 36) throw Error('Expected 9 float32 values per triangle.');
  const r = span / 2;
  const bounds = [
    ['x', cx - r, 1],
    ['x', cx + r, -1],
    ['z', cz - r, 1],
    ['z', cz + r, -1],
    ['y', lo, 1],
    ['y', hi, -1],
  ];
  const triangles = [];
  const at = (i) => ({ x: bytes.readFloatLE(i), y: bytes.readFloatLE(i + 4), z: bytes.readFloatLE(i + 8) });
  for (let start = 0; start < bytes.length; start += 36) {
    let poly = [at(start), at(start + 12), at(start + 24)];
    if (!poly.every((p) => Number.isFinite(p.x + p.y + p.z)))
      throw Error('Non-finite coordinate at byte ' + start);
    // The eastern sail overlaps the narrow bow walkway in the training harbour.
    if (name === 's1p1' && poly.every((p) => p.z < -40)) poly = clip(poly, 'x', 8, -1);
    for (const [axis, bound, dir] of bounds) {
      poly = clip(poly, axis, bound, dir);
      if (poly.length < 3) break;
    }
    for (let k = 2; k < poly.length; k++) {
      const a = poly[0],
        b = poly[k - 1],
        c = poly[k];
      const u = b.x - a.x,
        v = b.z - a.z,
        w = c.x - a.x,
        h = c.z - a.z,
        d = u * h - v * w;
      if (Math.abs(d) < 1e-6) continue;
      const x0 = Math.min(a.x, b.x, c.x),
        z0 = Math.min(a.z, b.z, c.z);
      const x1 = Math.max(a.x, b.x, c.x),
        z1 = Math.max(a.z, b.z, c.z);
      const t = { id: triangles.length, a, b, c, u, v, w, h, d, x0, z0, x1, z1, visible: true };
      triangles.push(t);
    }
  }
  return triangles;
}

// Surface lookup is continuous. The grid stores candidate triangle IDs, never elevation samples.
function index(triangles) {
  const grid = new Map();
  for (const t of triangles) {
    for (let x = cell(t.x0); x <= cell(t.x1); x++)
      for (let z = cell(t.z0); z <= cell(t.z1); z++) {
        const k = gridKey(x, z);
        if (!grid.has(k)) grid.set(k, []);
        grid.get(k).push(t);
      }
  }
  return function lookup(x, z, visit) {
    const candidates = grid.get(gridKey(cell(x), cell(z)));
    if (!candidates) return;
    for (const t of candidates) {
      if (!t.visible || x < t.x0 || x > t.x1 || z < t.z0 || z > t.z1) continue;
      const dx = x - t.a.x,
        dz = z - t.a.z;
      const f = (dx * t.h - dz * t.w) / t.d,
        g = (dz * t.u - dx * t.v) / t.d;
      if (f < -1e-7 || g < -1e-7 || f + g > 1.0000001) continue;
      visit(t, t.a.y + (t.b.y - t.a.y) * f + (t.c.y - t.a.y) * g);
    }
  };
}

function topology(triangles, lookup) {
  const group = triangles.map((t) => t.id);
  function find(i) {
    while (i !== group[i]) {
      group[i] = group[group[i]];
      i = group[i];
    }
    return i;
  }
  function join(a, b) {
    a = find(a);
    b = find(b);
    if (a !== b) group[Math.max(a, b)] = Math.min(a, b);
  }
  const points = new Map(),
    edges = new Map();
  function point(p) {
    const key = [p.x, p.z, p.y].map((v) => Math.round(v * 1000)).join(',');
    if (!points.has(key)) points.set(key, points.size);
    return points.get(key);
  }
  for (const t of triangles) {
    const p = [t.a, t.b, t.c];
    for (let i = 0; i < 3; i++) {
      const a = p[i],
        b = p[(i + 1) % 3],
        j = point(a),
        k = point(b);
      if (j === k) continue;
      const id = Math.min(j, k) * 0x1000000 + Math.max(j, k);
      const match = edges.get(id);
      if (match) {
        join(match.t.id, t.id);
        edges.delete(id);
      } else {
        const length = distance(a, b);
        if (length <= 1e-5) continue;
        const factor = Math.sign(t.d) / length;
        edges.set(id, { t, a, b, length, nx: (b.z - a.z) * factor, nz: (a.x - b.x) * factor });
      }
    }
  }
  // Join along tile seams and T-junctions, without joining vertically separated floors.
  for (const e of edges.values()) {
    const count = Math.ceil(e.length / 0.45);
    for (let k = 0; k < count; k++) {
      const p = lerp(e.a, e.b, (k + 0.5) / count);
      lookup(p.x + 0.003 * e.nx, p.z + 0.003 * e.nz, (other, y) => {
        if (Math.abs(y - p.y) < 0.57) join(other.id, e.t.id);
      });
    }
  }
  const groups = new Map();
  for (const t of triangles) {
    const id = find(t.id);
    if (!groups.has(id))
      groups.set(id, {
        id,
        area: 0,
        x0: Infinity,
        x1: -Infinity,
        z0: Infinity,
        z1: -Infinity,
        y0: Infinity,
        y1: -Infinity,
        datum12: 0,
      });
    const g = (t.group = groups.get(id));
    g.area += Math.abs(t.d) / 2;
    g.x0 = Math.min(g.x0, t.x0);
    g.x1 = Math.max(g.x1, t.x1);
    g.z0 = Math.min(g.z0, t.z0);
    g.z1 = Math.max(g.z1, t.z1);
    g.y0 = Math.min(g.y0, t.a.y, t.b.y, t.c.y);
    g.y1 = Math.max(g.y1, t.a.y, t.b.y, t.c.y);
    // Fields of Glory includes an extensive flat background plane at +12 m.
    if (t.a.y === 12 && t.b.y === 12 && t.c.y === 12) g.datum12 += Math.abs(t.d) / 2;
  }
  return { edges: [...edges.values()], groups: [...groups.values()].sort((a, b) => b.area - a.area) };
}

function proximity(triangles, core, lookup) {
  // Estimate how much of a disconnected ground patch is near the centre island.
  // We only use these probes for patch selection; they never enter the DMAP.
  const probes = [];
  for (const r of [0, 5, 13, 21]) {
    const n = r === 0 ? 1 : r === 5 ? 6 : 12;
    for (let i = 0; i < n; i++)
      probes.push([r * Math.cos((i * 2 * Math.PI) / n), r * Math.sin((i * 2 * Math.PI) / n), r]);
  }
  for (const t of triangles) {
    if (t.group === core) continue;
    const x = (t.a.x + t.b.x + t.c.x) / 3,
      z = (t.a.z + t.b.z + t.c.z) / 3;
    const g = t.group;
    if (!('near' in g)) {
      g.near = 0;
      g.close = 0;
    }
    let hit = false;
    for (const [dx, dz, r] of probes) {
      lookup(x + dx, z + dz, (a) => {
        if (a.group === core) hit = true;
      });
      if (!hit) continue;
      g.near += Math.abs(t.d) * 0.5;
      if (r <= 5) g.close += Math.abs(t.d) * 0.5;
      break;
    }
  }
}
function select(name, triangles, groups, lookup) {
  const [x, z] = fields[name];
  let core;
  lookup(x, z, (t) => {
    if (!core || t.group.area > core.area) core = t.group;
  });
  if (!core || core.area < (name[0] === 's' && name !== 's2p1' ? 2000 : 60000))
    throw Error(name + ': unexpected central ground; review the sheet bounds and cache revision.');
  // The CC starting platforms can be separate islands; select them by footprint and height.
  // Some contain an opening at the exact centre. Never substitute an invented vertex.
  const platforms = {
    s5p1: [
      [91, -10, 4],
      [-91, 10, 4],
    ],
    s5p2: [
      [75, -20, -1.5],
      [-75, -20, -1.5],
    ],
    s5p3: [
      [90, -90, 7],
      [-90, 90, 7],
    ],
    s5p4: [
      [87, 30, 0],
      [-87, -30, 0],
    ],
    s5p5: [
      [117, 50, 3],
      [-117, -50, 3],
    ],
    s5p7: [
      [12, 118, 7],
      [188, 83, 7],
    ],
  };
  const extra = new Set();
  for (const [px, pz, py] of platforms[name] || []) {
    const found = groups.find(
      (g) =>
        g.x0 <= px &&
        g.x1 >= px &&
        g.z0 <= pz &&
        g.z1 >= pz &&
        g.area > 30 &&
        g.area < 165 &&
        g.y0 <= py + 0.5 &&
        g.y1 >= py - 0.5
    );
    if (!found) throw Error(name + ': missing platform ' + [px, pz]);
    extra.add(found);
  }
  if (!name.startsWith('s5') && name !== 's1p1') proximity(triangles, core, lookup);
  // Preserve separated base areas as well as nearby terrain. Coordinates below
  // are selection centres for disconnected patches, never player/spawn markers.
  function keep(g) {
    if (g === core || extra.has(g)) return true;
    const gx = 0.5 * (g.x0 + g.x1),
      gz = 0.5 * (g.z0 + g.z1),
      dx = Math.abs(gx - x),
      dz = Math.abs(gz - z);
    const near = g.near > 0.4 * g.area || g.close > 0.14 * g.area;
    switch (name) {
      case 's5p1':
        return dx < 30 && dz < 25 && g.y0 >= 1.5 && g.area > 8;
      case 's5p7':
        return dx < 44 && dz < 39 && g.area > 120;
      case 's5p2':
      case 's5p3':
      case 's5p4':
      case 's5p5':
      case 's5p6':
        return false;
      case 's1p1':
        return g.area > 2 && !(g.area > 1000 && g.y1 > 20) && g.y1 >= 0;
      case 's2p1':
        return (
          g.area > 10 &&
          g.area < 14000 &&
          g.y1 > -1.9 &&
          (near ||
            (g.area > 120 &&
              [
                [-340, 112],
                [48, -247],
                [210, 289],
              ].some(([a, b]) => Math.hypot(gx - a, gz - b) < 38)))
        );
      case 'r2p1':
        return (
          g.area > 10 &&
          g.area < 200000 &&
          g.datum12 < 0.94 * g.area &&
          (near ||
            (g.area > 90 &&
              [
                [230, -133],
                [-230, -133],
                [0, 265],
              ].some(([a, b]) => Math.hypot(gx - a, gz - b) < 38)))
        );
      case 'l1p3':
        return (
          g.area > 14 &&
          (near ||
            (g.area > 46 &&
              [
                [0, -303],
                [261, 151],
                [-261, 151],
              ].some(([a, b]) => Math.hypot(gx - a, gz - b) < 79)))
        );
      case 'y6p1':
        return (
          g.area > 12 &&
          g.area < 15000 &&
          (near ||
            (g.area > 120 &&
              g.area < 2000 &&
              [
                [0, 301],
                [261, -150],
                [-261, -150],
              ].some(([a, b]) => Math.hypot(gx - a, gz - b) < 42)))
        );
      case 'e3p1':
        return g.area > 7;
      default:
        throw Error(name);
    }
  }
  const selected = new Set(groups.filter(keep));
  for (const t of triangles) t.visible = selected.has(t.group);
  return selected;
}

const CONTOUR = 0,
  BOUNDARY = 1,
  CLIFF = 2,
  LOWER = 3;

// Trace the actual line of intersection between a navigation face and Y=elevation.
// A half-open height interval delegates horizontal edges to one side of a level.
function slice(t, emit) {
  const p = [t.a, t.b, t.c];
  const min = Math.min(t.a.y, t.b.y, t.c.y),
    max = Math.max(t.a.y, t.b.y, t.c.y);
  for (let level = Math.floor(min) + 1; level <= max; level++) {
    const cuts = [];
    for (let i = 0; i < 3; i++) {
      const a = p[i],
        b = p[(i + 1) % 3];
      if (a.y < level === b.y < level) continue;
      const cut = lerp(a, b, (level - a.y) / (b.y - a.y));
      cut.y = level;
      cuts.push(cut);
    }
    if (cuts.length === 2 && distance(cuts[0], cuts[1]) > 1e-4) emit(cuts[0], cuts[1], level);
  }
}

function segments(triangles, edges, lookup, store) {
  function covered(p) {
    let above = false;
    lookup(p.x, p.z, (_, h) => {
      if (h > p.y + 1.6) above = true;
    });
    return above;
  }
  function boundary(e, p) {
    // Follow the outward normal. Ignore shared seams, then distinguish a lower
    // deck from a nearby drop. A hole with no sampled landing stays an outline.
    let diff = Infinity;
    for (const offset of [0.003, 0.4, 1.1, 2]) {
      lookup(p.x + offset * e.nx, p.z + offset * e.nz, (_, y) => {
        if (Math.abs(p.y - y) < Math.abs(diff)) diff = p.y - y;
      });
      if (Number.isFinite(diff)) {
        if (offset === 0.003 && Math.abs(diff) < 0.57) return -1;
        break;
      }
    }
    if (covered(p)) return LOWER;
    return Number.isFinite(diff) && diff >= 1.2 ? CLIFF : BOUNDARY;
  }
  // Only the visibility/class changes are probed. Every emitted vertex stays on
  // the original 3D segment, including where a bridge starts covering it.
  function split(a, b, level, type) {
    const n = Math.ceil(distance(a, b) / 0.32);
    let prev = type(lerp(a, b, 0.5 / n)),
      start = a;
    for (let i = 1; i < n; i++) {
      const next = type(lerp(a, b, (i + 0.5) / n));
      if (next === prev) continue;
      let lo = (i - 0.5) / n,
        hi = (i + 0.5) / n;
      for (let j = 0; j < 6; j++) {
        const m = (lo + hi) * 0.5;
        if (type(lerp(a, b, m)) === prev) lo = m;
        else hi = m;
      }
      const cut = lerp(a, b, (lo + hi) * 0.5);
      if (prev >= 0) store(start, cut, prev, level);
      prev = next;
      start = cut;
    }
    if (prev >= 0) store(start, b, prev, level);
  }
  for (const t of triangles)
    if (t.visible) slice(t, (a, b, level) => split(a, b, level, (p) => (covered(p) ? -1 : CONTOUR)));
  for (const e of edges) if (e.t.visible) split(e.a, e.b, 0, (p) => boundary(e, p));
}

function simplify(points, error) {
  const mask = new Uint8Array(points.length),
    todo = [[0, points.length - 1]];
  mask[0] = mask[points.length - 1] = 1;
  while (todo.length) {
    const [i, j] = todo.pop(),
      a = points[i],
      b = points[j],
      u = b.x - a.x,
      v = b.z - a.z;
    let worst = error * error,
      index = -1;
    for (let k = i + 1; k < j; k++) {
      const p = points[k],
        x = p.x - a.x,
        z = p.z - a.z;
      const f = Math.max(0, Math.min(1, (x * u + z * v) / (u * u + v * v || 1)));
      const d = (x - f * u) ** 2 + (z - f * v) ** 2;
      if (d > worst) {
        worst = d;
        index = k;
      }
    }
    if (index < 0) continue;
    mask[index] = 1;
    todo.push([i, index], [index, j]);
  }
  return points.filter((_, i) => mask[i]);
}

// Snap only graph keys to 1 mm. Keep original coordinates. Do not join levels at
// overlapping XZ positions or trace straight through ambiguous saddle branches.
function connect(triangles, edges, lookup) {
  const vertices = new Map(),
    links = new Map(),
    paths = [];
  function vertex(point, kind) {
    const key = kind + ':' + [point.x, point.z, point.y].map((v) => Math.round(v * 1000)).join(',');
    if (!vertices.has(key)) vertices.set(key, { point, id: vertices.size, links: [] });
    return vertices.get(key);
  }
  segments(triangles, edges, lookup, (a, b, kind, level) => {
    const from = vertex(a, kind),
      to = vertex(b, kind);
    if (from === to) return;
    const key = Math.min(from.id, to.id) * 0x1000000 + Math.max(from.id, to.id);
    if (links.has(key)) {
      // Two triangles below a ridge touching the same level do not cross it.
      if (kind === CONTOUR) links.delete(key);
    } else links.set(key, { from, to, kind, level });
  });
  for (const link of links.values()) {
    link.from.links.push(link);
    link.to.links.push(link);
  }
  function trace(node, link) {
    const { kind, level } = link;
    const points = [node.point];
    let len = 0;
    while (!link.used) {
      link.used = true;
      const next = link.from === node ? link.to : link.from;
      len += distance(node.point, next.point);
      points.push(next.point);
      if (next.links.length !== 2) break;
      node = next;
      link = node.links[0] === link ? node.links[1] : node.links[0];
    }
    // Drop isolated sub-metre contour speckles; preserve much shorter edge
    // pieces wherever the visibility class changes.
    if (len < (kind === CONTOUR ? 0.68 : 0.075)) return;
    const verts = simplify(points, 0.025);
    if (verts.length === 2 && distance(verts[0], verts[1]) < 0.001) return;
    paths.push({ kind, level, verts });
  }
  for (const node of vertices.values())
    if (node.links.length !== 2) for (const link of node.links) if (!link.used) trace(node, link);
  for (const link of links.values()) if (!link.used) trace(link.from, link);
  return paths;
}

function encode(paths) {
  const n = paths.reduce((a, b) => a + b.verts.length, 0);
  if (!paths.length || paths.length > 100000 || n > 1000000) throw Error('DMAP outside renderer limits.');
  const data = Buffer.alloc(12 + 7 * paths.length + 8 * n);
  data.write('DMAP');
  data.writeInt32LE(1, 4);
  data.writeInt32LE(paths.length, 8);
  let offset = 12;
  for (const { kind, level, verts } of paths) {
    data[offset++] = kind;
    offset = data.writeInt16LE(level, offset);
    offset = data.writeInt32LE(verts.length, offset);
    for (const p of verts) {
      offset = data.writeFloatLE(p.x, offset);
      offset = data.writeFloatLE(p.z, offset);
    }
  }
  return zlib.gzipSync(data, { level: 9 });
}

function build(source, name) {
  const triangles = readTriangles(source, fields[name], name);
  const lookup = index(triangles);
  const { edges, groups } = topology(triangles, lookup);
  const selected = select(name, triangles, groups, lookup);
  const paths = connect(triangles, edges, lookup);
  const data = encode(paths);
  const counts = [0, 0, 0, 0],
    levels = new Set();
  let points = 0;
  for (const p of paths) {
    counts[p.kind]++;
    points += p.verts.length;
    if (!p.kind) levels.add(p.level);
  }
  const summary = {
    name,
    faces: triangles.filter((t) => t.visible).length,
    groups: selected.size,
    levels: levels.size,
    contours: counts[0],
    edges: counts[1],
    cliffs: counts[2],
    lower: counts[3],
    paths: paths.length,
    points,
    bytes: data.length,
  };
  return { data, summary };
}
module.exports = { fields, readTriangles, index, topology, connect, encode, build };

if (require.main === module) {
  const [src, dst, ...names] = process.argv.slice(2);
  if (!src || !dst) throw Error('node bake.cjs triangles_directory output_directory [field ...]');
  for (const name of names) if (!Object.hasOwn(fields, name)) throw Error('Unknown field: ' + name);
  const outputs = (names.length ? names : Object.keys(fields)).map((name) =>
    build(fs.readFileSync(path.join(src, name + '.bin')), name)
  );
  fs.mkdirSync(dst, { recursive: true });
  for (const { data, summary } of outputs) fs.writeFileSync(path.join(dst, summary.name + '.dmap'), data);
  console.table(outputs.map((o) => o.summary));
}
