import { describe, expect, it } from 'vitest';
import { sessionName } from './sessionName';

describe('sessionName', () => {
  it('names an enrolled computer, and otherwise the app', () => {
    expect(sessionName({ clientType: 'desktop', deviceName: 'Reception 2' })).toBe('Reception 2');
    expect(sessionName({ clientType: 'desktop', deviceName: null })).toBe('HC360 Desktop');
    expect(sessionName({ clientType: 'web', deviceName: null })).toBe('Web browser');
  });

  it('tells a session of the executive dashboard, which is reached over the internet, from a browser at the hospital', () => {
    expect(sessionName({ clientType: 'executive', deviceName: null })).toBe('Executive dashboard (over the internet)');
  });
});
