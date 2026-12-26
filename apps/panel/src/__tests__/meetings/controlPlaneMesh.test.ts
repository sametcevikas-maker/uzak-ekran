/**
 * @jest-environment-options {"url": "http://100.64.0.3:3000/"}
 */
import { controlPlaneSocketUrl, controlPlaneUrl } from '@/lib/controlPlane';

afterEach(() => {
  delete process.env.NEXT_PUBLIC_SOCKET_URL;
});

test('a page at a mesh address reaches the control plane there, on its own port', () => {
  process.env.NEXT_PUBLIC_SOCKET_URL = 'http://100.79.207.62:8080';
  expect(controlPlaneUrl()).toBe('http://100.64.0.3:8080');
  expect(controlPlaneSocketUrl()).toBe('ws://100.64.0.3:8080');
});

test('unless the one that was built in is https', () => {
  process.env.NEXT_PUBLIC_SOCKET_URL = 'https://api.example';
  expect(controlPlaneUrl()).toBe('https://api.example');
});
