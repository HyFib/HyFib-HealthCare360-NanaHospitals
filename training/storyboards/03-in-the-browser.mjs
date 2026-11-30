// Shared video 3 of 3, for every member of staff: what is different because HC360 runs in a browser (Chrome or Edge)
// and not in HC360 Desktop: the address, printing, the few jobs that still need HC360 Desktop, scanners, pop-ups and
// alerts, a shared computer, and a lost connection. It repeats nothing of 00-getting-started (sign-in, the menu, the
// bell, the lock screen, signing out) or 01-everyday-tools. Recorded as the front office executive (Anitha Krishnan).
//
// Sources: docs/requirements/BROWSER-PARITY.md and ADR-016 (web edition), core/print/print.ts, core/connection and
// shell/ConnectionIndicator.tsx, shell/OfflineCopy.tsx, shell/LockScreen.tsx, modules/emr/DigitalSignature.tsx,
// modules/patients/identityCheck.ts, modules/printers/manifest.ts, core/bridge/scans.ts, modules/radiology/viewer.ts.

const nav = { role: 'navigation', name: 'Main navigation' };
const receipts = { role: 'table', name: 'Receipts' };

export default {
  id: '03-in-the-browser',
  title: 'HC360 in your browser: the address, printing, and what to do when the connection is lost',
  role: '*',
  roleLabel: 'All staff',
  user: 'frontoffice',
  signIn: 'on-screen',
  wave: 0,
  audience: 'For every member of staff at Nana Hospitals: what is different now that HC360 opens in a browser.',
  intro:
    'HC360 now opens in a browser, Chrome or Edge. It is the same HC360, with a few differences. This video shows the address, printing, the jobs that still need HC360 Desktop, a shared computer, and what to do when the connection is lost.',
  objectives: [
    'Open HC360 at the hospital’s own address, and keep a shared computer safe.',
    'Print from the browser’s print window, and know which jobs still need HC360 Desktop.',
    'Keep your work and follow the banner when the connection to HC360 is lost.',
  ],
  modules: ['shell', 'print'],
  covers: [],
  scenes: [
    {
      title: 'Open HC360',
      steps: [
        {
          show: { role: 'heading', name: 'Sign in' },
          say: 'HC360 opens in Chrome or Edge, at the hospital’s own address. Your IT help desk gives you the address. Check it before you type your password.',
        },
        {
          show: { role: 'heading', name: 'Sign in' },
          say: 'HC360 opens only on the hospital’s networks, or through its VPN. Nothing is installed on your computer. The browser always opens the current HC360.',
        },
        {
          fill: [{ label: 'User name' }, 'frontoffice'],
          say: 'Sign in as you learned in the first video. Type your user name.',
          zoom: 1.5,
        },
        {
          fill: [{ label: 'Password' }, () => process.env.HC360_DEMO_PASSWORD],
          secret: true,
          say: 'Then your password. On a shared computer, if the browser offers to save it, choose not to.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Sign in' },
          say: 'Click Sign in.',
          wait: { role: 'heading', level: 1 },
        },
      ],
    },
    {
      title: 'Printing',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Billing' },
          say: 'Every print in HC360 now opens the browser’s own print window. Here is one. Open Billing.',
        },
        {
          nav: 'Receipts',
          say: 'Then open Receipts.',
          wait: { role: 'row', name: /NHRC260000002/ },
        },
        {
          click: { role: 'button', name: 'Reprint NHRC260000002' },
          say: 'To print Rajendran Pillai’s receipt again, open the menu on its row.',
          after: 'The menu offers a receipt for the receipt printer, or an A4 receipt.',
          wait: { role: 'menuitem', name: 'A4 receipt' },
          result: { role: 'menu', name: 'Reprint NHRC260000002' },
          zoom: 1.4,
        },
        {
          show: { role: 'menuitem', name: 'Receipt printer (80 mm)' },
          say: 'Choose the paper. HC360 then opens the print window. In it, choose the printer, check the paper, and click Print.',
          zoom: 1.4,
        },
        {
          press: 'Escape',
          say: 'In a browser, HC360 cannot tell you that a printer is paused or offline. After you click Print, check that the paper comes out.',
        },
        {
          show: receipts,
          say: 'Bills, tokens and UHID cards print the same way. At a counter with one printer, IT can set the browser to print at once, with no print window.',
          zoom: 1.2,
        },
      ],
    },
    {
      title: 'What still needs HC360 Desktop',
      steps: [
        {
          click: { within: nav, role: 'button', name: 'Patients' },
          say: 'A few jobs need a device that a browser cannot reach. Open Patients.',
        },
        {
          nav: 'Find patient',
          say: 'Then open Find patient.',
          wait: { role: 'searchbox', name: 'Search patients' },
        },
        {
          show: { role: 'searchbox', name: 'Search patients' },
          say: 'A barcode scanner that plugs into the computer types like a keyboard. Click the box you want to fill, then scan.',
          zoom: 1.4,
        },
        {
          click: { role: 'row', name: /Rajendran Pillai/ },
          say: 'Open a patient’s record.',
          wait: { role: 'tab', name: 'Identity' },
        },
        {
          click: { role: 'tab', name: 'Identity' },
          say: 'Where the hospital uses fingerprint checks, they are made on the Identity tab.',
          wait: { text: /With the patient’s consent, UIDAI confirms/ },
        },
        {
          show: { text: /With the patient’s consent, UIDAI confirms/ },
          say: 'A browser cannot read a fingerprint. Fingerprints are captured in HC360 Desktop. A doctor’s DSC signing token also needs HC360 Desktop. Use a workstation that has it.',
          zoom: 1.3,
        },
        {
          show: { role: 'button', name: /^Notifications/ },
          say: 'Alerts appear only on this bell, inside HC360. Keep the HC360 tab open. If your browser stops a new window that HC360 opens, allow pop-ups for the HC360 address.',
          zoom: 1.8,
        },
      ],
    },
    {
      title: 'A shared computer',
      steps: [
        {
          click: { role: 'button', name: /^Account menu for/ },
          say: 'On a shared computer, closing the tab or the window does not sign you out.',
          wait: { role: 'menu' },
          zoom: 1.4,
        },
        {
          show: { role: 'menuitem', name: 'Sign out' },
          press: 'Escape',
          say: 'Your session stays open, and the next person can carry on as you. Choose Sign out, or lock the screen. Never work in a colleague’s open browser.',
          zoom: 1.4,
        },
      ],
    },
    {
      title: 'When the connection is lost',
      steps: [
        {
          // The connection is cut in the browser itself, as when the WiFi drops: the banner is the real one.
          before: async ({ page }) => {
            await page.context().setOffline(true);
          },
          show: { text: 'This computer is offline' },
          say: 'When HC360 cannot be reached, a banner appears at the top of the screen. It says what is wrong.',
          after: 'Your unsaved work stays on this screen.',
          wait: { text: 'This computer is offline' },
          result: { text: 'This computer is offline' },
        },
        {
          show: { text: 'This computer is offline' },
          say: 'Do not press Refresh, and do not close the tab. Signing in again needs the connection. When it is back, save again with the same details. That does not save twice. If you changed anything, first check whether it was saved.',
        },
        {
          show: { text: 'No offline copy on this computer' },
          say: 'Where HC360 kept an offline copy on this computer, the banner opens it, read only. Here there is none. Work from the printed pre-downtime pack and the paper forms.',
        },
        {
          click: { role: 'button', name: 'Check again' },
          // The connection comes back after the click; the second click asks again, as a person would once it is back.
          after_do: async ({ page }) => {
            await page.context().setOffline(false);
            await page.getByRole('button', { name: 'Check again' }).click({ timeout: 3000 }).catch(() => undefined);
            await page.getByText('This computer is offline').waitFor({ state: 'hidden', timeout: 25000 });
          },
          say: 'HC360 checks the connection every fifteen seconds. Check again asks at once.',
          after: 'When the connection returns, the banner goes, and HC360 refreshes what is on the screen.',
          wait: { role: 'navigation', name: 'Main navigation' },
        },
      ],
    },
  ],
  recap: [
    'Open HC360 at the hospital’s own address, in Chrome or Edge. Never let a shared computer save your password.',
    'Printing opens the browser’s print window: choose the printer, check the paper, click Print.',
    'Fingerprint checks and DSC signing need HC360 Desktop. Closing the tab does not sign you out.',
    'When the connection is lost, keep the screen open, and follow the banner.',
  ],
  check: [
    {
      q: 'You finish work on a shared computer. What do you do?',
      a: 'Choose Sign out, or lock the screen. Closing the tab or the window does not sign you out.',
    },
    {
      q: 'The banner says HC360 cannot be reached while you are typing. What do you not do?',
      a: 'Do not press Refresh and do not close the tab. Your unsaved work stays on the screen. Signing in again needs the connection.',
    },
  ],
};
