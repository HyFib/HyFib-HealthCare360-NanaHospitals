// Wave 0, for the roles that must sign in with a code: sign in with an authenticator code. Recorded as the HR manager
// (Kalaiselvi Murthy) on a server that asks for two-step verification, as the hospital's does. The video sets the code
// up at the first sign-in and types it at the second. The key that the set-up screen shows is read from the page
// during the run and kept in memory only; the code is computed for the server's clock (pipeline/totp.mjs). Nothing
// secret is written here.

import { totp } from '../pipeline/totp.mjs';

const PERIOD = 30000;

/** The server's clock now, in milliseconds: its Date header, plus the time this computer has waited since. */
async function serverNow(state) {
  if (!state.clock) {
    const response = await fetch(`${process.env.HC360_SERVER ?? 'https://localhost:7360'}/health/live`);
    state.clock = { server: new Date(response.headers.get('date')).getTime(), local: Date.now() };
  }
  return state.clock.server + (Date.now() - state.clock.local);
}

const pause = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

/**
 * The code a phone shows now for the key kept in state. It waits for a fresh 30-second period when fewer than
 * 4 seconds remain in this one, or when `after` (a period already used) has not passed yet: a code works once.
 */
async function codeNow(state, afterPeriod = -1) {
  for (;;) {
    const now = await serverNow(state);
    const period = Math.floor(now / PERIOD);
    if (period > afterPeriod && PERIOD - (now % PERIOD) > 4000) {
      state.usedPeriod = period;
      return totp(state.key, now);
    }
    await pause(1000);
  }
}

