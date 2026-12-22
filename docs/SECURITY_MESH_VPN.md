# Mesh VPN Security Threat Model

## Overview

This document describes the security architecture, threat model, and mitigations for the UzakEkran Mesh VPN implementation using the WireGuard protocol with DERP relay support.

---

## System Architecture

```
┌─────────────────┐     ┌──────────────────┐     ┌─────────────────┐
│   Node A        │     │  Control Plane   │     │   Node B        │
│  (Initiator)    │────▶│  (mTLS + Auth)   │◀───▶│  (Responder)    │
└────────┬────────┘     └────────┬─────────┘     └────────┬────────┘
         │                       │                        │
         │      WireGuard        │                        │
         │◀─────────────────────▶│                        │
         │   Noise_IK Handshake  │                        │
         │    + Transport        │                        │
         │                       │                        │
         ▼                       ▼                        ▼
┌─────────────────────────────────────────────────────────────────┐
│                    DERP Relay (Optional)                        │
│  - Encrypted passthrough (WireGuard keys)                      │
│  - No plaintext access to traffic                              │
│  - Metadata only: timing, volume, peer IPs                     │
└─────────────────────────────────────────────────────────────────┘
```

---

## WireGuard Protocol Security Properties

### Cryptographic Primitives

| Primitive | Algorithm | Security Level |
|-----------|-----------|----------------|
| Key Exchange | X25519 (Curve25519) | ~128-bit |
| AEAD Encryption | ChaCha20-Poly1305 | 256-bit key, 128-bit tag |
| Hash/KDF | BLAKE2s | 256-bit output |
| Key Derivation | HKDF-BLAKE2s | 256-bit |

### Noise_IK Handshake Pattern

```
Initiator                                          Responder
─────────────────────────────────────────────────────────────────────
s:  Static key pair (long-term identity)
e:  Ephemeral key pair (per-session)

→ e
← e, ee, s, es
→ s, se

Key Derivation:
ck = HASH(protocol_name)
ck, k = KDF(ck, DH(e, rs))
ck, k = KDF(ck, DH(s, rs))
ck, k = KDF(ck, DH(e, rs))  // if PSK
ck, k = KDF(ck, DH(s, re))
ck, k = KDF(ck, DH(e, re))  // if PSK

Final: tx_key = k, rx_key = k'
```

### Security Guarantees

1. **Perfect Forward Secrecy (PFS)**: Ephemeral keys are deleted after handshake. Compromise of long-term keys doesn't reveal past session keys.

2. **Identity Hiding**: Responder's static public key is encrypted. Passive observers cannot identify the responder.

3. **Key Compromise Impersonation (KCI) Resistance**: Knowledge of victim's static private key doesn't allow impersonation of other parties.

4. **Replay Protection**: 64-bit counter + sliding window (default 64 packets). Each packet authenticated with Poly1305.

5. **DoS Resistance**: Cookie mechanism (MAC1) requires attacker to have victim's public key. Rate-limited cookie replies.

---

## DERP Relay Trust Model

### Threat: Malicious DERP Server

**Capabilities:**
- Observe connection metadata (source/dest IP, timing, packet sizes)
- Drop, delay, or reorder packets
- Cannot decrypt traffic (encrypted with WireGuard keys end-to-end)
- Cannot inject valid packets (lacks session keys)

**Mitigations:**
- End-to-end encryption: DERP only sees WireGuard transport packets
- Multiple DERP servers: Traffic can be routed through different relays
- DERP server public keys pinned in configuration
- Encrypt DERP traffic option: Additional layer over WebSocket/WSS

### Threat: DERP Server Compromise

**Impact:** Metadata exposure only. No plaintext traffic, no session keys.
**Recovery:** Rotate WireGuard keys, switch to different DERP servers.

### Threat: Traffic Analysis

**Mitigations:**
- Fixed MTU (1420 bytes) reduces size correlation
- Keepalive traffic (25s interval) masks idle periods
- Padding can be added for constant-rate traffic (future enhancement)

