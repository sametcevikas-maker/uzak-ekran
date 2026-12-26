/**
 * @jest-environment-options {"url": "http://192.168.1.20:3000/"}
 */
import { controlPlaneUrl } from '@/lib/controlPlane';

test('a page at any other address uses the control plane that was built in', () => {
  process.env.NEXT_PUBLIC_SOCKET_URL = 'http://server:8080/';
  expect(controlPlaneUrl()).toBe('http://server:8080');
  delete process.env.NEXT_PUBLIC_SOCKET_URL;
});
