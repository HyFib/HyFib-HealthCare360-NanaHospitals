// Wave 6 (back office): the quality manager's dashboard and the corrective and preventive actions register (first of two
// parts; the second is w6-quality-surveillance-and-downtime). Recorded as the quality manager (Dr. Meera Krishnan) at
// 11:10 am. The viewer has watched w6-quality-manager (incidents, indicators, risks). setup() makes what the nurse of the
// female ward and her colleagues did earlier: two incidents, and three actions at three stages.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-quality-dashboard-and-capa',
  title: 'Quality: the dashboard and corrective actions',
  role: 'QualityManager',
  roleLabel: 'Quality manager',
  user: 'quality',
  wave: 6,
  audience: 'For the quality manager of Nana Hospitals, who has watched the incidents video.',
  intro:
    'The quality dashboard shows the state of safety in the hospital on one page. The corrective action register follows every action until a second person has checked that it worked.',
  objectives: [
    'Read the quality dashboard and find what is overdue.',
    'Find an action in the register by its status and see when it can be checked.',
    'Plan an action, start it and mark it done with what was done.',
  ],
  modules: ['quality'],
  covers: ['/quality', '/quality/capas'],
  setup: async ({ api }) => {
    const nurse = await api('nurse');
    const quality = await api('quality');
    const nurseMe = await nurse.get('/api/v1/auth/me');
    const report = async (body) => {
      const made = await nurse.post('/api/v1/quality/incidents', {
        isAnonymous: false,
        flagAsSentinel: false,
        ...body,
      });
      await quality.post(`/api/v1/quality/incidents/${made.id}/transition`, { status: 'UnderReview', note: null });
      return made.id;
    };
    const fall = await report({
      type: 'PatientFall',
      severity: 'Mild',
      occurredAt: '2026-11-10T21:30:00+05:30',
      location: 'Female general ward',
      description: 'A patient slipped on a wet floor near the bathroom at night and had a small bruise on her knee.',
      immediateAction: 'The patient was helped up and checked by the doctor on duty.',
    });
    const drug = await report({
      type: 'MedicationError',
      severity: 'NoHarm',
      occurredAt: '2026-11-14T09:20:00+05:30',
      location: 'Female general ward',
      description: 'A dose was given forty minutes after its time because the chart was not checked at the round.',
      immediateAction: 'The doctor was told and the next dose was given on time.',
    });
    const plan = async (incidentId, action, dueDate) => {
      const made = await quality.post('/api/v1/quality/capas', {
        source: 'Incident',
        incidentId,
        riskId: null,
        type: 'Corrective',
        action,
        ownerUserId: nurseMe.id,
        dueDate,
      });
      if (typeof made === 'string') return made;
      if (made?.id) return made.id;
      const list = await quality.get('/api/v1/quality/capas?status=&pageSize=50');
      const rows = list.items ?? list;
      return rows.find((c) => c.action === action).id;
    };
    // An action whose due date has passed: the planner may move a due date back, the nurse has not started it.
    const overdue = await plan(fall, 'Put a non-slip mat and a warning sign at the bathroom door of the female ward.', '2026-11-30');
    const detail = await quality.get(`/api/v1/quality/capas/${overdue}`);
    await quality.put(`/api/v1/quality/capas/${overdue}`, {
      action: detail.action,
      ownerUserId: detail.ownerUserId,
      dueDate: '2026-11-12',
      effectivenessCheckDue: detail.effectivenessCheckDue ?? null,
      version: detail.version,
    });
    // An action the nurse has finished: it waits for the check.
    const done = await plan(drug, 'Check the medicine chart at the start of every round and sign each dose on time.', '2026-11-30');
    await nurse.post(`/api/v1/quality/capas/${done}/start`, {});
    await nurse.post(`/api/v1/quality/capas/${done}/complete`, {
      note: 'The ward sister briefed every nurse and put a chart check on the round sheet.',
    });
  },
  scenes: [
    {
      title: 'The quality dashboard',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Quality and safety' },
          say: 'Open Quality and safety from the menu.',
        },
        {
          nav: 'Quality dashboard',
          say: 'Open the Quality dashboard.',
          after: 'It counts the incidents, the actions, the risks and the indicators of the last 12 months.',
          wait: { role: 'heading', name: 'Quality dashboard' },
        },
        {
          show: { role: 'button', name: /^Actions overdue/ },
          say: 'Start with Actions overdue. An action is overdue when its due date has passed and it is not yet done.',
          zoom: 1.3,
        },
        {
          show: { role: 'table', name: 'Most overdue actions' },
          say: 'Most overdue actions lists the worst ones, with how late each is. Someone must chase these first.',
          zoom: 1.2,
        },
        {
          show: { role: 'combobox', name: 'Period' },
          say: 'Period changes the dates the dashboard covers. The rest of the page follows it.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'Find an action and see when it can be checked',
      steps: [
        {
          nav: 'Corrective actions (CAPA)',
          say: 'Open Corrective actions.',
          after: 'Each action has an owner, a due date, an effect check date and a status.',
          wait: { role: 'heading', name: 'Corrective and preventive actions' },
        },
        {
          select: [{ label: 'Status' }, 'Awaiting check'],
          native: true,
          say: 'Choose the status Awaiting check. These are actions that their owner says are done.',
          after: 'One action is listed: the medicine chart check.',
          wait: { role: 'row', name: /Check the medicine chart/ },
        },
        {
          click: { role: 'row', name: /Check the medicine chart/ },
          say: 'Open the action.',
          wait: { role: 'button', name: 'Check effectiveness' },
        },
        {
          click: { role: 'button', name: 'Check effectiveness' },
          say: 'Click Check effectiveness. A second person must do this. The owner and the person who marked it done cannot.',
          wait: { role: 'dialog', name: /^Did .* work/ },
        },
        {
          show: { text: 'Effective can be recorded only from the check date; not effective can be recorded any day.' },
          say: 'The check date is 30 days after the action is done, unless the hospital sets another wait. Before it, only Not effective can be recorded.',
          zoom: 1.2,
        },
        { press: 'Escape', say: 'Close this window. The evidence of an effective action is entered from the check date.' },
      ],
    },
    {
      title: 'Plan an action and mark it done',
      steps: [
        {
          nav: 'Corrective actions (CAPA)',
          say: 'Open Corrective actions again.',
          wait: { role: 'button', name: 'Plan an action' },
        },
        {
          click: { role: 'button', name: 'Plan an action' },
          say: 'An indicator that misses its target needs an action. Click Plan an action.',
          wait: { role: 'dialog', name: /^Plan a corrective/ },
        },
        {
          select: [{ label: 'Arising from' }, 'Quality indicator off target'],
          native: true,
          say: 'Choose where the action comes from: here, a quality indicator off target.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Action' }, 'Hold a hand hygiene refresher in every ward and audit 20 observations each week.'],
          say: 'Write the action.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Owner' }, 'Meera'],
          say: 'Choose the owner.',
          wait: { role: 'option', name: /Meera Krishnan/ },
        },
        {
          click: { role: 'option', name: /Meera Krishnan/ },
          say: 'Here, yourself. A person cannot verify an action that they own.',
        },
        {
          click: { role: 'button', name: 'Plan action' },
          say: 'Click Plan action.',
          after: 'The action is in the register as Open, with its due date.',
          wait: { role: 'row', name: /Hold a hand hygiene refresher/ },
        },
        {
          click: { role: 'row', name: /Hold a hand hygiene refresher/ },
          say: 'Open the new action.',
          wait: { role: 'button', name: 'Start' },
        },
        {
          click: { role: 'button', name: 'Start' },
          say: 'The owner clicks Start when the work begins.',
          wait: { role: 'button', name: 'Mark done' },
        },
        {
          click: { role: 'button', name: 'Mark done' },
          say: 'When the work is finished, click Mark done.',
          wait: { role: 'dialog', name: /^Mark .* as done/ },
        },
        {
          fill: [{ label: 'What was done' }, 'Refresher held in all wards. 20 observations audited in the first week.'],
          say: 'Write what was done. The second person reads this as the evidence.',
          zoom: 1.3,
        },
        {
          click: { within: { role: 'dialog' }, role: 'button', name: 'Mark done' },
          say: 'Click Mark done.',
          after: 'The action now waits for its check, from a date 30 days away.',
          wait: { text: 'Awaiting check' },
        },
      ],
    },
  ],
  recap: [
    'The dashboard shows what is overdue, which risks are highest and which indicators are off target.',
    'Every action has an owner, a due date and a status. Use the status filter to find the ones that wait for a check.',
    'A second person checks that an action worked. The owner and whoever marked it done cannot, and Effective is recorded only from the check date.',
  ],
  check: [
    {
      q: 'Who can check that a corrective action worked?',
      a: 'A second person of the quality team. Not the owner, and not the person who marked the action done.',
    },
    {
      q: 'An action was marked done today. Can it be recorded as effective today?',
      a: 'No. Effective can be recorded only from the check date, 30 days after it is done unless the hospital sets another wait. Not effective can be recorded any day.',
    },
  ],
};
