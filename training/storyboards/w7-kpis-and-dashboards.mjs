// Wave 7 (insights): KPI definitions, KPI targets, dashboards and BI extracts, recorded as the hospital administrator
// at 11:10 am. The MIS analyst watches too: the screens are the same, and the MIS analyst may build dashboards and
// extracts, but only the hospital administrator sets targets. Nothing is made in setup: the targets, the dashboards of
// the administrator and the extracts all start empty, and the video makes one of each.

const nav = { role: 'navigation', name: 'Main navigation' };
const targetDialog = { role: 'dialog', name: 'Target for Bed occupancy' };
const newDashboard = { role: 'dialog', name: 'New dashboard' };
const addTile = { role: 'dialog', name: 'Add a tile' };
const newExtract = { role: 'dialog', name: 'New BI extract' };

export default {
  id: 'w7-kpis-and-dashboards',
  title: 'Insights: KPI definitions, targets, dashboards and BI extracts',
  role: 'HospitalAdmin',
  roleLabel: 'Hospital administrator',
  user: 'hospitaladmin',
  wave: 7,
  alsoFor: ['MisAnalyst'],
  audience: 'For the hospital administrators and the MIS analyst of Nana Hospitals.',
  intro:
    'Managers ask what a figure means, whether it is good enough, and where to see it every day. This video shows how HC360 answers: KPI definitions, targets, dashboards and BI extracts.',
  objectives: [
    'Read how a KPI is calculated, and from what.',
    'Set a target for a KPI, and say what happens when it is missed.',
    'Build a dashboard, and choose who sees it.',
    'Write a report to an extract for a BI tool, and say what it carries.',
  ],
  modules: ['analytics'],
  covers: ['/analytics/kpis', '/analytics/kpi-targets', '/analytics/dashboards', '/analytics/extracts'],
  scenes: [
    {
      title: 'What a KPI means',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Analytics' },
          say: 'Open Analytics from the menu.',
        },
        {
          nav: 'KPI definitions',
          say: 'Choose KPI definitions. Anyone who reads a figure can check here what it means.',
          after: 'The page lists the eight KPIs of the executive dashboard, and below them every report.',
          wait: { role: 'heading', name: 'KPI definitions' },
        },
        {
          show: { role: 'row', name: /^Bed occupancy/ },
          say: 'Each KPI has its unit, and whether higher or lower is better. Then how it is calculated, and the records its figures come from.',
          zoom: 1.3,
        },
        {
          show: { role: 'row', name: /^Deaths, LAMA and DAMA register/ },
          say: 'The reports are listed too. A report that lists patients says so here. Opening it is recorded for each patient.',
          zoom: 1.3,
        },
        {
          fill: [{ role: 'searchbox', name: 'Search KPIs and reports' }, 'median'],
          say: 'To find a definition, type a word in Search. Type median. The page keeps only what matches.',
          wait: { role: 'row', name: /^Lab turnaround \(median\)/ },
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'Set a target',
      steps: [
        {
          nav: 'KPI targets',
          say: 'Now open KPI targets. Only the hospital administrator sets targets.',
          after: 'None of the eight KPIs has a target yet.',
          wait: { role: 'button', name: 'Set a target for Bed occupancy' },
        },
        {
          click: { role: 'button', name: 'Set a target for Bed occupancy' },
          say: 'Click Set on Bed occupancy.',
          wait: targetDialog,
        },
        {
          fill: [{ within: targetDialog, label: 'Target' }, '75'],
          say: 'Type the target: 75 percent.',
        },
        {
          fill: [{ within: targetDialog, label: 'Amber at' }, '60'],
          say: 'Type the amber threshold. At 60 or below, the KPI needs attention.',
        },
        {
          fill: [{ within: targetDialog, label: 'Red at' }, '50'],
          say: 'Type the red threshold. At 50 or below, the target is missed. For a figure where lower is better, red comes above the target.',
        },
        {
          select: [{ within: targetDialog, label: 'Tell this role when it turns amber or red' }, 'MisAnalyst'],
          native: true,
          say: 'Choose the role to be told. Everyone who holds that role at this hospital is told.',
          zoom: 1.3,
        },
        {
          click: { within: targetDialog, role: 'button', name: 'Save target' },
          say: 'Click Save target.',
          after: 'The target 75.0%, the two thresholds and the role MisAnalyst are saved. This month so far says Not checked yet.',
          wait: { role: 'cell', name: '75.0%' },
        },
        {
          show: { role: 'row', name: /^Bed occupancy/ },
          say: 'HC360 checks this month’s figure every hour. The executive dashboard shows On target, Needs attention or Target missed. The role is told when the figure turns worse.',
          zoom: 1.3,
        },
      ],
    },
    {
      title: 'Build a dashboard',
      steps: [
        {
          nav: 'Dashboards',
          say: 'Next, open Dashboards.',
          after: 'Two hospital templates are listed. Everyone who may read analytics sees them. Make a copy to adapt one.',
          wait: { role: 'heading', name: 'Hospital templates' },
        },
        {
          click: { role: 'button', name: 'New dashboard' },
          say: 'To build your own, click New dashboard.',
          wait: newDashboard,
        },
        {
          fill: [{ within: newDashboard, label: 'Name' }, 'Morning review'],
          say: 'Give it a name: Morning review.',
        },
        {
          click: { within: newDashboard, role: 'switch' },
          say: 'Turn on sharing. Colleagues can then view this dashboard, but only you can change it.',
          zoom: 1.3,
        },
        {
          click: { within: newDashboard, role: 'button', name: 'Create and add tiles' },
          say: 'Click Create and add tiles.',
          wait: { role: 'button', name: 'Add a tile' },
        },
        {
          click: { role: 'button', name: 'Add a tile' },
          say: 'Click Add a tile. Each tile is one report.',
          wait: addTile,
        },
        {
          fill: [{ within: addTile, role: 'searchbox', name: 'Search reports' }, 'occupancy'],
          say: 'Search for the report. Type occupancy.',
          wait: { role: 'button', name: /^Bed occupancy by ward/ },
        },
        {
          click: { within: addTile, role: 'button', name: /^Bed occupancy by ward/ },
          say: 'Choose Bed occupancy by ward. Reports that list patients are not offered here.',
          wait: { within: addTile, role: 'button', name: 'Add tile' },
        },
        {
          click: { within: addTile, role: 'button', name: 'Add tile' },
          say: 'Click Add tile.',
          wait: { role: 'button', name: 'Save dashboard' },
        },
        {
          click: { role: 'button', name: 'Save dashboard' },
          say: 'Click Save dashboard.',
          after: 'The dashboard is saved. It says it is yours, shared with colleagues.',
          wait: { text: /Yours, shared with colleagues/ },
        },
      ],
    },
    {
      title: 'Send a report to a BI tool',
      steps: [
        {
          nav: 'BI extracts',
          say: 'Finally, open BI extracts. An extract writes a report as a file for a tool such as Power BI. Hospital administrators and the MIS analyst may make them.',
          after: 'There are no extracts yet. The page shows the folder where the files are written.',
          wait: { text: 'No BI extracts yet' },
        },
        {
          show: { text: 'Extract folder' },
          say: 'IT shares this folder, read-only, with the BI tool. HC360 writes the files into it. People who may read the folder are chosen by IT.',
          zoom: 1.2,
        },
        {
          click: { role: 'button', name: 'New extract' },
          say: 'Click New extract.',
          wait: newExtract,
        },
        {
          fill: [{ within: newExtract, label: 'Name' }, 'Bed occupancy for Power BI'],
          say: 'Type a name for it.',
        },
        {
          select: [{ within: newExtract, label: 'Report' }, 'Bed occupancy by ward'],
          native: true,
          say: 'Choose the report. A report that lists patients cannot be an extract.',
          zoom: 1.2,
        },
        {
          show: { text: /Each refresh replaces the file, so/ },
          say: 'Each refresh replaces the file with one row for each row of the report, and the facility code first. This report counts beds, and names no patient.',
          zoom: 1.2,
        },
        {
          click: { within: newExtract, role: 'button', name: 'Create extract' },
          say: 'Click Create extract.',
          after: 'The extract is listed, with its file bed-occupancy.csv. Its status says Waiting for the first refresh.',
          wait: { role: 'row', name: /Bed occupancy for Power BI/ },
        },
      ],
    },
  ],
  recap: [
    'KPI definitions show how each figure is calculated, and from what. Patient lists are marked.',
    'A target has two thresholds and a role to tell. Only the hospital administrator sets it.',
    'A dashboard is built from reports. Share it, and colleagues view it; only you change it. An extract writes a report to a folder for a BI tool.',
  ],
  check: [
    {
      q: 'A manager asks what Bed occupancy means. Where do you look?',
      a: 'KPI definitions, under Analytics. It shows how the figure is calculated and the records it comes from.',
    },
    {
      q: 'You share your dashboard with colleagues. What can they do with it?',
      a: 'They can view it. Only you can change it.',
    },
  ],
};
