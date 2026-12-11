import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { FeatureDto } from './api';
import { FeatureList } from './FeatureList';

// The list itself is tested; the confirmation around it is the house ConfirmDialog (Fluent dialogs flake in jsdom).
const portal: FeatureDto = {
  key: 'features.patientPortal',
  code: 'patientPortal',
  name: 'Patient portal',
  description: 'Patients sign in on their own phone to book appointments and see reports.',
  whenOff: 'Patients cannot sign in, register or book appointments online.',
  defaultEnabled: true,
  enabled: true,
  section: 'outsideTheHospital',
  sectionName: 'Outside the hospital',
  needs: [],
  neededBy: [],
  endpoints: 64,
  version: null,
};

const video: FeatureDto = {
  key: 'features.telehealth',
  code: 'telehealth',
  name: 'Video consultations',
  description: 'Doctors see patients over video.',
  whenOff: 'Video consultations disappear from the menus and nobody can join one.',
  defaultEnabled: true,
  enabled: false,
  section: 'outsideTheHospital',
  sectionName: 'Outside the hospital',
  needs: [],
  neededBy: [],
  endpoints: 18,
  version: null,
};

const billing: FeatureDto = {
  key: 'features.billing',
  code: 'billing',
  name: 'Billing',
  description: 'Bills, receipts, deposits and refunds.',
  whenOff: 'No bill is made.',
  defaultEnabled: true,
  enabled: true,
  section: 'billingAndFinance',
  sectionName: 'Billing and finance',
  needs: [],
  neededBy: ['wards'],
  endpoints: 0,
  version: null,
};

const wards: FeatureDto = {
  key: 'features.wards',
  code: 'wards',
  name: 'Wards, beds and nursing',
  description: 'Admissions, beds, nursing and discharge.',
  whenOff: 'Nobody is admitted.',
  defaultEnabled: true,
  enabled: true,
  section: 'inpatient',
  sectionName: 'In-patient',
  needs: ['billing'],
  neededBy: [],
  endpoints: 0,
  version: null,
};

function renderList(features: FeatureDto[] = [portal, video], onChange = vi.fn(), saving = false) {
  render(
    <FluentProvider theme={webLightTheme}>
      <FeatureList features={features} saving={saving} onChange={onChange} />
    </FluentProvider>,
  );
  return onChange;
}

describe('FeatureList', () => {
  it('shows each feature with what it does, what stops while it is off, and whether it is on', () => {
    renderList();

    expect(screen.getByText('Patient portal')).toBeInTheDocument();
    expect(screen.getByText(portal.description)).toBeInTheDocument();
    expect(screen.getByText(portal.whenOff)).toBeInTheDocument();
    expect(screen.getAllByText('When it is off')).toHaveLength(2);

    const portalSwitch = screen.getByRole('switch', { name: 'Patient portal' });
    const videoSwitch = screen.getByRole('switch', { name: 'Video consultations' });
    expect(portalSwitch).toBeChecked();
    expect(videoSwitch).not.toBeChecked();
    // Beside each switch, as in Windows settings.
    expect(screen.getByText('On').closest('label')).toHaveAttribute('for', portalSwitch.id);
    expect(screen.getByText('Off').closest('label')).toHaveAttribute('for', videoSwitch.id);
  });

  it('asks to turn a feature off or on', async () => {
    const onChange = renderList();

    await userEvent.click(screen.getByRole('switch', { name: 'Patient portal' }));
    expect(onChange).toHaveBeenLastCalledWith(portal, false);

    await userEvent.click(screen.getByRole('switch', { name: 'Video consultations' }));
    expect(onChange).toHaveBeenLastCalledWith(video, true);
  });

  it('holds the switches while a change is being saved', () => {
    renderList([portal, video], vi.fn(), true);

    expect(screen.getByRole('switch', { name: 'Patient portal' })).toBeDisabled();
    expect(screen.getByRole('switch', { name: 'Video consultations' })).toBeDisabled();
  });

  it('lists the switches in their sections, in the order the server gives', () => {
    renderList([billing, wards, portal, video]);

    const headings = screen.getAllByRole('heading', { level: 2 }).filter((h) => h.tagName === 'H2' && h.id);
    expect(headings.map((h) => h.textContent)).toEqual(['Billing and finance', 'In-patient', 'Outside the hospital']);
    const outside = screen.getByRole('group', { name: 'Outside the hospital' });
    expect(
      within(outside)
        .getAllByRole('switch')
        .map((s) => s.getAttribute('aria-label')),
    ).toEqual(['Patient portal', 'Video consultations']);
  });

  it('says what each switch needs, what needs it, and when the server does not enforce it yet', () => {
    renderList([billing, wards, portal]);

    expect(screen.getByText('Needs Billing.')).toBeInTheDocument();
    expect(screen.getByText('Needed by Wards, beds and nursing.')).toBeInTheDocument();
    // Billing and the wards are not under their switches yet; the portal is.
    expect(screen.getAllByText(/^Not enforced yet/)).toHaveLength(2);
    const portalCard = screen.getByRole('switch', { name: 'Patient portal' }).closest('section');
    expect(portalCard).not.toBeNull();
    expect(within(portalCard as HTMLElement).queryByText(/^Not enforced yet/)).not.toBeInTheDocument();
  });

  it('leaves a switch free when the others allow the change', () => {
    renderList([billing, { ...wards, enabled: false }]);
    // The wards are off, so Billing may go off too; the wards may come on, as Billing is on.
    expect(screen.getByRole('switch', { name: 'Billing' })).toBeEnabled();
    expect(screen.getByRole('switch', { name: 'Wards, beds and nursing' })).toBeEnabled();
    expect(screen.queryByText(/ first\.$/)).not.toBeInTheDocument();
  });

  it('holds a switch that cannot change as the others stand, and says what to change first', () => {
    const { unmount } = render(
      <FluentProvider theme={webLightTheme}>
        <FeatureList features={[billing, wards]} saving={false} onChange={vi.fn()} />
      </FluentProvider>,
    );
    const billingSwitch = screen.getByRole('switch', { name: 'Billing' });
    expect(billingSwitch).toBeDisabled();
    expect(billingSwitch).toHaveAccessibleDescription('Turn off Wards, beds and nursing first.');
    unmount();

    renderList([
      { ...billing, enabled: false },
      { ...wards, enabled: false },
    ]);
    const wardsSwitch = screen.getByRole('switch', { name: 'Wards, beds and nursing' });
    expect(wardsSwitch).toBeDisabled();
    expect(wardsSwitch).toHaveAccessibleDescription('Turn on Billing first.');
    expect(screen.getByRole('switch', { name: 'Billing' })).toBeEnabled();
  });
});