export default {
  id: '04-authenticator',
  title: 'Sign in with an authenticator code',
  role: 'HrManager',
  roleLabel: 'HR manager',
  user: 'hrmanager',
  signIn: 'on-screen',
  server: { enforceMfa: true },
  wave: 0,
  alsoFor: ['SuperAdmin', 'HospitalAdmin', 'Accountant'],
  audience:
    'For the HR manager, the hospital administrator, the accountant and the system administrator, and for anyone who holds an administrative right.',
  intro:
    'Some accounts in HC360 can change pay, money and access. They sign in with two things: the password, and a six-digit code from an authenticator app on your own phone. This video shows the first sign-in, every later sign-in, and what to do when the phone is lost.',
  objectives: [
    'Set up two-step verification at your first sign-in.',
    'Sign in with your password and the code from your phone.',
    'Know what to do when a code fails, or when the phone is lost.',
  ],
  modules: ['account'],
  covers: [],
  scenes: [
    {
      title: 'Why a code',
      steps: [
        {
          show: { role: 'heading', name: 'Sign in' },
          say: 'HR managers, hospital administrators, accountants and system administrators must sign in with a code. So must anyone who holds an administrative right. A stolen password alone cannot open HC360.',
        },
        {
          fill: [{ label: 'User name' }, 'hrmanager'],
          say: 'At your first sign-in, type your user name and your password as usual.',
          zoom: 1.5,
        },
        {
          fill: [{ label: 'Password' }, () => process.env.HC360_DEMO_PASSWORD],
          secret: true,
          say: 'Your password stays as it is. The code is added to it: it does not replace the password.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Sign in' },
          say: 'Click Sign in.',
          after:
            'HC360 does not open your home page. It asks you to turn on two-step verification. Until you do, this account can do nothing else.',
          wait: { role: 'heading', name: 'Turn on two-step verification' },
        },
      ],
    },
    {
      title: 'Set up the code on your phone',
      steps: [
        {
          fill: [{ label: 'Your password (to start)' }, () => process.env.HC360_DEMO_PASSWORD],
          secret: true,
          say: 'Type your password again. HC360 asks because the way you sign in is about to change.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Set up two-step verification' },
          say: 'Click Set up two-step verification.',
          after: 'A square code and a key appear.',
          wait: { text: "Can't scan? Enter this key in the app instead:" },
        },
        {
          show: { text: '1. Open Microsoft Authenticator or Google Authenticator and scan this code.' },
          say: 'On your own phone, open Microsoft Authenticator or Google Authenticator. Add an account, and scan the square code on the screen.',
        },
        {
          show: { text: "Can't scan? Enter this key in the app instead:" },
          say: 'If the camera cannot scan, type the key shown under the code into the app. Never photograph this screen, and never send the code or the key to anyone.',
        },
        {
          show: { text: "Can't scan? Enter this key in the app instead:" },
          say: 'Set this up only on your own phone, never on a shared one. The code belongs to you alone.',
        },
        {
          // The key is read from the page and kept in memory only. The code is computed for the server's clock.
          before: async ({ page, state }) => {
            const row = page.getByText("Can't scan? Enter this key in the app instead:").locator('xpath=following-sibling::div[1]');
            state.key = (await row.innerText()).replace(/\s+/g, '');
            state.code = await codeNow(state);
          },
          fill: [{ label: /6-digit code/ }, ({ state }) => state.code],
          secret: true,
          say: 'The app now shows a six-digit code. Type it here.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Turn on' },
          say: 'Click Turn on.',
          after: 'Your home page opens. The sign-in is complete.',
          wait: { role: 'heading', name: /^Good morning/ },
        },
      ],
    },
    {
      title: 'Check it, and sign in again',
      steps: [
        {
          click: { role: 'button', name: /^Account menu for/ },
          say: 'Open your account menu to see where the setting is kept.',
          wait: { role: 'menu' },
          zoom: 1.4,
        },
        {
          click: { role: 'menuitem', name: 'My account and security' },
          say: 'Choose My account and security.',
          after: 'The badge under your name now reads Two-step verification on.',
          wait: { text: 'Two-step verification on' },
        },
        {
          show: { text: 'Two-step verification on' },
          say: 'As the first screen said, your other devices are signed out once it is on. Sign in there again.',
        },
        {
          click: { role: 'button', name: /^Account menu for/ },
          say: 'Now sign out, and sign in again, as you will at every shift.',
          wait: { role: 'menu' },
          zoom: 1.4,
        },
        {
          click: { role: 'menuitem', name: 'Sign out' },
          say: 'Choose Sign out.',
          wait: { role: 'heading', name: 'Sign in' },
        },
        {
          fill: [{ label: 'User name' }, 'hrmanager'],
          say: 'Type your user name.',
          zoom: 1.5,
        },
        {
          fill: [{ label: 'Password' }, () => process.env.HC360_DEMO_PASSWORD],
          secret: true,
          say: 'Type your password.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Sign in' },
          say: 'Click Sign in.',
          after: 'HC360 now asks for the six-digit code from your authenticator app.',
          wait: { role: 'heading', name: 'Two-step verification' },
        },
        {
          // A code works once: this one is of a later 30-second period than the one used at set-up.
          before: async ({ state }) => {
            state.code = await codeNow(state, state.usedPeriod);
          },
          fill: [{ label: 'Verification code' }, ({ state }) => state.code],
          secret: true,
          say: 'Open the app and type the code it shows. A code lasts 30 seconds. If it changes while you type, type the new one.',
          zoom: 1.5,
        },
        {
          click: { role: 'button', name: 'Verify' },
          say: 'Click Verify.',
          after: 'Your home page opens.',
          wait: { role: 'heading', name: /^Good morning/ },
        },
      ],
    },
    {
      title: 'When a code fails, or the phone is lost',
      steps: [
        {
          show: { role: 'heading', name: /^Good morning/ },
          say: 'If codes keep failing, check the time on your phone. Set it to automatic. A wrong clock gives wrong codes.',
        },
        {
          show: { role: 'heading', name: /^Good morning/ },
          say: 'If you lose your phone or change it, tell the IT help desk at once. An administrator then resets your two-step verification.',
        },
        {
          show: { role: 'heading', name: /^Good morning/ },
          say: 'The reset waits for a second administrator to approve it. After that, you set up the code again at your next sign-in.',
        },
        {
          show: { role: 'heading', name: /^Good morning/ },
          say: 'For these accounts, two-step verification cannot be turned off.',
        },
      ],
    },
  ],
  recap: [
    'These accounts sign in with the password and a six-digit code from an authenticator app on your own phone.',
    'At the first sign-in, scan the square code, type the code the app shows, and click Turn on. Never share the code or the key.',
    'A code lasts 30 seconds. If codes fail, set the phone’s time to automatic. If you lose the phone, tell the IT help desk at once.',
  ],
  check: [
    {
      q: 'The code on your phone changes while you are typing it. What do you do?',
      a: 'Type the new code. A code lasts 30 seconds.',
    },
    {
      q: 'You lose the phone that holds your authenticator. What do you do?',
      a: 'Tell the IT help desk at once. An administrator resets it, a second administrator approves, and you set up the code again at your next sign-in.',
    },
  ],
};
