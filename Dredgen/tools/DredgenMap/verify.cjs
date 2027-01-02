'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const zlib = require('node:zlib');
const { fields, readTriangles, index, topology, connect, encode, build } = require('./bake.cjs');

function testSurface() {
  function quad(x0, x1, z0, z1, h0, h1 = h0) {
    const a = [x0, h0, z0],
      b = [x0, h0, z1],
      c = [x1, h1, z1],
      d = [x1, h1, z0];
    return [...a, ...b, ...c, ...a, ...c, ...d];
  }
  function trace(...faces) {
    const values = faces.flat(),
      raw = Buffer.alloc(values.length * 4);
    values.forEach((value, i) => raw.writeFloatLE(value, i * 4));
    const tt = readTriangles(raw, [0, 0, 32, -8, 8]);
    const at = index(tt);
    const { edges } = topology(tt, at);
    return connect(tt, edges, at);
  }
  const ramp = trace(quad(-5, 5, -4, 4, -2.5, 2.5));
  const levels = ramp.filter((p) => p.kind === 0).sort((a, b) => a.level - b.level);
  assert.deepEqual(
    levels.map((p) => p.level),
    [-2, -1, 0, 1, 2]
  );
  for (const path of levels) {
    assert.equal(path.verts.length, 2);
    assert.ok(path.verts.every((p) => Math.abs(p.x - path.level * 2) < 1e-5));
  }
  const slab = trace(quad(-4, 0, -4, 4, 2), quad(0, 4, -4, 0, 2), quad(0, 4, 0, 4, 2));
  assert.equal(slab.length, 1, 'A flat surface has no interior contours or visible T-seam');
  assert.equal(slab[0].kind, 1);
  assert.equal(slab[0].verts.length, 5);
  const drop = trace(quad(-4, 0, -4, 4, 3), quad(0.4, 4, -4, 4, 0));
  assert.ok(
    drop.some((p) => p.kind === 2 && p.verts.every((v) => v.x === 0)),
    'Missing upper edge of drop'
  );
  const decks = trace(quad(-6, 6, -2, 2, 0), quad(-2, 2, -6, 6, 4));
  const lower = decks.filter((p) => p.kind === 3);
  assert.equal(lower.length, 2, 'Missing covered lower deck');
  for (const p of lower) assert.ok(p.verts.every((v) => Math.abs(Math.abs(v.x) - 2) < 0.01));
  assert.throws(() => readTriangles(Buffer.alloc(8), fields.s5p1));
  assert.throws(() => encode([]));
}

// A decoded float32 point on an outer edge can fall microscopically outside the
// original triangle. Try a 1 mm neighbourhood before rejecting its source level.
function supported(lookup, x, z, level) {
  let hit = false;
  function sample(_, y) {
    if (Math.abs(level - y) <= 0.01) hit = true;
  }
  lookup(x, z, sample);
  for (const radius of [0.000025, 0.00025, 0.001]) {
    if (hit) break;
    for (let i = 0; i < 12 && !hit; i++) {
      const a = (i * Math.PI) / 6;
      lookup(x + radius * Math.cos(a), z + radius * Math.sin(a), sample);
    }
  }
  return hit;
}

function validate(data, name, input) {
  const [cx, cz, span, lo, hi] = fields[name];
  // Do not preselect components or apply the generation height/sail cut.
  const lookup = input && index(readTriangles(input, [cx, cz, span, -4096, 4096]));
  assert.equal(data.toString('ascii', 0, 4), 'DMAP');
  assert.equal(data.readInt32LE(4), 1);
  const count = data.readInt32LE(8);
  assert.ok(count > 0 && count <= 100000);
  let offset = 12,
    total = 0,
    contours = 0,
    outline = false;
  for (let i = 0; i < count; i++) {
    const kind = data.readUInt8(offset),
      level = data.readInt16LE(offset + 1),
      n = data.readInt32LE(offset + 3);
    offset += 7;
    assert.ok(kind <= 3 && n >= 2);
    if (kind === 0) assert.ok(level >= lo && level <= hi);
    if (kind === 1) outline = true;
    total += n;
    assert.ok(total <= 1000000);
    let lastX, lastZ;
    for (let j = 0; j < n; j++) {
      const x = data.readFloatLE(offset),
        z = data.readFloatLE(offset + 4);
      offset += 8;
      assert.ok(
        Math.abs(x - cx) <= span * 0.5 + 0.001 && Math.abs(z - cz) <= span * 0.5 + 0.001,
        name + ' outside sheet'
      );
      assert.ok(x !== lastX || z !== lastZ, name + ' repeated adjacent point');
      if (kind === 0) {
        contours++;
        if (lookup) assert.ok(supported(lookup, x, z, level), name + ' contour vertex outside source level');
      }
      lastX = x;
      lastZ = z;
    }
  }
  assert.equal(offset, data.length);
  assert.ok(outline);
  return { paths: count, points: total, contours };
}

testSurface();
const root = process.argv[2] || path.resolve(__dirname, '../../Dredgen/Maps'),
  source = process.argv[3];
let paths = 0,
  points = 0,
  contourVertices = 0,
  bytes = 0;
for (const name of Object.keys(fields)) {
  const bytesOnDisk = fs.readFileSync(path.join(root, name + '.dmap'));
  const data = zlib.gunzipSync(bytesOnDisk),
    input = source && fs.readFileSync(path.join(source, name + '.bin')),
    stats = validate(data, name, input);
  if (source) {
    const rebuilt = build(input, name);
    assert.ok(zlib.gunzipSync(rebuilt.data).equals(data), name + ' differs from the current input');
  }
  paths += stats.paths;
  points += stats.points;
  contourVertices += stats.contours;
  bytes += bytesOnDisk.length;
}
console.log('DMAP checks passed.', {
  fields: Object.keys(fields).length,
  paths,
  points,
  bytes,
  contourVertices,
  rebuilt: !!source,
});
