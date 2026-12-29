// erikterm's page of questions: the buttons or choices, a note and images (chosen, pasted or dropped) below each <article data-key>, spots marked in a
// <figure data-point>, answers that survive a reload, "Send to agent", diagrams (<pre class="mermaid">), and every picture large when it is clicked. A page with controls of its own calls erikterm.send({ key: answer, ... }) instead. Served by anything but `erikterm cli ask`, or once that has ended, it offers "Copy answers" instead.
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
  const accept = make('button', { type: 'button', textContent: 'Accept recommended', title: 'For the questions you have not answered yet' });
  const bar = make('div', { className: 'ask-bar' }, count, make('span', { className: 'ask-meter' }, fill), accept, send);
  count.setAttribute('role', 'status');
  if (questions.length) questions[0].before(bar);

  const heading = q => (q.querySelector('h1,h2,h3,h4')?.textContent || q.dataset.key).trim();
  const of = q => Object.hasOwn(answers, q.dataset.key) ? answers[q.dataset.key] : (answers[q.dataset.key] = {});
  const imagesOf = q => images.get(q) || [];
  const marksOf = q => (of(q).marks ||= []);
  const given = q => !!(of(q).answer || of(q).note || imagesOf(q).length || marksOf(q).length);

  // <ul data-options><li data-name="Blue" data-recommended>Why, in a line, or a picture.</li></ul> in a question: one can be chosen, with data-multiple on the article any number.
  function options(q, list) {
    const many = q.hasAttribute('data-multiple');
    const inputs = [...list.children].map(item => {
      const name = item.dataset.name || item.textContent.trim(), input = make('input', { type: many ? 'checkbox' : 'radio', name: 'ask-' + q.dataset.key, value: name });
      const title = make('span', {}, make('b', { textContent: name }));
      input.askRecommended = item.hasAttribute('data-recommended');
      if (input.askRecommended) title.append(make('span', { className: 'ask-tag', textContent: 'recommended' }));
      input.onchange = () => { of(q).answer = inputs.filter(i => i.checked).map(i => i.value).join(' + ') || undefined; show(); };
      // A chosen one can be taken back, as a button can.
      input.onclick = () => { if (!many && of(q).answer === name) { of(q).answer = undefined; show(); } };
      const why = make('span', { className: 'ask-why' }, ...(item.dataset.name ? item.childNodes : []));
      item.replaceWith(make('label', {}, input, title, ...(why.textContent.trim() || why.children.length ? [why] : [])));
      return input;
    });
    const set = make('fieldset', { className: 'ask-options' }, make('legend', { textContent: many ? 'Choose any number' : 'Choose one' }), ...list.children);
    list.replaceWith(set);
    q.askRecommend = () => {
      if (of(q).answer) return;
      of(q).answer = inputs.filter(i => i.askRecommended).slice(0, many ? undefined : 1).map(i => i.value).join(' + ') || undefined;
    };
    q.askRecommends = () => !of(q).answer && inputs.some(i => i.askRecommended);
    return () => {
      const chosen = (of(q).answer || '').split(' + ');
      for (const i of inputs) { i.checked = many ? chosen.includes(i.value) : of(q).answer === i.value; i.disabled = sent; }
    };
  }

  // <figure data-point><img></figure>: a click marks a spot, a drag a box, each with a note. The agent gets the picture with the marks drawn on it.
  function pointing(q, figure, number) {
    const img = figure.querySelector('img');
    if (!img) return () => {};
    const box = make('div', { className: 'ask-point' }), list = make('div', { className: 'ask-marks' });
    const mine = () => marksOf(q).filter(m => m.picture === number);
    let start, moving;
    img.replaceWith(box);
    img.draggable = false;
    box.append(img);
    figure.append(list);
    const at = e => {
      const r = box.getBoundingClientRect(), within = v => Math.min(1, Math.max(0, v));
      return [within((e.clientX - r.x) / r.width), within((e.clientY - r.y) / r.height)];
    };
    const draw = () => {
      box.querySelectorAll('.ask-mark').forEach(m => m.remove());
      mine().forEach((m, i) => {
        const mark = make('div', { className: 'ask-mark' + (isSpot(m) ? ' ask-spot' : '') }, make('b', { textContent: i + 1 }));
        Object.assign(mark.style, { left: m.x * 100 + '%', top: m.y * 100 + '%', width: isSpot(m) ? '' : m.w * 100 + '%', height: isSpot(m) ? '' : m.h * 100 + '%' });
        box.append(mark);
      });
    };
    const rows = () => list.replaceChildren(...mine().map((m, i) => {
      const note = make('input', { value: m.note || '', placeholder: 'What about this spot?', maxLength: 500, disabled: sent }), remove = make('button', { type: 'button', textContent: 'Remove', hidden: sent });
      note.setAttribute('aria-label', `Note for mark ${i + 1}`);
      note.oninput = () => { m.note = note.value.trim() || undefined; show(); };
      remove.setAttribute('aria-label', `Remove mark ${i + 1}`);
      remove.onclick = () => { of(q).marks = marksOf(q).filter(o => o !== m); rows(); show(); };
      return make('div', {}, make('b', { textContent: i + 1 }), note, remove);
    }));
    box.onpointerdown = e => {
      if (sent || e.button || e.target.closest('button')) return;
      box.setPointerCapture(e.pointerId);
      start = at(e);
      moving = { picture: number, x: start[0], y: start[1], w: 0, h: 0 };
      marksOf(q).push(moving);
      draw();
    };
    box.onpointermove = e => {
      if (!moving) return;
      const [x, y] = at(e);
      Object.assign(moving, { x: Math.min(start[0], x), y: Math.min(start[1], y), w: Math.abs(x - start[0]), h: Math.abs(y - start[1]) });
      draw();
    };
    box.onpointercancel = () => { if (moving) { of(q).marks = marksOf(q).filter(m => m !== moving); moving = null; draw(); } };
    box.onpointerup = () => {
      if (!moving) return;
      moving = null;
      rows();
      show();
      list.lastElementChild?.querySelector('input').focus();
    };
    (q.askPictures ||= []).push({ img, box, mine });
    rows();
    return () => { draw(); if (sent) rows(); };
  }
  const isSpot = m => m.w < .01 && m.h < .015;

  /** The picture with its marks on it, as the user sees them. */
  async function marked({ img, box, mine }) {
    await img.decode().catch(() => {});
    const canvas = make('canvas', { width: img.naturalWidth || 1, height: img.naturalHeight || 1 }), c = canvas.getContext('2d');
    const scale = canvas.width / (box.clientWidth || canvas.width), style = getComputedStyle(document.documentElement);
    c.drawImage(img, 0, 0, canvas.width, canvas.height);
    Object.assign(c, { lineWidth: 3 * scale, textAlign: 'center', textBaseline: 'middle', font: `700 ${14 * scale}px system-ui`, strokeStyle: style.getPropertyValue('--bad') });
    mine().forEach((m, i) => {
      const x = m.x * canvas.width, y = m.y * canvas.height;
      if (!isSpot(m)) c.strokeRect(x, y, m.w * canvas.width, m.h * canvas.height);
      c.fillStyle = style.getPropertyValue('--bad');
      c.beginPath();
      c.arc(x, y, 13 * scale, 0, 7);
      c.fill();
      c.fillStyle = style.getPropertyValue('--on');
      c.fillText(i + 1, x, y);
    });
    return new Promise(done => canvas.toBlob(done, 'image/png'));
  }
  const pointed = q => (q.askPictures || []).filter(p => p.mine().length);
  const noteOf = q => [of(q).note, ...pointed(q).flatMap(p => p.mine().map((m, i) => `mark ${i + 1}${pointed(q).length > 1 ? ' in ' + (p.img.alt || p.img.getAttribute('src')) : ''}: ${m.note || 'no note'}`))].filter(Boolean).join('; ') || null;

  for (const q of questions) {
    const box = make('div', { className: 'ask-answer' });
    const choices = q.querySelector('ul[data-options],ol[data-options]'), showOptions = choices && options(q, choices);
    const showMarks = [...q.querySelectorAll('figure[data-point]')].map((figure, i) => pointing(q, figure, i));
    const buttons = (choices ? '' : q.dataset.choices || (showMarks.length ? '' : 'Yes|No')).split('|').map(c => c.trim()).filter(Boolean).map(choice => {
      const b = make('button', { type: 'button', textContent: choice, className: choice.toLowerCase() === 'no' ? 'no' : '' });
      b.onclick = () => { of(q).answer = of(q).answer === choice ? undefined : choice; show(); };
      return b;
    });
    const note = make('input', { value: of(q).note || '', placeholder: (choices ? 'Something else, or a note' : 'Add a note') + (served ? ', or paste an image' : ''), maxLength: 2000 });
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
      showOptions?.();
      showMarks.forEach(f => f());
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
    count.textContent = sent ? 'Sent to the agent. A next question shows up here, or you can close this page.' : `${done} of ${questions.length} answered`;
    fill.style.width = (questions.length ? 100 * done / questions.length : 0) + '%';
    send.textContent = sent ? 'Sent ✓' : served ? 'Send to agent' : 'Copy answers';
    send.disabled = sent || !done;
    accept.hidden = sent || !questions.some(q => q.askRecommends?.());
    try {
      if (sent) localStorage.removeItem(store); // a follow-up at this address starts empty
      else localStorage.setItem(store, JSON.stringify(answers));
    } catch { /* a private window */ }
  }

  const all = pictures => Promise.all(questions.map(async q => ({
    key: q.dataset.key, question: heading(q), answer: of(q).answer || null, note: noteOf(q),
    images: pictures ? [...(await Promise.all(pointed(q).map(marked))).filter(Boolean), ...imagesOf(q).map(i => i.blob)] : [],
  })));
  accept.onclick = () => { questions.forEach(q => q.askRecommend?.()); show(); };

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

  // The agent's next page comes at the same address: this tab then shows it. It looks for two hours.
  const round = async () => {
    const reply = await fetch('ask-round');
    return reply.ok ? reply.text() : null;
  };
  let mine = null;
  if (served) round().then(r => { mine = r; }, () => { /* the command has ended */ });
  function followUp() {
    const until = Date.now() + 2 * 3600e3;
    const look = async () => {
      try {
        const now = await round();
        if (now && now !== mine) return location.reload();
      } catch { /* there is none yet */ }
      if (Date.now() < until) setTimeout(look, 2000);
    };
    if (mine) setTimeout(look, 1000);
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
    if (sent) followUp();
    return sent;
  }

  send.onclick = async () => {
    if (!served) return copy(await all(false));
    send.disabled = true;
    try {
      if (!await post(await all(true))) count.textContent = 'The agent is no longer waiting. Copy your answers instead' + (images.size || questions.some(q => pointed(q).length) ? ' (without the images).' : '.');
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

  // The colours follow the terminal's theme while the page is in sight; "ask-colours" tells what has drawn with them.
  const sheet = make('style', {}), looks = () => ['--bg', '--fg', '--accent', '--ok', '--bad'].map(n => getComputedStyle(document.documentElement).getPropertyValue(n)).join();
  document.querySelector('link[href$="ask.css"]')?.after(sheet);
  let next;
  async function follow() {
    clearTimeout(next);
    if (!served || !sheet.isConnected) return;
    if (!document.hidden) {
      try {
        const reply = await fetch('ask-theme.css');
        if (!reply.ok) return next = 0; // another server, or an erikterm that doesn't tell
        const css = await reply.text(), before = looks();
        if (css !== sheet.textContent) sheet.textContent = css;
        if (looks() !== before) dispatchEvent(new Event('ask-colours'));
      } catch { return next = 0; /* the command has ended */ }
    }
    next = setTimeout(follow, 2000);
  }
  document.addEventListener('visibilitychange', () => { if (next && !document.hidden) follow(); });
  follow();
})();

