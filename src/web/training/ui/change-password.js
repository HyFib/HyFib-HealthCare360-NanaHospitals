// Choosing a new password: at the first sign-in (the temporary password from HR), or at any time.
import { api, showMessage, signOut } from './common.js';

const form = document.getElementById('change');
const message = document.getElementById('message');
document.getElementById('sign-out').addEventListener('click', signOut);

form.addEventListener('submit', async (event) => {
  event.preventDefault();
  const currentPassword = form.current.value;
  const newPassword = form.new.value;
  if (!currentPassword) {
    showMessage(message, 'error', 'Type the password you signed in with.');
    return;
  }
  if ([...newPassword].length < 10) {
    showMessage(message, 'error', 'Your new password needs at least 10 characters.');
    return;
  }
  if (newPassword !== form.again.value) {
    showMessage(message, 'error', 'The two new passwords are not the same. Type them again.');
    form.again.value = '';
    return;
  }
  const button = form.querySelector('button[type="submit"]');
  button.disabled = true;
  const { ok, data } = await api('/change-password', { method: 'POST', body: { currentPassword, newPassword } });
  button.disabled = false;
  if (!ok) {
    showMessage(message, 'error', data.message ?? 'The password was not changed. Try again.');
    return;
  }
  showMessage(message, 'ok', 'Your new password is saved. Opening your training…');
  setTimeout(() => location.assign('/training'), 800);
});

form.current.focus();
