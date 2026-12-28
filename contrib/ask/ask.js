// erikterm's page of questions: the buttons and a note below each <article data-key>, answers that survive a reload, and
// "Send to agent". A page with controls of its own calls erikterm.send({ key: answer, ... }) instead. Served by anything but `erikterm cli ask`, or once that has ended, it offers "Copy answers" instead.
(() => {
  const questions = [...document.querySelectorAll('article[data-key]')];
  const store = 'erikterm-ask:' + location.pathname + ':' + document.title;
  let served = !!document.querySelector('meta[name="erikterm-ask"]'), sent = false, answers = {};
  try { answers = JSON.parse(localStorage.getItem(store)) || {}; } catch { /* a private window */ }

  const make = (tag, props, ...children) => {
    const e = Object.assign(document.createElement(tag), props);
    e.append(...children);
    return e;
  };
  const count = make('strong', {}), fill = make('i', {}), send = make('button', { type: 'button', className: 'ask-send' });
  const bar = make('div', { className: 'ask-bar' }, count, make('span', { className: 'ask-meter' }, fill), send);
  count.setAttribute('role', 'status');
  if (questions.length) questions[0].before(bar);

  const heading = q => (q.querySelector('h1,h2,h3,h4')?.textContent || q.dataset.key).trim();
  const of = q => Object.hasOwn(answers, q.dataset.key) ? answers[q.dataset.key] : (answers[q.dataset.key] = {});
  const given = q => !!(of(q).answer || of(q).note);

  for (const q of questions) {
    const box = make('div', { className: 'ask-answer' });
    const buttons = (q.dataset.choices || 'Yes|No').split('|').map(c => c.trim()).filter(Boolean).map(choice => {
      const b = make('button', { type: 'button', textContent: choice, className: choice.toLowerCase() === 'no' ? 'no' : '' });
      b.onclick = () => { of(q).answer = of(q).answer === choice ? undefined : choice; show(); };
      return b;
    });
    const note = make('input', { value: of(q).note || '', placeholder: 'Add a note (optional)', maxLength: 2000 });
    note.setAttribute('aria-label', 'Note: ' + heading(q));
    note.oninput = () => { of(q).note = note.value.trim() || undefined; show(); };
    box.append(...buttons, note);
    q.append(box);
    q.askShow = () => {
      for (const b of buttons) { b.setAttribute('aria-pressed', String(b.textContent === of(q).answer)); b.disabled = sent; }
      note.disabled = sent;
    };
  }

  function show() {
    const done = questions.filter(given).length;
    questions.forEach(q => q.askShow());
    count.textContent = sent ? 'Sent to the agent. You can close this page.' : `${done} of ${questions.length} answered`;
    fill.style.width = (questions.length ? 100 * done / questions.length : 0) + '%';
    send.textContent = sent ? 'Sent ✓' : served ? 'Send to agent' : 'Copy answers';
    send.disabled = sent || !done;
    try { localStorage.setItem(store, JSON.stringify(answers)); } catch { /* a private window */ }
  }

  const all = () => questions.map(q => ({ key: q.dataset.key, question: heading(q), answer: of(q).answer || null, note: of(q).note || null }));

  async function copy(list) {
    const text = list.map((a, i) => `${i + 1}. ${a.key}: ${a.answer || 'no answer'}${a.note ? ` (${a.note})` : ''}`).join('\n');
    try {
      await navigator.clipboard.writeText(text);
      send.textContent = 'Copied ✓';
    } catch {
      document.querySelector('.ask-copy')?.remove();
      const area = make('textarea', { className: 'ask-copy', value: text, rows: list.length + 1, readOnly: true });
      if (bar.isConnected) bar.after(area); else document.body.prepend(area);
      area.select();
    }
  }

  /** Sends the answers to the agent; false when it isn't waiting. */
  async function post(list) {
    if (!served || sent) return false;
    try {
      const reply = await fetch('answers', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ answers: list }) });
      sent = reply.ok;
    } catch { /* the command has ended */ }
    served = sent;
    show();
    return sent;
  }

  send.onclick = async () => {
    if (!served) return copy(all());
    send.disabled = true;
    if (!await post(all())) count.textContent = 'The agent is no longer waiting. Copy your answers instead.';
  };

  window.erikterm = {
    /** For a page with controls of its own: { key: 'answer' } or [{ key, answer, note }]. True: sent. False: copied, as nobody waits. */
    async send(given) {
      const list = (Array.isArray(given) ? given : Object.entries(given).map(([key, answer]) => ({ key, answer })))
        .map(a => ({ key: String(a.key), question: a.question ?? null, answer: a.answer == null ? null : String(a.answer), note: a.note == null ? null : String(a.note) }));
      if (await post(list)) return true;
      await copy(list);
      return false;
    },
  };
  show();
})();
