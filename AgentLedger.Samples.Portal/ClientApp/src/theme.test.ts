import { describe, expect, it } from 'vitest';

import { theme } from './theme';
import type { StatusTone } from './utils/status';

/** The WCAG contrast ratio of two `#rrggbb` colours. */
function contrast(first: string, second: string): number {
  const a = luminance(first);
  const b = luminance(second);
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
}

function luminance(hex: string): number {
  const channel = (start: number) => {
    const value = parseInt(hex.slice(start, start + 2), 16) / 255;
    return value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(1) + 0.7152 * channel(3) + 0.0722 * channel(5);
}

// An outlined chip draws its label in the main colour, and the default chip in the text colour.
const chipTextColors: Record<StatusTone, string> = {
  default: theme.palette.text.primary,
  info: theme.palette.info.main,
  success: theme.palette.success.main,
  warning: theme.palette.warning.main,
  error: theme.palette.error.main,
};

describe('theme', () => {
  // A status chip is small text, so WCAG AA asks for 4.5:1 on every surface it sits on.
  it.each(Object.entries(chipTextColors))(
    'theme_GivenTheChipColourOf(%s)_ShouldReachAaContrastOnPaperAndPage',
    (_tone, color) => {
      // Act
      const onPaper = contrast(color, theme.palette.background.paper);
      const onPage = contrast(color, theme.palette.background.default);

      // Assert
      expect(onPaper).toBeGreaterThanOrEqual(4.5);
      expect(onPage).toBeGreaterThanOrEqual(4.5);
    },
  );
});
