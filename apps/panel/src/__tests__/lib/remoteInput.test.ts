import { agentMouseButton, isExtendedKey, AgentMouseButton } from '@/lib/remoteInput';

describe('agentMouseButton', () => {
  it('maps browser buttons to agent buttons', () => {
    expect(agentMouseButton(0)).toBe(AgentMouseButton.Left);
    // The browser numbers the middle button 1 and the right button 2; the agent the other way round.
    expect(agentMouseButton(1)).toBe(AgentMouseButton.Middle);
    expect(agentMouseButton(2)).toBe(AgentMouseButton.Right);
    expect(agentMouseButton(3)).toBe(AgentMouseButton.XButton1);
    expect(agentMouseButton(4)).toBe(AgentMouseButton.XButton2);
  });

  it('ignores unknown buttons', () => {
    expect(agentMouseButton(5)).toBeNull();
    expect(agentMouseButton(-1)).toBeNull();
  });
});

describe('isExtendedKey', () => {
  it('marks right-hand modifiers and keypad Enter', () => {
    expect(isExtendedKey({ location: 2, key: 'Control' })).toBe(true);
    expect(isExtendedKey({ location: 2, key: 'Alt' })).toBe(true);
    expect(isExtendedKey({ location: 3, key: 'Enter' })).toBe(true);
  });

  it('leaves other keys alone', () => {
    expect(isExtendedKey({ location: 1, key: 'Control' })).toBe(false);
    expect(isExtendedKey({ location: 0, key: 'Enter' })).toBe(false);
    expect(isExtendedKey({ location: 3, key: '5' })).toBe(false);
  });
});
