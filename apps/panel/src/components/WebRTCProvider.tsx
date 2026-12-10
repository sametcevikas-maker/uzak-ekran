'use client';

import { createContext, useContext, useEffect, useRef, useState, ReactNode } from 'react';
import io from 'socket.io-client';
type Socket = ReturnType<typeof io>;
import { useAppStore } from '@/store';
import type { ConnectionState, FileTransfer, ClipboardItem } from '@/types';
import type { SynergyConfig, ScreenLayout, SynergyPeerState } from '@/lib/synergy/types';
import { deserialize, SynergyMessageType } from '@/lib/synergy/protocol';

interface WebRTCContextValue {
  peerConnections: Map<string, RTCPeerConnection>;
  dataChannels: Map<string, Map<string, RTCDataChannel>>;
  connections: Map<string, ConnectionState>;
  connect: (computerId: string, signalingUrl: string, authToken: string) => Promise<void>;
  disconnect: (computerId: string) => void;
  sendInput: (computerId: string, data: ArrayBuffer) => void;
  sendFile: (computerId: string, data: ArrayBuffer) => void;
  sendClipboard: (computerId: string, data: ArrayBuffer) => void;
  requestScreenshot: (computerId: string) => void;
  toggleFullscreen: (computerId: string) => void;
  setQuality: (computerId: string, quality: 'low' | 'medium' | 'high') => void;
  // File transfer methods
  sendFileStart: (computerId: string, fileName: string, fileSize: number) => void;
  sendFileChunk: (computerId: string, offset: number, chunk: Uint8Array) => void;
  sendFileEnd: (computerId: string, checksum: string) => void;
  sendFileRequest: (computerId: string, remotePath: string) => void;
  // Clipboard methods
  sendClipboardText: (computerId: string, text: string) => void;
  sendClipboardImage: (computerId: string, dataUrl: string) => void;
  sendClipboardFiles: (computerId: string, fileNames: string[]) => void;
  requestClipboard: (computerId: string) => void;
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

interface ClipboardTransferState {
  type: 'text' | 'image' | 'files';
  data: string;
  transferId: string;
}

export function WebRTCProvider({ children }: { children: ReactNode }) {
  const peerConnectionsRef = useRef<Map<string, RTCPeerConnection>>(new Map());
  const dataChannelsRef = useRef<Map<string, Map<string, RTCDataChannel>>>(new Map());
  const signalingSocketsRef = useRef<Map<string, Socket>>(new Map());
  const [connections, setConnections] = useState<Map<string, ConnectionState>>(new Map());

  // File transfer state
  const fileTransferStatesRef = useRef<Map<string, FileTransferState>>(new Map());
  // Clipboard state
  const clipboardStatesRef = useRef<Map<string, ClipboardTransferState>>(new Map());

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

  const createPeerConnection = async (computerId: string, signalingUrl: string, authToken: string) => {
    const pc = new RTCPeerConnection({
      iceServers: [
        { urls: 'stun:stun.l.google.com:19302' },
        { urls: 'stun:stun1.l.google.com:19302' },
      ],
      bundlePolicy: 'max-bundle',
    });

    peerConnectionsRef.current.set(computerId, pc);
    dataChannelsRef.current.set(computerId, new Map());

    pc.onconnectionstatechange = () => {
      const state = pc.connectionState;
      console.log(`WebRTC connection state for ${computerId}:`, state);

      if (state === 'connected') {
        updateConnection(computerId, { status: 'connected' });
      } else if (state === 'disconnected' || state === 'failed') {
        updateConnection(computerId, { status: 'disconnected' });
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

    // Create data channels
    const inputChannel = pc.createDataChannel('input', { ordered: true });
    setupDataChannel(computerId, inputChannel);

    const fileChannel = pc.createDataChannel('file', { ordered: true });
    setupDataChannel(computerId, fileChannel);

    const clipboardChannel = pc.createDataChannel('clipboard', { ordered: true });
    setupDataChannel(computerId, clipboardChannel);

    // Create Synergy data channel
    const synergyChannel = pc.createDataChannel('synergy', { ordered: true });
    setupDataChannel(computerId, synergyChannel);

    // Connect to signaling server via Socket.IO
    const socketUrl = signalingUrl.replace(/\/$/, '');
    // socket.io-client v2 has no `auth` option, so the token goes in the query.
    const socket = io(socketUrl + '/signaling', {
      query: { token: authToken },
      transports: ['websocket', 'polling'],
      reconnection: true,
      reconnectionAttempts: 10,
      reconnectionDelay: 1000,
      reconnectionDelayMax: 5000,
      timeout: 10000,
    });

    signalingSocketsRef.current.set(computerId, socket);

    socket.on('connect', async () => {
      console.log('Socket.IO signaling connected for', computerId);
      updateConnection(computerId, { status: 'connecting' });

      // Create offer
      const offer = await pc.createOffer();
      await pc.setLocalDescription(offer);

      socket.emit('offer', {
        target: computerId,
        payload: offer,
      });
    });

    socket.on('offer', async (msg: SignalingMessage) => {
      if (msg.payload) {
        await pc.setRemoteDescription(new RTCSessionDescription(msg.payload));
        const answer = await pc.createAnswer();
        await pc.setLocalDescription(answer);
        socket.emit('answer', {
          target: computerId,
          payload: answer,
        });
      }
    });

    socket.on('answer', async (msg: SignalingMessage) => {
      if (msg.payload) {
        await pc.setRemoteDescription(new RTCSessionDescription(msg.payload));
      }
    });

    socket.on('ice-candidate', async (msg: SignalingMessage) => {
      if (msg.payload) {
        await pc.addIceCandidate(new RTCIceCandidate(msg.payload));
      }
    });

    socket.on('peer-connected', (msg: SignalingMessage) => {
      updateConnection(computerId, { peerId: msg.peerId, status: 'connected' });
    });

    socket.on('peer-disconnected', () => {
      updateConnection(computerId, { status: 'disconnected' });
    });

    socket.on('disconnect', (reason: string) => {
      console.log('Signaling disconnected for', computerId, reason);
      updateConnection(computerId, { status: 'disconnected' });
    });

    socket.on('connect_error', (error: Error) => {
      console.error('Signaling connection error for', computerId, error);
      updateConnection(computerId, { status: 'failed', error: 'Signaling connection failed' });
    });
  };

  const setupDataChannel = (computerId: string, channel: RTCDataChannel) => {
    channel.onopen = () => {
      console.log(`Data channel opened: ${channel.label} for ${computerId}`);
    };

    channel.onmessage = (event) => {
      handleDataChannelMessage(computerId, channel.label, event.data);
    };

    channel.onclose = () => {
      console.log(`Data channel closed: ${channel.label} for ${computerId}`);
      const channels = dataChannelsRef.current.get(computerId);
      channels?.delete(channel.label);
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
        // Handle input acknowledgment or response
        console.log(`Input response from ${computerId}:`, msgType);
        break;
      case 'file':
        handleFileMessage(computerId, msgType, new Uint8Array(buffer, 1));
        break;
      case 'clipboard':
        handleClipboardMessage(computerId, msgType, new Uint8Array(buffer, 1));
        break;
      case 'synergy':
        handleSynergyMessage(computerId, new Uint8Array(buffer));
        break;
    }
  };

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
                currentScreenId: parsedPayload.toScreenId,
                version: currentLayout.version + 1,
              },
            });
          }
          break;
        }
        case SynergyMessageType.LayoutSync: {
          // Update layout from peer
          if (parsedPayload.layout) {
            useAppStore.setState({ synergyLayout: parsedPayload.layout });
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

  const handleClipboardMessage = (computerId: string, msgType: number, payload: Uint8Array) => {
    const decoder = new TextDecoder();

    switch (msgType) {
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
    if (existing?.connectionState === 'connected') {
      return;
    }

    await createPeerConnection(computerId, signalingUrl, authToken);
  };

  const disconnect = (computerId: string) => {
    const pc = peerConnectionsRef.current.get(computerId);
    if (pc) {
      pc.close();
      peerConnectionsRef.current.delete(computerId);
    }

    const channels = dataChannelsRef.current.get(computerId);
    channels?.forEach((channel) => channel.close());
    dataChannelsRef.current.delete(computerId);

    updateConnection(computerId, { status: 'disconnected' });
  };

  const sendData = (computerId: string, label: string, data: ArrayBuffer | Uint8Array) => {
    const channels = dataChannelsRef.current.get(computerId);
    const channel = channels?.get(label);
    if (channel?.readyState === 'open') {
      // RTCDataChannel.send() accepts ArrayBuffer or ArrayBufferView
      const buffer = data instanceof Uint8Array ? data.buffer : data;
      // Use send with ArrayBuffer directly
      channel.send(buffer as ArrayBuffer);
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
    const encoder = new TextEncoder();
    const textBytes = encoder.encode(text);
    const buffer = new ArrayBuffer(1 + textBytes.length);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.ClipboardText);
    new Uint8Array(buffer, 1, textBytes.length).set(textBytes);
    sendData(computerId, 'clipboard', buffer);
  };

  const sendClipboardImage = (computerId: string, dataUrl: string) => {
    const encoder = new TextEncoder();
    const dataBytes = encoder.encode(dataUrl);
    const buffer = new ArrayBuffer(1 + dataBytes.length);
    const view = new DataView(buffer);
    view.setUint8(0, DataChannelMessageType.ClipboardImage);
    new Uint8Array(buffer, 1, dataBytes.length).set(dataBytes);
    sendData(computerId, 'clipboard', buffer);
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

  const requestScreenshot = (computerId: string) => {
    const channels = dataChannelsRef.current.get(computerId);
    const channel = channels?.get('input');
    if (channel?.readyState === 'open') {
      channel.send(new Uint8Array([0xFF, 0x00])); // Screenshot request opcode
    }
  };

  const toggleFullscreen = (computerId: string) => {
    // Send fullscreen toggle via input channel
    const channels = dataChannelsRef.current.get(computerId);
    const channel = channels?.get('input');
    if (channel?.readyState === 'open') {
      channel.send(new Uint8Array([0xFE, 0x01])); // Fullscreen toggle opcode
    }
  };

  const setQuality = (computerId: string, quality: 'low' | 'medium' | 'high') => {
    const pc = peerConnectionsRef.current.get(computerId);
    if (!pc) return;

    // Adjust video quality by modifying sender parameters
    const senders = pc.getSenders();
    const videoSender = senders.find((s) => s.track?.kind === 'video');
    if (videoSender) {
      const params = videoSender.getParameters();
      params.encodings = params.encodings || [{}];

      switch (quality) {
        case 'low':
          params.encodings[0].maxBitrate = 1_000_000;
          params.encodings[0].maxFramerate = 15;
          break;
        case 'medium':
          params.encodings[0].maxBitrate = 5_000_000;
          params.encodings[0].maxFramerate = 30;
          break;
        case 'high':
          params.encodings[0].maxBitrate = 20_000_000;
          params.encodings[0].maxFramerate = 60;
          break;
      }

      videoSender.setParameters(params);
    }
  };

  const value = {
    peerConnections: peerConnectionsRef.current,
    dataChannels: dataChannelsRef.current,
    connections,
    connect,
    disconnect,
    sendInput,
    sendFile,
    sendClipboard,
    requestScreenshot,
    toggleFullscreen,
    setQuality,
    // File transfer
    sendFileStart,
    sendFileChunk,
    sendFileEnd,
    sendFileRequest,
    // Clipboard
    sendClipboardText,
    sendClipboardImage,
    sendClipboardFiles,
    requestClipboard,
    // Synergy
    sendSynergy: (computerId: string, data: ArrayBuffer) => sendData(computerId, 'synergy', data),
    sendSynergyLayout: (computerId: string, layout: ScreenLayout) => {
      const encoder = new TextEncoder();
      const layoutBytes = encoder.encode(JSON.stringify({ layout }));
      const buffer = new ArrayBuffer(1 + layoutBytes.length);
      const view = new DataView(buffer);
      view.setUint8(0, SynergyMessageType.LayoutSync);
      new Uint8Array(buffer, 1, layoutBytes.length).set(layoutBytes);
      sendData(computerId, 'synergy', buffer);
    },
    sendSynergyConfig: (computerId: string, config: SynergyConfig) => {
      const encoder = new TextEncoder();
      const configBytes = encoder.encode(JSON.stringify({ config }));
      const buffer = new ArrayBuffer(1 + configBytes.length);
      const view = new DataView(buffer);
      view.setUint8(0, SynergyMessageType.ConfigUpdate);
      new Uint8Array(buffer, 1, configBytes.length).set(configBytes);
      sendData(computerId, 'synergy', buffer);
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