---

## Key Management Threats

### Threat: Private Key Theft (Malware, Insider, Backup Leak)

**Impact:** Attacker can impersonate node, decrypt recorded traffic (if no PFS).

**Mitigations:**
- Keys stored via Windows DPAPI (ProtectedData.CurrentUser)
- Additional entropy: Machine name + User name + App-specific path
- Keys never written to disk in plaintext
- Automatic key rotation (configurable, default 24h)
- Forward secrecy: Past sessions protected even if current key compromised

### Threat: Key Rotation Failure

**Impact:** Stale keys increase exposure window.

**Mitigations:**
- Background service with persistent timer
- Old keys retained for `MaxOldKeysRetained` intervals (default 3 = 72h)
- Graceful transition: Both old and new keys accepted during overlap
- Key rotation callback notifies control plane to update peers

### Threat: Weak Key Generation

**Impact:** Predictable private keys.

**Mitigations:**
- `RandomNumberGenerator.GetBytes()` (CSPRNG)
- Curve25519 clamping applied automatically
- No custom RNG implementations

---

## Replay Attack Prevention

### Sliding Window Mechanism

```
Window Size: 64 packets (configurable, power of 2)

Top Counter: Highest authenticated counter received
Bitmap: 64 bits tracking received packets in window

Acceptance Rules:
1. Counter == 0 → REJECT (reserved)
2. Counter <= Top - Window → REJECT (too old)
3. Counter > Top → ACCEPT, advance window, mark bit 0
4. Counter in window → CHECK bitmap
   - Bit set → REJECT (replay)
   - Bit clear → ACCEPT, set bit
```

### Strict Mode (Default)

- Rejects out-of-order packets within window
- Higher security, may cause issues on high-latency/jittery links
- Configurable via `StrictReplayProtection`

### Threat: Counter Wraparound

**Impact:** After 2^64 packets (~584 years at 1M pps), counter wraps.

**Mitigation:**
- Key rotation every 24h (configurable) → New session, counter resets
- Session key rotation triggered by `RekeyIntervalSec` (default 120s for high-traffic)

---

## MITM Resistance

### Handshake Authentication

1. **Initiator authenticates Responder**: Responder's static public key encrypted in message 2. Only holder of corresponding private key can decrypt.

2. **Responder authenticates Initiator**: Initiator's static public key encrypted in message 3. Only holder of corresponding private key can decrypt.

3. **Mutual authentication**: Both parties derive same session keys only if both have correct static private keys.

### Control Plane mTLS

- Mutual TLS for all control plane communication
- Certificate pinning (SHA-256 thumbprint) prevents CA compromise impact
- Certificate rotation monitoring (30-day expiry warning)

### Threat: Compromised Control Plane

**Impact:** Attacker can:
- Map network topology (which nodes exist)
- Redirect connections (change peer endpoints)
- Inject malicious peer entries

**Cannot:**
- Decrypt WireGuard traffic (keys never sent to control plane)
- Impersonate nodes (requires static private keys)
- Perform MITM on established sessions

**Mitigations:**
- Control plane only distributes public keys and endpoints
- Nodes verify peer public keys match control plane records
- Optional: Signed peer records (future enhancement)

---

## Attack Trees

### Goal: Decrypt Mesh VPN Traffic

```
DECRYPT TRAFFIC
├─ Compromise Node Private Key
│  ├─ Malware on Node → DPAPI extraction
│  ├─ Physical Access → Memory dump
│  ├─ Backup Leak → Config file exposure
│  └─ Insider Threat → Export from Credential Manager
├─ Break Cryptography
│  ├─ Break Curve25519 (ECDLP) → ~2^128 ops
│  ├─ Break ChaCha20-Poly1305 → ~2^256 ops
│  ├─ Break BLAKE2s → ~2^128 ops (collision)
│  └─ Break HKDF → ~2^256 ops
├─ Replay Attack
│  ├─ Capture packets → Replay within window
│  └─ Counter prediction → Requires key
├─ Side Channel
│  ├─ Timing attack on handshake
│  ├─ Power analysis (physical)
│  └─ Cache timing (shared host)
└─ MITM on Handshake
   ├─ Compromise Control Plane → Redirect endpoints
   ├─ Compromise DERP → Strip/add packets
   └─ Rogue DERP → Impersonate peer (fails auth)
```

