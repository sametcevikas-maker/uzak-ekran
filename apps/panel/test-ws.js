const WebSocket = require('ws');

const token = 'eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJpc3MiOiJ1emVrLWNvbnRyb2wtcGxhbmUiLCJzdWIiOiJ0ZXN0LW5vZGUtMDAxIiwiZXhwIjoxNzk1ODU4MDg3LCJpYXQiOjE3OTU4NTcxODcsIm5vZGVfaWQiOiJ0ZXN0LW5vZGUtMDAxIn0.od4id3pNEKQB1slENokXf-t4gMRBHx7iTX4-kG6Ul3I';

const ws = new WebSocket('ws://localhost:8080/api/v1/ws?token=' + token);

ws.on('open', () => {
    console.log('WebSocket connected');
    
    // Send join message
    ws.send(JSON.stringify({ type: 'join', target: 'panel' }));
    
    // Send offer (mock)
    setTimeout(() => {
        ws.send(JSON.stringify({
            type: 'offer',
            target: 'test-node-001',
            payload: { type: 'offer', sdp: 'test' }
        }));
    }, 1000);
});

ws.on('message', (data) => {
    console.log('Received:', data.toString());
});

ws.on('close', () => {
    console.log('WebSocket closed');
    process.exit(0);
});

ws.on('error', (err) => {
    console.error('Error:', err.message);
    process.exit(1);
});

// Timeout after 10 seconds
setTimeout(() => {
    console.log('Timeout');
    ws.close();
    process.exit(0);
}, 10000);
