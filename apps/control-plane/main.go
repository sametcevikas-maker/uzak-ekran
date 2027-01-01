package main

import (
	"bufio"
	"context"
	"crypto/tls"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"net"
	"net/http"
	"net/netip"
	"os"
	"os/signal"
	"slices"
	"strings"
	"sync"
	"syscall"
	"time"

	"github.com/gin-gonic/gin"
	"github.com/gorilla/websocket"
	"github.com/prometheus/client_golang/prometheus/promhttp"
	"github.com/zishang520/socket.io/v2/socket"
	"go.uber.org/zap"
	"golang.org/x/sync/errgroup"
	"google.golang.org/grpc"
	"google.golang.org/grpc/credentials"
	"google.golang.org/grpc/health"
	healthgrpc "google.golang.org/grpc/health/grpc_health_v1"

	"uzek.local/control-plane/internal/access"
	"uzek.local/control-plane/internal/agentupdate"
	"uzek.local/control-plane/internal/auth"
	"uzek.local/control-plane/internal/chat"
	"uzek.local/control-plane/internal/companies"
	"uzek.local/control-plane/internal/config"
	"uzek.local/control-plane/internal/derp"
	"uzek.local/control-plane/internal/desktop"
	"uzek.local/control-plane/internal/ice"
	"uzek.local/control-plane/internal/kvm"
	"uzek.local/control-plane/internal/limit"
	"uzek.local/control-plane/internal/mailer"
	"uzek.local/control-plane/internal/meetings"
	"uzek.local/control-plane/internal/mesh"
	"uzek.local/control-plane/internal/node"
	"uzek.local/control-plane/internal/policy"
	"uzek.local/control-plane/internal/push"
	"uzek.local/control-plane/internal/quota"
	"uzek.local/control-plane/internal/recordings"
	"uzek.local/control-plane/internal/sharing"
	"uzek.local/control-plane/internal/store"
	"uzek.local/control-plane/internal/telemetry"
	"uzek.local/control-plane/internal/wake"
)

var (
	version   = "dev"
	commit    = "none"
	buildTime = "unknown"
)

