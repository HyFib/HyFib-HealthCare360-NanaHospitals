import { describe, expect, it } from 'vitest';
import { versionText } from './systemInfo';

describe('the version staff read', () => {
  it('names the build, which tells two builds of one version apart', () => {
    expect(versionText({ version: '1.0.0', build: 83 })).toBe('1.0.0 (build 83)');
  });

  it('is the version alone for a build made without a number, or a server that does not say', () => {
    expect(versionText({ version: '1.0.0', build: null })).toBe('1.0.0');
    expect(versionText({ version: '1.0.0' })).toBe('1.0.0');
  });
});
