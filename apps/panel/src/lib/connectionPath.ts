// Which way a remote screen takes to the browser, told by the address of the computer that
// the browser uses, and the test mode that allows only the mesh (docs/adr/012-telefon-gecidi.md).

type Stat = Record<string, unknown>;

const text = (v: unknown): string => (typeof v === 'string' ? v.toLowerCase() : '');

/** 100.64.0.0/10, which the mesh and Tailscale both use. */
const isSharedRange = (address: string) => {
  const m = /^100\.(\d+)\.\d+\.\d+$/.exec(address);
  return !!m && Number(m[1]) >= 64 && Number(m[1]) <= 127;
};

/**
 * The mesh addresses among a computer's own. Its IPv6 one has a prefix of its own and ends in
 * the IPv4 one (control plane: internal/mesh/alloc.go), which tells that from a Tailscale address.
 * A computer with IPv6 off has only the IPv4 one: the mesh hands those out from 100.64.0.1 up,
 * Tailscale anywhere in the range, so there the first 65,000 count as the mesh's.
 */
export function meshAddresses(addresses: Iterable<string>): Set<string> {
  const found = new Set<string>();
  const all = Array.from(addresses, (a) => a.toLowerCase());
  for (const address of all) {
    const m = /^fd7a:7a6b:6d73:.*?([0-9a-f]{1,4}):([0-9a-f]{1,4})$/.exec(address);
    if (!m) continue;
    const [high, low] = [parseInt(m[1], 16), parseInt(m[2], 16)];
    found.add(address);
    found.add([high >> 8, high & 255, low >> 8, low & 255].join('.'));
  }
  return found.size > 0 ? found : new Set(all.filter((a) => a.startsWith('100.64.')));
}

const isLocal = (address: string) =>
  /^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|169\.254\.|fe80:|f[cd])/.test(address);

/** "mesh", "Tailscale", "yerel ağ"..., or null while no way is in use or the browser does not tell. */
export function connectionPath(stats: ReadonlyArray<Stat>): string | null {
  const byId = (id: unknown) => stats.find((s) => s.id === id);
  const transport = stats.find((s) => s.type === 'transport' && typeof s.selectedCandidatePairId === 'string');
  const pair =
    (transport && byId(transport.selectedCandidatePairId)) ||
    stats.find((s) => s.type === 'candidate-pair' && s.nominated === true && s.state === 'succeeded');
  if (!pair) return null;
  const remote = byId(pair.remoteCandidateId);
  if (remote?.candidateType === 'relay' || byId(pair.localCandidateId)?.candidateType === 'relay') return 'aktarma sunucusu';
  const address = text(remote?.address ?? remote?.ip);
  if (!address) return null;
  const offered = stats.filter((s) => s.type === 'remote-candidate').map((s) => text(s.address ?? s.ip));
  if (meshAddresses(offered).has(address)) return 'mesh';
  if (address.startsWith('fd7a:115c:a1e0:')) return 'Tailscale';
  if (isSharedRange(address)) return offered.some((a) => a.startsWith('fd7a:115c:a1e0:')) ? 'Tailscale' : 'VPN';
  return isLocal(address) ? 'yerel ağ' : 'internet';
}

/**
 * The panel opened with ?yol=mesh connects only through the mesh. At home the computers also
 * reach each other directly, so without it nobody can tell whether the mesh would do.
 */
export const onlyMesh = (): boolean =>
  typeof window !== 'undefined' && new URLSearchParams(window.location.search).get('yol') === 'mesh';

const CANDIDATE = /^(?:a=)?(?:candidate:)?\S+ \d+ \S+ \d+ (\S+) \d+ typ /i;

/** The address in a candidate, as an SDP line or as signaled by itself. */
export const candidateAddress = (candidate: string): string | null => CANDIDATE.exec(candidate.trim())?.[1].toLowerCase() ?? null;

/**
 * A description with only the candidates whose address is in `keep`. The agent also looks for a
 * way itself, to every address the panel tells it, so the panel's own description keeps none.
 */
export function withCandidatesOnly(sdp: string, keep: ReadonlySet<string>): string {
  return sdp
    .split('\n')
    .filter((line) => !line.startsWith('a=candidate:') || keep.has(candidateAddress(line) ?? ''))
    .join('\n');
}

/** The mesh addresses of the computer that wrote this description. */
export const meshAddressesIn = (sdp: string): Set<string> =>
  meshAddresses(
    sdp
      .split('\n')
      .filter((line) => line.startsWith('a=candidate:'))
      .map((line) => candidateAddress(line) ?? ''),
  );