// testPageHTML contains the WebRTC test page HTML
const testPageHTML = `<!DOCTYPE html>
<html>
<head>
    <title>UzakEkran WebRTC Auto Test</title>
    <script src="https://cdn.socket.io/4.8.1/socket.io.min.js"></script>
    <style>
        body { font-family: sans-serif; padding: 20px; background: #f5f5f5; }
        .container { max-width: 800px; margin: 0 auto; background: white; padding: 20px; border-radius: 8px; box-shadow: 0 2px 10px rgba(0,0,0,0.1); }
        .status { padding: 15px; margin: 15px 0; border-radius: 6px; font-weight: bold; text-align: center; }
        .connected { background: #d4edda; color: #155724; border: 1px solid #c3e6cb; }
        .disconnected { background: #f8d7da; color: #721c24; border: 1px solid #f5c6cb; }
        .connecting { background: #fff3cd; color: #856404; border: 1px solid #ffeeba; }
        .error { background: #f8d7da; color: #721c24; border: 1px solid #f5c6cb; }
        video { width: 100%; max-width: 800px; height: auto; background: black; border: 1px solid #ddd; border-radius: 4px; }
        button { padding: 12px 24px; margin: 5px; cursor: pointer; border: none; border-radius: 4px; font-size: 14px; font-weight: 500; transition: all 0.2s; }
        .btn-primary { background: #007bff; color: white; }
        .btn-primary:hover:not(:disabled) { background: #0056b3; }
        .btn-danger { background: #dc3545; color: white; }
        .btn-danger:hover:not(:disabled) { background: #c82333; }
        .btn-secondary { background: #6c757d; color: white; }
        button:disabled { opacity: 0.5; cursor: not-allowed; }
        #logs { height: 300px; overflow-y: auto; background: #1e1e1e; color: #d4d4d4; padding: 15px; font-family: 'Monaco', 'Consolas', monospace; font-size: 12px; border-radius: 4px; white-space: pre-wrap; }
        .log-entry { margin: 2px 0; }
        .log-info { color: #4fc3f7; }
        .log-success { color: #81c784; }
        .log-error { color: #e57373; }
        .log-warning { color: #ffb74d; }
        .stats { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 10px; margin: 15px 0; }
        .stat-box { background: #f8f9fa; padding: 10px; border-radius: 4px; text-align: center; border: 1px solid #e9ecef; }
        .stat-label { font-size: 11px; color: #6c757d; text-transform: uppercase; }
        .stat-value { font-size: 18px; font-weight: bold; color: #343a40; }
        h1 { color: #343a40; margin-bottom: 5px; }
        h2 { color: #495057; font-size: 18px; margin: 20px 0 10px; }
        .token-info { background: #e7f3ff; border: 1px solid #b6d4fe; padding: 10px; border-radius: 4px; font-family: monospace; font-size: 12px; margin-bottom: 15px; word-break: break-all; }
    </style>
</head>
<body>
    <div class="container">
        <h1>UzakEkran WebRTC Connection Test</h1>
        <p>Connect to the running agent and view the remote desktop stream.</p>

        <div class="token-info" id="tokenInfo">Loading agent token...</div>

        <div>
            <button id="btnConnect" class="btn-primary" onclick="connect()">Connect to Agent</button>
            <button id="btnDisconnect" class="btn-danger" onclick="disconnect()" disabled>Disconnect</button>
            <button id="btnScreenshot" class="btn-secondary" onclick="takeScreenshot()" disabled>Screenshot</button>
        </div>

        <div id="status" class="status disconnected">Waiting to connect...</div>

        <div class="stats">
            <div class="stat-box">
                <div class="stat-label">Connection State</div>
                <div class="stat-value" id="statConnection">-</div>
            </div>
            <div class="stat-box">
                <div class="stat-label">ICE State</div>
                <div class="stat-value" id="statIce">-</div>
            </div>
            <div class="stat-box">
                <div class="stat-label">Video</div>
                <div class="stat-value" id="statVideo">-</div>
            </div>
            <div class="stat-box">
                <div class="stat-label">Data Channels</div>
                <div class="stat-value" id="statChannels">0/3</div>
            </div>
        </div>

        <video id="video" autoplay playsinline muted></video>

        <h2>Input Test Controls</h2>
        <div style="margin: 15px 0; padding: 15px; background: #f8f9fa; border-radius: 4px;">
            <div style="margin-bottom: 10px;">
                <label style="display: block; margin-bottom: 5px; font-weight: bold;">Test Input Injection:</label>
                <div style="display: flex; gap: 10px; flex-wrap: wrap; align-items: center;">
                    <button id="btnTestMouseMove" class="btn-secondary" onclick="testMouseMove()" disabled>Test Mouse Move (100,100)</button>
                    <button id="btnTestMouseClick" class="btn-secondary" onclick="testMouseClick()" disabled>Test Mouse Click</button>
                    <button id="btnTestMouseWheel" class="btn-secondary" onclick="testMouseWheel()" disabled>Test Mouse Wheel</button>
                    <button id="btnTestKeyPress" class="btn-secondary" onclick="testKeyPress()" disabled>Test Key Press (A)</button>
                    <button id="btnTestTextInput" class="btn-secondary" onclick="testTextInput()" disabled>Test Text Input</button>
                </div>
            </div>
            <div style="font-size: 12px; color: #6c757d;">
                <strong>Tip:</strong> You can also use the video element directly - move mouse, click, scroll, and type on it to test real-time input injection.
            </div>
        </div>

        <h2>File Transfer Test</h2>
        <div style="margin: 15px 0; padding: 15px; background: #f8f9fa; border-radius: 4px;">
            <div style="margin-bottom: 10px;">
                <label style="display: block; margin-bottom: 5px; font-weight: bold;">Test File Transfer:</label>
                <div style="display: flex; gap: 10px; flex-wrap: wrap; align-items: center;">
                    <button id="btnTestFileTransfer" class="btn-secondary" onclick="testFileTransfer()" disabled>Test File Transfer (test-transfer.txt)</button>
                </div>
            </div>
            <div style="font-size: 12px; color: #6c757d;">
                <strong>Tip:</strong> Sends a small text file via the file data channel (FileStart -> FileChunk -> FileEnd).
            </div>
        </div>

        <h2>Connection Logs</h2>
        <div id="logs"></div>
    </div>

    <script>
        // Configuration
        const CONTROL_PLANE_URL = 'http://localhost:8080';
        const TARGET_NODE_ID = 'test-node-001';

        // State
        let pc = null;
        let socket = null;
        let currentToken = null;
        let currentNodeId = null;
        let pendingRemoteCandidates = [];
        const VIDEO = document.getElementById('video');
        const STATUS = document.getElementById('status');
        const LOGS = document.getElementById('logs');
        const BTN_CONNECT = document.getElementById('btnConnect');
        const BTN_DISCONNECT = document.getElementById('btnDisconnect');
        const BTN_SCREENSHOT = document.getElementById('btnScreenshot');
        const TOKEN_INFO = document.getElementById('tokenInfo');

        // Stats elements
        const STAT_CONNECTION = document.getElementById('statConnection');
        const STAT_ICE = document.getElementById('statIce');
        const STAT_VIDEO = document.getElementById('statVideo');
        const STAT_CHANNELS = document.getElementById('statChannels');

        // Logging
        function log(message, type) {
            type = type || 'info';
            const time = new Date().toLocaleTimeString();
            const entry = document.createElement('div');
            entry.className = 'log-entry log-' + type;
            entry.textContent = '[' + time + '] ' + message;
            LOGS.appendChild(entry);
            LOGS.scrollTop = LOGS.scrollHeight;
            console.log('[' + time + '] ' + message);
        }

        function setStatus(text, className) {
            STATUS.textContent = text;
            STATUS.className = 'status ' + className;
        }

        function updateStat(element, value, good) {
            good = (good !== false);
            element.textContent = value;
            element.style.color = good ? '#28a745' : '#dc3545';
        }

        function setButtons(connecting, connected) {
            BTN_CONNECT.disabled = connecting || connected;
            BTN_DISCONNECT.disabled = !connected;
            BTN_SCREENSHOT.disabled = !connected;
            setInputButtons(connected);
        }

        async function setRemoteDescriptionAndFlush(description) {
            await pc.setRemoteDescription(new RTCSessionDescription(description));
            while (pendingRemoteCandidates.length > 0) {
                await pc.addIceCandidate(new RTCIceCandidate(pendingRemoteCandidates.shift()));
            }
        }

        async function fetchAgentToken() {
            try {
                // Try to register a new node to get a fresh token
                const response = await fetch('/api/v1/register', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({
                        node_id: 'panel-test-' + Date.now(),
                        public_key: 'test-public-key-panel-' + Date.now(),
                        hostname: 'panel-browser'
                    })
                });

                if (response.ok) {
                    const data = await response.json();
                    currentToken = data.access_token;
                    currentNodeId = data.node_id;
                    TOKEN_INFO.textContent = 'Token ready for ' + currentNodeId;
                    log('Got fresh token from control plane', 'success');
                    return true;
                } else {
                    log('Failed to get token: ' + response.status, 'error');
                    return false;
                }
            } catch (e) {
                log('Token fetch error: ' + e.message, 'error');
                return false;
            }
        }

        async function connect() {
            if (!currentToken) {
                log('No token available; retrying token request...', 'warning');
                setStatus('Getting access token...', 'connecting');
                setButtons(true, false);
                const gotToken = await fetchAgentToken();
                if (!gotToken) {
                    setStatus('Could not get access token. Check the control plane.', 'error');
                    setButtons(false, false);
                    return;
                }
            }

            log('Starting connection to agent...', 'info');
            setStatus('Connecting...', 'connecting');
            setButtons(true, false);
            updateStat(STAT_CONNECTION, 'connecting', false);
            updateStat(STAT_ICE, 'checking', false);
            updateStat(STAT_VIDEO, 'pending', false);
            updateStat(STAT_CHANNELS, '0/3', false);

            try {
                pendingRemoteCandidates = [];
                // Create peer connection
                pc = new RTCPeerConnection({
                    iceServers: [
                        { urls: 'stun:stun.l.google.com:19302' },
                        { urls: 'stun:stun1.l.google.com:19302' },
                    ],
                    bundlePolicy: 'max-bundle',
                });

                pc.oniceconnectionstatechange = function() {
                    log('ICE state: ' + pc.iceConnectionState, 'info');
                    updateStat(STAT_ICE, pc.iceConnectionState, pc.iceConnectionState === 'connected' || pc.iceConnectionState === 'completed');
                };

                pc.onicecandidate = function(event) {
                    if (event.candidate && socket && socket.connected) {
                        log('ICE candidate: ' + event.candidate.candidate.substring(0, 60) + '...', 'info');
                        socket.emit('ice-candidate', {
                            target: TARGET_NODE_ID,
                            payload: {
                                candidate: event.candidate.candidate,
                                sdpMid: event.candidate.sdpMid,
                                sdpMLineIndex: event.candidate.sdpMLineIndex,
                            }
                        });
                    }
                };

                pc.ontrack = function(event) {
                    log('Track received: ' + event.track.kind, 'success');
                    updateStat(STAT_VIDEO, event.track.kind === 'video' ? 'playing' : 'audio', true);
                    if (event.track.kind === 'video') {
                        VIDEO.srcObject = new MediaStream([event.track]);
                        VIDEO.play().catch(function(e) { log('Video play error: ' + e.message, 'error'); });
                    }
                };

                // Request the agent's video track in the SDP offer.
                pc.addTransceiver('video', { direction: 'recvonly' });

                // Create data channels
                var channels = [
                    { name: 'input', label: 'Input' },
                    { name: 'file', label: 'File' },
                    { name: 'clipboard', label: 'Clipboard' }
                ];

                var openChannels = 0;
                channels.forEach(function(ch) {
                    var channel = pc.createDataChannel(ch.name, { ordered: true });
                    if (ch.name === 'input') {
                        window.inputDataChannel = channel; // Store reference for input sending
                    }
                    if (ch.name === 'file') {
                        window.fileDataChannel = channel; // Store reference for file sending
                    }
                    channel.onopen = function() {
                        openChannels++;
                        log(ch.label + ' channel opened', 'success');
                        updateStat(STAT_CHANNELS, openChannels + '/3', openChannels === 3);
                    };
                    channel.onclose = function() {
                        openChannels--;
                        log(ch.label + ' channel closed', 'warning');
                        updateStat(STAT_CHANNELS, openChannels + '/3', false);
                    };
                    channel.onmessage = function(e) {
                        log(ch.label + ' message: ' + (e.data.byteLength || e.data.length) + ' bytes', 'info');
                    };
                });

                // Set up video input handlers after connection
                pc.onconnectionstatechange = function() {
                    log('Connection state: ' + pc.connectionState, pc.connectionState === 'connected' ? 'success' : 'info');
                    updateStat(STAT_CONNECTION, pc.connectionState, pc.connectionState === 'connected');
                    if (pc.connectionState === 'connected') {
                        setStatus('Connected to Agent!', 'connected');
                        setButtons(false, true);
                        setupVideoInputHandlers();
                    } else if (pc.connectionState === 'disconnected' || pc.connectionState === 'failed') {
                        setStatus('Disconnected: ' + pc.connectionState, 'disconnected');
                        setButtons(false, false);
                    }
                };

                // Use Socket.IO signaling (same origin, no CORS issues)
                socket = io(CONTROL_PLANE_URL + '/signaling', {
                    path: '/socket.io',
                    query: { token: currentToken },
                    transports: ['websocket', 'polling'],
                    reconnection: false,
                    timeout: 10000,
                });

                socket.on('connect', async function() {
                    log('Socket.IO signaling connected', 'success');
                    setStatus('Signaling connected; creating offer...', 'connecting');

                    try {
                        var offer = await pc.createOffer();
                        await pc.setLocalDescription(offer);
                        socket.emit('offer', {
                            target: TARGET_NODE_ID,
                            payload: pc.localDescription,
                        });
                        log('Offer sent to agent', 'info');
                    } catch (e) {
                        log('Could not create/send offer: ' + e.message, 'error');
                    }
                });

                socket.on('answer', async function(msg) {
                    try {
                        if (!msg || !msg.payload) throw new Error('Answer payload is missing');
                        await setRemoteDescriptionAndFlush(msg.payload);
                        log('Answer received and applied', 'success');
                    } catch (e) {
                        log('Answer error: ' + e.message, 'error');
                    }
                });

                socket.on('offer', async function(msg) {
                    try {
                        if (!msg || !msg.payload) throw new Error('Offer payload is missing');
                        await setRemoteDescriptionAndFlush(msg.payload);
                        var answer = await pc.createAnswer();
                        await pc.setLocalDescription(answer);
                        socket.emit('answer', {
                            target: msg.peerId || TARGET_NODE_ID,
                            payload: pc.localDescription,
                        });
                        log('Answer sent', 'info');
                    } catch (e) {
                        log('Offer error: ' + e.message, 'error');
                    }
                });

                socket.on('ice-candidate', async function(msg) {
                    try {
                        if (msg && msg.payload) {
                            if (!pc.remoteDescription) {
                                pendingRemoteCandidates.push(msg.payload);
                                log('Queued ICE candidate until remote description is set', 'info');
                            } else {
                                await pc.addIceCandidate(new RTCIceCandidate(msg.payload));
                                log('ICE candidate added', 'success');
                            }
                        }
                    } catch (e) {
                        log('ICE candidate error: ' + e.message, 'error');
                    }
                });

                socket.on('peer-connected', function(msg) {
                    log('Peer connected: ' + (msg && msg.peerId || 'unknown'), 'success');
                });

                socket.on('connect_error', function(error) {
                    log('Socket.IO signaling error: ' + error.message, 'error');
                    setStatus('Signaling connection failed', 'error');
                    setButtons(false, false);
                });

                socket.on('disconnect', function(reason) {
                    log('Socket.IO signaling disconnected: ' + reason, 'warning');
                    if (!pc || pc.connectionState !== 'connected') {
                        setStatus('Signaling disconnected', 'disconnected');
                        setButtons(false, false);
                    }
                });

            } catch (e) {
                log('Connection error: ' + e.message, 'error');
                setStatus('Error: ' + e.message, 'error');
                setButtons(false, false);
            }
        }

        function disconnect() {
            log('Disconnecting...', 'info');
            if (pc) {
                pc.close();
                pc = null;
            }
            if (socket) {
                socket.disconnect();
                socket = null;
            }
            VIDEO.srcObject = null;
            setStatus('Disconnected', 'disconnected');
            setButtons(false, false);
            updateStat(STAT_CONNECTION, '-', false);
            updateStat(STAT_ICE, '-', false);
            updateStat(STAT_VIDEO, '-', false);
            updateStat(STAT_CHANNELS, '0/3', false);
        }

        function takeScreenshot() {
            if (VIDEO.srcObject) {
                var canvas = document.createElement('canvas');
                canvas.width = VIDEO.videoWidth;
                canvas.height = VIDEO.videoHeight;
                var ctx = canvas.getContext('2d');
                ctx.drawImage(VIDEO, 0, 0);
                var link = document.createElement('a');
                link.download = 'uzek-screenshot-' + Date.now() + '.png';
                link.href = canvas.toDataURL('image/png');
                link.click();
                log('Screenshot saved', 'success');
            }
        }

        // Data channel message types (must match agent's DataChannelMessageType enum)
        const InputMsgType = {
            MouseMove: 0x01,
            MouseDown: 0x02,
            MouseUp: 0x03,
            MouseWheel: 0x04,
            KeyDown: 0x05,
            KeyUp: 0x06,
            TextInput: 0x07,
            Hotkey: 0x08,
        };

        const FileMsgType = {
            FileStart: 0x10,
            FileChunk: 0x11,
            FileEnd: 0x12,
            FileRequest: 0x13,
            FileAck: 0x14,
        };

        function getInputChannel() {
            var channels = pc ? pc.getSenders().map(function(s) { return s.dtmf; }) : [];
            // Find the input data channel from the peer connection
            if (pc && pc.sctp) {
                // Data channels are not directly accessible from pc in all browsers
                // We'll track them when created
                return window.inputDataChannel;
            }
            return window.inputDataChannel;
        }

        function getFileChannel() {
            return window.fileDataChannel;
        }

        function sendFile(msgType, payload) {
            var channel = getFileChannel();
            if (!channel || channel.readyState !== 'open') {
                log('File channel not open', 'error');
                return false;
            }
            var buffer = new ArrayBuffer(1 + payload.byteLength);
            var view = new DataView(buffer);
            view.setUint8(0, msgType);
            new Uint8Array(buffer, 1).set(new Uint8Array(payload));
            channel.send(buffer);
            return true;
        }

        function sendInput(msgType, payload) {
            var channel = getInputChannel();
            if (!channel || channel.readyState !== 'open') {
                log('Input channel not open', 'error');
                return false;
            }
            var buffer = new ArrayBuffer(1 + payload.byteLength);
            var view = new DataView(buffer);
            view.setUint8(0, msgType);
            new Uint8Array(buffer, 1).set(new Uint8Array(payload));
            channel.send(buffer);
            return true;
        }

        function testMouseMove() {
            // MouseMove: x (int32), y (int32) = 8 bytes
            var buffer = new ArrayBuffer(8);
            var view = new DataView(buffer);
            view.setInt32(0, 100, true);  // x
            view.setInt32(4, 100, true);  // y
            if (sendInput(InputMsgType.MouseMove, buffer)) {
                log('Sent MouseMove: (100, 100)', 'success');
            }
        }

        function testMouseClick() {
            // MouseDown: button (uint8) = 1 byte (0=left, 1=right, 2=middle)
            // Then MouseUp
            var bufferDown = new ArrayBuffer(1);
            var viewDown = new DataView(bufferDown);
            viewDown.setUint8(0, 0); // Left button

            var bufferUp = new ArrayBuffer(1);
            var viewUp = new DataView(bufferUp);
            viewUp.setUint8(0, 0); // Left button

            if (sendInput(InputMsgType.MouseDown, bufferDown)) {
                log('Sent MouseDown: left button', 'success');
            }
            setTimeout(function() {
                if (sendInput(InputMsgType.MouseUp, bufferUp)) {
                    log('Sent MouseUp: left button', 'success');
                }
            }, 100);
        }

        function testMouseWheel() {
            // MouseWheel: delta (int32) = 4 bytes
            var buffer = new ArrayBuffer(4);
            var view = new DataView(buffer);
            view.setInt32(0, 120, true); // Positive = scroll up
            if (sendInput(InputMsgType.MouseWheel, buffer)) {
                log('Sent MouseWheel: delta=120 (scroll up)', 'success');
            }
        }

        function testKeyPress() {
            // KeyDown: vk (uint16), scanCode (uint16), extended (uint8) = 5 bytes
            // 'A' key: VK_A = 0x41, scanCode = 0x1E
            var bufferDown = new ArrayBuffer(5);
            var viewDown = new DataView(bufferDown);
            viewDown.setUint16(0, 0x41, true);   // VK_A
            viewDown.setUint16(2, 0x1E, true);   // scanCode
            viewDown.setUint8(4, 0);             // not extended

            var bufferUp = new ArrayBuffer(5);
            var viewUp = new DataView(bufferUp);
            viewUp.setUint16(0, 0x41, true);
            viewUp.setUint16(2, 0x1E, true);
            viewUp.setUint8(4, 0);

            if (sendInput(InputMsgType.KeyDown, bufferDown)) {
                log('Sent KeyDown: VK_A (0x41)', 'success');
            }
            setTimeout(function() {
                if (sendInput(InputMsgType.KeyUp, bufferUp)) {
                    log('Sent KeyUp: VK_A (0x41)', 'success');
                }
            }, 100);
        }

        function testTextInput() {
            // TextInput: UTF-8 string
            var text = 'Hello from WebRTC!';
            var encoder = new TextEncoder();
            var payload = encoder.encode(text);
            if (sendInput(InputMsgType.TextInput, payload.buffer)) {
                log('Sent TextInput: "' + text + '"', 'success');
            }
        }

        function testFileTransfer() {
            var fileContent = 'Hello from file transfer test! This is a test file.\nLine 2\nLine 3';
            var encoder = new TextEncoder();
            var fileBytes = encoder.encode(fileContent);

            // Send FileStart
            var nameBytes = encoder.encode('test-transfer.txt');
            var startBuffer = new ArrayBuffer(1 + 2 + nameBytes.length + 8);
            var startView = new DataView(startBuffer);
            startView.setUint8(0, FileMsgType.FileStart);
            startView.setUint16(1, nameBytes.length, true);
            new Uint8Array(startBuffer, 3, nameBytes.length).set(nameBytes);
            startView.setBigUint64(3 + nameBytes.length, BigInt(fileBytes.length), true);

            if (sendFile(FileMsgType.FileStart, startBuffer)) {
                log('Sent FileStart: test-transfer.txt (' + fileBytes.length + ' bytes)', 'success');
            }

            // Send FileChunk
            var chunkBuffer = new ArrayBuffer(1 + 8 + fileBytes.length);
            var chunkView = new DataView(chunkBuffer);
            chunkView.setUint8(0, FileMsgType.FileChunk);
            chunkView.setBigUint64(1, BigInt(0), true);
            new Uint8Array(chunkBuffer, 9, fileBytes.length).set(fileBytes);

            if (sendFile(FileMsgType.FileChunk, chunkBuffer)) {
                log('Sent FileChunk: ' + fileBytes.length + ' bytes', 'success');
            }

            // Send FileEnd
            var endBuffer = new ArrayBuffer(1);
            var endView = new DataView(endBuffer);
            endView.setUint8(0, FileMsgType.FileEnd);
            if (sendFile(FileMsgType.FileEnd, endBuffer)) {
                log('Sent FileEnd', 'success');
            }
        }

        // Set up real-time input handlers on video element
        function setupVideoInputHandlers() {
            if (!VIDEO) return;

            // Mouse move
            VIDEO.addEventListener('mousemove', function(e) {
                if (!pc || pc.connectionState !== 'connected') return;
                var rect = VIDEO.getBoundingClientRect();
                var x = Math.round(e.clientX - rect.left);
                var y = Math.round(e.clientY - rect.top);

                var buffer = new ArrayBuffer(8);
                var view = new DataView(buffer);
                view.setInt32(0, x, true);
                view.setInt32(4, y, true);
                sendInput(InputMsgType.MouseMove, buffer);
            });

            // Mouse down
            VIDEO.addEventListener('mousedown', function(e) {
                if (!pc || pc.connectionState !== 'connected') return;
                e.preventDefault();
                var buffer = new ArrayBuffer(1);
                var view = new DataView(buffer);
                // e.button: 0=left, 1=middle, 2=right
                view.setUint8(0, e.button);
                sendInput(InputMsgType.MouseDown, buffer);
            });

            // Mouse up
            VIDEO.addEventListener('mouseup', function(e) {
                if (!pc || pc.connectionState !== 'connected') return;
                e.preventDefault();
                var buffer = new ArrayBuffer(1);
                var view = new DataView(buffer);
                view.setUint8(0, e.button);
                sendInput(InputMsgType.MouseUp, buffer);
            });

            // Mouse wheel
            VIDEO.addEventListener('wheel', function(e) {
                if (!pc || pc.connectionState !== 'connected') return;
                e.preventDefault();
                var buffer = new ArrayBuffer(4);
                var view = new DataView(buffer);
                // deltaY is negative for scroll up, positive for scroll down
                // Convert to Windows convention (positive = up)
                view.setInt32(0, -Math.round(e.deltaY), true);
                sendInput(InputMsgType.MouseWheel, buffer);
            }, { passive: false });

            // Keyboard events
            VIDEO.addEventListener('keydown', function(e) {
                if (!pc || pc.connectionState !== 'connected') return;
                // Only send for printable keys and some special keys
                if (e.key.length === 1 || ['Enter', 'Escape', 'Tab', 'Backspace', 'Delete', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].includes(e.key)) {
                    var buffer = new ArrayBuffer(5);
                    var view = new DataView(buffer);
                    // Map common keys to virtual key codes
                    var vk = getVirtualKeyCode(e.key);
                    var scanCode = getScanCode(e.key);
                    view.setUint16(0, vk, true);
                    view.setUint16(2, scanCode, true);
                    view.setUint8(4, e.location === KeyboardEvent.DOM_KEY_LOCATION_RIGHT ? 1 : 0);
                    sendInput(InputMsgType.KeyDown, buffer);
                }
            });

            VIDEO.addEventListener('keyup', function(e) {
                if (!pc || pc.connectionState !== 'connected') return;
                if (e.key.length === 1 || ['Enter', 'Escape', 'Tab', 'Backspace', 'Delete', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight'].includes(e.key)) {
                    var buffer = new ArrayBuffer(5);
                    var view = new DataView(buffer);
                    var vk = getVirtualKeyCode(e.key);
                    var scanCode = getScanCode(e.key);
                    view.setUint16(0, vk, true);
                    view.setUint16(2, scanCode, true);
                    view.setUint8(4, e.location === KeyboardEvent.DOM_KEY_LOCATION_RIGHT ? 1 : 0);
                    sendInput(InputMsgType.KeyUp, buffer);
                }
            });

            // Make video focusable for keyboard events
            VIDEO.setAttribute('tabindex', '0');
            VIDEO.style.outline = 'none';

            // Focus video on click for keyboard input
            VIDEO.addEventListener('click', function() {
                VIDEO.focus();
            });
        }

        // Map keys to Windows Virtual Key Codes
        function getVirtualKeyCode(key) {
            var keyMap = {
                'Enter': 0x0D, 'Escape': 0x1B, 'Tab': 0x09, 'Backspace': 0x08, 'Delete': 0x2E,
                'ArrowUp': 0x26, 'ArrowDown': 0x28, 'ArrowLeft': 0x25, 'ArrowRight': 0x27,
                'Shift': 0x10, 'Control': 0x11, 'Alt': 0x12, 'Meta': 0x5B,
                ' ': 0x20,
            };
            if (keyMap[key]) return keyMap[key];
            if (key.length === 1) {
                return key.toUpperCase().charCodeAt(0);
            }
            return 0;
        }

        function getScanCode(key) {
            var scanMap = {
                'Enter': 0x1C, 'Escape': 0x01, 'Tab': 0x0F, 'Backspace': 0x0E, 'Delete': 0x53,
                'ArrowUp': 0x48, 'ArrowDown': 0x50, 'ArrowLeft': 0x4B, 'ArrowRight': 0x4D,
                'Shift': 0x2A, 'Control': 0x1D, 'Alt': 0x38, 'Meta': 0x5B,
                ' ': 0x39,
            };
            if (scanMap[key]) return scanMap[key];
            // For letter keys, approximate scan codes
            if (key.length === 1 && /[a-zA-Z]/.test(key)) {
                var letter = key.toUpperCase();
                var base = 'QWERTYUIOPASDFGHJKLZXCVBNM'.indexOf(letter);
                if (base >= 0) {
                    var scanCodes = [0x10,0x11,0x12,0x13,0x14,0x15,0x16,0x17,0x18,0x19,  // Q-P
                                    0x1E,0x1F,0x20,0x21,0x22,0x23,0x24,0x25,0x26,      // A-L
                                    0x2C,0x2D,0x2E,0x2F,0x30,0x31,0x32];               // Z-M
                    return scanCodes[base] || 0;
                }
            }
            return 0;
        }

        // Enable test buttons when connected
        function setInputButtons(enabled) {
            var buttons = ['btnTestMouseMove', 'btnTestMouseClick', 'btnTestMouseWheel', 'btnTestKeyPress', 'btnTestTextInput', 'btnTestFileTransfer'];
            buttons.forEach(function(id) {
                var btn = document.getElementById(id);
                if (btn) btn.disabled = !enabled;
            });
        }

        // Initialize
        (async function() {
            var gotToken = await fetchAgentToken();
            setButtons(false, false);
            if (!gotToken) {
                TOKEN_INFO.textContent = 'Automatic token request failed. Click Connect to Agent to retry.';
                TOKEN_INFO.style.color = '#dc3545';
            }
        })();
    </script>
</body>
</html>`

