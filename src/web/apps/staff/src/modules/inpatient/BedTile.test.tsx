import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { formatTime } from '@hc360/core';
import { render, screen } from '@testing-library/react';
import { describe, expect, it, vi } from 'vitest';
import type { BedBoardItem, BedOccupant } from './api';
import { BedTile } from './BedTile';

// A bed tile's early warning score: the stay's latest score that the server sends, with the time of its set when later
// observations scored nothing, and the server's reason when the stay's latest observations have no score (shown, and in the
// tile's accessible name). The board's own screen test checks the tiles with axe.

const occupant = (patch: Partial<BedOccupant> = {}): BedOccupant => ({
  admissionId: '0192a000-0000-7000-8000-000000000c21',
  admissionNumber: 'IP26000051',
  patientId: '0192a000-0000-7000-8000-000000000021',
  uhid: 'NH26000151',
  patientName: 'Kavya Selvam',
  gender: 'Female',
  age: '3Y',
  consultantName: 'Dr. Meera Iyer',
  admittedAt: '2026-10-01T04:30:00Z',
  lengthOfStayDays: 2,
  expectedDischargeDate: null,
  status: 'Admitted',
  payerType: 'Self',
  ...patch,
});

const bed = (o: BedOccupant): BedBoardItem => ({
  bedId: '0192a000-0000-7000-8000-000000000b21',
  label: 'PW-01',
  roomNumber: null,
  status: 'Occupied',
  statusReason: null,
  statusChangedAt: '2026-10-01T04:30:00Z',
  hasOxygen: false,
  hasVentilator: false,
  hasMonitor: false,
  reservedUntil: null,
  occupant: o,
  alerts: [],
});

const pews22 = {
  chart: 'Pews' as const,
  name: 'PEWS',
  score: 22,
  level: 'emergency',
  call: 'Emergency' as const,
  isComplete: true,
  recordedAt: '2026-10-02T03:30:00Z',
  summary: 'PEWS 22 (emergency)',
};

function show(item: BedBoardItem) {
  return render(
    <FluentProvider theme={webLightTheme}>
      <BedTile bed={item} now={Date.parse('2026-10-02T05:00:00Z')} onOpen={vi.fn()} />
    </FluentProvider>,
  );
}

describe('a bed tile’s early warning score', () => {
  it('shows the latest score by its name', () => {
    show(bed(occupant({ earlyWarning: pews22 })));
    expect(screen.getByText(/· PEWS 22$/)).toBeInTheDocument();
  });

  it('keeps the score, with its time, after observations it cannot score, and says why', async () => {
    const note = 'The observations at 10:30 have none of the PEWS parameters';
    show(bed(occupant({ earlyWarning: pews22, earlyWarningNote: note })));
    expect(screen.getByText(new RegExp(`· PEWS 22 at ${formatTime(pews22.recordedAt)}$`))).toBeInTheDocument();
    expect(screen.getByText(note)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: new RegExp(note) })).toBeInTheDocument();
  });

  it('says why a child has no score while PEWS is not switched on', () => {
    const note = 'PEWS is not switched on at this hospital (the chart awaits clinical sign-off)';
    show(bed(occupant({ earlyWarning: null, earlyWarningNote: note })));
    expect(screen.getByText(note)).toBeInTheDocument();
    expect(screen.queryByText(/· PEWS/)).not.toBeInTheDocument();
  });
});
