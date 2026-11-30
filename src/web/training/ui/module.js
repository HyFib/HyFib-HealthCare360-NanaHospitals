// A module: the video (with what has been watched sent to the server), its chapters, and its quiz. The server keeps
// the answers; this page sees a question's explanation only after the attempt is sent.
import { api, clock, el, fill, fillBar, joinAnd, length, showMessage } from './common.js';

const id = decodeURIComponent(location.pathname.split('/').filter(Boolean).pop());
const video = document.getElementById('video');
const message = document.getElementById('message');
const quizMessage = document.getElementById('quiz-message');
const startButton = document.getElementById('start');
const form = document.getElementById('quiz-form');
const result = document.getElementById('result');

let assigned = false;
let attempt = null;

// ------------------------------------------------------------------------------------- what has been watched
// The ranges played, [from, to] in seconds of the video. Sent every 15 seconds, and when the video is paused or ends,
// and when the page is hidden or closed.
let current = null;
const pending = [];

function closeRange() {
  if (current && current[1] - current[0] >= 0.25) pending.push(current);
  current = null;
}

video.addEventListener('timeupdate', () => {
  if (video.paused || video.seeking) return;
  const t = video.currentTime;
  if (current && t >= current[1] && t - current[1] <= 3) current[1] = t;
  else {
    closeRange();
    current = [t, t];
  }
});
video.addEventListener('seeking', closeRange);
video.addEventListener('pause', () => {
  closeRange();
  send();
});
video.addEventListener('ended', () => {
  if (current) current[1] = Math.max(current[1], video.currentTime);
  closeRange();
  send();
});
// The quiz counts what was watched at up to double speed.
video.addEventListener('ratechange', () => {
  if (video.playbackRate > 2) video.playbackRate = 2;
});
video.addEventListener('error', () => {
  showMessage(
    message,
    'error',
    'The video could not be played in this browser. Try again, or use Google Chrome. If it still does not play, tell HR.',
  );
});
document.addEventListener('visibilitychange', () => {
  if (document.visibilityState === 'hidden') send(true);
});
window.addEventListener('pagehide', () => send(true));
setInterval(() => send(), 15000);

async function send(leaving = false) {
  if (!assigned) return;
  const ranges = pending.splice(0);
  if (current && current[1] > current[0]) {
    ranges.push([current[0], current[1]]);
    current = [current[1], current[1]];
  }
  if (!ranges.length) return;
  const {
    ok,
    status: code,
    data,
  } = await api('/progress', {
    method: 'POST',
    body: { module: id, ranges },
    keepalive: leaving,
  });
  if (ok) update(data.status);
  else if (code === 0 || code >= 500) pending.unshift(...ranges); // sent again with the next post
}

function seek(seconds) {
  video.currentTime = seconds;
  video.scrollIntoView({ block: 'center', behavior: 'smooth' });
  video.play().catch(() => {});
}

// ------------------------------------------------------------------------------------------------ the page

function timeButton(seconds, label) {
  return el(
    'button',
    { type: 'button', onclick: () => seek(seconds) },
    el('span', { class: 'time', text: clock(seconds) }),
    el('span', { text: label }),
  );
}

function update(s) {
  if (!s) return;
  document.getElementById('meter').style.width = `${s.watchedPercent}%`;
  document.getElementById('meter-box').setAttribute('aria-label', `Watched ${s.watchedPercent}%`);
  document.getElementById('watched').textContent =
    s.quiz === 'watch'
      ? `You have watched ${s.watchedPercent}% of this video. The quiz opens at 90%.`
      : `You have watched ${s.watchedPercent}% of this video.`;

  const rewatch = document.getElementById('rewatch');
  rewatch.hidden = s.quiz !== 'rewatch';
  document
    .getElementById('rewatch-list')
    .replaceChildren(...s.rewatch.map((p) => el('li', {}, timeButton(p.at, `Watch again from ${p.label}`))));

  const intro = document.getElementById('quiz-intro');
  startButton.disabled = s.quiz !== 'ready';
  if (s.quiz === 'watch') {
    intro.textContent = 'The quiz has 5 questions. It opens when you have watched 90% of the video.';
    startButton.textContent = 'Start the quiz';
  } else if (s.quiz === 'rewatch') {
    intro.textContent = `Your last score was ${s.lastScore}%. Before you try again, watch the video again from ${joinAnd(s.rewatch.map((p) => p.label))}.`;
    startButton.textContent = 'Try the quiz again';
  } else if (s.complete) {
    intro.textContent = `You passed with ${s.bestScore}%. You can take the quiz again to practise; your best score is kept.`;
    startButton.textContent = 'Practise the quiz';
  } else if (s.attempts) {
    intro.textContent = `Your last score was ${s.lastScore}%. You need 80% (4 of 5) to pass. You can try again now.`;
    startButton.textContent = 'Try the quiz again';
  } else {
    intro.textContent = 'The quiz has 5 questions. Answer 4 of them right (80%) to pass.';
    startButton.textContent = 'Start the quiz';
  }
}

startButton.addEventListener('click', async () => {
  startButton.disabled = true;
  await send();
  const { ok, data } = await api(`/quiz/${encodeURIComponent(id)}/start`);
  if (!ok) {
    showMessage(quizMessage, 'warn', data.message ?? 'The quiz could not start. Try again.');
    update(data.status);
    return;
  }
  quizMessage.hidden = true;
  result.hidden = true;
  attempt = data;
  showQuestions(data.questions);
});

