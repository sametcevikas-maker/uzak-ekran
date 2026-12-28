'use client';

import { createContext, useContext, useEffect, useRef, useState, ReactNode } from 'react';
import { io, type Socket } from 'socket.io-client';
import { useAppStore } from '@/store';
import { FAST_MOVE_LABEL, FAST_MOVE_OPTIONS, markFastChannelReady } from '@/lib/mouseMoves';
import { parseRecordingStatus, recordingControl, recordingEndNotice, type RecordingStatus } from '@/lib/recordings';
import type { ConnectionState, FileTransfer, ClipboardItem } from '@/types';
import type { SynergyConfig, ScreenLayout, SynergyPeerState } from '@/lib/synergy/types';
import { deserialize, serialize, SynergyMessageType } from '@/lib/synergy/protocol';
import {
  CLIPBOARD_CHUNK,
  CLIPBOARD_SYNC,
  ChunkAssembler,
  ClipboardLoopGuard,
  MIME,
  bytesToDataUrl,
  dataUrlToBytes,
  decodeEnvelope,
  encodeEnvelope,
  frameEnvelope,
  getText,
  type ClipboardFormat,
} from '@/lib/clipboard/protocol';
import { FileTransferEngine, fileSource, type TransferInfo } from '@/lib/filetransfer/engine';
import { isFileProtocolMessage, type DirectoryListing } from '@/lib/filetransfer/protocol';
import { parseUriList } from '@/lib/filetransfer/uriList';
import { refreshComputers } from '@/hooks/useComputerList';
import { TOUCH_QUERY } from '@/hooks/useMediaQuery';
import { DISPLAY_LIST, parseDisplayList } from '@/lib/displays';
import { DEFAULT_ICE_SERVERS, iceServers } from '@/lib/iceServers';
import { withSmoothPlayback } from '@/lib/lowLatency';
import { preferStereoOpus } from '@/lib/opusSdp';
import {
  MAX_CONNECT_ATTEMPTS,
  PATH_TIMEOUT_MS,
  closeSocket,
  hasNoPathYet,
  normalizeRemoteCandidate,
  offerActionOnSignalingConnect,
} from '@/lib/signaling';

/** Largest clipboard payload sent or accepted (matches the agent default). */
const CLIPBOARD_MAX_BYTES = 16 * 1024 * 1024;
/** Data-channel message size for clipboard chunks; 16 KiB works across browsers and SCTP stacks. */
const CLIPBOARD_CHUNK_SIZE = 16 * 1024;
/** How long a closed session stays open underneath, for its last message to get through. */
const LINGER_MS = 1000;

interface WebRTCContextValue {
  peerConnections: Map<string, RTCPeerConnection>;
  dataChannels: Map<string, Map<string, RTCDataChannel>>;
  connections: Map<string, ConnectionState>;
  connect: (computerId: string, signalingUrl: string, authToken: string) => Promise<void>;
  disconnect: (computerId: string) => void;
  /** The computer's window closes: ends the session, unless a meeting still shows it. */
  closeWindow: (computerId: string) => void;
  /** A meeting begins or stops showing the computer. Ends the session when nothing else uses it. */
  setInMeeting: (computerId: string, on: boolean) => void;
  /** Starts or stops recording the computer's picture, on that computer. */
  setRecording: (computerId: string, on: boolean) => void;
  sendInput: (computerId: string, data: ArrayBuffer) => void;
  sendFile: (computerId: string, data: ArrayBuffer) => void;
  sendClipboard: (computerId: string, data: ArrayBuffer) => void;
  // File transfer methods
  sendFileStart: (computerId: string, fileName: string, fileSize: number) => void;
  sendFileChunk: (computerId: string, offset: number, chunk: Uint8Array) => void;
  sendFileEnd: (computerId: string, checksum: string) => void;
  sendFileRequest: (computerId: string, remotePath: string) => void;
  /** Sends files to the computer's incoming folder (resumable, BLAKE3 verified). */
  uploadFiles: (computerId: string, files: File[]) => void;
  /** Downloads a file from the computer by its full path. */
  downloadRemoteFile: (computerId: string, remotePath: string, name?: string) => void;
  /** Lists a folder on the computer; "" lists its drives. */
  listRemoteDirectory: (computerId: string, path: string) => Promise<DirectoryListing>;
  /** Accepts or declines a file a computer offered on its own (Explorer "Send to"). */
  acceptIncomingFile: (transferId: string) => void;
  declineIncomingFile: (transferId: string) => void;
  pauseTransfer: (transferId: string) => void;
  resumeTransfer: (transferId: string) => void;
  cancelTransfer: (transferId: string) => void;
  // Clipboard methods
  sendClipboardText: (computerId: string, text: string) => void;
  sendClipboardImage: (computerId: string, dataUrl: string) => void;
  sendClipboardFiles: (computerId: string, fileNames: string[]) => void;
  requestClipboard: (computerId: string) => void;
  /** Reads this browser's clipboard (text, HTML, PNG) and sends it to the computer. */
  sendLocalClipboard: (computerId: string) => Promise<boolean>;
  // Synergy methods
  sendSynergy: (computerId: string, data: ArrayBuffer) => void;
  sendSynergyLayout: (computerId: string, layout: ScreenLayout) => void;
  sendSynergyConfig: (computerId: string, config: SynergyConfig) => void;
}

const WebRTCContext = createContext<WebRTCContextValue | null>(null);

interface SignalingMessage {
  type: string;
  target?: string;
  peerId?: string;
  payload?: any;
}

// File transfer state per computer
interface FileTransferState {
  fileName: string;
  fileSize: number;
  receivedBytes: number;
  chunks: Uint8Array[];
  transferId: string;
}

