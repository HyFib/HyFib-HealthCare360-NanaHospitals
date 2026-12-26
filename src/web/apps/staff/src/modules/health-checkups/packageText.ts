import type { PackageDto } from './api';

/** Who a package is for, in words: "Women, 30+ y". */
export function packageAudience(p: Pick<PackageDto, 'gender' | 'minAgeYears' | 'maxAgeYears'>): string {
  const who = p.gender === 'Male' ? 'Men' : p.gender === 'Female' ? 'Women' : 'Everyone';
  const age =
    p.minAgeYears !== null && p.maxAgeYears !== null
      ? `${p.minAgeYears}–${p.maxAgeYears} y`
      : p.minAgeYears !== null
        ? `${p.minAgeYears}+ y`
        : p.maxAgeYears !== null
          ? `≤ ${p.maxAgeYears} y`
          : 'all ages';
  return `${who}, ${age}`;
}
