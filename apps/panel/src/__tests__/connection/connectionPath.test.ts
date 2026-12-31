import { candidateAddress, connectionPath, meshAddresses, meshAddressesIn, withCandidatesOnly } from '@/lib/connectionPath';

const MESH6 = 'fd7a:7a6b:6d73::6440:1';
const TAILSCALE6 = 'fd7a:115c:a1e0::2901:cf84';

/** getStats with the computer reached at `used`, one of the addresses it offered. */
const stats = (used: string, offered: string[], type = 'host') => [
  { id: 'T', type: 'transport', selectedCandidatePairId: 'P' },
  { id: 'P0', type: 'candidate-pair', state: 'failed', remoteCandidateId: 'R0' },
  { id: 'P', type: 'candidate-pair', state: 'succeeded', nominated: true, localCandidateId: 'L', remoteCandidateId: `R-${used}` },
  { id: 'L', type: 'local-candidate', candidateType: 'host' },
  ...offered.map((address) => ({ id: `R-${address}`, type: 'remote-candidate', candidateType: type, address })),
];

describe('connectionPath', () => {
  const all = ['192.168.1.27', '100.64.0.1', '100.79.207.62', MESH6, TAILSCALE6, '2a02:db8::5'];

  it.each([
    ['100.64.0.1', 'mesh'],
    [MESH6, 'mesh'],
    ['100.79.207.62', 'Tailscale'],
    [TAILSCALE6, 'Tailscale'],
    ['192.168.1.27', 'yerel ağ'],
    ['2a02:db8::5', 'internet'],
  ])('%s is %s', (used, path) => {
    expect(connectionPath(stats(used, all))).toBe(path);
  });

  it('tells the mesh by its IPv4 address when the computer has IPv6 off', () => {
    const offered = ['192.168.1.27', '100.64.0.1', '100.79.207.62'];
    expect(connectionPath(stats('100.64.0.1', offered))).toBe('mesh');
    expect(connectionPath(stats('100.79.207.62', offered))).toBe('VPN');
  });

  it('names the relay instead of its address', () => {
    expect(connectionPath(stats('203.0.113.9', ['203.0.113.9'], 'relay'))).toBe('aktarma sunucusu');
  });

  it('says nothing before there is a way, or when the browser keeps the address to itself', () => {
    expect(connectionPath([])).toBeNull();
    expect(connectionPath([{ id: 'P', type: 'candidate-pair', nominated: true, state: 'succeeded', remoteCandidateId: 'gone' }])).toBeNull();
  });

  it('works without a transport entry, as in older browsers', () => {
    expect(connectionPath(stats('100.64.0.1', all).slice(1))).toBe('mesh');
  });
});

describe('mesh addresses', () => {
  it('takes the IPv4 one out of the IPv6 one', () => {
    expect(Array.from(meshAddresses(['FD7A:7A6B:6D73::6440:1', '100.65.1.2']))).toEqual([MESH6, '100.64.0.1']);
    expect(Array.from(meshAddresses(['fd7a:7a6b:6d73:0:0:0:6441:102']))).toContain('100.65.1.2');
  });

  it('are none on a computer outside the mesh', () => {
    expect(meshAddresses(['192.168.1.27', '100.79.207.62', TAILSCALE6]).size).toBe(0);
  });
});

describe('candidates', () => {
  const line = (address: string) => `a=candidate:1560480682 1 udp 2113937663 ${address} 53306 typ host generation 0`;
  const sdp = ['v=0', 'm=video 9 UDP/TLS/RTP/SAVPF 96', line('192.168.1.27'), line('100.64.0.1'), line(MESH6), 'a=mid:0', ''].join('\r\n');

  it('reads the address with and without the candidate: prefix', () => {
    expect(candidateAddress('1560480682 1 udp 2113937663 100.64.0.1 53306 typ host generation 0')).toBe('100.64.0.1');
    expect(candidateAddress(`candidate:1 1 udp 1 ${MESH6} 5 typ srflx raddr 0.0.0.0 rport 0`)).toBe(MESH6);
    expect(candidateAddress('')).toBeNull();
  });

  it('keeps only the ones asked for, and every other line', () => {
    const kept = withCandidatesOnly(sdp, meshAddressesIn(sdp));
    expect(kept).toBe(sdp.replace(`${line('192.168.1.27')}\r\n`, ''));
    expect(withCandidatesOnly(sdp, new Set())).not.toContain('a=candidate');
  });
});