// Every picture on the page, large, one after the other: click one, then the arrow keys, the buttons or the small pictures below.
(() => {
  const el = (t, p = {}, ...c) => { const e = Object.assign(document.createElement(t), p); e.append(...c); return e; };
  const button = (className, label, text) => { const b = el('button', { type: 'button', className, title: label, textContent: text }); b.setAttribute('aria-label', label); return b; };
  const pictures = ['figure img', '.ask-diagram img', '.ask-images img', '.ask-options img'].map(s => s + ':not(a img, button img)').join(), clicked = '.ask-point, .ask-options'; // in those a click does something else: a button enlarges
  const count = el('span', { className: 'g-count' }), caption = el('strong'), size = button('g-size', 'Actual size (Z)', '100%'), close = button('g-close', 'Close (Esc)', '✕');
  const sheet = el('div', { className: 'g-sheet' }), stage = el('div', { className: 'g-stage' }, sheet), prev = button('g-prev', 'Previous (←)', '‹'), next = button('g-next', 'Next (→)', '›'), strip = el('div', { className: 'g-strip' });
  const box = el('dialog', { className: 'gallery' }, el('header', {}, count, caption, size, close), el('div', { className: 'g-main' }, prev, stage, next), strip);
  box.setAttribute('aria-label', 'Pictures'); document.body.append(box);
  let list = [], at = 0, large = false, natural = [1, 1];

  const captionOf = i => i.closest('figure')?.querySelector('figcaption')?.textContent.trim() || i.alt || '';
  const vector = i => i.src.startsWith('data:image/svg') || /\.svg($|\?)/.test(i.src);
  const fit = () => { const s = Math.min(stage.clientWidth / natural[0], stage.clientHeight / natural[1]); return vector(list[at]) ? s : Math.min(s, 1.5); };
  // Large: the picture's own pixels, or twice what fits when that is more. `spot`: the point (0 to 1) to keep in the middle.
  function lay(spot = [.5, .5]) {
    const f = fit(), s = large ? Math.max(1, f * 2) : f; sheet.style.width = natural[0] * s + 'px'; sheet.style.height = natural[1] * s + 'px';
    stage.classList.toggle('g-large', large); size.textContent = large ? 'Fit' : '100%'; size.title = large ? 'Fit the window (Z)' : 'Actual size (Z)'; size.setAttribute('aria-label', size.title);
    stage.scrollLeft = sheet.clientWidth * spot[0] - stage.clientWidth / 2; stage.scrollTop = sheet.clientHeight * spot[1] - stage.clientHeight / 2;
  }
  const middle = () => [(stage.scrollLeft + stage.clientWidth / 2) / sheet.clientWidth, (stage.scrollTop + stage.clientHeight / 2) / sheet.clientHeight];
  function go(n) {
    const spot = middle(), before = natural; at = (n + list.length) % list.length;
    const img = list[at], marks = [...(img.closest('.ask-point')?.querySelectorAll('.ask-mark') || [])].map(m => m.cloneNode(true));
    natural = [img.naturalWidth || 800, img.naturalHeight || 600];
    // Two pictures of one size (a before and an after) stay at the same spot, so going back and forth shows what changed.
    const same = before[0] === natural[0] && before[1] === natural[1]; if (!same) large = false;
    sheet.replaceChildren(el('img', { src: img.src, alt: img.alt, draggable: false }), ...marks);
    count.textContent = `${at + 1} of ${list.length}`; caption.textContent = captionOf(img); prev.hidden = next.hidden = strip.hidden = list.length < 2;
    [...strip.children].forEach((b, i) => { b.setAttribute('aria-current', i === at); if (i === at) b.scrollIntoView({ block: 'nearest', inline: 'nearest' }); });
    lay(same ? spot : undefined);
  }
  function open(img) {
    list = [...document.querySelectorAll(pictures)]; large = false; natural = [1, 1];
    strip.replaceChildren(...list.map((p, i) => { const b = button('', captionOf(p) || `Picture ${i + 1}`, ''); b.append(el('img', { src: p.src, alt: '' })); b.onclick = () => go(i); return b; }));
    box.showModal(); go(Math.max(0, list.indexOf(img))); stage.focus();
  }

  prev.onclick = () => go(at - 1); next.onclick = () => go(at + 1); close.onclick = () => box.close();
  size.onclick = () => { large = !large; lay(); };
  let drag; stage.tabIndex = -1;
  stage.onpointerdown = e => { if (e.button) return; drag = { x: e.clientX, y: e.clientY, l: stage.scrollLeft, t: stage.scrollTop, moved: false }; if (e.pointerType === 'mouse') stage.setPointerCapture(e.pointerId); };
  stage.onpointermove = e => { if (!drag) return; const [x, y] = [e.clientX - drag.x, e.clientY - drag.y]; if (Math.hypot(x, y) > 5) drag.moved = true; if (large && drag.moved && e.pointerType === 'mouse') { stage.scrollLeft = drag.l - x; stage.scrollTop = drag.t - y; } };
  stage.onpointercancel = () => drag = null;
  stage.onpointerup = e => {
    const d = drag; drag = null; if (!d) return; const x = e.clientX - d.x;
    if (d.moved) { if (!large && Math.abs(x) > 60) go(at + (x < 0 ? 1 : -1)); return; } // a swipe
    const r = sheet.getBoundingClientRect(), p = [(e.clientX - r.x) / r.width, (e.clientY - r.y) / r.height];
    if (p.some(v => v < 0 || v > 1)) return box.close(); // beside the picture
    large = !large; lay(p);
  };
  box.onkeydown = e => { const k = { Escape: () => box.close(), ArrowLeft: () => go(at - 1), ArrowRight: () => go(at + 1), Home: () => go(0), End: () => go(-1), z: () => size.click(), Z: () => size.click() }[e.key]; if (k && !e.ctrlKey && !e.metaKey && !e.altKey) { e.preventDefault(); k(); } };
  addEventListener('resize', () => box.open && lay(middle()));

  document.addEventListener('click', e => { const i = e.target.closest?.(pictures); if (i && !e.defaultPrevented && !i.closest(clicked)) open(i); });
  // Pictures come later too (diagrams, the user's own): each can be reached with Tab, and one to point at has a button for it.
  const ready = () => {
    for (const i of document.querySelectorAll(pictures)) {
      if (i.askLarge) continue;
      i.askLarge = true;
      if (i.closest(clicked)) {
        const b = button('g-open', 'Enlarge', '⤢ Enlarge');
        b.onclick = e => { e.preventDefault(); open(i); };
        if (!i.closest('.ask-point')) { const around = el('span', { className: 'ask-picture' }); i.replaceWith(around); around.append(i); }
        i.after(b);
      } else {
        i.tabIndex = 0;
        i.setAttribute('role', 'button');
        i.addEventListener('keydown', e => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(i); } });
      }
    }
  };
  ready(); new MutationObserver(ready).observe(document.body, { childList: true, subtree: true });
})();

