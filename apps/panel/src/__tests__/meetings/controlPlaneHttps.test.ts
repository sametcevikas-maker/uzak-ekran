/**
 * @jest-environment-options {"url": "https://pc.example/"}
 */
import { controlPlaneSocketUrl, controlPlaneUrl } from '@/lib/controlPlane';

afterEach(() => {
  delete process.env.NEXT_PUBLIC_SOCKET_URL;
});

test('a page over https reaches the control plane at its own address', () => {
  process.env.NEXT_PUBLIC_SOCKET_URL = 'http://server:8080';
  expect(controlPlaneUrl()).toBe('https://pc.example');
  expect(controlPlaneSocketUrl()).toBe('wss://pc.example');
});

test('unless the one that was built in is https too', () => {
  process.env.NEXT_PUBLIC_SOCKET_URL = 'https://api.example';
  expect(controlPlaneUrl()).toBe('https://api.example');
});
