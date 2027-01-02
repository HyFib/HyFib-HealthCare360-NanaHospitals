import { FluentProvider, Toaster, webLightTheme } from '@fluentui/react-components';
import { bridge, type DeviceInfo } from '@hc360/core';
import { TOASTER_ID } from '@hc360/ui';
import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AdministrationElsewhere } from './AdministrationElsewhere';

// A Windows account that pressed "Skip for now" when HC360 Desktop first started could never be enrolled afterwards, so an
// administrator there read where administration opens and had no way to make it open.

const DEVICE: DeviceInfo = {
  deviceId: null,
  deviceSecret: null,
  deviceName: 'PC-1',
  machineName: 'PC-1',
  appVersion: '1.0.1',
  osVersion: 'Windows 11',
  kiosk: false,
};

const ENROL = { name: 'Enrol this computer' };

/** The note, once HC360 Desktop has answered what this computer is. */
async function renderNote() {
  render(
    <FluentProvider theme={webLightTheme}>
      <AdministrationElsewhere />
      <Toaster toasterId={TOASTER_ID} />
    </FluentProvider>,
  );
  await act(async () => undefined);
  expect(screen.getByText(/open in HC360 Desktop on a computer IT has enrolled/)).toBeInTheDocument();
}

function inDesktop(device: Partial<DeviceInfo>) {
  vi.spyOn(bridge, 'isDesktop', 'get').mockReturnValue(true);
  vi.spyOn(bridge, 'deviceInfo').mockResolvedValue({ ...DEVICE, ...device });
  return vi.spyOn(bridge, 'enrolDevice').mockResolvedValue(undefined);
}

describe('AdministrationElsewhere', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('opens the enrolment window in HC360 Desktop', async () => {
    const enrolDevice = inDesktop({ canEnrol: true });
    await renderNote();

    await userEvent.click(screen.getByRole('button', ENROL));

    expect(enrolDevice).toHaveBeenCalledOnce();
  });

  it('says so when the window could not be opened', async () => {
    inDesktop({ canEnrol: true }).mockRejectedValue(new Error('timeout'));
    await renderNote();

    await userEvent.click(screen.getByRole('button', ENROL));

    expect(await screen.findByText('Could not open the enrolment window')).toBeInTheDocument();
  });

  it.each([
    ['a kiosk or queue display', { kiosk: true, canEnrol: false }],
    ['an HC360 Desktop from before it could enrol later', {}],
  ])('offers nothing on %s', async (_, device) => {
    inDesktop(device);
    await renderNote();

    expect(screen.queryByRole('button', ENROL)).not.toBeInTheDocument();
  });

  it('offers nothing in a browser, which cannot be enrolled', async () => {
    const deviceInfo = vi.spyOn(bridge, 'deviceInfo');
    await renderNote();

    expect(screen.queryByRole('button', ENROL)).not.toBeInTheDocument();
    expect(deviceInfo).not.toHaveBeenCalled();
  });
});
