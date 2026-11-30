// Wave 4 (diagnostics): the radiology registers and set-up screens. Imaging turnaround, the PCPNDT Form F register and
// the procedures and report templates. Recorded as the radiologist (Dr. Vikram Shetty) at 11:10 am
// (src/web/demo/story.mjs). Radiographers watch too: they see Imaging turnaround, and they record Form F details, but
// the register and the set-up screens are the radiologist's (diagnostics.md, permissions table). The training morning
// holds no ultrasound in pregnancy, so the Form F register is empty and its download is shown, not used.

const nav = { role: 'navigation', name: 'Main navigation' };
const dialog = { role: 'dialog' };

export default {
  id: 'w4-radiology-registers',
  title: 'Radiology: turnaround, the PCPNDT Form F register, procedures and templates',
  role: 'Radiologist',
  roleLabel: 'Radiologist',
  user: 'radiologist',
  wave: 4,
  alsoFor: ['Radiographer'],
  audience: 'For radiologists and radiographers of the Nana Hospitals imaging department.',
  intro:
    'Three more Radiology screens: how fast studies are done, the register of ultrasounds in pregnancy, and what the department offers. The radiologist keeps the register and the set-up. Both of you read the turnaround.',
  objectives: [
    'Read the imaging turnaround for a day and a modality.',
    'Know what the PCPNDT Form F register holds, and who completes each form.',
    'Add a report template, and find the procedure that needs Form F.',
  ],
  modules: ['radiology'],
  covers: ['/radiology/tat', '/radiology/form-f', '/radiology/setup'],
  scenes: [
    {
      title: 'Imaging turnaround',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Radiology' },
          say: 'Open Radiology from the menu.',
        },
        {
          nav: 'Imaging turnaround',
          say: 'Open the Imaging turnaround screen. Radiologists and radiographers both see it.',
          after: 'The screen shows today: 19/11/2026.',
          wait: { role: 'table', name: 'Imaging turnaround by modality' },
        },
        {
          show: { role: 'img', name: /Median turnaround per modality/ },
          say: 'The chart shows the median time for each modality. The first bar is order to scan. The second is scan to report.',
          zoom: 1.2,
        },
        {
          show: { role: 'row', name: /Digital X-ray/ },
          say: 'The table gives the studies, the reported ones, and the times. Under each time, 90% is the time that nine studies in ten stay within.',
          zoom: 1.3,
        },
        {
          show: { role: 'heading', name: 'Repeated images' },
          say: 'Repeated images lists the reasons radiographers gave for a repeat. It is for training and equipment checks. Today none is recorded.',
          zoom: 1.3,
        },
        {
          select: [{ label: 'Modality' }, 'Ultrasound'],
          native: true,
          say: 'To look at one modality, choose it. The dates change the period in the same way.',
          after: 'No ultrasound study was done today, so the screen says so.',
          wait: { text: 'No studies in this period' },
        },
        {
          select: [{ label: 'Modality' }, 'All'],
          native: true,
          say: 'Choose All to see every modality again.',
          wait: { role: 'table', name: 'Imaging turnaround by modality' },
        },
      ],
    },
    {
      title: 'The Form F register',
      steps: [
        {
          nav: 'PCPNDT Form F register',
          say: 'Open the PCPNDT Form F register. Radiologists and the hospital administrator see it. Radiographers do not.',
          wait: { role: 'table', name: 'Form F register' },
        },
        {
          show: { text: /Appropriate Authority/ },
          say: 'Every ultrasound in pregnancy needs a Form F. This register lists the month’s forms. Send them to the Appropriate Authority by the 5th of the next month.',
          zoom: 1.3,
        },
        {
          show: { role: 'columnheader', name: 'Woman' },
          say: 'Each row is one woman’s form: her UHID, the pregnancy, who referred her, the indications, the result and the doctor.',
          zoom: 1.3,
        },
        {
          show: { label: 'Month' },
          say: 'Choose the Month to open an earlier register. This morning no form is recorded, so the register is empty.',
          zoom: 1.4,
        },
        {
          show: { role: 'button', name: 'Download CSV' },
          say: 'Download CSV makes the file for the Appropriate Authority. It holds the women’s names, UHIDs and results. HC360 writes your name in the audit log.',
          zoom: 1.3,
        },
        {
          show: { role: 'table', name: 'Form F register' },
          say: 'The radiographer or the radiologist records the woman’s details before the scan. The scan does not start without them. The doctor who scanned completes the form with the result, then signs the report.',
        },
      ],
    },
    {
      title: 'Procedures and templates',
      steps: [
        {
          nav: 'Procedures and templates',
          say: 'Open Procedures and templates. This screen is the radiologist’s.',
          after: 'The Procedures tab lists what can be ordered in imaging.',
          wait: { role: 'table', name: 'Imaging procedures' },
        },
        {
          show: { role: 'columnheader', name: 'Slot' },
          say: 'Each procedure has a modality, a body part, a slot length, whether it usually needs contrast, and the preparation the patient is told.',
          zoom: 1.2,
        },
        {
          click: { text: 'Ultrasound obstetric (pregnancy)' },
          say: 'Click the obstetric ultrasound to open it.',
          wait: { role: 'dialog', name: 'Ultrasound obstetric (pregnancy)' },
        },
        {
          show: { role: 'switch', name: /needs PCPNDT Form F/ },
          say: 'This switch makes the procedure need Form F. The scan starts only after the woman’s declaration. Its report is signed only with the form completed.',
          zoom: 1.4,
        },
        {
          press: 'Escape',
          say: 'Press Escape to close it without a change.',
          wait: { role: 'table', name: 'Imaging procedures' },
        },
        {
          click: { role: 'tab', name: 'Report templates' },
          say: 'Open the Report templates tab. A template holds the usual wording of a normal study.',
          wait: { role: 'table', name: 'Report templates' },
        },
        {
          click: { role: 'button', name: 'Add template' },
          say: 'Click Add template.',
          wait: { role: 'dialog', name: 'Add report template' },
        },
        {
          fill: [{ label: 'Code' }, 'TPL-DX-ABDOMEN'],
          say: 'Type a code.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Name' }, 'Abdomen X-ray, normal'],
          say: 'Type the name.',
          zoom: 1.3,
        },
        {
          select: [{ label: 'Modality' }, 'Digital X-ray (DX)'],
          native: true,
          say: 'Choose the modality.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Body part' }, 'Abdomen'],
          say: 'Type the body part. HC360 offers templates for the study’s body part first.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Findings' }, 'Bowel gas pattern is normal. No dilated loops. No abnormal calcification.'],
          say: 'Write the normal findings. The radiologist edits them for each patient.',
          zoom: 1.3,
        },
        {
          fill: [{ label: 'Impression' }, 'No significant abnormality detected on the abdominal radiograph.'],
          say: 'Write the usual impression.',
          zoom: 1.3,
        },
        {
          click: { within: dialog, role: 'button', name: 'Add template' },
          say: 'Click Add template.',
          after: 'The new template is in the list, In use.',
          wait: { text: /TPL-DX-ABDOMEN/ },
          result: { text: /TPL-DX-ABDOMEN/ },
        },
      ],
    },
  ],
  recap: [
    'Imaging turnaround shows order to scan and scan to report for each modality.',
    'The Form F register lists the month’s ultrasounds in pregnancy, to send by the 5th of the next month.',
    'A procedure marked for Form F cannot be scanned or signed without the form.',
  ],
  check: [
    {
      q: 'What makes an ultrasound need a Form F?',
      a: 'The procedure is marked as an ultrasound in pregnancy. The scan then starts only after the woman’s declaration.',
    },
    {
      q: 'When are the month’s Form F forms sent to the Appropriate Authority?',
      a: 'By the 5th of the next month.',
    },
  ],
};