### Goal: Impersonate Node

```
IMPERSONATE NODE
├─ Steal Static Private Key (see above)
├─ MITM Handshake
│  ├─ Control Plane Compromise + No Cert Pinning
│  └─ DERP Compromise + No Key Verification
├─ Key Compromise Impersonation
│  ├─ WireGuard KCI resistant by design
│  └─ PSK adds additional protection
└─ Session Hijack
   ├─ Predict session keys → Requires DH break
   ├─ Counter prediction → Requires key
   └─ Replay handshake → Fails (ephemeral keys)
```

### Node Admission (control plane)

Joining the mesh takes three steps, each checked by the control plane:

1. **Enrollment** (`POST /api/v1/register`): an ECDSA signature that proves the
   node holds its enrollment private key and, for a node the control plane does
   not know yet, a one-time key from the panel or the shared enrollment key
   (ADR-006). A node deleted in the panel has its public key blocked.
2. **Approval**: a panel user approves the node (panel "Mesh Ağı" page,
   `POST /api/v1/mesh/nodes/:id/approve`). Until then the node gets its mesh
   address and nothing else: no peers, no packet filter entries on other
   nodes, and the DERP servers refuse its key (`/mesh/derp/verify`). meshd
   keeps its WireGuard engine stopped while it waits. `/revoke` takes an
   approval back at once. `mesh.auto_approve` turns this step off (closed
   networks only).
3. **ACL**: only approved nodes match ACL patterns (`*` means every approved
   node), and an empty ACL allows nothing.

An approval is stored in the mesh state file together with the node's
enrollment public key. With `storage.path` set (the Docker default) the node
registry survives restarts, so a known node ID can only come back with its own
key. Without it, after a restart anyone with the enrollment key could enroll a
known node ID with a key of their own; that node does not inherit the
approval, it waits again and the panel marks it "identity changed".

One-time keys (`UZK-...`, 125 random bits, stored only as SHA-256) enroll one
node and expire (24 hours by default, at most 30 days). A leaked one that was
already used is worthless.

Open: while the shared key (`UZEK_ENROLLMENT_KEY`) is set, whoever knows it can
enroll new nodes, and a blocked computer can come back under a new key pair and
node ID. Such a node still waits for approval before it reaches the mesh.
Leave `UZEK_ENROLLMENT_KEY` empty to accept one-time keys only.

### Goal: Denial of Service

```
DENIAL OF SERVICE
├─ Flood Handshake Initiations
│  ├─ Cookie mechanism (MAC1) requires peer public key
│  ├─ Rate limit: CookieRateLimit (default 10/s)
│  └─ Max concurrent handshakes (default 100)
├─ Flood Transport Packets
│  ├─ Replay window drops duplicates
│  ├─ Auth tag verification drops invalid
│  └─ Bandwidth saturation (network-level)
├─ DERP Exhaustion
│  ├─ Connection limits per DERP
│  └─ Message size limits (1MB default)
└─ Control Plane Overload
   ├─ Rate limiting on API
   └─ mTLS client cert required
```

---

## Key Compromise Scenarios

### Scenario 1: Single Node Key Compromise

**Impact:**
- Attacker can impersonate compromised node
- Can establish new sessions as that node
- Past sessions protected by PFS (ephemeral keys deleted)
- Future sessions protected after key rotation

**Response:**
1. Rotate keys immediately on compromised node
2. Control plane revokes old public key
3. Peers reject connections using old key (after rotation propagates)
4. Audit logs for suspicious connections