// serverOnly reports whether agents take this message from the control plane
// only, so that no peer may have it relayed to them.
func serverOnly(msgType string) bool {
	switch msgType {
	case "update", "desktop-release", "wake", "recording-request", "allowed-users", "signal-refused", "kvm-desk",
		"peer-connected", "peer-disconnected":
		return true
	}
	return false
}

func main() {
	var configPath, backupDir, twoFactorOff string
	var hashPassword, resetSavedPolicy bool
	flag.StringVar(&configPath, "config", "config.yaml", "Path to configuration file")
	flag.BoolVar(&resetSavedPolicy, "reset-saved-policy", false, "Delete the policy saved from the panel (storage.path database) so config.yaml's policy applies again, and exit")
	flag.BoolVar(&hashPassword, "hash-password", false, "Read a password from stdin, print its bcrypt hash for auth.users[].password_hash, and exit")
	flag.StringVar(&backupDir, "backup", "", "Copy the databases (storage.path and those next to it) into this directory, also while the server runs, and exit")
	flag.StringVar(&twoFactorOff, "two-factor-off", "", "Turn two-step sign-in off for the account with this email, for somebody who lost the phone and the recovery codes, and exit. Stop the server first: it would not notice")
	flag.Parse()

	if hashPassword {
		fmt.Fprint(os.Stderr, "Password: ")
		line, err := bufio.NewReader(os.Stdin).ReadString('\n')
		if err != nil && line == "" {
			fmt.Fprintln(os.Stderr, "no password read:", err)
			os.Exit(1)
		}
		h, err := auth.HashPassword(strings.TrimRight(line, "\r\n"))
		if err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		fmt.Println(h)
		return
	}

	logger, _ := zap.NewProduction()
	defer logger.Sync()
	log := logger.Sugar()

	log.Infof("Starting Uzak Ekran Control Plane v%s (commit: %s, built: %s)", version, commit, buildTime)

	cfg, err := config.Load(configPath)
	if err != nil {
		log.Fatalw("Failed to load config", "error", err)
	}

	if backupDir != "" {
		written, err := store.Backup(cfg.Storage.Path, backupDir)
		if err != nil {
			log.Fatalw("Backup failed", "error", err)
		}
		log.Infow("Backup written", "directory", backupDir, "files", written)
		return
	}

	if resetSavedPolicy {
		if cfg.Storage.Path == "" {
			log.Fatalw("storage.path / UZEK_DB_PATH is not set: there is no saved policy")
		}
		db, err := store.Open(cfg.Storage.Path)
		if err != nil {
			log.Fatalw("Cannot open the database", "path", cfg.Storage.Path, "error", err)
		}
		defer db.Close()
		if err := db.DeleteSetting(policy.SettingsKey); err != nil {
			log.Fatalw("Cannot delete the saved policy", "error", err)
		}
		log.Infow("Saved policy deleted; the policy section of config.yaml applies at the next start", "path", cfg.Storage.Path)
		return
	}

	if twoFactorOff != "" {
		if cfg.Storage.Path == "" {
			log.Fatalw("storage.path / UZEK_DB_PATH is not set: no account has two-step sign-in")
		}
		db, err := store.Open(cfg.Storage.Path)
		if err != nil {
			log.Fatalw("Cannot open the database", "path", cfg.Storage.Path, "error", err)
		}
		defer db.Close()
		users, err := auth.NewUserStore(cfg.Auth.Users, os.Getenv("UZEK_ADMIN_EMAIL"), os.Getenv("UZEK_ADMIN_PASSWORD"), log)
		if err != nil {
			log.Fatalw("Failed to load panel users", "error", err)
		}
		if _, err := users.Load(db, log); err != nil {
			log.Fatalw("Saved panel accounts not loaded", "error", err)
		}
		u, err := users.TurnTwoFactorOff(twoFactorOff)
		if err != nil {
			log.Fatalw("Two-step sign-in not changed", "email", twoFactorOff, "error", err)
		}
		log.Infow("Two-step sign-in is off; the password alone signs in from the next start on", "email", u.Email)
		return
	}

	// Initialize telemetry
	tel, err := telemetry.New(telemetry.Config{
		Enabled:      cfg.Telemetry.Enabled,
		ServiceName:  cfg.Telemetry.ServiceName,
		OTLPEndpoint: cfg.Telemetry.OTLPEndpoint,
		MetricsPort:  cfg.Telemetry.MetricsPort,
		SamplingRate: cfg.Telemetry.SamplingRate,
	}, log)
	if err != nil {
		log.Fatalw("Failed to initialize telemetry", "error", err)
	}
	defer tel.Shutdown()

	// Initialize node registry
	registry := node.NewRegistry(log)

	// Which company each computer belongs to (ADR-016). Without a database
	// there is only the main one.
	companyStore := companies.New()

	// Who of one company may connect to computers of another (ADR-017).
	sharedStore := sharing.New()

	// Initialize DERP map manager
	derpMap := derp.NewMapManager(cfg.DERP, log)

	// Initialize policy engine
	policyEngine := policy.NewEngine(cfg.Policy, log)
	if err := mesh.ValidateRules(cfg.Policy.DefaultACL); err != nil {
		log.Fatalw("Invalid policy.default_acl", "error", err)
	}
	policyEngine.SetValidator(mesh.ValidateRules)

	// Persistent state (ADR-005): the node registry and the policy saved from
	// the panel survive a restart. Without storage.path everything stays in
	// memory, as it used to.
	persistCtx, stopPersist := context.WithCancel(context.Background())
	persistDone := make(chan struct{})
	var accountSettings auth.SettingsStore // nil without a database
	if cfg.Storage.Path == "" {
		close(persistDone)
		log.Warnw("storage.path / UZEK_DB_PATH is not set: nodes, node tags and policy edits are kept in memory and are lost on a restart")
	} else {
		db, err := store.Open(cfg.Storage.Path)
		if err != nil {
			log.Fatalw("Cannot open the database", "path", cfg.Storage.Path, "error", err)
		}
		defer db.Close()
		if companyStore, err = companies.Load(db); err != nil {
			// Going on would show every company's computers to the main one.
			log.Fatalw("Cannot load the companies from the database", "path", cfg.Storage.Path, "error", err)
		}
		if sharedStore, err = sharing.Load(db); err != nil {
			// Nobody but its own people reaches a company's computers then.
			log.Errorw("Cannot load the permissions from the database: sharing is off", "path", cfg.Storage.Path, "error", err)
			sharedStore = sharing.New()
		}
		registry.UseCompanies(companyStore)
		registry.SetPersister(db)
		accountSettings = db
		n, err := registry.Load()
		if err != nil {
			log.Fatalw("Cannot load nodes from the database", "path", cfg.Storage.Path, "error", err)
		}
		policyEngine.SetSettings(db)
		saved, err := policyEngine.LoadSaved()
		if err != nil {
			// Keep running on the policy from config.yaml; the next panel save replaces the bad one.
			log.Errorw("Saved policy not used, config.yaml policy stays", "error", err)
		}
		policySource := "config.yaml"
		if saved {
			policySource = "database (saved from the panel; the policy section of config.yaml is ignored)"
		}
		log.Infow("Database ready", "path", cfg.Storage.Path, "nodes", n, "policy_from", policySource)
		go func() {
			defer close(persistDone)
			registry.RunPersistence(persistCtx, node.DefaultLastSeenFlush)
		}()
	}

	// Mesh VPN state (meshd login, long poll, DERP verification)
	meshStore, err := newMeshStore(cfg, registry, policyEngine, log)
	if err != nil {
		log.Fatalw("Invalid mesh configuration", "error", err)
	}
	registry.SetOnTags(func(string) { meshStore.Changed() })
	policyEngine.SetOnChange(meshStore.Changed)
	if cfg.Mesh.AutoApprove {
		log.Warnw("mesh.auto_approve is on: every enrolled node joins the mesh without a panel user approving it")
	} else {
		log.Infow("New mesh nodes wait for approval in the panel (Mesh Ağı) or POST /api/v1/mesh/nodes/:id/approve")
		if cfg.Mesh.StateFile == "" {
			log.Warnw("mesh.state_file is not set: mesh approvals are lost on a restart")
		}
	}
	if len(cfg.Policy.DefaultACL) == 0 {
		log.Warnw("policy.default_acl is empty: no mesh node may reach another until rules are added")
	}
	if cfg.Mesh.DERPVerifyKey == "" {
		log.Infow("Mesh DERP verification is off (set UZEK_DERP_VERIFY_KEY on the control plane and the DERP servers to turn it on)")
	} else if len(cfg.Mesh.DERPVerifyKey) < 16 {
		log.Fatalw("mesh.derp_verify_key / UZEK_DERP_VERIFY_KEY must be at least 16 characters (openssl rand -hex 32)")
	}
	meshDisabled := ""
	enrollment := cfg.EnrollmentMode()
	controlled := enrollment == config.EnrollmentKeyRequired || enrollment == config.EnrollmentOneTime
	if !controlled && !cfg.Mesh.AllowOpenEnrollment {
		meshDisabled = "set an enrollment key (UZEK_ENROLLMENT_KEY) or storage.path for one-time keys, or mesh.allow_open_enrollment"
		log.Warnw("Mesh VPN is disabled: without an enrollment key anyone could enroll a node and join the mesh. Set UZEK_ENROLLMENT_KEY.")
	}
	if cfg.Mesh.StateFile == "" {
		log.Warnw("mesh.state_file is not set: mesh addresses are kept in memory only and may move after a restart")
	}

	// Initialize auth manager
	authMgr := auth.NewManager(cfg.Auth, log)
	userStore, err := auth.NewUserStore(cfg.Auth.Users, os.Getenv("UZEK_ADMIN_EMAIL"), os.Getenv("UZEK_ADMIN_PASSWORD"), log)
	if err != nil {
		log.Fatalw("Failed to load panel users", "error", err)
	}
	if accountSettings != nil {
		if n, err := userStore.Load(accountSettings, log); errors.Is(err, auth.ErrTwoFactorUnreadable) {
			log.Fatalw("Accounts with two-step sign-in would open with a password alone", "error", err)
		} else if err != nil {
			// The built-in accounts keep working; adding accounts stays off.
			log.Errorw("Saved panel accounts not loaded", "error", err)
		} else if n > 0 {
			log.Infow("Panel accounts loaded from the database", "accounts", n)
		}
	}
	authMgr.SetUsers(userStore)
	limits := &quota.Quota{
		Limits: quota.Limits{
			Computers: int(cfg.Members.MaxComputers),
			Accounts:  int(cfg.Members.MaxAccounts),
			Storage:   cfg.Members.MaxStorageMB << 20,
		},
		Companies: companyStore, Users: userStore,
	}
	registry.SetRoom(limits.MoreComputers)
	var meetingRooms *meetings.Service // nil without a media server or a database
	switch {
	case !cfg.Meetings.Enabled():
		log.Infow("Meetings are off (set UZEK_LIVEKIT_URL and UZEK_LIVEKIT_SECRET to turn them on)")
	case cfg.Storage.Path == "":
		log.Warnw("Meetings are off: they need storage.path / UZEK_DB_PATH")
	default:
		path := store.MeetingsPath(cfg.Storage.Path)
		db, err := store.OpenMeetings(path)
		if err != nil {
			log.Fatalw("Cannot open the meetings database", "path", path, "error", err)
		}
		defer db.Close()
		planPath := store.CalendarPath(cfg.Storage.Path)
		plans, err := store.OpenCalendar(planPath)
		if err != nil {
			log.Fatalw("Cannot open the calendar database", "path", planPath, "error", err)
		}
		defer plans.Close()
		guestPath := store.GuestsPath(cfg.Storage.Path)
		guests, err := store.OpenGuests(guestPath)
		if err != nil {
			log.Fatalw("Cannot open the database of meeting guests", "path", guestPath, "error", err)
		}
		defer guests.Close()
		meetingRooms, err = meetings.New(db, userStore, meetings.Options{
			LiveKitURL: cfg.Meetings.LiveKitURL,
			Key:        cfg.Meetings.Key,
			Secret:     cfg.Meetings.Secret,
			SecureURL:  cfg.Meetings.SecureURL,

			RecordingsDir: store.MeetingRecordingsDir(cfg.Storage.Path),
			QuotaFull:     limits.Full,
			Operated:      func(company string) bool { return !companyStore.SignedUp(company) },
			Calendar:      plans,
			Guests:        guests,
			Log:           log,
		})
		if err != nil {
			log.Fatalw("Invalid meetings configuration", "error", err)
		}
		log.Infow("Meetings are on", "livekit", cfg.Meetings.LiveKitURL, "path", path)
	}
	var pushes *push.Service // nil without a database and an https address
	switch {
	case cfg.Storage.Path == "":
		log.Warnw("Notifications to closed panels are off: they need storage.path / UZEK_DB_PATH")
	case cfg.Meetings.SecureURL == "":
		log.Infow("Notifications to closed panels are off (set UZEK_PUBLIC_PANEL_URL to the panel's https address to turn them on)")
	default:
		path := store.PushPath(cfg.Storage.Path)
		db, err := store.OpenPushes(path)
		if err != nil {
			log.Fatalw("Cannot open the database of devices that get notifications", "path", path, "error", err)
		}
		defer db.Close()
		if pushes, err = push.New(db, cfg.Meetings.SecureURL, log); err != nil {
			log.Fatalw("Cannot start the notifications", "path", path, "error", err)
		}
		log.Infow("Notifications to closed panels are on", "path", path)
	}
	var chats *chat.Service // nil without a database
	if cfg.Storage.Path == "" {
		log.Warnw("The chat is off: it needs storage.path / UZEK_DB_PATH")
	} else {
		path := store.ChatPath(cfg.Storage.Path)
		db, err := store.OpenChats(path)
		if err != nil {
			log.Fatalw("Cannot open the chat database", "path", path, "error", err)
		}
		defer db.Close()
		options := chat.Options{
			Authenticate: func(token string) (string, bool) {
				claims, err := authMgr.ValidateToken(token)
				if err != nil || claims.Kind != auth.KindUser && claims.Kind != auth.KindMeeting {
					return "", false
				}
				return claims.Subject, true
			},
			FilesDir:  store.ChatFilesDir(cfg.Storage.Path),
			MaxFile:   cfg.Chat.MaxFileMB << 20,
			MaxTotal:  cfg.Chat.MaxTotalMB << 20,
			Hold:      limits.Hold,
			SecureURL: cfg.Meetings.SecureURL,
			Log:       log,
		}
		if meetingRooms != nil { // a nil *meetings.Service would not be a nil interface
			options.Meetings = meetingRooms
		}
		if pushes != nil {
			options.Push = pushes
		}
		if chats, err = chat.New(db, userStore, options); err != nil {
			log.Fatalw("Cannot start the chat", "error", err)
		}
		if meetingRooms != nil {
			meetingRooms.SetCalls(chats.CallOf)
		}
		go chats.Run(persistCtx)
		log.Infow("The chat is on", "path", path, "files", options.FilesDir, "calls", meetingRooms != nil)
	}
	limits.Stored = []func(string, []string) (int64, error){
		func(_ string, users []string) (int64, error) { return chats.Stored(users) },
		meetingRooms.Stored,
	}
	if err := cfg.Auth.CheckEnrollmentKey(); err != nil {
		log.Fatalw("Invalid enrollment key", "error", err)
	}
	switch enrollment {
	case config.EnrollmentKeyRequired:
		log.Infow("Node registration requires the enrollment key (X-Enrollment-Key)", "one_time_keys", cfg.Storage.Path != "")
	case config.EnrollmentOneTime:
		log.Infow("Node registration requires a one-time enrollment key from the panel (no UZEK_ENROLLMENT_KEY is set)")
	case config.EnrollmentOpen:
		log.Warnw("OPEN node registration (auth.allow_open_enrollment / UZEK_ALLOW_OPEN_ENROLLMENT): " +
			"anyone who can reach /api/v1/register can enroll a node. Use only for development; set UZEK_ENROLLMENT_KEY instead.")
	default:
		log.Errorw("Node registration is CLOSED: no enrollment key, so every agent registration is refused (503 enrollment_closed). " +
			"Set UZEK_ENROLLMENT_KEY (openssl rand -hex 24) and give agents the same key (Agent:EnrollmentKey); " +
			"for development only, UZEK_ALLOW_OPEN_ENROLLMENT=true.")
	}

	// gRPC server
	grpcServer := grpc.NewServer(
		grpc.Creds(credentials.NewTLS(&tls.Config{
			MinVersion: tls.VersionTLS12,
		})),
		grpc.UnaryInterceptor(authMgr.UnaryInterceptor()),
		grpc.StreamInterceptor(authMgr.StreamInterceptor()),
	)

	// Health check
	healthServer := health.NewServer()
	healthgrpc.RegisterHealthServer(grpcServer, healthServer)
	healthServer.SetServingStatus("", healthgrpc.HealthCheckResponse_SERVING)

	// HTTP server for REST API and WebSocket
	gin.SetMode(gin.ReleaseMode)
	router := gin.New()
	// Only a proxy next to the server (the panel's) may say whose request it
	// passes on: sign-ins and sign-ups are counted by address.
	if err := router.SetTrustedProxies([]string{"127.0.0.0/8", "::1", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"}); err != nil {
		log.Fatalw("Invalid trusted proxies", "error", err)
	}
	router.Use(gin.Recovery())
	router.Use(telemetry.GinMiddleware(tel))
	router.Use(limit.Body(1<<20, "/api/v1/chat/chats/:id/files", "/api/v1/recordings/answers/:request"))

	// Simple CORS middleware for API endpoints
	router.Use(func(c *gin.Context) {
		c.Writer.Header().Set("Access-Control-Allow-Origin", "*")
		c.Writer.Header().Set("Access-Control-Allow-Methods", "GET, POST, PUT, DELETE, OPTIONS")
		c.Writer.Header().Set("Access-Control-Allow-Headers", "Origin, Content-Type, Accept, Authorization")
		c.Writer.Header().Set("Access-Control-Allow-Credentials", "true")
		if c.Request.Method == "OPTIONS" {
			c.AbortWithStatus(http.StatusNoContent)
			return
		}
		c.Next()
	})

	// Metrics endpoint (no auth)
	router.GET("/metrics", gin.WrapH(promhttp.Handler()))

	// Health endpoint (no auth)
	router.GET("/healthz", func(c *gin.Context) {
		c.JSON(http.StatusOK, gin.H{"status": "ok", "version": version, "enrollment": enrollment})
	})

	// Where the panel is: the program's window (docs/adr/015) asks before anybody
	// has signed in, so that nobody has to type the address.
	router.GET("/api/v1/panel", func(c *gin.Context) {
		c.JSON(http.StatusOK, gin.H{"url": cfg.Meetings.SecureURL})
	})

	// Signaling bridge: maps nodeID to its Socket.IO socket; agents' legacy
	// WebSockets are in agents.
	type SignalingBridge struct {
		mu              sync.RWMutex
		socketIOConns   map[string]*socket.Socket // nodeID -> Socket.IO socket
		socketIONodeIDs map[*socket.Socket]string // Socket.IO socket -> nodeID
	}

	bridge := &SignalingBridge{
		socketIOConns:   make(map[string]*socket.Socket),
		socketIONodeIDs: make(map[*socket.Socket]string),
	}
	agents := newAgentConns()
	sendToAgent := func(nodeID string, message []byte) bool {
		ws := agents.get(nodeID)
		return ws != nil && ws.WriteMessage(websocket.TextMessage, message) == nil
	}

	// Who may use which computer (internal/access).
	guard := &access.Guard{
		Users: userStore, Nodes: registry, Companies: companyStore, Sharing: sharedStore, Quota: limits,
		NodesSignal: enrollment == config.EnrollmentOpen, Log: log,
		Closed: func(company string) { go meetingRooms.CompanyClosed(company) },
	}
	signedIn, err := access.NewSignedIn(guard, accountSettings)
	if err != nil {
		log.Errorw("Starting without who is signed in on the computers", "error", err)
	}
	// tellAllowed lets a computer's agent know who may connect to it now. It ends the
	// session of anybody else: that does not run through this server.
	tellUsers := func(nodeID string, users []string) {
		message, err := json.Marshal(gin.H{"type": "allowed-users", "payload": gin.H{"users": users}})
		if err == nil {
			sendToAgent(nodeID, message)
		}
	}
	tellAllowed := func(nodeID string) { tellUsers(nodeID, guard.UsersOf(nodeID)) }

	// Updating a computer's agent from the panel (internal/agentupdate).
	updates := agentupdate.New(registry, agentupdate.Options{SendToAgent: sendToAgent, Log: log})

	// Waking a sleeping computer through one next to it (internal/wake).
	wakes := wake.New(registry, wake.Options{SendToAgent: sendToAgent, SameCompany: guard.SameCompany, Visible: guard.Visible, Log: log})

	// Watching the recordings on the computers (internal/recordings).
	recorded := recordings.New(registry, recordings.Options{SendToAgent: sendToAgent, May: guard.MayUse, Log: log})

	// One mouse and keyboard for computers beside each other (internal/kvm).
	desks, err := kvm.New(registry, kvm.Options{
		Settings: accountSettings, SendToAgent: sendToAgent, SameCompany: guard.SameCompany, Visible: guard.Visible, Log: log,
	})
	if err != nil {
		log.Errorw("Starting without how the computers stand beside each other", "error", err)
	}

	// Private mode: Windows Remote Desktop in the panel (internal/desktop).
	desktops := desktop.New(registry, desktop.Options{
		GuacdAddr:      cfg.Desktop.GuacdAddr,
		Security:       cfg.Desktop.Security,
		KeyboardLayout: cfg.Desktop.KeyboardLayout,
		SendToAgent:    sendToAgent,
		May:            guard.MayUse,
		// Another company's agent must not choose what this server connects to.
		TrustReported: func(nodeID string) bool {
			company, ok := registry.Company(nodeID)
			return ok && company == companies.Main
		},
		Log: log,
	})

	// A deleted node leaves the mesh and loses its signaling connection now,
	// not when its token expires.
	registry.SetOnDelete(func(id string) {
		meshStore.Remove(id)
		guard.Forget(id)
		signedIn.Forget(id)
		desks.Forget(id)
		tellAllowed(id) // nobody
		desktops.Recheck()
		bridge.mu.RLock()
		sio := bridge.socketIOConns[id]
		bridge.mu.RUnlock()
		agents.closeAll(id)
		if sio != nil {
			sio.Disconnect(true)
		}
	})

	guard.Moved = func(id string) {
		meshStore.Changed()
		desks.Forget(id)
		tellAllowed(id)
		desktops.Recheck()
	}

	// Initialize Socket.IO server for signaling
	ioServer := socket.NewServer(nil, nil)

	// Get signaling namespace - provide a no-op connection handler for initialization
	signalingNsp := ioServer.Of("/signaling", func(args ...any) {
		// No-op initialization handler
	})

	// relay passes a signaling message on to a panel (Socket.IO) or an agent
	// (WebSocket), if the sender may send it there. Who sent it and what it is
	// the receiver learns from the server, not from the message.
	relay := func(from, target, msgType string, msg map[string]interface{}) bool {
		allowed := guard.MaySignal
		if msgType == kvm.SignalType {
			allowed = desks.MaySignal
		}
		if serverOnly(msgType) || !allowed(from, target) {
			return false
		}
		forwarded := make(map[string]interface{}, len(msg)+2)
		for key, value := range msg {
			forwarded[key] = value
		}
		forwarded["type"] = msgType
		forwarded["peerId"] = from

		log.Infow("Relaying signaling", "type", msgType, "from", from, "target", target)
		signalingNsp.To(socket.Room(target)).Emit(msgType, forwarded)
		if _, toUser := access.UserOf(target); toUser {
			return true
		}
		message, err := json.Marshal(forwarded)
		if err != nil || !sendToAgent(target, message) {
			log.Warnw("Signaling not delivered to an agent", "type", msgType, "target", target, "error", err)
		}
		return true
	}

	// tellPanels sends an event to every open panel of these accounts.
	tellPanels := func(accounts []string, event string) {
		var open []*socket.Socket
		bridge.mu.RLock()
		for address, cli := range bridge.socketIOConns {
			if id, ok := access.UserOf(address); ok && slices.Contains(accounts, id) {
				open = append(open, cli)
			}
		}
		bridge.mu.RUnlock()
		for _, cli := range open {
			cli.Emit(event)
		}
	}
	guard.Shared = func(nodes, accounts []string) {
		for _, id := range nodes {
			tellAllowed(id)
		}
		tellPanels(accounts, "sharing-changed")
	}
	go func() {
		ticker := time.NewTicker(10 * time.Second)
		defer ticker.Stop()
		for {
			select {
			case <-persistCtx.Done():
				return
			case <-ticker.C:
				guard.ExpireShared()
			}
		}
	}()

	// Set up connection handler
	signalingNsp.On("connection", func(args ...any) {
		// First arg is the socket
		cli := args[0].(*socket.Socket)

		// Token comes from the Socket.IO v3+ auth payload or, for older
		// clients, the ?token= query parameter.
		token := socketIOToken(cli.Handshake())
		if token == "" {
			log.Warnw("Socket.IO connection missing token")
			cli.Disconnect(true)
			return
		}

		claims, err := authMgr.ValidateToken(token)
		if err != nil {
			log.Warnw("Socket.IO invalid token", "error", err)
			cli.Disconnect(true)
			return
		}

		// nodeID is this peer's signaling address. Agents use their node ID;
		// panel users get a per-connection address so replies reach them.
		var nodeID string
		switch claims.Kind {
		case auth.KindNode:
			nodeID = claims.NodeID
			node, ok := registry.Get(nodeID)
			if !ok {
				log.Warnw("Socket.IO node not found", "nodeID", nodeID)
				cli.Disconnect(true)
				return
			}
			cli.SetData(map[string]interface{}{"nodeID": nodeID, "node": node})
		case auth.KindUser:
			if _, ok := userStore.Get(claims.Subject); !ok {
				log.Warnw("Socket.IO user no longer exists", "user", claims.Subject)
				cli.Disconnect(true)
				return
			}
			nodeID = access.Address(claims.Subject, string(cli.Id()))
			cli.SetData(map[string]interface{}{"nodeID": nodeID, "userID": claims.Subject})
		default:
			cli.Disconnect(true)
			return
		}

		log.Infof("Socket.IO signaling connected for node: %s", nodeID)

		// Register this Socket.IO socket in the bridge
		bridge.mu.Lock()
		bridge.socketIOConns[nodeID] = cli
		bridge.socketIONodeIDs[cli] = nodeID
		bridge.mu.Unlock()

		// Join room for this node
		cli.Join(socket.Room(nodeID))

		// Forward panel signaling to either another Socket.IO peer or a legacy WebSocket agent.
		forwardSocketSignal := func(eventType string, args ...any) {
			if len(args) == 0 {
				log.Warnw("Socket.IO signaling event missing payload", "type", eventType, "from", nodeID)
				return
			}
			msg, ok := args[0].(map[string]interface{})
			if !ok {
				log.Warnw("Socket.IO signaling payload has unexpected type", "type", eventType, "from", nodeID)
				return
			}
			target, ok := msg["target"].(string)
			if !ok || target == "" {
				log.Warnw("Socket.IO signaling payload missing target", "type", eventType, "from", nodeID)
				return
			}

			if !relay(nodeID, target, eventType, msg) {
				log.Warnw("Signaling refused", "type", eventType, "from", nodeID, "target", target)
				if eventType == "offer" {
					cli.Emit("signal-refused", gin.H{"target": target})
				}
			}
		}

		cli.On("offer", func(args ...any) { forwardSocketSignal("offer", args...) })
		cli.On("answer", func(args ...any) { forwardSocketSignal("answer", args...) })
		cli.On("ice-candidate", func(args ...any) { forwardSocketSignal("ice-candidate", args...) })

		cli.On("disconnect", func(reason ...any) {
			log.Infof("Socket.IO signaling disconnected for node: %s, reason: %v", nodeID, reason)
			bridge.mu.Lock()
			delete(bridge.socketIOConns, nodeID)
			delete(bridge.socketIONodeIDs, cli)
			bridge.mu.Unlock()
		})
	})

	// Wrap Socket.IO handler with CORS headers
	socketIOHandler := ioServer.ServeHandler(nil)
	corsSocketIOHandler := http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.Header().Set("Access-Control-Allow-Origin", "*")
		w.Header().Set("Access-Control-Allow-Methods", "GET, POST, OPTIONS")
		w.Header().Set("Access-Control-Allow-Headers", "Origin, Content-Type, Accept, Authorization")
		w.Header().Set("Access-Control-Allow-Credentials", "true")
		if r.Method == "OPTIONS" {
			w.WriteHeader(http.StatusNoContent)
			return
		}
		socketIOHandler.ServeHTTP(w, r)
	})

	// Attach Socket.IO to Gin router with CORS wrapper
	router.Any("/socket.io/*any", gin.WrapH(corsSocketIOHandler))

	// Legacy WebSocket signaling endpoint (token in query param) - kept for backward compatibility
	var upgrader = websocket.Upgrader{
		CheckOrigin: func(r *http.Request) bool { return true },
	}

	router.GET("/api/v1/ws", func(c *gin.Context) {
		token := c.Query("token")
		if token == "" {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "missing token"})
			return
		}

		claims, err := authMgr.ValidateToken(token)
		if err != nil {
			c.JSON(http.StatusUnauthorized, gin.H{"error": "invalid token"})
			return
		}
		if claims.Kind != auth.KindNode {
			c.JSON(http.StatusForbidden, gin.H{"error": "legacy WebSocket is for agents only"})
			return
		}

		nodeID := claims.NodeID
		_, ok := registry.Get(nodeID)
		if !ok {
			c.JSON(http.StatusNotFound, gin.H{"error": "node not found"})
			return
		}

		rawWS, err := upgrader.Upgrade(c.Writer, c.Request, nil)
		if err != nil {
			log.Errorw("WebSocket upgrade failed", "error", err)
			return
		}
		// All writes to this connection go through ws.WriteMessage, which is
		// serialised: signaling reaches it from several goroutines.
		ws := newLegacyConn(rawWS)

		// Set WebSocket timeouts - short read deadline to detect dead connections
		ws.SetReadDeadline(time.Now().Add(30 * time.Second))
		ws.EnableWriteCompression(false)
		// Signaling is a few kB; one agent must not fill the memory.
		rawWS.SetReadLimit(1 << 20)

		// Track last activity for idle timeout
		lastActivity := time.Now()
		activityMu := sync.Mutex{}

		updateActivity := func() {
			activityMu.Lock()
			lastActivity = time.Now()
			ws.SetReadDeadline(time.Now().Add(30 * time.Second))
			activityMu.Unlock()
			// Keep the node listed as online in the panel while it is connected.
			registry.Touch(nodeID)
		}
		updateActivity()

		// Pongs to our pings and any message from the agent count as activity;
		// otherwise the 30s read deadline drops a healthy connection.
		ws.SetPongHandler(func(string) error {
			updateActivity()
			return nil
		})

		// Enable keep-alive ping handler - respond to pings immediately
		ws.SetPingHandler(func(appData string) error {
			updateActivity()
			return ws.WriteControl(websocket.PongMessage, []byte(appData), time.Now().Add(5*time.Second))
		})

		done := make(chan struct{}) // closed with the connection
		defer close(done)

		// Send periodic pings to keep connection alive (every 10 seconds)
		go func() {
			ticker := time.NewTicker(10 * time.Second)
			defer ticker.Stop()
			for {
				select {
				case <-done:
					return
				case <-ticker.C:
				}
				if err := ws.WriteControl(websocket.PingMessage, []byte{}, time.Now().Add(15*time.Second)); err != nil {
					log.Debugw("Failed to send ping", "error", err)
					return
				}
			}
		}()

		// Idle timeout monitor (close if no activity for 60 seconds)
		go func() {
			ticker := time.NewTicker(15 * time.Second)
			defer ticker.Stop()
			for {
				select {
				case <-done:
					return
				case <-ticker.C:
				}
				activityMu.Lock()
				idle := time.Since(lastActivity)
				activityMu.Unlock()
				if idle > 60*time.Second {
					log.Infow("Closing idle WebSocket", "nodeID", nodeID, "remote", rawWS.RemoteAddr().String(), "idle", idle)
					ws.Close()
					return
				}
			}
		}()

		defer ws.Close()

		// The remote address tells an agent's overlapping connections apart.
		remote := rawWS.RemoteAddr().String()
		log.Infow("WebSocket connected for node: "+nodeID, "remote", remote, "userAgent", c.Request.UserAgent())

		// The node is offline only when its last connection is gone: a reconnect
		// may overlap with this one, in either order.
		agents.add(nodeID, ws)
		defer func() {
			if !agents.remove(nodeID, ws) {
				registry.MarkOffline(nodeID)
				desks.Disconnected(nodeID)
			}
		}()

		// Deleted while this connection was being set up: SetOnDelete's callback
		// did not see it.
		if _, ok := registry.Get(nodeID); !ok {
			return
		}

		// Handle WebSocket messages - bridge between legacy WS and Socket.IO
		for {
			_, msg, err := ws.ReadMessage()
			if err != nil {
				log.Infow("Legacy WebSocket closed", "nodeID", nodeID, "remote", remote, "error", err)
				break
			}
			updateActivity()

			// Parse and route signaling message
			var signalMsg map[string]interface{}
			if err := json.Unmarshal(msg, &signalMsg); err != nil {
				log.Errorw("Failed to parse signaling message", "error", err)
				continue
			}

			msgType, _ := signalMsg["type"].(string)
			log.Debugw("Received signaling message (legacy WS)", "nodeID", nodeID, "type", msgType)

			// Handle ping/pong for keepalive
			if msgType == "ping" {
				pongMsg := map[string]interface{}{
					"type": "pong",
				}
				pongBytes, _ := json.Marshal(pongMsg)
				if err := ws.WriteMessage(websocket.TextMessage, pongBytes); err != nil {
					log.Errorw("WebSocket write failed", "error", err)
					break
				}
				continue
			}

			if desktops.HandleAgentMessage(nodeID, msgType, msg) || updates.HandleAgentMessage(nodeID, msgType, msg) ||
				wakes.HandleAgentMessage(nodeID, msgType, msg) || recorded.HandleAgentMessage(nodeID, msgType, msg) ||
				desks.HandleAgentMessage(nodeID, msgType, msg) {
				continue
			}
			if msgType == "join" {
				// Somebody may have lost this computer while its agent was away.
				tellAllowed(nodeID)
			} else if target, ok := signalMsg["target"].(string); ok && target != "" {
				if !relay(nodeID, target, msgType, signalMsg) {
					log.Warnw("Signaling refused", "type", msgType, "from", nodeID, "target", target)
				}
			} else {
				log.Infow("Signaling message received (no target)", "from", nodeID, "type", msgType)
			}

			// Acknowledge all messages to keep connection alive
			if msgType != "ping" && msgType != "pong" {
				ackMsg := map[string]interface{}{
					"type":          "ack",
					"original_type": msgType,
				}
				ackBytes, _ := json.Marshal(ackMsg)
				if err := ws.WriteMessage(websocket.TextMessage, ackBytes); err != nil {
					log.Errorw("WebSocket write failed for ack", "error", err)
					break
				}
			}
		}
	})

	// Node registration endpoint (see internal/node/enroll.go).
	router.POST("/api/v1/register", node.EnrollHandler(registry, authMgr, node.EnrollOptions{
		EnrollmentKey:    cfg.Auth.EnrollmentKey,
		AllowOpen:        cfg.Auth.AllowOpenEnrollment,
		RequireSignature: cfg.Auth.RequireNodeSignature,
		TokenTTL:         cfg.Auth.TokenExpiry,
		Number:           guard.Number,
	}, log))

	// The tokens of a deleted computer end with it, also when another one takes
	// its ID.
	authMgr.SetNodeKey(registry.KeyID)

	// Meetings (internal/meetings) and the chat (internal/chat): panel users, and
	// guests who see nothing else.
	inMeetings := router.Group("/api/v1")
	inMeetings.Use(authMgr.GinMiddleware(), auth.RequireKind(auth.KindUser, auth.KindMeeting))
	meetingRooms.RegisterRoutes(inMeetings, router.Group("/api/v1"))
	chats.RegisterRoutes(inMeetings, router.Group("/api/v1"))
	pushes.RegisterRoutes(inMeetings)
	if meetingRooms != nil {
		router.Any(meetings.ProxyPath+"/*path", meetingRooms.ProxyHandler())
	}

	// closeSignaling closes the signaling sockets of an account's panels.
	closeSignaling := func(user string) {
		var open []*socket.Socket
		bridge.mu.RLock()
		for address, cli := range bridge.socketIOConns {
			if id, ok := access.UserOf(address); ok && id == user {
				open = append(open, cli)
			}
		}
		bridge.mu.RUnlock()
		for _, cli := range open {
			cli.Disconnect(true)
		}
	}

	// accountChanged closes what an account may no longer use, and tells the
	// others.
	accountChanged := func(before, after *auth.User) {
		if before == nil {
			chats.PeopleChanged(after.Company)
			return
		}
		chats.PeopleChanged(before.Company)
		if after != nil && after.Company != before.Company {
			chats.PeopleChanged(after.Company)
		}
		for _, n := range registry.List() {
			company, _ := registry.Company(n.ID)
			if before.MayUse(n.ID, company) && (after == nil || !after.MayUse(n.ID, company)) {
				tellAllowed(n.ID)
			}
		}
		desktops.Recheck()
		guard.AccountChanged(before, after)
		if after == nil {
			// What those who signed up leave behind, and nobody else is part of, is
			// deleted: the server's admin gets none of it (ADR-017).
			member := companyStore.SignedUp(before.Company)
			go func() {
				meetingRooms.AccountRemoved(before.ID)
				if member {
					meetingRooms.Forget(before.ID)
				}
			}()
			go func() {
				chats.AccountRemoved(before.ID)
				if member {
					chats.Forget(before.ID)
				}
			}()
			pushes.Forget(before.ID)
		} else if (before.Role == auth.RoleMeeting) == (after.Role == auth.RoleMeeting) {
			return
		}
		// The account is gone, or its token is of the wrong kind now.
		closeSignaling(before.ID)
	}

	// Mail: codes for signing up and for new passwords (ADR-017), and news about an
	// account to its owner (ADR-022)
	var mail auth.Mail
	if cfg.Mail.Addr != "" {
		sender, err := mailer.New(mailer.Options{Addr: cfg.Mail.Addr, User: cfg.Mail.User, Password: cfg.Mail.Password, From: cfg.Mail.From})
		if err != nil {
			log.Fatalw("Invalid mail settings (UZEK_SMTP_ADDR, UZEK_SMTP_USER, UZEK_SMTP_PASSWORD, UZEK_SMTP_FROM)", "error", err)
		}
		mail = sender.Send
	}
	// Panel login/refresh (public), /auth/me and two-step sign-in
	auth.RegisterUserRoutes(router.Group("/api/v1"), authMgr, userStore, auth.SignInOptions{
		Mail:      mail,
		Log:       log,
		Companies: companyStore,
		Removed:   func(u *auth.User) { accountChanged(u, nil) },
		Computers: func(company string) int { return len(registry.InCompany(company)) },
	})
	auth.RegisterAccountRoutes(router.Group("/api/v1"), authMgr, userStore, auth.AccountOptions{
		Companies:   companyStore,
		NodeCompany: registry.Company,
		Room:        limits.MoreAccounts,
		Changed:     accountChanged,
		Mail:        mail,
		Log:         log,
	})

	auth.RegisterPasswordRoutes(router.Group("/api/v1"), authMgr, userStore, auth.PasswordOptions{
		Mail: mail,
		// Whoever knew the old password is out: their token is no longer valid,
		// and this ends what they have open.
		Changed: func(user string) {
			for _, n := range registry.List() {
				users := guard.UsersOf(n.ID)
				if others := slices.DeleteFunc(slices.Clone(users), func(id string) bool { return id == user }); len(others) < len(users) {
					tellUsers(n.ID, others)
					tellUsers(n.ID, users)
				}
			}
			desktops.SignOut(user)
			pushes.Forget(user) // before the panels that are still signed in connect again
			chats.SignOut(user)
			closeSignaling(user)
		},
		Log: log,
	})

	// Signing up (ADR-017)
	signUp := auth.SignUpOptions{
		Open:      cfg.Auth.SignUp,
		Companies: companyStore,
		Added:     func(u *auth.User) { chats.PeopleChanged(u.Company) },
		Removed:   func(u *auth.User) { accountChanged(u, nil) },
		Mail:      mail,
		Notice:    auth.Notice(cfg.Auth.NoticeFile),
		Log:       log,
	}
	switch {
	case signUp.Open && accountSettings == nil:
		log.Warnw("Signing up is off: it needs storage.path / UZEK_DB_PATH")
	case signUp.Open && signUp.Mail == nil:
		log.Warnw("Anybody who reaches the panel can sign up, and their emails are NOT checked: set UZEK_SMTP_ADDR")
	case signUp.Open:
		log.Infow("Anybody who reaches the panel can sign up", "mail", cfg.Mail.Addr)
	}
	if signUp.Open && signUp.Notice.Text() == "" {
		log.Warnw("People who sign up are not told what happens to their personal data: UZEK_NOTICE_FILE is missing or not filled in", "file", cfg.Auth.NoticeFile)
	}
	auth.RegisterSignUpRoutes(router.Group("/api/v1"), authMgr, userStore, signUp)

	// REST API: computers and panel users
	api := router.Group("/api/v1")
	api.Use(authMgr.GinMiddleware(), auth.RequireKind(auth.KindNode, auth.KindUser))
	{
		api.GET("/derp/map", derp.GetMapHandler(derpMap))
	}

	// Mesh VPN API (see internal/mesh): node token, DERP verify key, or
	// panel user depending on the route.
	mesh.RegisterRoutes(router.Group("/api/v1"), mesh.HandlerOptions{
		Store:         meshStore,
		AuthMgr:       authMgr,
		Log:           log,
		PollTimeout:   cfg.Mesh.PollTimeout,
		DERPVerifyKey: cfg.Mesh.DERPVerifyKey,
		Disabled:      meshDisabled,
		OnLogin:       registry.SetOS,
		Visible:       guard.Visible,
		Manage:        guard.ManageNode,
	})

	// Computers: a panel user reaches those they may use, an admin manages those
	// of their company (internal/access).
	users := router.Group("/api/v1")
	users.Use(authMgr.GinMiddleware(), auth.RequireKind(auth.KindUser))
	{
		use := users.Group("", guard.UseNode)
		manage := users.Group("", guard.ManageNode)
		managers := users.Group("", guard.Managers)
		operators := users.Group("", guard.Operators)

		users.GET("/nodes", node.ListNodesHandler(registry, guard.Listed, signedIn.Of))
		use.GET("/nodes/:id", node.GetNodeHandler(registry, signedIn.Of))
		manage.DELETE("/nodes/:id", node.DeleteNodeHandler(registry, authMgr))
		manage.PUT("/nodes/:id/tags", node.SetTagsHandler(registry))
		managers.POST("/nodes", node.RegisterNodeHandler(registry, authMgr))
		node.RegisterEnrollmentRoutes(managers, registry, enrollment, guard.Caller)
		guard.RegisterCompanyRoutes(users)
		guard.RegisterSharingRoutes(users)
		signedIn.RegisterRoutes(users)

		operators.GET("/policy", policy.GetPolicyHandler(policyEngine))
		operators.POST("/policy", policy.UpdatePolicyHandler(policyEngine, authMgr))

		// Also who runs the server has no say in a member's computer.
		desktops.RegisterRoutes(use, use.Group("", guard.Operators), router.Group("/api/v1"))
		updates.RegisterRoutes(users, manage)
		wakes.RegisterRoutes(use)
		desks.RegisterRoutes(users)
		ice.RegisterRoutes(users, cfg.ICE)

		fromAgents := router.Group("/api/v1")
		fromAgents.Use(authMgr.GinMiddleware(), auth.RequireKind(auth.KindNode))
		recorded.RegisterRoutes(use, manage, fromAgents, router.Group("/api/v1"))
	}

	// Serve WebRTC test page at /test-webrtc-auto.html (same-origin, no CORS issues)
	router.GET("/test-webrtc-auto.html", func(c *gin.Context) {
		c.Header("Content-Type", "text/html; charset=utf-8")
		c.String(http.StatusOK, testPageHTML)
	})

	httpServer := &http.Server{
		Addr:              cfg.Server.HTTPAddr,
		Handler:           router,
		ReadHeaderTimeout: 10 * time.Second,
		WriteTimeout:      30 * time.Second,
		IdleTimeout:       120 * time.Second,
	}

	// gRPC listener
	grpcListener, err := net.Listen("tcp", cfg.Server.GRPCAddr)
	if err != nil {
		log.Fatalw("Failed to listen on gRPC address", "addr", cfg.Server.GRPCAddr, "error", err)
	}

	// HTTP listener
	httpListener, err := net.Listen("tcp", cfg.Server.HTTPAddr)
	if err != nil {
		log.Fatalw("Failed to listen on HTTP address", "addr", cfg.Server.HTTPAddr, "error", err)
	}

	g, ctx := errgroup.WithContext(context.Background())

	// Start gRPC server
	g.Go(func() error {
		log.Infof("gRPC server listening on %s", cfg.Server.GRPCAddr)
		if err := grpcServer.Serve(grpcListener); err != nil {
			return fmt.Errorf("gRPC server error: %w", err)
		}
		return nil
	})

	// Start HTTP server
	g.Go(func() error {
		log.Infof("HTTP server listening on %s", cfg.Server.HTTPAddr)
		if err := httpServer.Serve(httpListener); err != nil && err != http.ErrServerClosed {
			return fmt.Errorf("HTTP server error: %w", err)
		}
		return nil
	})

	// Wait for shutdown signal
	g.Go(func() error {
		sigCh := make(chan os.Signal, 1)
		signal.Notify(sigCh, syscall.SIGINT, syscall.SIGTERM)
		select {
		case <-ctx.Done():
			return ctx.Err()
		case sig := <-sigCh:
			log.Infof("Received signal %s, shutting down...", sig)
			meetingRooms.Close() // saves what is being recorded
			grpcServer.GracefulStop()
			shutdownCtx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
			defer cancel()
			return httpServer.Shutdown(shutdownCtx)
		}
	})

	err = g.Wait()
	stopPersist() // writes the last-seen times once more
	<-persistDone
	if err != nil {
		log.Errorw("Server error", "error", err)
		os.Exit(1)
	}

	log.Info("Control plane stopped gracefully")
}