function showQuestions(questions) {
  form.replaceChildren(
    el('p', { text: 'Choose one answer for each question. Then press "Send my answers".' }),
    ...questions.map((q, i) =>
      el(
        'fieldset',
        { 'data-question': q.id },
        el('legend', { text: `${i + 1}. ${q.stem}` }),
        ...q.options.map((option, j) =>
          el(
            'label',
            { class: 'option' },
            el('input', { type: 'radio', name: `q${i}`, value: String(j) }),
            el('span', { text: option }),
          ),
        ),
      ),
    ),
    el('div', { id: 'answer-message', hidden: true }),
    el('button', { type: 'submit', text: 'Send my answers' }),
  );
  form.hidden = false;
  startButton.hidden = true;
  document.getElementById('quiz-intro').hidden = true;
  form.scrollIntoView({ block: 'start', behavior: 'smooth' });
}

form.addEventListener('submit', async (event) => {
  event.preventDefault();
  const answers = attempt.questions.map((_, i) => {
    const chosen = form.querySelector(`input[name="q${i}"]:checked`);
    return chosen ? Number(chosen.value) : null;
  });
  const missing = answers.map((a, i) => (a == null ? String(i + 1) : null)).filter(Boolean);
  const answerMessage = document.getElementById('answer-message');
  if (missing.length) {
    showMessage(
      answerMessage,
      'error',
      `Answer every question. Question ${joinAnd(missing)} ${missing.length === 1 ? 'has' : 'have'} no answer yet.`,
    );
    return;
  }
  const button = form.querySelector('button[type="submit"]');
  button.disabled = true;
  await send();
  const { ok, data } = await api(`/quiz/${encodeURIComponent(id)}/submit`, {
    method: 'POST',
    body: { attemptId: attempt.attemptId, answers },
  });
  button.disabled = false;
  if (!ok) {
    showMessage(answerMessage, 'error', data.message ?? 'Your answers were not sent. Try again.');
    return;
  }
  showResult(data);
});

function showResult(data) {
  form.hidden = true;
  form.replaceChildren();
  attempt = null;
  fill(
    result,
    el('h3', { text: 'Your result' }),
    el('p', { class: 'score', text: `${data.score}%` }),
    el('p', { text: `${data.correct} of ${data.total} answers are right.` }),
    data.passed
      ? el('div', { class: 'message ok', role: 'status', text: 'Well done. You passed this quiz.' })
      : el('div', {
          class: 'message warn',
          role: 'status',
          text: 'You did not pass this time. You need 80% (4 of 5 answers right) to pass.',
        }),
    data.wrong.length
      ? el('h3', {
          text: data.wrong.length === 1 ? 'The answer that was not right' : 'The answers that were not right',
        })
      : null,
    el(
      'ol',
      { class: 'review' },
      ...data.wrong.map((w) =>
        el(
          'li',
          { 'data-question': w.id },
          el('p', {}, el('strong', { text: w.stem })),
          el('p', { text: `Your answer: ${w.yourAnswer}` }),
          el('p', { text: `Why: ${w.why}` }),
          el('button', {
            type: 'button',
            class: 'secondary',
            text: `Watch again from ${w.label}`,
            onclick: () => seek(w.at),
          }),
        ),
      ),
    ),
    data.passed
      ? null
      : el('p', {
          text: 'Watch each of these parts for at least 30 seconds (or until the next step starts). Then the quiz opens again, with some new questions.',
        }),
    el('p', {}, el('a', { class: 'button secondary', href: '/training', text: 'Back to my modules' })),
  );
  result.hidden = false;
  startButton.hidden = false;
  document.getElementById('quiz-intro').hidden = false;
  update(data.status);
  result.scrollIntoView({ block: 'start', behavior: 'smooth' });
}

async function load() {
  const { ok, data } = await api(`/module/${encodeURIComponent(id)}`);
  if (!ok) {
    showMessage(message, 'error', data.message ?? 'This module could not be loaded.');
    document.querySelector('.player').hidden = true;
    return;
  }
  fillBar(data.user);
  const { module: m } = data;
  assigned = data.assigned;
  document.title = `${m.title} · HC360 training`;
  document.getElementById('title').textContent = m.title;
  document.getElementById('meta').textContent = [m.roleLabel, data.optional ? 'Optional' : null, length(m.seconds)]
    .filter(Boolean)
    .join(' · ');
  document
    .getElementById('chapters')
    .replaceChildren(...m.chapters.map((c) => el('li', {}, timeButton(c.start, c.title))));
  document.getElementById('objectives').replaceChildren(...m.objectives.map((o) => el('li', { text: o })));
  video.src = `/training/videos/${encodeURIComponent(m.id)}.mp4`;
  if (assigned) update(data.status);
  else {
    document.getElementById('watched').textContent = 'You are previewing this module: it is not on your list.';
    document.getElementById('quiz-intro').textContent = 'This module has no quiz for you.';
    document.getElementById('meter-box').hidden = true;
  }
  const target = location.hash && document.getElementById(location.hash.slice(1));
  if (target && !target.hidden) target.scrollIntoView({ block: 'start' });
}

load();
