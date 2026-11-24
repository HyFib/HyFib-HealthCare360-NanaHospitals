// The sign-in page (/training when signed out).
import { api, showMessage } from './common.js';

const form = document.getElementById('sign-in');
const message = document.getElementById('message');

form.addEventListener('submit', async (event) => {
  event.preventDefault();
  const username = form.username.value.trim();
  const password = form.password.value;
  if (!username || !password) {
    showMessage(message, 'error', 'Type your user name and your password.');
    return;
  }
  const button = form.querySelector('button[type="submit"]');
  button.disabled = true;
  const { ok, data } = await api('/login', { method: 'POST', body: { username, password } });
  button.disabled = false;
  if (!ok) {
    showMessage(message, 'error', data.message ?? 'Sign-in failed. Try again.');
    form.password.value = '';
    form.password.focus();
    return;
  }
  location.assign(data.mustChange ? '/training/change-password' : '/training');
});

document.getElementById('username').focus();
