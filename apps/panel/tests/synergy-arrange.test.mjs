// Run: npm run test:synergy  (Node 22.7+, uses --experimental-transform-types)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import {
  applyPlacements,
  computeLinks,
  normalizePlacements,
  overlaps,
  placementsOf,
  removeScreen,
  screenForComputer,
  snapPlacement,
} from '../src/lib/synergy/arrange.ts';

const P = (id, x, y, width = 1920, height = 1080) => ({ id, x, y, width, height });

test('side by side screens link both ways', () => {
  const links = computeLinks([P('a', 0, 0), P('b', 1920, 0)]);
  assert.deepEqual(links.get('a'), { rightOf: 'b' });
  assert.deepEqual(links.get('b'), { leftOf: 'a' });
});

test('stacked screens link above and below', () => {
  const links = computeLinks([P('top', 0, 0), P('bottom', 400, 1080)]);
  assert.deepEqual(links.get('top'), { below: 'bottom' });
  assert.deepEqual(links.get('bottom'), { above: 'top' });
});

test('touching only at a corner is not a link', () => {
  const links = computeLinks([P('a', 0, 0), P('b', 1920, 1080)]);
  assert.deepEqual(links.get('a'), {});
  assert.deepEqual(links.get('b'), {});
});

test('a gap breaks the link', () => {
  const links = computeLinks([P('a', 0, 0), P('b', 1950, 0)]);
  assert.deepEqual(links.get('a'), {});
});

test('the neighbour sharing the longer edge wins', () => {
  // b covers 200px of a's right edge, c covers 880px.
  const links = computeLinks([P('a', 0, 0), P('b', 1920, -880), P('c', 1920, 200)]);
  assert.equal(links.get('a').rightOf, 'c');
});

test('snap pulls a nearby edge onto the neighbour', () => {
  const snapped = snapPlacement(P('b', 1930, 6), [P('a', 0, 0)], 20);
  assert.equal(snapped.x, 1920);
  assert.equal(snapped.y, 0);
});

test('snap leaves a far screen alone', () => {
  const snapped = snapPlacement(P('b', 2500, 300), [P('a', 0, 0)], 20);
  assert.deepEqual([snapped.x, snapped.y], [2500, 300]);
});

test('overlap detection ignores touching edges', () => {
  assert.equal(overlaps(P('a', 0, 0), P('b', 1920, 0)), false);
  assert.equal(overlaps(P('a', 0, 0), P('b', 1900, 0)), true);
});

test('unplaced screens are laid out in a row', () => {
  const screens = [screenForComputer('PC1', 'Masaüstü'), screenForComputer('PC2', 'Laptop', 1366, 768)];
  const placed = placementsOf(screens);
  assert.deepEqual(placed.map((p) => [p.id, p.x, p.y, p.width]), [
    ['screen-PC1', 0, 0, 1920],
    ['screen-PC2', 1920, 0, 1366],
  ]);
});

test('applyPlacements stores links, offsets and a new version', () => {
  const layout = {
    screens: [screenForComputer('PC1', 'A'), screenForComputer('PC2', 'B')],
    currentScreenId: 'screen-PC1',
    version: 4,
  };
  const next = applyPlacements(layout, normalizePlacements([P('screen-PC1', 1920, 500), P('screen-PC2', 0, 500)]));
  assert.equal(next.version, 5);
  const [a, b] = next.screens;
  assert.deepEqual(a.position, { leftOf: 'screen-PC2', rightOf: undefined, above: undefined, below: undefined, xOffset: 1920, yOffset: 0 });
  assert.equal(b.position.rightOf, 'screen-PC1');
  assert.equal(b.position.xOffset, 0);
  // Input is not changed.
  assert.deepEqual(layout.screens[0].position, {});
});

test('removeScreen drops links to it and moves the current screen', () => {
  const layout = applyPlacements(
    { screens: [screenForComputer('PC1', 'A'), screenForComputer('PC2', 'B')], currentScreenId: 'screen-PC2', version: 1 },
    [P('screen-PC1', 0, 0), P('screen-PC2', 1920, 0)]
  );
  const next = removeScreen(layout, 'screen-PC2');
  assert.equal(next.screens.length, 1);
  assert.equal(next.screens[0].position.rightOf, undefined);
  assert.equal(next.currentScreenId, 'screen-PC1');
});

test('agent default screen ids match', () => {
  // SynergyDefaults.CreateDefaultLayout uses "screen-" + Environment.MachineName.
  const s = screenForComputer('SAMET-PC', 'x');
  assert.equal(s.id, 'screen-SAMET-PC');
  assert.equal(s.computerId, 'SAMET-PC');
  assert.deepEqual(s.bounds, { x: 0, y: 0, width: 1920, height: 1080, left: 0, top: 0, right: 1920, bottom: 1080 });
});
