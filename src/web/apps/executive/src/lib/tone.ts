import { tokens } from '@fluentui/react-components';
import type { ChangeTone } from '@hc360/core';

/** The colour of a trend line: green when the figure got better, red when worse, the brand colour otherwise. */
export function toneColour(tone: ChangeTone): string {
  return tone === 'bad'
    ? tokens.colorPaletteRedForeground1
    : tone === 'good'
      ? tokens.colorPaletteGreenForeground1
      : tokens.colorBrandForeground1;
}
