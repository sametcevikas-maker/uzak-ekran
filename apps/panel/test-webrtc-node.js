const WebSocket = require('ws');
const { RTCPeerConnection, RTCSessionDescription, RTCIceCandidate } = require('wrtc');

const token = 'eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJ1emVrLWNvbnRyb2wtcGxhbmUiLCJzdWIiOiJ0ZXN0LW5vZGUtMDAxIiwiZXhwIjoxNzk1ODU4MDg3LCJpYXQiOjE3OTU4NTcxODcsIm5vZGVfaWQiOiJ0ZXN0LW5vZGUtMDAxIn0.od4id3pNEKQB1slENokXf-t4gMRBHx7iTX4-kG6Ul3I';

const ws = new WebSocket('ws://localhost:8080/api/v1/ws?token=' + token);

let pc = null;

ws.on('open', async () => {
    console.log('WebSocket connected');
    
    // Send join message
    ws.send(JSON.stringify({ type: 'join', target: 'panel' }));
    
    // Create peer connection
    pc = new RTCPeerConnection({
        iceServers: [
            { urls: 'stun:stun.l.google.com:19302' },
            { urls: 'stun:stun1.l.google.com:19302' },
        ],
        bundlePolicy: 'max-bundle',
    });
    
    pc.onconnectionstatechange = () => {
        console.log('Connection state:', pc.connectionState);
    };
    
    pc.oniceconnectionstatechange = () => {
        console.log('ICE state:', pc.iceConnectionState);
    };
    
    pc.onicecandidate = (event) => {
        if (event.candidate && ws.readyState === WebSocket.OPEN) {
            console.log('ICE candidate:', event.candidate.candidate.substring(0, 60) + '...');
            ws.send(JSON.stringify({
                type: 'ice-candidate',
                target: 'test-node-001',
                payload: {
                    candidate: event.candidate.candidate,
                    sdpMid: event.candidate.sdpMid,
                    sdpMLineIndex: event.candidate.sdpMLineIndex,
                }
            }));
        }
    };
    
    pc.ontrack = (event) => {
        console.log('Track received:', event.track.kind);
        if (event.track.kind === 'video') {
            console.log('Video track received! Width/height would be available here');
            // In a real app, you'd attach to a video element
        }
    };
    
    // Create data channels
    const inputChannel = pc.createDataChannel('input', { ordered: true });
    inputChannel.onopen = () => console.log('Input channel opened');
    inputChannel.onclose = () => console.log('Input channel closed');
    inputChannel.onmessage = (e) => console.log('Input message:', e.data);
    
    const fileChannel = pc.createDataChannel('file', { ordered: true });
    fileChannel.onopen = () => console.log('File channel opened');
    
    const clipboardChannel = pc.createDataChannel('clipboard', { ordered: true });
    clipboardChannel.onopen = () => console.log('Clipboard channel opened');
    
    // Create offer
    const offer = await pc.createOffer();
    await pc.setLocalDescription(offer);
    
    ws.send(JSON.stringify({
        type: 'offer',
        target: 'test-node-001',
        payload: offer
    }));
    console.log('Offer sent');
});

ws.on('message', async (data) => {
    try {
        const msg = JSON.parse(data.toString());
        console.log('Received:', msg.type);
        
        if (msg.type === 'answer') {
            await pc.setRemoteDescription(new RTCSessionDescription(msg.payload));
            console.log('Answer set');
        } else if (msg.type === 'offer') {
            await pc.setRemoteDescription(new RTCSessionDescription(msg.payload));
            const answer = await pc.createAnswer();
            await pc.setLocalDescription(answer);
            ws.send(JSON.stringify({
                type: 'answer',
                target: 'test-node-001',
                payload: answer
            }));
            console.log('Answer sent');
        } else if (msg.type === 'ice-candidate' && msg.payload) {
            await pc.addIceCandidate(new RTCIceCandidate(msg.payload));
            console.log('ICE candidate added');
        } else if (msg.type === 'peer-connected') {
            console.log('Peer connected:', msg.peerId);
        } else if (msg.type === 'ack') {
            console.log('Ack for:', msg.original_type);
        }
    } catch (e) {
        console.error('Error:', e.message);
    }
});

ws.on('close', () => {
    console.log('WebSocket closed');
    if (pc) pc.close();
    process.exit(0);
});

ws.on('error', (err) => {
    console.error('Error:', err.message);
    if (pc) pc.close();
    process.exit(1);
});

// Timeout after 30 seconds
setTimeout(() => {
    console.log('Timeout');
    if (pc) pc.close();
    ws.close();
    process.exit(0);
}, 30000);
