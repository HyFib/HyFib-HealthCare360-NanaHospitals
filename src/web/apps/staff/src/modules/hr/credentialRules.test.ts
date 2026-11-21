import { describe, expect, it } from 'vitest';
import { saysLifetime } from './credentialRules';

describe('saysLifetime', () => {
  it.each(['Lifetime registration', 'registered for life', 'LIFETIME', '  Valid FOR LIFE  '])(
    'accepts "%s"',
    (notes) => {
      expect(saysLifetime(notes)).toBe(true);
    },
  );

  it.each(['', '   ', null, undefined, 'wildlife officer', 'BLS: life support course', 'life'])(
    'does not accept %j',
    (notes) => {
      expect(saysLifetime(notes)).toBe(false);
    },
  );
});
