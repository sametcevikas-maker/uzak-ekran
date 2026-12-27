import type { Metadata } from 'next';
import { GuestPage } from '@/components/meeting/GuestPage';

export const metadata: Metadata = {
  title: 'Toplantıya katılın',
  description: 'Program kurmadan, tarayıcıdan görüntülü ve sesli toplantı.',
  robots: { index: false, follow: false },
};

/** Where a link for guests leads: a meeting for people without an account. */
export default function Page() {
  return <GuestPage />;
}
