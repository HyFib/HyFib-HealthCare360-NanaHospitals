import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanGuestName, keepGuestName, readGuestName } from './guestName';
import { GuestNameStep } from './GuestNameStep';

// The SMS link works for whoever it reaches: the patient, or a neighbour her son forwarded it to. Whoever joins says who
// they are, and the doctor admits or declines each person waiting by that name.

describe('cleanGuestName', () => {
  it('keeps a name of 2 to 60 characters as typed, without extra spaces, as the hub does', () => {
    expect(cleanGuestName('  Ravi   Kumar ')).toBe('Ravi Kumar');
    expect(cleanGuestName('Ravi (son)')).toBe('Ravi (son)');
    expect(cleanGuestName('லட்சுமி')).toBe('லட்சுமி');
    expect(cleanGuestName('Jo')).toBe('Jo');
    expect(cleanGuestName('a'.repeat(60))).toBe('a'.repeat(60));
  });

  it('refuses a missing, one-letter or over-long name', () => {
    expect(cleanGuestName('')).toBeNull();
    expect(cleanGuestName('   ')).toBeNull();
    expect(cleanGuestName(' A ')).toBeNull();
    expect(cleanGuestName('a'.repeat(61))).toBeNull();
  });

  it('refuses control and invisible formatting characters, and keeps the joiners Indian scripts use', () => {
    expect(cleanGuestName('As\u0007ha')).toBeNull();
    expect(cleanGuestName('‮ahsa')).toBeNull();
    expect(cleanGuestName('As​ha')).toBeNull();
    expect(cleanGuestName('क्‌ष')).toBe('क्‌ष');
    expect(cleanGuestName('ക്‍ഷമ')).toBe('ക്‍ഷമ');
  });
});

describe('the name kept for this tab', () => {
  afterEach(() => sessionStorage.clear());

  it('is kept per consultation, and read back only while it is a name', () => {
    keepGuestName('session-1', 'Lakshmi');
    sessionStorage.setItem('hc360:portal:tele-name:session-2', ' ');

    expect(readGuestName('session-1')).toBe('Lakshmi');
    expect(readGuestName('session-2')).toBeNull();
    expect(readGuestName('session-3')).toBeNull();
  });
});

describe('GuestNameStep', () => {
  function showStep() {
    const onContinue = vi.fn();
    render(
      <FluentProvider theme={webLightTheme}>
        <GuestNameStep onContinue={onContinue} />
      </FluentProvider>,
    );
    return onContinue;
  }

  it('asks who is joining, with the name left empty for them to give', () => {
    showStep();

    expect(screen.getByRole('heading', { name: 'Who is joining?' })).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: /Your name/ })).toHaveValue('');
  });

  it('does not go on without a name', async () => {
    const onContinue = showStep();

    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));
    await userEvent.type(screen.getByRole('textbox', { name: /Your name/ }), 'R');
    await userEvent.click(screen.getByRole('button', { name: 'Continue' }));

    expect(onContinue).not.toHaveBeenCalled();
    expect(screen.getByText('Enter your name: 2 to 60 letters.')).toBeInTheDocument();
  });

  it('goes on with the name given, as the hub keeps it', async () => {
    const onContinue = showStep();

    await userEvent.type(screen.getByRole('textbox', { name: /Your name/ }), '  Ravi   (son) ');
    await userEvent.keyboard('{Enter}');

    expect(onContinue).toHaveBeenCalledWith('Ravi (son)');
  });
});
