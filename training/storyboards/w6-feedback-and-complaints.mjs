// Wave 6 (back office): patient feedback, read and acted on. The analytics, the responses, a complaint recorded and
// followed to closing, and the feedback form with its QR code. Recorded as the CRM executive (Sathish Kumar) at
// 11:10 am; the quality manager does the same work. No feedback exists at 11:10 am, so setup records three answers
// taken by phone this morning, one of them a low score that raises a complaint by itself.

const nav = { role: 'navigation', name: 'Main navigation' };

export default {
  id: 'w6-feedback-and-complaints',
  title: 'Feedback: forms, responses, complaints and the analysis',
  role: 'CrmExecutive',
  roleLabel: 'CRM executive',
  user: 'crm',
  wave: 6,
  alsoFor: ['QualityManager'],
  audience:
    'For the CRM executive and the quality manager of Nana Hospitals, who read patient feedback and handle complaints.',
  intro:
    'Patients tell the hospital how it did. HC360 gathers their answers, scores them, and turns a low score into a complaint that someone must resolve. The CRM executive and the quality manager do this work together.',
  objectives: [
    'Read the feedback analysis and follow a low score to its response and its complaint.',
    'Record a complaint, take it, resolve it with what was done, and close it.',
    'Read a feedback form, and know who may change it.',
  ],
  modules: ['feedback'],
  covers: ['/feedback', '/feedback/responses', '/feedback/complaints', '/feedback/forms'],
  setup: async ({ api }) => {
    // This morning the CRM executive phoned three out-patients and took their answers on the out-patient form.
    const crm = await api('crm');
    const forms = await crm.get('/api/v1/feedback/forms?activeOnly=true');
    const opd = (forms.items ?? forms).find((f) => f.code === 'OPD');
    const patient = async (name) => {
      const found = await crm.get(`/api/v1/patients?search=${encodeURIComponent(name)}&pageSize=5`);
      return (found.items ?? found).find((p) => p.fullName === name).id;
    };
    await crm.post('/api/v1/feedback/responses', {
      formId: opd.id,
      patientId: await patient('Ravi Kumar'),
      visitId: null,
      ratings: { doctor: 5, nursing: 5, frontDesk: 4, billing: 4, cleanliness: 5, overall: 5 },
      nps: 10,
      comment: 'The doctor explained everything clearly and registration was quick.',
      wantsCallback: false,
      contactPhone: null,
    });
    await crm.post('/api/v1/feedback/responses', {
      formId: opd.id,
      patientId: await patient('Priya Menon'),
      visitId: null,
      ratings: { doctor: 4, nursing: 4, frontDesk: 3, billing: 4, cleanliness: 4, overall: 4 },
      nps: 8,
      comment: null,
      wantsCallback: false,
      contactPhone: null,
    });
    await crm.post('/api/v1/feedback/responses', {
      formId: opd.id,
      patientId: await patient('Meenakshi Sundaram'),
      visitId: null,
      ratings: { doctor: 4, nursing: 3, frontDesk: 2, billing: 1, cleanliness: 4, overall: 2 },
      nps: 3,
      comment: 'I waited a long time at the billing counter and nobody explained the charges.',
      wantsCallback: true,
      contactPhone: '9876543210',
    });
  },
  scenes: [
    {
      title: 'The analysis',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Patient feedback' },
          say: 'Open Patient feedback from the menu.',
        },
        {
          nav: 'Feedback analytics',
          say: 'Open Feedback analytics.',
          after: 'This screen shows how patients rate the hospital, and how fast complaints are resolved.',
          wait: { role: 'heading', name: 'Feedback analytics' },
        },
        {
          show: { text: 'Net promoter score', exact: true },
          say: 'The net promoter score asks one question: would you recommend us? Scores of 9 and 10 count for us. Scores of 0 to 6 count against us.',
          zoom: 1.2,
        },
        {
          show: { text: 'Low scores', exact: true },
          say: 'A low score is any rating of 2 stars or less, or a recommend score of 6 or less. Each low score raises a complaint by itself.',
          zoom: 1.2,
        },
        {
          show: { text: 'Ratings by aspect', exact: true },
          say: 'Each bar is the average of one aspect. Below 3 stars needs attention.',
        },
        {
          click: { role: 'button', name: /^Low scores/ },
          say: 'Click Low scores to read them.',
          after: 'The responses list now shows the low scores only.',
          wait: { role: 'heading', name: 'Feedback responses' },
        },
      ],
    },
    {
      title: 'Read a response',
      steps: [
        {
          show: { role: 'table', name: 'Feedback responses' },
          say: 'Each row is one answer: when it came, the form, the rating, the recommend score and the sentiment. Sentiment is worked out on the server from the comment.',
          zoom: 1.2,
        },
        {
          click: { role: 'row', name: /Out-patient feedback/ },
          say: 'Click the row to read the whole answer.',
          after: 'The answer shows the stars for each aspect and the comment. The patient asked for a call back, and the low score raised a complaint.',
          wait: { text: /The low score raised complaint/ },
        },
        {
          show: { text: /The low score raised complaint/ },
          say: 'Opening a patient’s feedback is recorded in the audit log. The complaint has its own number.',
          zoom: 1.3,
        },
        {
          press: 'Escape',
          say: 'Close the answer to return to the menu.',
          wait: { role: 'heading', name: 'Feedback responses' },
        },
      ],
    },
    {
      title: 'Handle a complaint',
      steps: [
        {
          nav: 'Complaints',
          say: 'Open Complaints.',
          after: 'The Open tab lists complaints not yet resolved. Open ones come first, then high priority, then the nearest deadline.',
          wait: { role: 'heading', name: 'Complaints' },
        },
        {
          show: { role: 'row', name: /Low feedback score|Feedback/ },
          say: 'The low score is here already, with priority High. HC360 raised it, because a rating of 1 star is high priority. High priority must be resolved within 24 hours. Normal priority has 72 hours.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'Record a complaint' },
          say: 'A relative comes to the desk to complain. Click Record a complaint.',
          wait: { role: 'dialog', name: 'Record a complaint' },
        },
        {
          click: { role: 'radio', name: 'In person' },
          say: 'Choose how it was made. Here, in person.',
          zoom: 1.2,
        },
        {
          fill: [{ label: /^What happened/ }, 'The ward nurse did not answer the bell for 30 minutes on Tuesday night.'],
          say: 'Write what happened, in the complainant’s words.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'About (area)' }, 'Nursing'],
          say: 'Write the area it is about.',
          zoom: 1.2,
        },
        {
          fill: [{ label: 'Contact name' }, 'Selvi Murugan'],
          say: 'Type the complainant’s name.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'dialog', name: 'Record a complaint' }, role: 'button', name: 'Record complaint' },
          say: 'The priority stays Normal. Click Record complaint.',
          after: 'The complaint has its number, the stage Open and its deadline.',
          wait: { text: 'What the complainant said', exact: true },
        },
        {
          click: { role: 'button', name: 'Assign to me' },
          say: 'Someone must own it. Click Assign to me.',
          after: 'You are the owner now.',
          wait: { text: 'You', exact: true },
        },
        {
          click: { role: 'button', name: 'Start handling' },
          say: 'Click Start handling when you begin work on it.',
          wait: { role: 'button', name: 'Mark resolved' },
        },
        {
          click: { role: 'button', name: 'Mark resolved' },
          say: 'When the problem is dealt with, click Mark resolved.',
          wait: { role: 'dialog', name: /Mark the complaint resolved/ },
        },
        {
          fill: [
            { label: 'How was it resolved?' },
            'Spoke to the ward in-charge. The bell was repaired and the nurse was counselled. Called Mrs. Selvi back.',
          ],
          say: 'A note is required. Write what was done. It stays with the complaint.',
          zoom: 1.2,
        },
        {
          click: { within: { role: 'dialog', name: /Mark the complaint resolved/ }, role: 'button', name: 'Mark resolved' },
          say: 'Click Mark resolved.',
          after: 'The resolution is kept on the complaint, and the stage is Resolved.',
          wait: { role: 'button', name: 'Close' },
        },
        {
          show: { role: 'button', name: 'Close' },
          say: 'A resolved complaint is not closed yet. Close it once the complainant is satisfied. If the problem is not fixed, reopen it with a reason. Anyone who handles complaints may close it.',
          zoom: 1.4,
        },
        {
          click: { role: 'button', name: 'Close' },
          say: 'Click Close.',
          after: 'The complaint is Closed.',
          wait: { text: /Closed/, exact: false },
        },
      ],
    },
    {
      title: 'Feedback forms',
      steps: [
        {
          nav: 'Feedback forms and QR codes',
          say: 'Open Feedback forms and QR codes.',
          after: 'Each form is a questionnaire for out-patients, in-patients, the portal or the QR posters.',
          wait: { role: 'heading', name: 'Feedback forms and QR codes' },
        },
        {
          click: { role: 'row', name: /OPD Out-patient feedback/ },
          say: 'Open the Out-patient feedback form.',
          wait: { text: 'Questionnaire', exact: true },
        },
        {
          show: { text: 'Questionnaire', exact: true },
          say: 'The form asks for ratings from 1 to 5 stars on the aspects ticked here, the recommend question and a comment box. Changes apply to every QR poster, kiosk and link of this form.',
        },
        {
          show: { text: 'QR code', exact: true },
          say: 'The QR code is for posters and kiosks. Here it asks an administrator to set the hospital’s portal address first. Only people who manage feedback may change a form: the CRM executive, the quality manager and the hospital administrator.',
        },
      ],
    },
  ],
  recap: [
    'The analysis shows the recommend score, the low scores and the average of each aspect. Every low score raises a complaint.',
    'A complaint has an owner and a deadline: 24 hours for high priority, 72 hours for normal. Resolve it with a note, then close it.',
    'Only people who manage feedback may change a form: the CRM executive, the quality manager and the hospital administrator.',
  ],
  check: [
    {
      q: 'What raises a complaint from feedback by itself?',
      a: 'A low score: any rating of 2 stars or less, or a recommend score of 6 or less.',
    },
    {
      q: 'What must you write to mark a complaint resolved?',
      a: 'A note of what was done. It stays with the complaint.',
    },
  ],
};
