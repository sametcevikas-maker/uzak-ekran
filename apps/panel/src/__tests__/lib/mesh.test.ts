import {
  buildLinks,
  combinePaths,
  formatAgo,
  formatBytes,
  formatLatency,
  relayHost,
  summarize,
  toMeshPaths,
} from '@/lib/mesh';

const NOW = Date.parse('2026-12-12T22:00:00Z');
const ago = (s: number) => new Date(NOW - s * 1000).toISOString();

// What GET /api/v1/mesh/paths returns for three nodes: pc1 and pc2 reach each
// other directly, pc1 reaches pc3 through the relay, pc3 never reported.
const API = {
  nodes: [
    {
      node_id: 'n1',
      name: 'pc1',
      addresses: ['100.64.0.1', 'fd7a:7a6b:6d73::6440:1'],
      online: true,
      reported_at: ago(5),
      stale: false,
      derp: [{ url: 'wss://derp.example.com/derp', home: true, connected: true }],
      peers: [
        { node_id: 'n2', name: 'pc2', path: 'direct', addr: '203.0.113.7:41641', latency_ms: 12.4, active: true, last_handshake: ago(30), rx_bytes: 2048, tx_bytes: 1024 },
        { node_id: 'n3', name: 'pc3', path: 'derp', derp: 'wss://derp.example.com/derp', active: true, last_handshake: ago(10), rx_bytes: 0, tx_bytes: 0 },
      ],
    },
    {
      node_id: 'n2',
      name: 'pc2',
      addresses: ['100.64.0.2'],
      online: true,
      reported_at: ago(8),
      stale: false,
      derp: [],
      peers: [{ node_id: 'n1', name: 'pc1', path: 'direct', addr: '198.51.100.1:41641', latency_ms: 11.9, last_handshake: ago(20) }],
    },
    { node_id: 'n3', name: 'pc3', addresses: ['100.64.0.3'], online: false, stale: false, derp: [], peers: [] },
  ],
};

describe('toMeshPaths', () => {
  it('parses the API answer', () => {
    const d = toMeshPaths(API);
    expect(d.disabled).toBeNull();
    expect(d.nodes).toHaveLength(3);
    expect(d.nodes[0].relays[0]).toEqual({ url: 'wss://derp.example.com/derp', home: true, connected: true });
    expect(d.nodes[0].peers[0]).toMatchObject({ nodeId: 'n2', path: 'direct', latencyMs: 12.4, rxBytes: 2048 });
    expect(d.nodes[0].peers[1]).toMatchObject({ path: 'derp', latencyMs: null, addr: '' });
    expect(d.nodes[2].reportedAt).toBeNull();
  });

  it('survives missing and unexpected fields', () => {
    const d = toMeshPaths({ disabled: 'no key', nodes: [{ node_id: 'x', peers: [{ node_id: 'y', path: 'teleport', latency_ms: 'fast' }] }] });
    expect(d.disabled).toBe('no key');
    expect(d.nodes[0]).toMatchObject({ name: 'x', addresses: [], online: false, relays: [] });
    expect(d.nodes[0].peers[0]).toMatchObject({ path: 'none', latencyMs: null, name: 'y' });
    expect(toMeshPaths(null).nodes).toEqual([]);
  });
});

describe('combinePaths', () => {
  it('agrees when both sides agree', () => {
    expect(combinePaths('direct', 'direct')).toBe('direct');
    expect(combinePaths('derp', 'derp')).toBe('derp');
    expect(combinePaths('none', 'none')).toBe('none');
  });
  it('is mixed when one side is direct and the other relayed', () => {
    expect(combinePaths('direct', 'derp')).toBe('mixed');
  });
  it('uses the side that has sent something', () => {
    expect(combinePaths('direct', 'none')).toBe('direct');
    expect(combinePaths(null, 'derp')).toBe('derp');
  });
  it('is unknown without a current report', () => {
    expect(combinePaths(null, null)).toBe('unknown');
  });
});

describe('buildLinks', () => {
  it('makes one row per pair, with both directions', () => {
    const { nodes } = toMeshPaths(API);
    const links = buildLinks(nodes);
    expect(links.map((l) => `${l.a.name}-${l.b.name}`)).toEqual(['pc1-pc2', 'pc1-pc3']);

    const [l12, l13] = links;
    expect(l12.path).toBe('direct');
    expect(l12.ab?.addr).toBe('203.0.113.7:41641');
    expect(l12.ba?.addr).toBe('198.51.100.1:41641');
    expect(l12.latencyMs).toBe(11.9);
    expect(l12.lastHandshake).toBe(ago(20));

    // pc3 is offline and never reported: only pc1's view counts.
    expect(l13.path).toBe('derp');
    expect(l13.ba).toBeNull();
    expect(l13.latencyMs).toBeNull();
    expect(l13.b.online).toBe(false);
  });

  it('ignores stale reports for the path but keeps them for detail', () => {
    const { nodes } = toMeshPaths(API);
    nodes[1].stale = true; // pc2's report is old
    nodes[0].peers[0].path = 'derp';
    const l12 = buildLinks(nodes)[0];
    expect(l12.path).toBe('derp');
    expect(l12.baFresh).toBe(false);
    expect(l12.ba?.path).toBe('direct');
  });

  it('puts pairs with an offline computer last', () => {
    const { nodes } = toMeshPaths(API);
    nodes[0].name = 'zeta'; // pc1 sorts last by name but its link with pc2 is online
    const links = buildLinks(nodes);
    expect(links[0].a.online && links[0].b.online).toBe(true);
    expect(links[1].b.online && links[1].a.online).toBe(false);
  });

  it('counts the summary', () => {
    const { nodes } = toMeshPaths(API);
    expect(summarize(nodes, buildLinks(nodes))).toEqual({ nodes: 3, online: 2, direct: 1, relayed: 1, noPath: 0 });
  });
});

describe('formatting', () => {
  it('formats times, latency, bytes and relay hosts', () => {
    expect(formatAgo(ago(5), NOW)).toBe('5 sn önce');
    expect(formatAgo(ago(125), NOW)).toBe('2 dk önce');
    expect(formatAgo(ago(3 * 3600), NOW)).toBe('3 sa önce');
    expect(formatAgo(ago(3 * 86400), NOW)).toBe('3 gün önce');
    expect(formatAgo(null, NOW)).toBe('hiç');
    expect(formatLatency(null)).toBe('—');
    expect(formatLatency(5.25)).toBe('5.3 ms');
    expect(formatLatency(115.4)).toBe('115 ms');
    expect(formatBytes(0)).toBe('0 B');
    expect(formatBytes(512)).toBe('512 B');
    expect(formatBytes(1536)).toBe('1.5 KB');
    expect(relayHost('wss://derp.example.com/derp')).toBe('derp.example.com');
    expect(relayHost('not a url')).toBe('not a url');
  });
});
