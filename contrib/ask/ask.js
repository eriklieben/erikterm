// erikterm's page of questions: the buttons, a note and images (chosen, pasted or dropped) below each <article data-key>, answers that survive a reload, and
// "Send to agent". A page with controls of its own calls erikterm.send({ key: answer, ... }) instead. Served by anything but `erikterm cli ask`, or once that has ended, it offers "Copy answers" instead.
(() => {
  const questions = [...document.querySelectorAll('article[data-key]')];
  const store = 'erikterm-ask:' + location.pathname + ':' + document.title;
  let served = !!document.querySelector('meta[name="erikterm-ask"]'), sent = false, answers = {};
  const images = new Map(); // question -> [{ blob, url }]; not kept over a reload: the page warns
  const imageTypes = ['image/png', 'image/jpeg', 'image/gif', 'image/webp'], maxImage = 20 * 1024 * 1024;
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
  const imagesOf = q => images.get(q) || [];
  const given = q => !!(of(q).answer || of(q).note || imagesOf(q).length);

  for (const q of questions) {
    const box = make('div', { className: 'ask-answer' });
    const buttons = (q.dataset.choices || 'Yes|No').split('|').map(c => c.trim()).filter(Boolean).map(choice => {
      const b = make('button', { type: 'button', textContent: choice, className: choice.toLowerCase() === 'no' ? 'no' : '' });
      b.onclick = () => { of(q).answer = of(q).answer === choice ? undefined : choice; show(); };
      return b;
    });
    const note = make('input', { value: of(q).note || '', placeholder: served ? 'Add a note, or paste an image' : 'Add a note', maxLength: 2000 });
    const choose = make('input', { type: 'file', accept: 'image/*', multiple: true, hidden: true });
    choose.onchange = () => { add(q, choose.files); choose.value = ''; };
    const image = make('button', { type: 'button', className: 'ask-add', textContent: 'Add image', title: 'Or paste one, or drop it on this question' });
    image.onclick = () => choose.click();
    const strip = make('div', { className: 'ask-images' }), problem = make('p', { className: 'ask-problem' });
    problem.setAttribute('role', 'alert');
    q.askProblem = text => { problem.textContent = text; problem.hidden = !text; };
    q.askProblem('');
    note.setAttribute('aria-label', 'Note: ' + heading(q));
    note.oninput = () => { of(q).note = note.value.trim() || undefined; show(); };
    box.append(...buttons, note, image, choose);
    q.append(box, strip, problem);
    q.addEventListener('dragover', e => { if (takes(e.dataTransfer)) { e.preventDefault(); q.classList.add('ask-drop'); } });
    q.addEventListener('dragleave', e => { if (!q.contains(e.relatedTarget)) q.classList.remove('ask-drop'); });
    q.addEventListener('drop', e => {
      q.classList.remove('ask-drop');
      if (takes(e.dataTransfer)) { e.preventDefault(); add(q, e.dataTransfer.files); }
    });
    q.askShow = () => {
      for (const b of buttons) { b.setAttribute('aria-pressed', String(b.textContent === of(q).answer)); b.disabled = sent; }
      note.disabled = sent;
      image.hidden = !served && !sent;
      image.disabled = sent;
      strip.replaceChildren(...imagesOf(q).map((one, i) => {
        const remove = make('button', { type: 'button', textContent: '×', title: 'Remove', hidden: sent });
        remove.setAttribute('aria-label', `Remove image ${i + 1}`);
        remove.onclick = () => { URL.revokeObjectURL(one.url); images.set(q, imagesOf(q).filter(o => o !== one)); show(); };
        return make('div', {}, make('img', { src: one.url, alt: `Your image ${i + 1}` }), remove);
      }));
    };
  }

  const takes = data => served && !sent && [...(data?.types || [])].includes('Files');

  /** Adds image files to a question; a kind the agent may not read becomes a PNG. */
  async function add(q, files) {
    q.askProblem('');
    for (const file of [...files]) {
      const blob = imageTypes.includes(file.type) ? file : await png(file);
      if (!blob) q.askProblem(`${file.name || 'That'} isn't an image this browser can read.`);
      else if (blob.size > maxImage) q.askProblem(`${file.name || 'That image'} is larger than 20 MB.`);
      else images.set(q, [...imagesOf(q), { blob, url: URL.createObjectURL(blob) }]);
    }
    show();
  }

  async function png(file) {
    try {
      const picture = await createImageBitmap(file), canvas = make('canvas', { width: picture.width, height: picture.height });
      canvas.getContext('2d').drawImage(picture, 0, 0);
      return await new Promise(done => canvas.toBlob(done, 'image/png'));
    } catch { return null; }
  }

  // A pasted image goes to the question with the focus, else the one under the pointer, else the only one.
  document.addEventListener('paste', e => {
    const files = [...(e.clipboardData?.files || [])].filter(f => f.type.startsWith('image/'));
    if (!files.length || !served || sent || !questions.length) return;
    e.preventDefault();
    const q = document.activeElement?.closest('article[data-key]') || document.querySelector('article[data-key]:hover') || (questions.length === 1 ? questions[0] : null);
    if (q) add(q, files);
    else count.textContent = 'Click in the question the image is for, then paste it again.';
  });
  addEventListener('beforeunload', e => { if (!sent && questions.some(q => imagesOf(q).length)) e.preventDefault(); });

  function show() {
    const done = questions.filter(given).length;
    questions.forEach(q => q.askShow());
    count.textContent = sent ? 'Sent to the agent. You can close this page.' : `${done} of ${questions.length} answered`;
    fill.style.width = (questions.length ? 100 * done / questions.length : 0) + '%';
    send.textContent = sent ? 'Sent ✓' : served ? 'Send to agent' : 'Copy answers';
    send.disabled = sent || !done;
    try { localStorage.setItem(store, JSON.stringify(answers)); } catch { /* a private window */ }
  }

  const all = () => questions.map(q => ({ key: q.dataset.key, question: heading(q), answer: of(q).answer || null, note: of(q).note || null, images: imagesOf(q).map(i => i.blob) }));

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

  class Refused extends Error {}
  const uploaded = new Map(); // blob -> its name there: a second try doesn't save it again

  async function upload(key, blobs) {
    for (const blob of blobs.filter(b => !uploaded.has(b))) {
      const reply = await fetch('images?' + encodeURIComponent(key), { method: 'POST', body: blob });
      if (!reply.ok) throw new Refused(reply.status === 413 ? 'At most 40 images can go along. Remove some and send again.' : `An image for "${key}" couldn't be saved. Remove it and send again.`);
      uploaded.set(blob, await reply.text());
    }
    return blobs.map(b => uploaded.get(b));
  }

  /** Sends the answers to the agent; false when it isn't waiting. */
  async function post(list) {
    if (!served || sent) return false;
    try {
      const answers = [];
      for (const a of list) answers.push({ ...a, images: await upload(a.key, a.images || []) });
      const reply = await fetch('answers', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ answers }) });
      sent = reply.ok;
    } catch (e) {
      if (e instanceof Refused) throw e;
      /* else the command has ended */
    }
    served = sent;
    show();
    return sent;
  }

  send.onclick = async () => {
    if (!served) return copy(all());
    send.disabled = true;
    try {
      if (!await post(all())) count.textContent = 'The agent is no longer waiting. Copy your answers instead' + (images.size ? ' (without the images).' : '.');
    } catch (e) {
      show();
      count.textContent = e.message;
    }
  };

  window.erikterm = {
    /** For a page with controls of its own: { key: 'answer' } or [{ key, answer, note, images: [File or Blob] }]. True: sent. False: copied, as nobody waits. */
    async send(given) {
      const list = (Array.isArray(given) ? given : Object.entries(given).map(([key, answer]) => ({ key, answer })))
        .map(a => ({ key: String(a.key), question: a.question ?? null, answer: a.answer == null ? null : String(a.answer), note: a.note == null ? null : String(a.note), images: [...(a.images || [])] }));
      if (await post(list)) return true;
      await copy(list);
      return false;
    },
  };
  show();
})();
