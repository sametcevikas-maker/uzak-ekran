'use client';

import dynamic from 'next/dynamic';

// The devices, the room and the link behind the # are the browser's.
const GuestMeeting = dynamic(() => import('@/components/meeting/GuestMeeting'), { ssr: false });

export const GuestPage = () => <GuestMeeting />;