export function WebRTCProvider({ children }: { children: ReactNode }) {
  const peerConnectionsRef = useRef<Map<string, RTCPeerConnection>>(new Map());
  const dataChannelsRef = useRef<Map<string, Map<string, RTCDataChannel>>>(new Map());
  const signalingSocketsRef = useRef<Map<string, Socket>>(new Map());
  const [connections, setConnections] = useState<Map<string, ConnectionState>>(new Map());

  // File transfer state
  const fileTransferStatesRef = useRef<Map<string, FileTransferState>>(new Map());
  // Protocol v1 transfers: one engine per computer, kept across reconnects so
  // unfinished transfers resume when the "file" channel opens again.
  const fileEnginesRef = useRef<Map<string, FileTransferEngine>>(new Map());
  const transferOwnerRef = useRef<Map<string, string>>(new Map());
  // Clipboard state: one origin id per tab, one chunk assembler per computer
  const clipboardGuardRef = useRef<ClipboardLoopGuard | null>(null);
  if (clipboardGuardRef.current === null) {
    clipboardGuardRef.current = new ClipboardLoopGuard(crypto.randomUUID());
  }
  const clipboardAssemblersRef = useRef<Map<string, ChunkAssembler>>(new Map());
  const clipboardTransferIdRef = useRef(Math.floor(Math.random() * 0xffffffff));
  // Recordings this panel saw running, by computer. Kept across reconnects: one may end in between.
  const recordingsRef = useRef<Map<string, RecordingStatus>>(new Map());

  // Store access
  const addFileTransfer = useAppStore((state) => state.addFileTransfer);
  const updateFileTransfer = useAppStore((state) => state.updateFileTransfer);
  const addClipboardItem = useAppStore((state) => state.addClipboardItem);
  const addNotification = useAppStore((state) => state.addNotification);

  const updateConnection = (computerId: string, updates: Partial<ConnectionState>) => {
    setConnections((prev) => {
      const newMap = new Map(prev);
      const current = newMap.get(computerId) || { computerId, status: 'disconnected' };
      newMap.set(computerId, { ...current, ...updates });
      return newMap;
    });
  };

  const createPeerConnection = async (computerId: string, signalingUrl: string, authToken: string, attempt = 1) => {
    const pc = new RTCPeerConnection({ iceServers: DEFAULT_ICE_SERVERS, bundlePolicy: 'max-bundle' });
    // Set before the offer: looking for ways begins with it.
    const serversToUse = iceServers();

    peerConnectionsRef.current.set(computerId, pc);
    dataChannelsRef.current.set(computerId, new Map());

    // In the field the first session after an agent restart got its answer but never found a
    // path, while the next one connected at once. So an attempt that finds none is replaced by
    // a new one here, instead of leaving that to the user. A session that was up is not: it
    // ended for another reason.
    let wasUp = false;
    const tryAgain = (reason: string): boolean => {
      if (wasUp || attempt >= MAX_CONNECT_ATTEMPTS || peerConnectionsRef.current.get(computerId) !== pc) {
        return false;
      }
      console.warn(`No path to ${computerId} on attempt ${attempt} (${reason}); trying again`);
      closeSession(computerId, pc);
      void createPeerConnection(computerId, signalingUrl, authToken, attempt + 1);
      updateConnection(computerId, { status: 'connecting', reconnecting: false });
      return true;
    };

    pc.onconnectionstatechange = () => {
      const state = pc.connectionState;
      console.log(`WebRTC connection state for ${computerId}:`, state);

      if (state === 'connected') {
        wasUp = true;
        updateConnection(computerId, { status: 'connected', reconnecting: false });
      } else if (state === 'disconnected') {
        // Consent checks missed (a busy remote PC, a Wi-Fi hiccup): this often comes back
        // by itself within seconds, so the screen stays open. The browser moves on to
        // 'failed' when it gives up, and that one closes the session.
        updateConnection(computerId, { status: 'connecting', reconnecting: true });
      } else if (state === 'failed') {
        if (tryAgain('the browser gave up')) return;
        updateConnection(computerId, { status: 'disconnected', reconnecting: false });
        // A failed session does not come back: close its signaling socket too.
        closeSession(computerId, pc);
      } else if (state === 'connecting') {
        updateConnection(computerId, { status: 'connecting' });
      }
    };

    pc.oniceconnectionstatechange = () => {
      console.log(`ICE connection state for ${computerId}:`, pc.iceConnectionState);
    };

    pc.onicecandidate = (event) => {
      if (event.candidate) {
        const socket = signalingSocketsRef.current.get(computerId);
        if (socket?.connected) {
          socket.emit('ice-candidate', {
            target: computerId,
            payload: {
              candidate: event.candidate.candidate,
              sdpMid: event.candidate.sdpMid,
              sdpMLineIndex: event.candidate.sdpMLineIndex,
            },
          });
        }
      }
    };

    pc.ondatachannel = (event) => {
      const channel = event.channel;
      const channels = dataChannelsRef.current.get(computerId);
      if (channels) {
        channels.set(channel.label, channel);
        setupDataChannel(computerId, channel);
      }
    };

    pc.ontrack = (event) => {
      console.log(`Track received for ${computerId}:`, event.track.kind);
      // Video track will be handled by the video element
    };

    // Ask for the agent's screen. Without a video m-line in our offer the
    // agent's answer cannot carry its send-only video track.
    pc.addTransceiver('video', { direction: 'recvonly' });
    // And for its sound (Opus). An agent without sound answers this section as inactive.
    pc.addTransceiver('audio', { direction: 'recvonly' });

    // Create data channels
    const inputChannel = pc.createDataChannel('input', { ordered: true });
    setupDataChannel(computerId, inputChannel);

    // Mouse moves, unordered and never resent; used once the agent greets on it.
    const moveChannel = pc.createDataChannel(FAST_MOVE_LABEL, FAST_MOVE_OPTIONS);
    setupDataChannel(computerId, moveChannel);
    // The agent opens the other channels itself and ondatachannel registers those. This one
    // only the panel opens: unregistered, no move would ever take it.
    dataChannelsRef.current.get(computerId)?.set(FAST_MOVE_LABEL, moveChannel);

    const fileChannel = pc.createDataChannel('file', { ordered: true });
    setupDataChannel(computerId, fileChannel);

    const clipboardChannel = pc.createDataChannel('clipboard', { ordered: true });
    setupDataChannel(computerId, clipboardChannel);

    // Create Synergy data channel
    const synergyChannel = pc.createDataChannel('synergy', { ordered: true });
    setupDataChannel(computerId, synergyChannel);

    // Connect to signaling server via Socket.IO
    const socketUrl = signalingUrl.replace(/\/$/, '');
    // The control plane reads the token from the Socket.IO v4 auth payload.
    // A reconnect sends the panel's current token: the one given here may
    // have expired by the time the control plane restarts.
    const socket = io(socketUrl + '/signaling', {
      auth: (cb) => cb({ token: useAppStore.getState().auth.token || authToken }),
      transports: ['websocket', 'polling'],
      reconnection: true,
      // Retries until the session is closed; one socket per session.
      reconnectionAttempts: Infinity,
      reconnectionDelay: 1000,
      reconnectionDelayMax: 5000,
      timeout: 10000,
    });

    signalingSocketsRef.current.set(computerId, socket);

    const p2pUp = () => pc.connectionState === 'connected';
    let everConnected = false;

    // The agent may send its ICE candidates a few milliseconds before its answer. The
    // browser refuses a candidate while it has no remote description, and a refused one is
    // lost: in the field that dropped the agent's Tailscale address, so a panel outside the
    // home network kept only the home router's public address and never connected.
    const pendingCandidates: RTCIceCandidateInit[] = [];
    const addRemoteCandidate = async (candidate: RTCIceCandidateInit) => {
      try {
        await pc.addIceCandidate(new RTCIceCandidate(normalizeRemoteCandidate(candidate)));
      } catch (error) {
        console.warn('Could not add ICE candidate from', computerId, error);
      }
    };
    const addPendingCandidates = async () => {
      while (pendingCandidates.length > 0) {
        await addRemoteCandidate(pendingCandidates.shift() as RTCIceCandidateInit);
      }
    };
    let offerInFlight = false;

    // Runs on every (re)connect of the signaling socket. Only the first one
    // makes an offer; see offerActionOnSignalingConnect.
    const sendOfferIfNeeded = async () => {
      if (offerInFlight) return; // that call sends on the socket once it is ready
      try {
        const action = offerActionOnSignalingConnect(pc);
        if (action === 'create') {
          offerInFlight = true;
          const servers = await serversToUse;
          if (peerConnectionsRef.current.get(computerId) !== pc) return; // closed meanwhile
          pc.setConfiguration({ ...pc.getConfiguration(), iceServers: servers });
          const offer = await pc.createOffer();
          try {
            // Stereo Opus: Chrome decodes mono unless its own description asks for stereo.
            await pc.setLocalDescription({ type: offer.type, sdp: preferStereoOpus(offer.sdp ?? '') });
          } catch (error) {
            console.warn('Stereo audio offer refused; offering the browser default', error);
            await pc.setLocalDescription(offer);
          }
        } else if (action === 'none') {
          return;
        }
        // Emitting while disconnected would be buffered and sent again next
        // to the resend on reconnect; the next "connect" sends it instead.
        const description = pc.localDescription;
        if (!socket.connected || !description) return;
        socket.emit('offer', {
          target: computerId,
          payload: {
            type: description.type,
            sdp: window.matchMedia?.(TOUCH_QUERY)?.matches ? withSmoothPlayback(description.sdp) : description.sdp,
          },
        });
      } catch (error) {
        console.error('Could not send WebRTC offer to', computerId, error);
      } finally {
        offerInFlight = false;
      }
    };

    socket.on('connect', () => {
      console.log('Socket.IO signaling connected for', computerId);
      everConnected = true;
      if (!p2pUp()) updateConnection(computerId, { status: 'connecting' });
      void sendOfferIfNeeded();
    });

    // The control plane did not pass the offer on: this account may not use the computer (any more).
    socket.on('signal-refused', (msg: SignalingMessage) => {
      if (msg.target !== computerId || p2pUp()) return;
      updateConnection(computerId, { status: 'failed', error: 'Bu bilgisayara bağlanma izniniz yok.' });
      closeSession(computerId, pc);
      void refreshComputers();
    });

    socket.on('offer', async (msg: SignalingMessage) => {
      if (!msg.payload) return;
      try {
        await pc.setRemoteDescription(new RTCSessionDescription(msg.payload));
        await addPendingCandidates();
        const answer = await pc.createAnswer();
        await pc.setLocalDescription(answer);
        socket.emit('answer', {
          target: computerId,
          payload: answer,
        });
      } catch (error) {
        console.error('Could not answer WebRTC offer from', computerId, error);
      }
    });

    socket.on('answer', async (msg: SignalingMessage) => {
      // A second answer to the same offer (it may be sent again after a
      // signaling reconnect) has nothing to apply to.
      if (!msg.payload || pc.signalingState !== 'have-local-offer') return;
      try {
        await pc.setRemoteDescription(new RTCSessionDescription(msg.payload));
      } catch (error) {
        console.error('Could not apply WebRTC answer from', computerId, error);
        return;
      }
      setTimeout(() => {
        if (hasNoPathYet(pc)) tryAgain(`none in ${PATH_TIMEOUT_MS / 1000} s`);
      }, PATH_TIMEOUT_MS);
      await addPendingCandidates();
    });

    socket.on('ice-candidate', async (msg: SignalingMessage) => {
      if (!msg.payload) return;
      if (!pc.remoteDescription) {
        pendingCandidates.push(msg.payload as RTCIceCandidateInit);
        return;
      }
      await addRemoteCandidate(msg.payload as RTCIceCandidateInit);
    });

    socket.on('peer-connected', (msg: SignalingMessage) => {
      updateConnection(computerId, { peerId: msg.peerId, status: 'connected' });
    });

    socket.on('peer-disconnected', () => {
      updateConnection(computerId, { status: 'disconnected' });
    });

    socket.on('disconnect', (reason: string) => {
      console.log('Signaling disconnected for', computerId, reason);
      // The media path is peer to peer: a control plane restart does not end it.
      if (p2pUp()) return;
      if (socket.active) {
        // Socket.IO reconnects by itself; the session is still being set up.
        updateConnection(computerId, { status: 'connecting' });
      } else {
        // The server closed the socket (for example it rejected the token).
        updateConnection(computerId, { status: 'disconnected', error: 'Signaling connection closed' });
        closeSession(computerId, pc);
      }
    });

    socket.on('connect_error', (error: Error) => {
      console.error('Signaling connection error for', computerId, error);
      // Once signaling has worked, an error is one failed reconnection
      // attempt; Socket.IO keeps retrying.
      if (everConnected) return;
      updateConnection(computerId, { status: 'failed', error: 'Signaling connection failed' });
      closeSession(computerId, pc);
    });
  };

  /**
   * Closes a computer's peer connection, data channels and signaling socket.
   * With `onlyPc`, only that session is closed: a late event of a session
   * that was already replaced must not close the new one.
   */
  const closeSession = (computerId: string, onlyPc?: RTCPeerConnection, lingerMs = 0) => {
    const pc = peerConnectionsRef.current.get(computerId);
    if (onlyPc && pc !== onlyPc) return;

    const socket = signalingSocketsRef.current.get(computerId);
    if (socket) {
      signalingSocketsRef.current.delete(computerId);
      closeSocket(socket);
    }

    const channels = dataChannelsRef.current.get(computerId);
    dataChannelsRef.current.delete(computerId);
    peerConnectionsRef.current.delete(computerId);
    const close = () => {
      channels?.forEach((channel) => channel.close());
      pc?.close();
    };
    if (lingerMs > 0 && pc) {
      pc.onconnectionstatechange = null; // this session is history for the panel
      setTimeout(close, lingerMs);
    } else {
      close();
    }
  };

  const toStoreTransfer = (computerId: string, info: TransferInfo): FileTransfer => ({
    id: info.id,
    computerId,
    fileName: info.name,
    fileSize: info.size,
    transferred: info.transferred,
    progress: info.size > 0 ? Math.min(100, (info.transferred / info.size) * 100) : info.status === 'completed' ? 100 : 0,
    speed: info.speed,
    eta: info.eta,
    status: info.status,
    direction: info.direction,
    remotePath: info.remotePath ?? info.savedAs,
    startedAt: new Date().toISOString(),
    error: info.error,
  });

  const getFileEngine = (computerId: string) => {
    let engine = fileEnginesRef.current.get(computerId);
    if (engine) return engine;
    const lastEmit = new Map<string, number>();
    engine = new FileTransferEngine({
      send: (bytes) => sendData(computerId, 'file', bytes),
      onUpdate: (info) => {
        const { fileTransfers } = useAppStore.getState();
        const existing = fileTransfers.find((t) => t.id === info.id);
        if (!existing) {
          transferOwnerRef.current.set(info.id, computerId);
          addFileTransfer(toStoreTransfer(computerId, info));
          return;
        }
        // Progress arrives per 16 KiB chunk; redraw at most ~10 times a second.
        const now = Date.now();
        const final = info.status !== 'transferring';
        if (!final && now - (lastEmit.get(info.id) ?? 0) < 100) return;
        lastEmit.set(info.id, now);
        const { startedAt, ...rest } = toStoreTransfer(computerId, info);
        updateFileTransfer(info.id, {
          ...rest,
          completedAt: info.status === 'completed' ? new Date().toISOString() : undefined,
        });
        if (info.status === 'completed' && info.direction === 'upload') {
          addNotification({
            type: 'success',
            title: 'Dosya gönderildi',
            message: info.savedAs ? `${info.name} → ${info.savedAs}` : `${info.name} gönderildi.`,
          });
        } else if (info.status === 'failed') {
          addNotification({ type: 'error', title: 'Dosya transferi başarısız', message: `${info.name}: ${info.error ?? ''}` });
        }
      },
      onIncomingOffer: (info) => {
        const computer = useAppStore.getState().computers.find((c) => c.id === computerId);
        addNotification({
          type: 'info',
          title: 'Gelen dosya',
          message: `${computer?.name ?? 'Bir bilgisayar'} ${info.name} (${Math.max(1, Math.round(info.size / 1024))} KB) göndermek istiyor. Transferler ekranından kabul edin.`,
        });
      },
      onDownloaded: (info, blob) => {
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = info.name;
        a.click();
        setTimeout(() => URL.revokeObjectURL(url), 60_000);
        addNotification({ type: 'success', title: 'Dosya İndirildi', message: `${info.name} BLAKE3 ile doğrulandı.` });
      },
    });
    fileEnginesRef.current.set(computerId, engine);
    return engine;
  };

  const engineForTransfer = (transferId: string) => {
    const computerId = transferOwnerRef.current.get(transferId);
    return computerId ? fileEnginesRef.current.get(computerId) : undefined;
  };

  const setupDataChannel = (computerId: string, channel: RTCDataChannel) => {
    // Blobs would be converted asynchronously and could reorder file chunks.
    channel.binaryType = 'arraybuffer';
    channel.onopen = () => {
      console.log(`Data channel opened: ${channel.label} for ${computerId}`);
      if (channel.label === 'file') fileEnginesRef.current.get(computerId)?.resumeAfterReconnect();
    };

    channel.onmessage = (event) => {
      if (channel.label === FAST_MOVE_LABEL) {
        // The agent's greeting: it reads moves from this channel.
        markFastChannelReady(channel);
        return;
      }
      handleDataChannelMessage(computerId, channel.label, event.data);
    };

    channel.onclose = () => {
      console.log(`Data channel closed: ${channel.label} for ${computerId}`);
      // Only forget this channel: after a reconnect the label belongs to the new session.
      const channels = dataChannelsRef.current.get(computerId);
      if (channels?.get(channel.label) === channel) channels.delete(channel.label);
    };

    channel.onerror = (error) => {
      console.error(`Data channel error (${channel.label}):`, error);
    };
  };

  // Data channel message types matching agent protocol
  enum DataChannelMessageType {
    // Input messages
    MouseMove = 0x01,
    MouseDown = 0x02,
    MouseUp = 0x03,
    MouseWheel = 0x04,
    KeyDown = 0x05,
    KeyUp = 0x06,
    TextInput = 0x07,
    Hotkey = 0x08,

    // File transfer messages
    FileStart = 0x10,
    FileChunk = 0x11,
    FileEnd = 0x12,
    FileRequest = 0x13,
    FileAck = 0x14,

    // Clipboard messages
    ClipboardText = 0x20,
    ClipboardImage = 0x21,
    ClipboardFiles = 0x22,
    ClipboardRequest = 0x23,
    ClipboardSync = 0x24,
    ClipboardChunk = 0x25,

    // From the agent: whether the picture is the screen, or Windows does not show it now;
    // then whether Remote Desktop shows that screen (the private mode)
    ScreenState = 0x31,
    // From the agent: see lib/recordings
    RecordingState = 0x35,
  }

  const handleDataChannelMessage = (computerId: string, label: string, data: any) => {
    // Convert data to ArrayBuffer if needed
    let buffer: ArrayBuffer;
    if (data instanceof ArrayBuffer) {
      buffer = data;
    } else if (data instanceof Blob) {
      // Handle blob by converting to array buffer - async
      data.arrayBuffer().then((buf) => handleDataChannelMessage(computerId, label, buf));
      return;
    } else if (data instanceof Uint8Array) {
      buffer = data.buffer.slice(data.byteOffset, data.byteOffset + data.byteLength) as ArrayBuffer;
    } else {
      return;
    }

    if (buffer.byteLength < 1) return;

    const view = new DataView(buffer);
    const msgType = view.getUint8(0);

    switch (label) {
      case 'input':
        if (msgType === DataChannelMessageType.ScreenState && buffer.byteLength > 1) {
          updateConnection(computerId, {
            screenAvailable: view.getUint8(1) !== 0,
            inRemoteDesktop: buffer.byteLength > 2 && view.getUint8(2) !== 0,
          });
          break;
        }
        if (msgType === DataChannelMessageType.RecordingState) {
          handleRecordingStatus(computerId, parseRecordingStatus(new Uint8Array(buffer, 1)));
            break;
          }
        if (msgType === DISPLAY_LIST) {
          const list = parseDisplayList(new Uint8Array(buffer, 1));
          if (list) updateConnection(computerId, { displays: list.displays, shownDisplay: list.shown });
          break;
        }
        // Handle input acknowledgment or response
        console.log(`Input response from ${computerId}:`, msgType);
        break;
      case 'file':
        if (isFileProtocolMessage(msgType)) getFileEngine(computerId).handle(new Uint8Array(buffer));
        else handleFileMessage(computerId, msgType, new Uint8Array(buffer, 1));
        break;
      case 'clipboard':
        handleClipboardMessage(computerId, msgType, new Uint8Array(buffer, 1));
        break;
      case 'synergy':
        handleSynergyMessage(computerId, new Uint8Array(buffer));
        break;
    }
  };

  const handleRecordingStatus = (computerId: string, recording: RecordingStatus | null) => {
    if (!recording) return;
    updateConnection(computerId, { recording });
    const known = recordingsRef.current.get(computerId);
    if (recording.on) {
      recordingsRef.current.set(computerId, recording);
    } else if (known) {
      recordingsRef.current.delete(computerId);
      if (known.number === recording.number) notifyRecordingEnd(computerId, recording);
    }
  };

  const notifyRecordingEnd = (computerId: string, recording: RecordingStatus) => {
    const { computers, selectedComputerId, privateComputerId, setActiveView } = useAppStore.getState();
    const name = computers.find((c) => c.id === computerId)?.name ?? computerId;
    addNotification({
      ...recordingEndNotice(recording, name),
      // The remote screen would cover the page.
      action: selectedComputerId || privateComputerId
        ? undefined
        : { label: 'Kayıtlara git', onClick: () => setActiveView('recordings') },
    });
  };

  const setRecording = (computerId: string, on: boolean) => sendData(computerId, 'input', recordingControl(on));

  const handleSynergyMessage = (computerId: string, data: Uint8Array) => {
    try {
      const result = deserialize(data);
      if (!result) return;

      const { type, payload, messageId } = result;
      const parsedPayload = JSON.parse(payload);

      console.log(`Synergy message from ${computerId}:`, SynergyMessageType[type], parsedPayload);

      // Update store based on message type
      switch (type) {
        case SynergyMessageType.CursorPosition: {
          // Update peer cursor position
          useAppStore.setState((state) => ({
            synergyPeers: state.synergyPeers.map((p): SynergyPeerState =>
              p.computerId === computerId
                ? { ...p, cursorPosition: { x: parsedPayload.x, y: parsedPayload.y }, lastSeen: Date.now() }
                : p
            ),
          }));
          break;
        }
        case SynergyMessageType.ScreenSwitch: {
          // Update layout with new current screen
          const currentLayout = useAppStore.getState().synergyLayout;
          if (currentLayout) {
            useAppStore.setState({
              synergyLayout: {
                ...currentLayout,
                // Not a layout edit: keep the version so the agent's next layout still applies.
                currentScreenId: parsedPayload.toScreenId,
              },
            });
          }
          break;
        }
        case SynergyMessageType.LayoutSync: {
          // Update layout from peer
          // The agent saves a layout with a higher version; an older one is stale.
          const incoming = parsedPayload.layout as ScreenLayout | undefined;
          const current = useAppStore.getState().synergyLayout;
          if (incoming && (!current || incoming.version >= current.version)) {
            useAppStore.setState({ synergyLayout: incoming });
          }
          break;
        }
        case SynergyMessageType.ConfigUpdate: {
          // Update config from peer
          if (parsedPayload.config) {
            useAppStore.setState({ synergyConfig: parsedPayload.config });
          }
          break;
        }
        case SynergyMessageType.Heartbeat: {
          // Update peer last seen
          useAppStore.setState((state) => ({
            synergyPeers: state.synergyPeers.map((p): SynergyPeerState =>
              p.computerId === computerId
                ? { ...p, lastSeen: parsedPayload.timestamp }
                : p
            ),
          }));
          break;
        }
      }
    } catch (e) {
      console.error('Failed to handle Synergy message:', e);
    }
  };

  const handleFileMessage = (computerId: string, msgType: number, payload: Uint8Array) => {
    const state = fileTransferStatesRef.current.get(computerId);
    const decoder = new TextDecoder();

    switch (msgType) {
      case DataChannelMessageType.FileStart: {
        // Payload: [fileNameLength(2), fileName, fileSize(8)]
        const nameLen = new DataView(payload.buffer, payload.byteOffset, 2).getUint16(0, true);
        const fileName = decoder.decode(payload.slice(2, 2 + nameLen));
        const fileSize = new DataView(payload.buffer, payload.byteOffset + 2 + nameLen, 8).getBigUint64(0, true);

        console.log(`File transfer started: ${fileName} (${fileSize} bytes)`);

        const transferId = crypto.randomUUID();
        fileTransferStatesRef.current.set(computerId, {
          fileName,
          fileSize: Number(fileSize),
          receivedBytes: 0,
          chunks: [],
          transferId,
        });

        // Create file transfer entry in store
        addFileTransfer({
          id: transferId,
          computerId,
          fileName,
          fileSize: Number(fileSize),
          progress: 0,
          speed: 0,
          status: 'transferring',
          direction: 'download',
          startedAt: new Date().toISOString(),
        });

        // Send ACK
        sendData(computerId, 'file', new Uint8Array([DataChannelMessageType.FileAck]));
        break;
      }

      case DataChannelMessageType.FileChunk: {
        if (!state) return;

        // Payload: [offset(8), data...]
        const offset = new DataView(payload.buffer, payload.byteOffset, 8).getBigUint64(0, true);
        const chunkData = payload.slice(8);

        state.chunks.push(chunkData);
        state.receivedBytes += chunkData.length;

        const progress = (state.receivedBytes / state.fileSize) * 100;

        updateFileTransfer(state.transferId, {
          progress: Math.min(progress, 100),
        });

        // Send ACK
        sendData(computerId, 'file', new Uint8Array([DataChannelMessageType.FileAck]));
        break;
      }

      case DataChannelMessageType.FileEnd: {
        if (!state) return;

        // Payload: checksum (32 bytes for SHA-256)
        const checksum = Array.from(payload).map(b => b.toString(16).padStart(2, '0')).join('');

        // Combine all chunks
        const totalSize = state.chunks.reduce((sum, c) => sum + c.length, 0);
        const fullData = new Uint8Array(totalSize);
        let offset = 0;
        for (const chunk of state.chunks) {
          fullData.set(chunk, offset);
          offset += chunk.length;
        }

        // Create blob and trigger download
        const blob = new Blob([fullData]);
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = state.fileName;
        a.click();
        URL.revokeObjectURL(url);

        console.log(`File transfer completed: ${state.fileName}`);

        updateFileTransfer(state.transferId, {
          progress: 100,
          status: 'completed',
          completedAt: new Date().toISOString(),
        });

        addNotification({
          type: 'success',
          title: 'Dosya İndirildi',
          message: `${state.fileName} başarıyla indirildi.`,
        });

        // Cleanup
        fileTransferStatesRef.current.delete(computerId);
        break;
      }

      case DataChannelMessageType.FileAck: {
        // Handle ACK for sent chunks
        console.log('File ACK received');
        break;
      }
    }
  };

  const applyClipboardPayload = (computerId: string, payload: Uint8Array) => {
    const envelope = decodeEnvelope(payload, CLIPBOARD_MAX_BYTES);
    if (!envelope) {
      console.warn('Malformed clipboard message ignored');
      return;
    }
    if (!clipboardGuardRef.current!.acceptRemote(envelope)) return;

    const uriList = getText(envelope, MIME.fileList);
    const files = uriList ? parseUriList(uriList) : [];
    if (files.length > 0) {
      addClipboardItem({
        id: crypto.randomUUID(),
        type: 'files',
        content: files.map((f) => f.name).join('\n'),
        files,
        timestamp: new Date().toISOString(),
        sourceComputerId: computerId,
        synced: true,
      });
      addNotification({
        type: 'info',
        title: 'Dosyalar kopyalandı',
        message: `${files.length} dosya bilgisayarda kopyalandı; Pano ekranından indirebilirsiniz.`,
      });
      return;
    }

    const text = getText(envelope, MIME.text);
    const html = getText(envelope, MIME.html);
    const png = envelope.formats.find((f) => f.mime === MIME.png);
    const imageUrl = png ? bytesToDataUrl(png.data, MIME.png) : null;
    if (text === null && !imageUrl) return;

    addClipboardItem({
      id: crypto.randomUUID(),
      type: imageUrl && !text ? 'image' : 'text',
      content: text ?? imageUrl!,
      html: html ?? undefined,
      imageUrl: imageUrl && text ? imageUrl : undefined,
      secret: envelope.secret || undefined,
      timestamp: new Date().toISOString(),
      sourceComputerId: computerId,
      synced: true,
    });

    // Read settings at call time: this handler is captured by the data channel.
    const { settings } = useAppStore.getState();
    if (settings.clipboardSync && !envelope.secret) {
      void writeBrowserClipboard(text, html, png?.data ?? null);
    }

    addNotification({
      type: 'info',
      title: 'Pano Senkronize Edildi',
      message: envelope.secret
        ? 'Gizli olarak işaretli içerik alındı (geçmişe kaydedilmez)'
        : imageUrl && !text
          ? 'Görsel panoya geldi'
          : `Metin panoya geldi (${text?.length ?? 0} karakter)`,
    });
  };

  /** Writes to this browser's clipboard. Fails silently when the tab has no focus. */
  const writeBrowserClipboard = async (text: string | null, html: string | null, png: Uint8Array | null) => {
    try {
      if (typeof ClipboardItem !== 'undefined' && navigator.clipboard?.write) {
        const parts: Record<string, Blob> = {};
        if (text !== null) parts[MIME.text] = new Blob([text], { type: MIME.text });
        if (html !== null) parts[MIME.html] = new Blob([html], { type: MIME.html });
        if (png) parts[MIME.png] = new Blob([png as BlobPart], { type: MIME.png });
        await navigator.clipboard.write([new ClipboardItem(parts)]);
      } else if (text !== null) {
        await navigator.clipboard.writeText(text);
      }
    } catch (error) {
      // Browsers only allow clipboard writes while the page has focus.
      console.debug('Browser clipboard not updated:', error);
    }
  };

  const sendClipboardFormats = (computerId: string, formats: ClipboardFormat[]) => {
    const total = formats.reduce((n, f) => n + f.data.byteLength, 0);
    if (formats.length === 0) return false;
    if (total > CLIPBOARD_MAX_BYTES) {
      addNotification({ type: 'warning', title: 'Pano gönderilemedi', message: 'İçerik 16 MB sınırını aşıyor.' });
      return false;
    }
    const guard = clipboardGuardRef.current!;
    const payload = encodeEnvelope({ origin: guard.origin, seq: guard.nextSeq(), secret: false, formats });
    clipboardTransferIdRef.current = (clipboardTransferIdRef.current + 1) >>> 0;
    for (const message of frameEnvelope(payload, CLIPBOARD_CHUNK_SIZE, clipboardTransferIdRef.current)) {
      sendData(computerId, 'clipboard', message);
    }
    return true;
  };

  const sendLocalClipboard = async (computerId: string): Promise<boolean> => {
    const encoder = new TextEncoder();
    const formats: ClipboardFormat[] = [];
    try {
      if (navigator.clipboard?.read) {
        const items = await navigator.clipboard.read();
        for (const item of items) {
          for (const mime of [MIME.text, MIME.html, MIME.png]) {
            if (!item.types.includes(mime) || formats.some((f) => f.mime === mime)) continue;
            const blob = await item.getType(mime);
            const data = mime === MIME.png ? new Uint8Array(await blob.arrayBuffer()) : encoder.encode(await blob.text());
            formats.push({ mime, data });
          }
        }
      } else {
        const text = await navigator.clipboard.readText();
        if (text) formats.push({ mime: MIME.text, data: encoder.encode(text) });
      }
    } catch (error) {
      console.warn('Clipboard read failed:', error);
      addNotification({
        type: 'error',
        title: 'Pano okunamadı',
        message: 'Tarayıcı panoya erişim izni vermedi.',
      });
      return false;
    }
    if (formats.length === 0) {
      addNotification({ type: 'info', title: 'Panoda gönderilecek bir şey yok', message: 'Metin ya da görsel kopyalayıp yeniden deneyin.', key: 'clipboard-empty' });
    }
    return sendClipboardFormats(computerId, formats);
  };

  const handleClipboardMessage = (computerId: string, msgType: number, payload: Uint8Array) => {
    const decoder = new TextDecoder();

    switch (msgType) {
      case DataChannelMessageType.ClipboardSync: {
        applyClipboardPayload(computerId, payload);
        break;
      }

      case DataChannelMessageType.ClipboardChunk: {
        let assembler = clipboardAssemblersRef.current.get(computerId);
        if (!assembler) {
          assembler = new ChunkAssembler(CLIPBOARD_MAX_BYTES);
          clipboardAssemblersRef.current.set(computerId, assembler);
        }
        const complete = assembler.add(payload);
        if (complete) applyClipboardPayload(computerId, complete);
        break;
      }

      case DataChannelMessageType.ClipboardText: {
        const text = decoder.decode(payload);
        console.log('Clipboard text received:', text.substring(0, 100));

        addClipboardItem({
          id: crypto.randomUUID(),
          type: 'text',
          content: text,
          timestamp: new Date().toISOString(),
          sourceComputerId: computerId,
          synced: true,
        });

        addNotification({
          type: 'info',
          title: 'Pano Senkronize Edildi',
          message: `Metin panoya kopyalandı (${text.length} karakter)`,
        });
        break;
      }

      case DataChannelMessageType.ClipboardImage: {
        // Payload is base64 encoded image data
        const dataUrl = decoder.decode(payload);
        console.log('Clipboard image received:', dataUrl.substring(0, 100));

        addClipboardItem({
          id: crypto.randomUUID(),
          type: 'image',
          content: dataUrl,
          timestamp: new Date().toISOString(),
          sourceComputerId: computerId,
          synced: true,
        });

        addNotification({
          type: 'info',
          title: 'Pano Senkronize Edildi',
          message: 'Görsel panoya kopyalandı',
        });
        break;
      }

      case DataChannelMessageType.ClipboardFiles: {
        const text = decoder.decode(payload);
        const fileNames = text.split('\n').filter(f => f.length > 0);
        console.log('Clipboard files received:', fileNames);

        addClipboardItem({
          id: crypto.randomUUID(),
          type: 'files',
          content: text,
          timestamp: new Date().toISOString(),
          sourceComputerId: computerId,
          synced: true,
        });

        addNotification({
          type: 'info',
          title: 'Pano Senkronize Edildi',
          message: `${fileNames.length} dosya panoya kopyalandı`,
        });
        break;
      }

      case DataChannelMessageType.ClipboardRequest: {
        console.log('Clipboard request received from', computerId);
        // Could respond with current clipboard content
        break;
      }
    }
  };

  const connect = async (computerId: string, signalingUrl: string, authToken: string) => {
    const existing = peerConnectionsRef.current.get(computerId);
    // A session that dropped for a moment is left to recover; a new one would start over.
    if (existing?.connectionState === 'connected' || existing?.connectionState === 'disconnected') {
      return;
    }

    // An unfinished earlier attempt is replaced, not left running next to the new one.
    closeSession(computerId);
    // How the previous session ended is history: the window opens now, and closes itself when
    // it finds "disconnected" here.
    updateConnection(computerId, {
      status: 'connecting',
      reconnecting: false,
      error: undefined,
      screenAvailable: undefined,
      inRemoteDesktop: undefined,
      recording: undefined,
      displays: undefined,
      shownDisplay: undefined,
    });
    await createPeerConnection(computerId, signalingUrl, authToken);
  };

  // Computers that a meeting shows: their session goes on without a window.
  const inMeetingRef = useRef(new Set<string>());

  const closeWindow = (computerId: string) => {
    if (!inMeetingRef.current.has(computerId)) disconnect(computerId);
    else if (recordingsRef.current.has(computerId)) setRecording(computerId, false);
  };

  const setInMeeting = (computerId: string, on: boolean) => {
    if (on) inMeetingRef.current.add(computerId);
    else if (inMeetingRef.current.delete(computerId) && useAppStore.getState().selectedComputerId !== computerId) disconnect(computerId);
  };

  const disconnect = (computerId: string) => {
    // Closing the window ends its recording; the agent would wait two minutes for a viewer.
    const recording = recordingsRef.current.get(computerId);
    if (recording) setRecording(computerId, false);
    closeSession(computerId, undefined, recording ? LINGER_MS : 0);
    updateConnection(computerId, { status: 'disconnected' });
  };

  // Close every session (and its signaling socket) when the provider goes away.
  useEffect(() => {
    const peerConnections = peerConnectionsRef.current;
    const sockets = signalingSocketsRef.current;
    return () => {
      const computerIds = new Set(Array.from(peerConnections.keys()).concat(Array.from(sockets.keys())));
      computerIds.forEach((computerId) => closeSession(computerId));
    };
    // closeSession only reads refs.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const sendData = (computerId: string, label: string, data: ArrayBuffer | Uint8Array) => {
    const channels = dataChannelsRef.current.get(computerId);
    const channel = channels?.get(label);
    if (channel?.readyState === 'open') {
      // Send the view itself: a Uint8Array may cover only part of its buffer.
      if (data instanceof Uint8Array) {
        channel.send(data as Uint8Array<ArrayBuffer>);
      } else {
        channel.send(data);
      }
    }
  };

  const sendInput = (computerId: string, data: ArrayBuffer) => sendData(computerId, 'input', data);
  const sendFile = (computerId: string, data: ArrayBuffer) => sendData(computerId, 'file', data);
  const sendClipboard = (computerId: string, data: ArrayBuffer) => sendData(computerId, 'clipboard', data);

  // File transfer methods
  const sendFileStart = (computerId: string, fileName: string, fileSize: number) => {
    const encoder = new TextEncoder();
    const nameBytes = encoder.encode(fileName);
    const buffer = new ArrayBuffer(1 + 2 + nameBytes.length + 8);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.FileStart);
    view.setUint16(1, nameBytes.length, true);
    new Uint8Array(buffer, 3, nameBytes.length).set(nameBytes);
    view.setBigUint64(3 + nameBytes.length, BigInt(fileSize), true);
    sendData(computerId, 'file', buffer);
  };

  const sendFileChunk = (computerId: string, offset: number, chunk: Uint8Array) => {
    const buffer = new ArrayBuffer(1 + 8 + chunk.length);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.FileChunk);
    view.setBigUint64(1, BigInt(offset), true);
    new Uint8Array(buffer, 9, chunk.length).set(chunk);
    sendData(computerId, 'file', buffer);
  };

  const sendFileEnd = (computerId: string, checksum: string) => {
    const buffer = new ArrayBuffer(1 + checksum.length);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.FileEnd);
    for (let i = 0; i < checksum.length; i++) {
      view.setUint8(1 + i, parseInt(checksum[i], 16));
    }
    sendData(computerId, 'file', buffer);
  };

  const sendFileRequest = (computerId: string, remotePath: string) => {
    const encoder = new TextEncoder();
    const pathBytes = encoder.encode(remotePath);
    const buffer = new ArrayBuffer(1 + pathBytes.length);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.FileRequest);
    new Uint8Array(buffer, 1, pathBytes.length).set(pathBytes);
    sendData(computerId, 'file', buffer);
  };

  // Clipboard methods
  const sendClipboardText = (computerId: string, text: string) => {
    sendClipboardFormats(computerId, [{ mime: MIME.text, data: new TextEncoder().encode(text) }]);
  };

  const sendClipboardImage = (computerId: string, dataUrl: string) => {
    // The agent accepts PNG; browsers put images on the clipboard as PNG.
    sendClipboardFormats(computerId, [{ mime: MIME.png, data: dataUrlToBytes(dataUrl) }]);
  };

  const sendClipboardFiles = (computerId: string, fileNames: string[]) => {
    const text = fileNames.join('\n');
    const encoder = new TextEncoder();
    const textBytes = encoder.encode(text);
    const buffer = new ArrayBuffer(1 + textBytes.length);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.ClipboardFiles);
    new Uint8Array(buffer, 1, textBytes.length).set(textBytes);
    sendData(computerId, 'clipboard', buffer);
  };

  const requestClipboard = (computerId: string) => {
    sendData(computerId, 'clipboard', new Uint8Array([DataChannelMessageType.ClipboardRequest]));
  };

  const value = {
    peerConnections: peerConnectionsRef.current,
    dataChannels: dataChannelsRef.current,
    connections,
    connect,
    disconnect,
    closeWindow,
    setInMeeting,
    setRecording,
    sendInput,
    sendFile,
    sendClipboard,
    // File transfer
    sendFileStart,
    sendFileChunk,
    sendFileEnd,
    sendFileRequest,
    uploadFiles: (computerId: string, files: File[]) => {
      const engine = getFileEngine(computerId);
      for (const file of files) engine.upload(fileSource(file));
    },
    downloadRemoteFile: (computerId: string, remotePath: string, name?: string) => {
      getFileEngine(computerId).download(remotePath, name);
    },
    listRemoteDirectory: (computerId: string, path: string) => getFileEngine(computerId).list(path),
    acceptIncomingFile: (transferId: string) => engineForTransfer(transferId)?.acceptIncoming(transferId),
    declineIncomingFile: (transferId: string) => engineForTransfer(transferId)?.declineIncoming(transferId),
    pauseTransfer: (transferId: string) => engineForTransfer(transferId)?.pause(transferId),
    resumeTransfer: (transferId: string) => engineForTransfer(transferId)?.resume(transferId),
    cancelTransfer: (transferId: string) => engineForTransfer(transferId)?.cancel(transferId),
    // Clipboard
    sendClipboardText,
    sendClipboardImage,
    sendClipboardFiles,
    requestClipboard,
    sendLocalClipboard,
    // Synergy
    sendSynergy: (computerId: string, data: ArrayBuffer) => sendData(computerId, 'synergy', data),
    // The agent only accepts framed Synergy v2 messages (version, type, length, message id).
    sendSynergyLayout: (computerId: string, layout: ScreenLayout) => {
      sendData(computerId, 'synergy', serialize(SynergyMessageType.LayoutSync, { layout }));
    },
    sendSynergyConfig: (computerId: string, config: SynergyConfig) => {
      sendData(computerId, 'synergy', serialize(SynergyMessageType.ConfigUpdate, { config }));
    },
  };

  return (
    <WebRTCContext.Provider value={value}>
      {children}
    </WebRTCContext.Provider>
  );
}

export function useWebRTC() {
  const context = useContext(WebRTCContext);
  if (!context) {
    throw new Error('useWebRTC must be used within a WebRTCProvider');
  }
  return context;
}