// socketIOToken reads the access token from a Socket.IO handshake: the auth
// payload ({token: "..."}) first, then the ?token= query parameter.
func socketIOToken(h *socket.Handshake) string {
	if h == nil {
		return ""
	}
	if m, ok := h.Auth.(map[string]any); ok {
		if t, ok := m["token"].(string); ok && t != "" {
			return t
		}
	}
	if vals := h.Query["token"]; len(vals) > 0 {
		return vals[0]
	}
	return ""
}

// newMeshStore builds the mesh state from the configuration.
func newMeshStore(cfg *config.Config, registry *node.Registry, policyEngine *policy.Engine, log *zap.SugaredLogger) (*mesh.Store, error) {
	var v4, v6 netip.Prefix
	var err error
	if cfg.Mesh.IPv4Prefix != "" {
		if v4, err = netip.ParsePrefix(cfg.Mesh.IPv4Prefix); err != nil {
			return nil, fmt.Errorf("mesh.ipv4_prefix: %w", err)
		}
	}
	if cfg.Mesh.IPv6Prefix != "" {
		if v6, err = netip.ParsePrefix(cfg.Mesh.IPv6Prefix); err != nil {
			return nil, fmt.Errorf("mesh.ipv6_prefix: %w", err)
		}
	}
	derpMap := mesh.DERPMapFromConfig(cfg.DERP)
	return mesh.NewStore(mesh.Options{
		IPv4Prefix:    v4,
		IPv6Prefix:    v6,
		NodeKeyExpiry: cfg.Mesh.NodeKeyExpiry,
		StateFile:     cfg.Mesh.StateFile,
		Lookup: func(id string) (mesh.NodeMeta, bool) {
			name, hostname, tags, ok := registry.Meta(id)
			if !ok {
				return mesh.NodeMeta{}, false
			}
			company, _ := registry.Company(id)
			identity, ok := registry.PublicKey(id)
			return mesh.NodeMeta{Name: name, Hostname: hostname, Tags: tags, Company: company, Identity: identity}, ok
		},
		Rules:       policyEngine.Rules,
		AutoApprove: cfg.Mesh.AutoApprove,
		DERPMap:     func() *mesh.DERPMap { return derpMap },
		Logf:        log.Warnf,
	})
}
