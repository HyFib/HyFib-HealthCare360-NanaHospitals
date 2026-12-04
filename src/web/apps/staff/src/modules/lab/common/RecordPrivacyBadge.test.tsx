import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { RecordPrivacyBadge } from './RecordPrivacyBadge';
import type { RecordPrivacy } from './types';

function renderBadge(privacy: RecordPrivacy) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <RecordPrivacyBadge {...privacy} />
    </FluentProvider>,
  );
}

// EHR-07: a department list's row for a patient whose chart the user may not open is marked as the ward screens mark it.
describe('the mark on a work-list row the user may not open', () => {
  it('reads "Restricted" for a restricted record, whose name the server sends as "Restricted patient"', () => {
    renderBadge({ isRestricted: true });
    expect(screen.getByText('Restricted')).toBeInTheDocument();
    expect(screen.queryByText('Confidential')).not.toBeInTheDocument();
  });

  it('reads "Confidential" for a record in a sensitive category the user does not hold, naming no category', () => {
    renderBadge({ isConfidential: true });
    expect(screen.getByText('Confidential')).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/HIV|mental|MTP|sexual/i);
  });

  it('shows nothing for a record the user may open, or a server that sends neither', () => {
    const { container } = renderBadge({ isRestricted: false, isConfidential: false });
    expect(container.textContent).toBe('');
    renderBadge({});
    expect(screen.queryByText('Restricted')).not.toBeInTheDocument();
  });
});
