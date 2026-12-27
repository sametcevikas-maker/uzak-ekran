import { render, screen } from '@testing-library/react';
import '@testing-library/jest-dom';
import { MemberUsage } from '@/components/MemberUsage';

const limits = { computers: 10, accounts: 5, storage: 1024 ** 3 };
const company = { id: 'c_1', name: 'Can', accounts: 1, computers: 3, signed_up: true, limits };

describe('MemberUsage', () => {
  it('shows what is used of what', () => {
    render(<MemberUsage company={{ ...company, storage: 512 * 1024 ** 2 }} limits={limits} />);
    expect(screen.getByText('3 / 10')).toBeInTheDocument();
    expect(screen.getByText('1 / 5')).toBeInTheDocument();
    expect(screen.getByText('512 MB / 1 GB')).toBeInTheDocument();
  });

  it('says only the limit where the server could not count', () => {
    render(<MemberUsage company={company} limits={limits} />);
    expect(screen.getByText('en çok 1 GB')).toBeInTheDocument();
  });
});