// <pre class="mermaid">flowchart LR ...</pre>: drawn by Mermaid in the page's colours. erikterm serves the script; without it the diagram's text stays.
// It runs in a frame that can reach neither this page nor the network, and what it draws comes back as an image.
(async () => {
  const sources = [...document.querySelectorAll('pre.mermaid')];
  if (!sources.length) return;
  const make = (tag, props, ...children) => { const e = Object.assign(document.createElement(tag), props); e.append(...children); return e; };
  const boxes = sources.map(pre => { const box = make('div', { className: 'ask-diagram' }); pre.replaceWith(box); box.append(pre); return box; });
  const say = (box, text) => box.append(make('p', { className: 'ask-problem', textContent: text }));

  // Without Mermaid the user is asked once, on a bar; after a "Not now" there is only a button at the first diagram.
  const get = () => fetch('ask-mermaid.js');
  async function permission(asked) {
    const yes = make('button', { type: 'button', className: 'ask-send', textContent: 'Download' }), no = make('button', { type: 'button', textContent: 'Not now' });
    const text = make('p', {}, make('strong', { textContent: 'This page has diagrams. ' }), 'To draw them, erikterm needs Mermaid (free, MIT licence, 5 MB from npmjs.org). It is kept on this computer, and erikterm looks for a newer version at most once a week.');
    const bar = make('div', { className: 'ask-permit' }, text, yes, no), draw = make('button', { type: 'button', textContent: 'Draw the diagrams…' });
    bar.setAttribute('role', 'region');
    bar.setAttribute('aria-label', 'Download Mermaid');
    const tell = answer => fetch('mermaid', { method: 'POST', body: answer });
    draw.onclick = () => { draw.remove(); document.body.prepend(bar); bar.scrollIntoView({ block: 'nearest' }); yes.focus(); };
    if (asked) boxes[0].append(draw); else document.body.prepend(bar);
    return new Promise(done => {
      no.onclick = () => { bar.remove(); boxes[0].append(draw); tell('no').catch(() => { /* the command has ended */ }); };
      yes.onclick = async () => {
        yes.disabled = no.disabled = true;
        yes.textContent = 'Downloading…';
        let problem = 'erikterm no longer serves this page.';
        try {
          const reply = await tell('yes');
          if (reply.ok) { bar.remove(); return done(); }
          problem = await reply.text();
        } catch { /* the command has ended */ }
        text.textContent = problem;
        yes.disabled = no.disabled = false;
        yes.textContent = 'Try again';
      };
    });
  }

  let code;
  try {
    let reply = await get();
    if (reply.status === 403) {
      await permission(await reply.text() === 'declined');
      reply = await get();
    }
    if (!reply.ok) throw new Error(reply.status === 503 ? await reply.text() : 'Diagrams are drawn when erikterm serves the page.');
    code = await reply.text();
  } catch (e) { return say(boxes[0], e.message); }

  let frame;
  const shown = [...sources];
  function draw() {
    const probe = make('canvas', {}).getContext('2d');
    const color = name => { probe.fillStyle = '#808080'; probe.fillStyle = getComputedStyle(document.documentElement).getPropertyValue(name).trim(); return probe.fillStyle.slice(0, 7); };
    const channels = hex => [1, 3, 5].map(i => parseInt(hex.slice(i, i + 2), 16));
    const mix = (a, b, part) => '#' + channels(a).map((v, i) => Math.round(v + (channels(b)[i] - v) * part).toString(16).padStart(2, '0')).join('');
    const [bg, fg, muted, line, accent, ok, bad] = ['--bg', '--fg', '--muted', '--line', '--accent', '--ok', '--bad'].map(color);
    const [box, second, faint] = [mix(bg, accent, .16), mix(bg, ok, .16), mix(bg, fg, .05)];
    const themeVariables = {
      darkMode: channels(bg)[1] < channels(fg)[1], background: bg, fontFamily: 'system-ui, sans-serif', fontSize: '16px', textColor: fg, titleColor: fg, lineColor: muted,
      mainBkg: box, primaryColor: box, primaryTextColor: fg, primaryBorderColor: accent, nodeTextColor: fg, secondaryColor: second, secondaryTextColor: fg, secondaryBorderColor: ok,
      tertiaryColor: faint, tertiaryTextColor: fg, tertiaryBorderColor: line, clusterBkg: faint, clusterBorder: line, edgeLabelBackground: bg,
      noteBkgColor: second, noteTextColor: fg, noteBorderColor: ok, actorBkg: box, actorBorder: accent, actorTextColor: fg, actorLineColor: line, signalColor: muted, signalTextColor: fg,
      labelBoxBkgColor: faint, labelBoxBorderColor: line, labelTextColor: fg, loopTextColor: muted, activationBkgColor: mix(bg, accent, .3), activationBorderColor: accent, sequenceNumberColor: bg,
      errorBkgColor: mix(bg, bad, .2), errorTextColor: fg,
    };
    const config = { startOnLoad: false, securityLevel: 'strict', theme: 'base', themeVariables, htmlLabels: false, flowchart: { htmlLabels: false } };
    const inline = text => text.replace(/<\/script/gi, '<\\/script').replace(/<!--/g, '<\\!--');
    frame?.remove();
    const mine = frame = make('iframe', { title: 'Draws the diagrams', sandbox: 'allow-scripts', tabIndex: -1, className: 'ask-draws' });
    frame.setAttribute('aria-hidden', 'true');
    frame.srcdoc = `<!doctype html><meta http-equiv="Content-Security-Policy" content="default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'"><body><script>${inline(code)}<\/script><script>
      mermaid.initialize(${JSON.stringify(config).replace(/</g, '\\u003c')});
      onmessage = async e => {
        for (const [i, text] of e.data.entries()) {
          try { parent.postMessage({ i, svg: (await mermaid.render('d' + i, text)).svg }, '*'); }
          catch (x) { parent.postMessage({ i, error: String(x.message || x) }, '*'); }
        }
      };
      parent.postMessage({ ready: true }, '*');<\/script>`;

    // A <br> in a label is an element by now; Mermaid wants its text.
    const textOf = pre => { const copy = pre.cloneNode(true); copy.querySelectorAll('br').forEach(b => b.replaceWith('<br/>')); return copy.textContent; };
    let left = sources.length;
    addEventListener('message', function drawn(e) {
      if (mine !== frame) return removeEventListener('message', drawn); // drawn again since, in other colours
      if (e.source !== frame.contentWindow) return;
      if (e.data.ready) return frame.contentWindow.postMessage(sources.map(textOf), '*');
      const { i, svg, error } = e.data;
      if (--left === 0) { removeEventListener('message', drawn); setTimeout(() => mine.remove()); }
      boxes[i].querySelector('.ask-problem')?.remove();
      if (error) return say(boxes[i], 'This diagram has a mistake: ' + error);
      const drawing = new DOMParser().parseFromString(svg, 'image/svg+xml').documentElement, size = (drawing.getAttribute('viewBox') || '').split(/[ ,]+/).map(Number);
      if (size.length !== 4 || !(size[2] > 0 && size[3] > 0)) return say(boxes[i], "This diagram couldn't be drawn.");
      drawing.setAttribute('width', size[2]);
      drawing.setAttribute('height', size[3]);
      drawing.style.maxWidth = '';
      const src = 'data:image/svg+xml,' + encodeURIComponent(new XMLSerializer().serializeToString(drawing));
      if (shown[i] !== sources[i]) return shown[i].src = src;
      shown[i] = make('img', { src, alt: sources[i].dataset.alt || 'Diagram', width: size[2], height: size[3] });
      sources[i].replaceWith(shown[i]);
    });
    document.body.append(frame);
  }
  draw();
  addEventListener('ask-colours', draw);
})();