### Scenario 2: PSK Compromise

**Impact:**
- Reduces handshake security to Noise_IK (no PSK)
- Still requires static private keys for impersonation
- Past sessions unaffected (PSK not used in transport)

**Response:**
1. Rotate PSK on all nodes
2. Distribute new PSK via secure channel

### Scenario 3: Control Plane CA Compromise

**Impact:**
- Attacker can issue valid mTLS certificates
- Can MITM control plane connections
- Cannot decrypt WireGuard traffic

**Response:**
1. Certificate pinning prevents CA-only compromise
2. Rotate CA, re-issue client certificates
3. Update pinned thumbprints

### Scenario 4: DERP Server Compromise

**Impact:**
- Metadata exposure for relayed connections
- Can drop/delay packets (DoS)
- Cannot decrypt or inject valid traffic

**Response:**
1. Switch to alternative DERP servers
2. Rotate WireGuard keys (defense in depth)
3. Monitor for traffic analysis attempts

---

## Hardening Checklist

### Configuration

- [ ] Strong private key (generated, not imported)
- [ ] PSK enabled for sensitive deployments
- [ ] Key rotation enabled (≤24h)
- [ ] Replay window ≥64, StrictReplayProtection=true
- [ ] mTLS enabled with certificate pinning
- [ ] DERP server public keys pinned
- [ ] Cookie rate limit configured
- [ ] Handshake timeout ≤5s
- [ ] `mesh.auto_approve` off; new nodes approved one by one in the panel
- [ ] `mesh.state_file` set (approvals survive restarts)
- [ ] ACL narrowed beyond `*→*` where nodes should not all reach each other

### Deployment

- [ ] DPAPI key storage verified (Windows)
- [ ] Credential Manager backup verified
- [ ] Control plane TLS certificates valid
- [ ] DERP servers accessible, certificates valid
- [ ] Firewall: Only WireGuard UDP port + mTLS port open
- [ ] Audit logging enabled for handshakes

### Monitoring

- [ ] Key rotation events logged
- [ ] Handshake failures alerted
- [ ] Replay attacks alerted
- [ ] Certificate expiry monitored (30-day warning)
- [ ] DERP health checks
- [ ] Peer connection state changes logged

### Incident Response

- [ ] Key compromise runbook documented
- [ ] Emergency key rotation procedure tested
- [ ] Control plane CA rotation procedure
- [ ] DERP failover tested
- [ ] Forensic key extraction procedures

---

## Compliance Mapping

| Requirement | Implementation |
|-------------|----------------|
| Encryption in Transit | ChaCha20-Poly1305 (WireGuard) |
| Encryption at Rest | DPAPI (Windows), Keychain (macOS), libsecret (Linux) |
| Key Rotation | Automated, configurable (default 24h) |
| Forward Secrecy | Per-session ephemeral keys (Noise_IK) |
| Authentication | Mutual (Noise_IK + mTLS) |
| Replay Protection | 64-bit counter + sliding window |
| Access Control | Control plane ACLs, peer authorization |
| Audit Logging | Handshake, rotation, connection events |
| Certificate Management | mTLS with pinning, rotation monitoring |

---

## References

1. [WireGuard Protocol Specification](https://www.wireguard.com/protocol/)
2. [Noise Protocol Framework](https://noiseprotocol.org/)
3. [RFC 7539 - ChaCha20-Poly1305](https://tools.ietf.org/html/rfc7539)
4. [RFC 7693 - BLAKE2](https://tools.ietf.org/html/rfc7693)
5. [RFC 5869 - HKDF](https://tools.ietf.org/html/rfc5869)
6. [Tailscale Security Architecture](https://tailscale.com/blog/how-tailscale-works/)
7. [NIST SP 800-57 Key Management](https://csrc.nist.gov/publications/detail/sp/800-57-part-1/rev-5/final)

---

*Document Version: 1.0*
*Last Updated: 2026-12-09*
*Classification: Internal - Security*